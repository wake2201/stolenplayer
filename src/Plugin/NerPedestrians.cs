// W11 NER adapter: pedestrians (original SidewalkAI, scene objects of the region scene; drivers of traffic cars belong to NerTraffic).
// Original facts (Cecil, 1.27c): SidewalkSpawner.<Start>d__3 places the scene's npcObjects after 0.2 s on random spawnTransforms
//   (no Instantiate: census identity). SidewalkAI.OnEnable IL_0012 binds ONE PlayerScript (FindGameObjectWithTag "Player");
//   Update reads PS.transform / illegal / is_in_vehicle / isPoliceChase (IL_06af..IL_1120) and calls StartPoliceChase (IL_073a,
//   IL_09d4, IL_0df0) / GetTazed (IL_10e2) on it. IsSeen / IsNotSeen only write sees_player (RaySensor callbacks).
// Simulator: the original SidewalkAI runs; pose / dominant clip / flags / walk state go out in the NER stream.
// Observer: SidewalkAI.Update and the decision entry points are skipped on the observed native, RichAI is disabled, the
//   transform follows the interpolated stream, the same original clip plays on the original Animation, the "!" / "?" sprite and
//   the minimap colour follow the original rules (NerPedestrianRules) from the simulator's state.
// Ragdoll (SidewalkAI.ActivateRagdoll(Transform) IL_0000..IL_0091: onceRagdoll guard, Destroy(gameObject), Instantiate(Ragdoll),
//   AddForce(hitter.forward * 400), Update_Last_Location, StartPoliceChase(starsAmount, null)): runs as the original on the PC
//   whose car / crowbar / trigger hit the pedestrian (that player's own police consequence); the other PC replays the same
//   method inside the NerHits scope (player-side calls skipped). Owner hit -> Ragdoll + Despawn events; observer hit -> Ragdoll
//   action to the owner, which replays it and emits the events (the hitter's PC already has its ragdoll: the event is a no-op there).
// W11.2: a pedestrian perceives both players (NerActors + NerContext: observed copies forward IsSeen / IsNotSeen, the simulator
//   runs SidewalkAI for the selected target with PS.transform redirected to the target's avatar; 0.38.1: simulating PC only).
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class NerPedestrians : NerAdapter
    {
        static NerPedestrians _inst;
        static long _skipped, _refused;
        internal static readonly string[] Refused = { "IsSeen", "IsNotSeen", "SpotMe", "Surprised", "ChasePlayer", "ChooseNewPoint", "BackToSidewalk", "SetTriggerRange", "PlayAngry", "CheckRecognize" };

        sealed class X { public NerClips Clips; public Behaviour Agent; public bool AgentWas; public int MarkKey; public float SeeT; public int MiniSeen = -1; public bool Police; }

        Harmony _h;
        readonly List<KeyValuePair<uint, Component>> _census = new List<KeyValuePair<uint, Component>>();
        readonly Dictionary<int, NerEntity> _byIid = new Dictionary<int, NerEntity>();
        readonly HashSet<int> _gone = new HashSet<int>();
        Func<object, bool> _esc, _sees, _call, _sit, _surprised, _isCar, _chasing, _walking, _idling, _back, _illegal, _once, _isPolice;
        Func<object, float> _peace; Func<object, object> _agent, _sprite, _mini, _gm; Func<object, Animation> _anim; Func<object, object> _gmEx, _gmQ;
        Action<object, bool> _setEsc, _setSees, _setCall, _setSurprised, _setChasing, _setWalking, _setIdling, _setBack, _setIllegal; Action<object, float> _setPeace;
        FieldInfo _miniColor; MethodInfo _ragdoll, _teleport;
        // 0.1.2 recognition (Recognition.cs (A)): the other player's recognizePlayer slot per pedestrian
        static Func<object, bool> _recog; static Action<object, bool> _setRecog; static Action<object> _checkRecog;
        internal static readonly RecognitionArm Arm = new RecognitionArm();
        bool _markOk;
        long _registered, _cars, _ragdollLocal, _ragdollSent, _ragdollReplayed, _ragdollStale, _takeovers, _marks, _snaps;
        static double Now { get { return Time.realtimeSinceStartup; } }

        public override string Name { get { return "pedestrians"; } }
        public override NerKind[] Kinds { get { return new[] { NerKind.Pedestrian }; } }

        public NerPedestrians()
        {
            var sw = AccessTools.TypeByName("SidewalkAI"); var gmT = AccessTools.TypeByName("GameManager"); var miniT = AccessTools.TypeByName("bl_MiniMapItem");
            if (sw == null || gmT == null) throw new Exception("SidewalkAI / GameManager not found");
            _esc = Fast.Getter<bool>(sw, "escape"); _sees = Fast.Getter<bool>(sw, "sees_player"); _call = Fast.Getter<bool>(sw, "callCops"); _sit = Fast.Getter<bool>(sw, "sitting");
            _surprised = Fast.Getter<bool>(sw, "surprised"); _isCar = Fast.Getter<bool>(sw, "isCar"); _chasing = Fast.Getter<bool>(sw, "chasingPlayer"); _walking = Fast.Getter<bool>(sw, "walking");
            _idling = Fast.Getter<bool>(sw, "idling"); _back = Fast.Getter<bool>(sw, "walkingBack"); _illegal = Fast.Getter<bool>(sw, "seeing_illegal"); _once = Fast.Getter<bool>(sw, "onceRagdoll");
            _isPolice = Fast.Getter<bool>(sw, "isPolice"); _peace = Fast.Getter<float>(sw, "peace_amount"); _agent = Fast.Getter<object>(sw, "agent"); _anim = Fast.Getter<Animation>(sw, "anim");
            _setEsc = Fast.Setter<bool>(sw, "escape"); _setSees = Fast.Setter<bool>(sw, "sees_player"); _setCall = Fast.Setter<bool>(sw, "callCops"); _setSurprised = Fast.Setter<bool>(sw, "surprised");
            _setChasing = Fast.Setter<bool>(sw, "chasingPlayer"); _setWalking = Fast.Setter<bool>(sw, "walking"); _setIdling = Fast.Setter<bool>(sw, "idling"); _setBack = Fast.Setter<bool>(sw, "walkingBack");
            _setIllegal = Fast.Setter<bool>(sw, "seeing_illegal"); _setPeace = Fast.Setter<float>(sw, "peace_amount");
            if (_esc == null || _sees == null || _call == null || _sit == null || _surprised == null || _isCar == null || _chasing == null || _walking == null || _idling == null || _back == null || _illegal == null
                || _once == null || _isPolice == null || _peace == null || _agent == null || _anim == null || _setEsc == null || _setSees == null || _setCall == null || _setSurprised == null
                || _setChasing == null || _setWalking == null || _setIdling == null || _setBack == null || _setIllegal == null || _setPeace == null)
                throw new Exception("original SidewalkAI fields incomplete");
            _sprite = Fast.Getter<object>(sw, "exclamation_sprite"); _mini = Fast.Getter<object>(sw, "minimap_icon"); _gm = Fast.Getter<object>(sw, "GM");
            _gmEx = Fast.Getter<object>(gmT, "exclamationIcon"); _gmQ = Fast.Getter<object>(gmT, "exclamationQuestion"); _miniColor = miniT != null ? AccessTools.Field(miniT, "IconColor") : null;
            _markOk = _sprite != null && _mini != null && _gm != null && _gmEx != null && _gmQ != null && _miniColor != null;
            _h = new Harmony("com.ts2mp.multiplayer.w11pedestrians");
            try
            {
                var upd = AccessTools.Method(sw, "Update", Type.EmptyTypes);
                if (upd == null) throw new Exception("SidewalkAI.Update not found");
                _h.Patch(upd, new HarmonyMethod(AccessTools.Method(typeof(NerPedestrians), "UpdatePrefix")), finalizer: new HarmonyMethod(AccessTools.Method(typeof(NerPedestrians), "UpdateFinalizer")));
                var skip = new HarmonyMethod(AccessTools.Method(typeof(NerPedestrians), "DecisionPrefix"));
                foreach (var m in Refused) foreach (var mi in AccessTools.GetDeclaredMethods(sw)) if (mi.Name == m && mi.ReturnType == typeof(void)) _h.Patch(mi, skip);
                _ragdoll = AccessTools.Method(sw, "ActivateRagdoll", new[] { typeof(Transform) });
                if (_ragdoll == null) throw new Exception("SidewalkAI.ActivateRagdoll(Transform) not found");
                _h.Patch(_ragdoll, new HarmonyMethod(AccessTools.Method(typeof(NerPedestrians), "RagdollPrefix")), new HarmonyMethod(AccessTools.Method(typeof(NerPedestrians), "RagdollPostfix")));
                _psSites = NerContext.Patch(_h, sw, "Update"); NerContext.InstallPlayerCalls(_h);
                _recog = Fast.Getter<bool>(sw, "recognizePlayer"); _setRecog = Fast.Setter<bool>(sw, "recognizePlayer"); _checkRecog = Fast.Call0(sw, "CheckRecognize");
                var onEnable = AccessTools.Method(sw, "OnEnable", Type.EmptyTypes);
                if (_recog != null && _setRecog != null && _checkRecog != null && onEnable != null)
                    _h.Patch(onEnable, null, new HarmonyMethod(AccessTools.Method(typeof(NerPedestrians), "EnablePostfix")));
                else { _recog = null; if (NerWorld.Instance != null) NerWorld.Instance.Log.Warn("NERPED SidewalkAI.recognizePlayer / CheckRecognize / OnEnable not found: wanted-poster recognition of the other player keeps one shared slot (0.1.1 behaviour)"); }
                var seen = Fast.Call0(sw, "IsSeen"); var lost = Fast.Call0(sw, "IsNotSeen");
                if (seen != null && lost != null)
                    _binding = new NerActors.Binding { Name = "pedestrian", Seen = seen, Lost = lost, SeenNames = new[] { "IsSeen" }, LostNames = new[] { "IsNotSeen" },
                        Busy = o => _sees(o) || _esc(o) || _call(o) || _chasing(o) || _surprised(o) };
                _inst = this;
            }
            catch { _h.UnpatchSelf(); _h = null; throw; }
        }

        // An observed pedestrian, or the driver of an observed traffic car (NerTraffic): the original decision code does not run here.
        static bool Gated(object o) { return NerWorld.IsObserved(o) || NerTraffic.DriverObserved(o); }
        // W11.2 (T1 / T2): perception of both players (NerActors) - observed copies forward their sensor callbacks, the simulator
        // records both players and runs SidewalkAI for the selected target (remote context: PS.transform reads of Update IL_0035 /
        // IL_0829 / IL_108a / IL_118a / IL_1301 -> the avatar, PS.illegal / is_in_vehicle / isPoliceChase / recognized / isInside
        // from the target, StartPoliceChase / GetTazed / isSeenByNPC / wasSeenIllegal -> consequences on the target's PC)
        NerActors.Binding _binding; NerActors _actors; static int _psSites;
        NerActors Act() { if (_actors == null && _binding != null && W != null) _actors = new NerActors(W, _binding); return _actors; }
        NerEntity Entity(object o) { var c = o as Component; NerEntity e; return c != null && _byIid.TryGetValue(c.GetInstanceID(), out e) ? e : null; }

        static bool UpdatePrefix(object __instance, ref bool __state)
        {
            __state = false;
            if (Gated(__instance)) { _skipped++; return false; }
            var s = _inst; if (s == null || s._actors == null || NerContext.Depth > 0) return true;
            var e = s.Entity(__instance); if (e != null && e.Local) __state = s._actors.UpdateEnter(e);
            if (__state) ArmEnter(__instance);
            return true;
        }
        static void UpdateFinalizer(object __instance, bool __state)
        {
            if (!__state) return;
            ArmExit(__instance);
            var s = _inst; if (s != null && s._actors != null) s._actors.UpdateExit();
        }

        // 0.1.2 (A): a new pedestrian life (pooled spawn): the original OnEnable rolled the local slot; the other player's rolls anew
        static void EnablePostfix(object __instance) { var c = __instance as Component; if (c != null) Arm.Spawned(c.GetInstanceID()); }
        // inside the remote context (PS.recognized = the target's own flag): the target's slot replaces the field; first time per
        // spawn the ORIGINAL CheckRecognize rolls it (Random.Range(0, 10) > 6 && PS.recognized)
        static void ArmEnter(object o)
        {
            var c = o as Component; if (_recog == null || c == null) return;
            try
            {
                bool remote;
                if (Arm.Enter(c.GetInstanceID(), _recog(o), out remote)) { _setRecog(o, false); _checkRecog(o); }
                else _setRecog(o, remote);
            }
            catch { }
        }
        static void ArmExit(object o)
        {
            var c = o as Component; if (_recog == null || c == null || !Arm.Inside) return;
            try { _setRecog(o, Arm.Exit(c.GetInstanceID(), _recog(o))); } catch { }
        }

        static bool DecisionPrefix(object __instance, MethodBase __originalMethod)
        {
            var s = _inst; string m = __originalMethod.Name;
            if (Gated(__instance))
            {
                _refused++;
                if (s != null && s.Act() != null && NerWorld.IsObserved(__instance)) { try { s.Act().Forward(s.Entity(__instance), m); } catch { } }
                return false;
            }
            if (s == null || s.Act() == null || s.W.Role != NerRole.Owner) return true;
            if (m != "IsSeen" && m != "IsNotSeen") return true;   // other decision entry points: the original (for the current context)
            var e = s.Entity(__instance); return e == null || s.Act().OwnCallback(e, m);
        }

        // ---- scan / registry ----
        public override void LeaveRegion()
        {
            _byIid.Clear(); _gone.Clear();
        }

        public override void Scan(int region, double now)
        {
            var census = WorldCensus.Instance; if (census == null) return;
            census.PedestriansOf(region, _census);
            foreach (var kv in _census)
            {
                var c = kv.Value; if (c == null) continue;
                int iid = c.GetInstanceID(); NerEntity e;
                if (_gone.Contains(iid) || (_byIid.TryGetValue(iid, out e) && e.Alive)) continue;
                bool car; try { car = _isCar(c); } catch { car = true; }
                if (car) { _cars++; continue; }   // a traffic car's driver: part of that car (NerTraffic)
                e = W.Register(this, NerKind.Pedestrian, kv.Key, c);
                if (e == null) continue;
                if (e.Ext == null) e.Ext = MakeX(c);
                _byIid[iid] = e; _registered++;
            }
        }

        X MakeX(Component c) { bool pol; try { pol = _isPolice(c); } catch { pol = false; } return new X { Clips = new NerClips(_anim(c)), Agent = _agent(c) as Behaviour, Police = pol }; }
        X Xof(NerEntity e) { var x = e.Ext as X; if (x == null && e.Alive) e.Ext = x = MakeX(e.Native); return x; }

        // ---- simulator ----
        public override bool Read(NerEntity e, out NerState s)
        {
            s = default(NerState);
            var o = e.Native; var x = Xof(e); if (x == null) return false;
            ushort f = 0;
            if (e.Go.activeInHierarchy) f |= NerFlags.Active;
            bool esc = _esc(o), sees = _sees(o), call = _call(o), sur = _surprised(o), chase = _chasing(o);
            if (esc) f |= NerPedestrianBits.Escape; if (sees) f |= NerPedestrianBits.SeesPlayer; if (call) f |= NerPedestrianBits.CallCops; if (sur) f |= NerPedestrianBits.Surprised;
            if (_sit(o)) f |= NerPedestrianBits.Sitting; if (chase) f |= NerPedestrianBits.Chasing; if (_back(o)) f |= NerPedestrianBits.WalkingBack; if (_illegal(o)) f |= NerPedestrianBits.SeeingIllegal;
            if (esc || call || sur || chase) f |= NerFlags.Alert;
            bool walk = _walking(o); if (walk) f |= NerFlags.Moving;
            uint clip; ushort nt; x.Clips.Dominant(out clip, out nt);
            var p = e.T.position;
            s = new NerState { Kind = e.Kind, Id = NerKinds.IdOf(e.Key), Flags = (ushort)(f | (x.Agent == null ? 0 : NerTransfer.Navigation(x.Agent.enabled))), X = p.x, Y = p.y, Z = p.z, Yaw = NerInterp.PackYaw(e.T.eulerAngles.y), Clip = clip, ClipTime = nt, Peace = NerConvert.Peace(_peace(o)),
                Aux = (ushort)((walk ? NerPedestrianBits.AuxWalking : 0) | (_idling(o) ? NerPedestrianBits.AuxIdling : 0)) };
            return true;
        }

        public override void SetObserved(NerEntity e, bool observed)
        {
            var x = Xof(e); if (x == null) return;
            if (observed) { if (x.Agent != null) { x.AgentWas = x.Agent.enabled; x.Agent.enabled = false; } x.Clips.Current = 0; x.MarkKey = 0; x.MiniSeen = -1; return; }
            if (x.Agent == null) return;
            x.Agent.enabled = NerTransfer.Restore(e.HasState ? e.Rx.Flags : (ushort)0, x.AgentWas || x.Agent.enabled);
            try
            {
                if (_teleport == null) _teleport = AccessTools.Method(x.Agent.GetType(), "Teleport", new[] { typeof(Vector3), typeof(bool) });
                if (_teleport != null && x.Agent.enabled) _teleport.Invoke(x.Agent, new object[] { e.T.position, true });   // original A* RichAI.Teleport: the walk continues where it stands
            }
            catch { }
        }

        void WriteFields(object o, NerState s)
        {
            _setEsc(o, s.Has(NerPedestrianBits.Escape)); _setSees(o, s.Has(NerPedestrianBits.SeesPlayer)); _setCall(o, s.Has(NerPedestrianBits.CallCops)); _setSurprised(o, s.Has(NerPedestrianBits.Surprised));
            _setChasing(o, s.Has(NerPedestrianBits.Chasing)); _setBack(o, s.Has(NerPedestrianBits.WalkingBack)); _setIllegal(o, s.Has(NerPedestrianBits.SeeingIllegal)); _setPeace(o, s.Peace);
            _setWalking(o, (s.Aux & NerPedestrianBits.AuxWalking) != 0); _setIdling(o, (s.Aux & NerPedestrianBits.AuxIdling) != 0);
        }

        static void SetActive(NerEntity e, NerState s) { bool active = s.Has(NerFlags.Active); if (e.Go.activeSelf != active && (active || e.Go.activeInHierarchy)) e.Go.SetActive(active); }
        static void Snap(NerEntity e, NerState s) { e.T.position = new Vector3(s.X, s.Y, s.Z); e.T.rotation = Quaternion.Euler(0f, NerInterp.UnpackYaw(s.Yaw), 0f); }

        public override void TakeOver(NerEntity e, NerRecord rec)
        {
            try { Snap(e, rec.State); WriteFields(e.Native, rec.State); SetActive(e, rec.State); _takeovers++; }
            catch (Exception ex) { W.Log.Warn("NER pedestrian takeover of " + e + " incomplete (" + ex.Message + ")"); }
        }

        // ---- observer ----
        public override void Apply(NerEntity e, NerState s, NerDecision d, bool first)
        {
            var x = Xof(e); if (x == null) return;
            WriteFields(e.Native, s); SetActive(e, s);
            if (first) { Snap(e, s); x.Clips.Play(s.Clip, s.ClipTime, true); _snaps++; }
        }

        public override void Present(NerEntity e, Vector3 pos, float yawDeg, float dt)
        {
            var x = Xof(e); if (x == null) return;
            if (e.Go.activeInHierarchy) { e.T.position = pos; e.T.rotation = Quaternion.Euler(0f, yawDeg, 0f); }
            x.Clips.Play(e.Rx.Clip, e.Rx.ClipTime, false);
            if (_markOk) Marker(e, x, dt);
        }

        // Original pedestrian marker rules (NerPedestrianRules) on the original sprite / minimap item, written only on change.
        void Marker(NerEntity e, X x, float dt)
        {
            var o = e.Native;
            var m = NerPedestrianRules.Marker(e.Rx.Peace);
            if (m.Key != x.MarkKey)
            {
                x.MarkKey = m.Key;
                var sr = _sprite(o) as SpriteRenderer; var gm = _gm(o);
                if (sr != null)
                {
                    var icon = gm != null ? (m.Alert ? _gmEx(gm) : _gmQ(gm)) as Sprite : null; if (icon != null && sr.sprite != icon) sr.sprite = icon;
                    sr.enabled = m.SpriteOn; if (m.SpriteOn) sr.color = new Color32(204, m.Green, 0, 255);
                }
                _marks++;
            }
            if (x.Police) return;
            int seen = NerPedestrianRules.Seen(e.Rx.Has(NerPedestrianBits.SeesPlayer), ref x.SeeT, dt) ? 1 : e.Rx.Has(NerPedestrianBits.SeesPlayer) ? x.MiniSeen : 0;
            if (seen == x.MiniSeen || seen < 0) return;
            x.MiniSeen = seen;
            var mini = _mini(o); if (mini != null) _miniColor.SetValue(mini, (Color)(seen == 1 ? new Color32(255, 209, 120, 200) : new Color32(255, 255, 255, 150)));
        }

        public override int Check(NerEntity e, List<string> problems)
        {
            var x = Xof(e); if (x == null) return 0;
            if (e.Observed && x.Agent != null && x.Agent.enabled) problems.Add(e + ": observed but its RichAI agent is enabled (would path on its own)");
            return 1;
        }

        // ---- ragdoll ----
        struct Hit { public NerEntity E; public Vector3 Fwd; public Vector3 Pos; }
        static Hit _hit; static bool _hitPending;

        static void RagdollPrefix(object __instance, Transform __0)
        {
            _hitPending = false;
            var s = _inst; var c = __instance as Component; if (s == null || c == null || NerHits.Active) return;
            try
            {
                NerEntity e; if (s._once(c) || !s._byIid.TryGetValue(c.GetInstanceID(), out e)) return;
                _hit = new Hit { E = e, Fwd = __0 != null ? __0.forward : c.transform.forward, Pos = c.transform.position }; _hitPending = true;
            }
            catch { }
        }

        static void RagdollPostfix(object __instance)
        {
            var s = _inst; if (s == null || !_hitPending) return;
            _hitPending = false;
            try { s.OnLocalRagdoll(_hit); } catch (Exception ex) { s.W.Log.Warn("NER pedestrian ragdoll routing failed: " + ex.Message); }
        }

        void OnLocalRagdoll(Hit h)
        {
            var e = h.E; _ragdollLocal++;
            if (e.Local) { Gone(e, h.Fwd, W.Me); W.Log.Info("NER pedestrian " + e + " hit here (original ActivateRagdoll): ragdoll + despawn events to the teammate"); return; }
            if (e.Observed && e.HasState) { W.SendAction(e, NerActionKind.Ragdoll, W.Me, 0f, h.Fwd, 0); _ragdollSent++; W.Log.Info("NER pedestrian " + e + " hit here (original ActivateRagdoll on the observed native, this player's own consequence): ragdoll action to its simulator P" + e.Owner); }
            Forget(e);
        }

        // Simulator: the pedestrian is gone for good (original Destroy) - the observer replays the ragdoll, the record leaves the book.
        void Gone(NerEntity e, Vector3 fwd, byte hitter)
        {
            var p = e.T != null ? e.T.position : Vector3.zero;
            int arg = (NerFlags.Active | NerFlags.Ragdoll) | (hitter << 16) | (NerHits.Yaw256(fwd) << 24);
            W.Emit(e, NerEventKind.Ragdoll, arg, 0f, p);
            W.Emit(e, NerEventKind.Despawn, 0, 0f, p);
            Forget(e);
        }

        void Forget(NerEntity e) { if (e.Iid != 0) { _gone.Add(e.Iid); _byIid.Remove(e.Iid); Arm.Forget(e.Iid); } W.Unregister(e); }

        // Observer hit an observed pedestrian: the simulator replays the original method (player-side calls skipped).
        public override void OnAction(NerEntity e, NerAction a)
        {
            if (NerAction.Perception(a.Kind)) { if (Act() != null && e.Alive) Act().OnAction(e, a); return; }   // W11.2: the other player perceived by this pedestrian
            if (a.Kind != NerActionKind.Ragdoll || !e.Alive) return;
            if (_once(e.Native)) { _ragdollStale++; return; }
            var fwd = new Vector3(a.X, a.Y, a.Z);
            ReplayRagdoll(e, fwd);
            Gone(e, fwd, a.Sender);
        }

        // Simulator's ragdoll event on this PC's observed native.
        public override void OnEvent(NerEntity e, NerEvent ev)
        {
            if (ev.Kind != NerEventKind.Ragdoll || !e.Alive || !e.Observed) return;
            if (_once(e.Native)) { _ragdollStale++; Forget(e); return; }
            ReplayRagdoll(e, NerHits.Forward((byte)((ev.Arg >> 24) & 0xFF)));
            Forget(e);
            W.Log.Info("NER pedestrian " + e + " hit on P" + ((ev.Arg >> 16) & 0xFF) + "'s PC: original ActivateRagdoll replayed here (police consequence stays with the hitter)");
        }

        void ReplayRagdoll(NerEntity e, Vector3 fwd)
        {
            var proxy = NerHits.Proxy(e.T.position, fwd); var native = e.Native;
            NerHits.Run(W, () => _ragdoll.Invoke(native, new object[] { proxy }));
            _ragdollReplayed++;
        }

        public override void Frame(double now, float dt) { if (_gone.Count > 256) _gone.Clear(); if (Act() != null && W.Role == NerRole.Owner) Act().Poll(now); }

        // W11.2: a player-side call this pedestrian made for this PC's player on the simulating PC (StartPoliceChase(stars, null) like
        // ActivateRagdoll IL_0088 / Update IL_073a, IL_09d4, IL_0df0; GetTazed IL_10e2; isSeenByNPC / wasSeenIllegal)
        public override void OnConsequence(NerConsequence c) { NerEntity e; if (W.TryEntity(c.Key, out e)) NerContext.ApplyConsequence(W, c, e, null); }

        public override string Stats
        {
            get
            {
                return "pedestrians " + _byIid.Count + " (registered " + _registered + ", drivers skipped " + _cars + ") updatesSkipped " + _skipped + " refused " + _refused + " snaps " + _snaps + " markers " + _marks
                    + " ragdolls local " + _ragdollLocal + " sent " + _ragdollSent + " replayed " + _ragdollReplayed + " stale " + _ragdollStale + " takeovers " + _takeovers + (_markOk ? "" : " (marker members missing)") + " | perception psTransformSites " + _psSites + " " + (Act() != null ? Act().Stats : "off");
            }
        }

        public override void Dispose()
        {
            if (ReferenceEquals(_inst, this)) _inst = null;
            if (_actors != null) _actors.Clear();
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
