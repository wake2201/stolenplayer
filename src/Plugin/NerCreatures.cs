// 0.1.11 NER adapter: creatures of the mansion heist (HauntedMansion only: PRIEST SPAWN/Priest, LesserImpPrefab, 4 MannequinAI).
// Original facts (1.27c): PriestSpawn.Start puts the priest on a random spawn (different on each PC); PriestAI / ImpAI / MannequinAI
//   bind the one PlayerScript; PriestAI.PlayerCaught -> PlayerScript.GetTazed(transform, 6) and stays `caught`; PriestAI.WasAttacked
//   (crowbar, PlayerScript.Attack) swaps the priest for the imp + BIG LIGHT; CheckForMasks activates MANNEQUINS (4 masks on the sensor).
// Simulator (region lease): the original Update runs for the nearer player (CreatureRules.Target), for the other PC's player inside the
//   remote context (NerContext: PS.transform -> avatar, noise / crouch / running of the snapshot, GetTazed -> consequence on that PC).
//   What the priest's ray sees of the other player is measured by the ray of the copy on that player's PC (Seen / Lost reports).
// Observer: Update skipped, RichAI off, pose / clip / active state from the stream. HurtPlayer (imp's attack clip) stays original on
//   both PCs: it tests its own player's distance.
// Cost: natives searched once per mansion scene; observer sight poll 10 Hz for one priest; nothing in other regions.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TS2MP.Plugin
{
    internal sealed class NerCreatures : NerAdapter
    {
        enum Sort : byte { Priest, Imp, Mannequin }
        sealed class X
        {
            public Sort Sort; public NerClips Clips; public Behaviour Agent; public bool AgentWas;
            public byte Target; public byte CaughtBy; public ushort CaughtLife; public double CaughtAt;      // simulator
            public bool Seen, Lit; public byte Flags; public double SeenAt = -10;                            // simulator: the other PC's sight report
            public bool Sent; public double SentAt, MuffleAt, GateAt;                                         // observer
        }

        static NerCreatures _inst;
        static long _skipped;
        Harmony _h; readonly Type _priest, _imp, _mann, _masks;
        readonly Dictionary<int, NerEntity> _byIid = new Dictionary<int, NerEntity>();
        int _scene; double _nextSight; Component _altar; NerEntity _in; bool _pmbMoving, _pmbSwapped; object _pmb; Transform _mannPlayer;

        readonly Func<object, object> _pAgent, _iAgent, _mAgent, _pRay, _pSensor, _pCeiling, _pRageSrc, _pPain, _pScare;
        readonly Func<object, Animation> _pAnim, _iAnim;
        readonly Func<object, bool> _pCaught, _pChase, _pRage, _pSees, _pMuted, _psLit, _psInside, _pmbMove, _mCan; readonly Func<object, float> _pAnger, _mAngle;
        readonly Action<object, bool> _setCaught, _setMuted, _setPsLit, _setPmbMove, _setMCan, _setMSees, _setDoorDelay; readonly Action<object, float> _setAnger, _setAngered, _setSeesTimer;
        readonly Func<object, Transform> _mPlayer; readonly Action<object, Transform> _setMPlayer; readonly Func<object, object> _psPmb;
        readonly Action<object> _explore, _normal, _muted, _attacked, _pulse, _ceilPulse; readonly MethodInfo _obstructed, _detected; readonly Action<object, float> _setMaxSpeed;
        readonly FieldInfo _aAnim, _aActivate; readonly MethodInfo _aMessage; readonly Action<object, float> _shake, _shakeTime;
        long _remoteRuns, _switches, _captures, _releases, _sights, _attacks, _altars, _takeovers;
        internal static int PsSites, SightSites;
        static double Now { get { return Time.realtimeSinceStartup; } }

        public override string Name { get { return "creatures"; } }
        public override NerKind[] Kinds { get { return new[] { NerKind.Creature }; } }

        public NerCreatures()
        {
            _priest = Need("PriestAI"); _imp = Need("ImpAI"); _mann = Need("MannequinAI"); _masks = Need("CheckForMasks");
            var ps = Need("PlayerScript"); var pmb = Need("PlayerMotorBehavior");
            _pAgent = Fast.Getter<object>(_priest, "myAI"); _iAgent = Fast.Getter<object>(_imp, "myAI"); _mAgent = Fast.Getter<object>(_mann, "myAI");
            _pAnim = Fast.Getter<Animation>(_priest, "myAnim"); _iAnim = Fast.Getter<Animation>(_imp, "myAnim");
            _pRay = Fast.Getter<object>(_priest, "rayLookAt"); _pSensor = Fast.Getter<object>(_priest, "playerSensor"); _pCeiling = Fast.Getter<object>(_priest, "ceilingSensor");
            _pRageSrc = Fast.Getter<object>(_priest, "rageSource"); _pPain = Fast.Getter<object>(_priest, "painAmbience"); _pScare = Fast.Getter<object>(_priest, "bigScare");
            _pCaught = Fast.Getter<bool>(_priest, "caught"); _setCaught = Fast.Setter<bool>(_priest, "caught"); _pChase = Fast.Getter<bool>(_priest, "goToPlayerSpot"); _pRage = Fast.Getter<bool>(_priest, "rage");
            _pSees = Fast.Getter<bool>(_priest, "seesPlayer"); _pMuted = Fast.Getter<bool>(_priest, "isMuted"); _setMuted = Fast.Setter<bool>(_priest, "isMuted");
            _pAnger = Fast.Getter<float>(_priest, "currentAnger"); _setAnger = Fast.Setter<float>(_priest, "currentAnger"); _setAngered = Fast.Setter<float>(_priest, "angered"); _setSeesTimer = Fast.Setter<float>(_priest, "seesTimer");
            _setDoorDelay = Fast.Setter<bool>(_priest, "doorDelay");
            _explore = Fast.Call0(_priest, "BeginExploring"); _normal = Fast.Call0(_priest, "SetGroupsNormal"); _muted = Fast.Call0(_priest, "SetGroupsMuted"); _attacked = Fast.Call0(_priest, "WasAttacked");
            _mPlayer = Fast.Getter<Transform>(_mann, "player"); _setMPlayer = Fast.Setter<Transform>(_mann, "player"); _mAngle = Fast.Getter<float>(_mann, "currentAngle");
            _mCan = Fast.Getter<bool>(_mann, "canMove"); _setMCan = Fast.Setter<bool>(_mann, "canMove"); _setMSees = Fast.Setter<bool>(_mann, "seesMe");
            _psLit = Fast.Getter<bool>(ps, "isHitByLight"); _setPsLit = Fast.Setter<bool>(ps, "isHitByLight"); _psInside = Fast.Getter<bool>(ps, "isInside");
            _psPmb = Fast.Getter<object>(ps, "PMB"); _pmbMove = Fast.Getter<bool>(pmb, "isMoving"); _setPmbMove = Fast.Setter<bool>(pmb, "isMoving");
            _shake = Fast.Setter<float>(ps, "shakeAmount"); _shakeTime = Fast.Setter<float>(ps, "shakeDuration");
            var sensorF = AccessTools.Field(_priest, "playerSensor"); var ceilF = AccessTools.Field(_priest, "ceilingSensor"); var agentF = AccessTools.Field(_priest, "myAI");
            _pulse = sensorF != null ? Fast.Call0(sensorF.FieldType, "Pulse") : null; _ceilPulse = ceilF != null ? Fast.Call0(ceilF.FieldType, "Pulse") : null;
            _obstructed = ceilF != null ? AccessTools.PropertyGetter(ceilF.FieldType, "IsObstructed") : null; _detected = sensorF != null ? AccessTools.PropertyGetter(sensorF.FieldType, "DetectedObjects") : null;
            _setMaxSpeed = agentF != null ? Fast.Setter<float>(agentF.FieldType, "maxSpeed") : null;   // public FIELD of Pathfinding.AIBase (MannequinAI.Update IL_0102 stfld); only IAstarAI.maxSpeed is a property
            _aAnim = AccessTools.Field(_masks, "animToPlay"); _aActivate = AccessTools.Field(_masks, "activateIfHas"); _aMessage = AccessTools.Method(_masks, "MessageSpawn");
            string missing = MissingMembers();
            if (missing != null) throw new Exception("original PriestAI / ImpAI / MannequinAI / CheckForMasks members incomplete: " + missing);
            _h = new Harmony("com.ts2mp.multiplayer.creatures");
            try
            {
                var pre = new HarmonyMethod(AccessTools.Method(typeof(NerCreatures), "UpdatePrefix")); var fin = new HarmonyMethod(AccessTools.Method(typeof(NerCreatures), "UpdateFinalizer"));
                foreach (var t in new[] { _priest, _imp, _mann })
                {
                    var upd = AccessTools.Method(t, "Update", Type.EmptyTypes); if (upd == null) throw new Exception(t.Name + ".Update not found");
                    _h.Patch(upd, pre, finalizer: fin); PsSites += NerContext.Patch(_h, t, "Update", "GoToPlayer");
                }
                _h.Patch(AccessTools.Method(_priest, "Update", Type.EmptyTypes), transpiler: new HarmonyMethod(AccessTools.Method(typeof(NerCreatures), "SightTranspiler")));
                _h.Patch(AccessTools.Method(_priest, "WasAttacked", Type.EmptyTypes), new HarmonyMethod(AccessTools.Method(typeof(NerCreatures), "AttackedPrefix")));
                NerContext.InstallPlayerCalls(_h);
                if (SightSites != 1) throw new Exception("PriestAI.Update sensor read not found (" + SightSites + ")");
                _inst = this;
            }
            catch { _h.UnpatchSelf(); _h = null; throw; }
        }
        // Every binding of the constructor is a readonly delegate / reflection field of this class: an unbound one is null and named here.
        string MissingMembers()
        {
            var l = new List<string>();
            foreach (var f in typeof(NerCreatures).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (f.IsInitOnly && (typeof(Delegate).IsAssignableFrom(f.FieldType) || typeof(MemberInfo).IsAssignableFrom(f.FieldType)) && f.GetValue(this) == null) l.Add(f.Name);
            return l.Count > 0 ? string.Join(", ", l.ToArray()) : null;
        }
        static Type Need(string n) { var t = AccessTools.TypeByName(n); if (t == null) throw new Exception(n + " not found"); return t; }

        // ---- what the priest's own ray reports: for the other PC's player its own PC decides (the avatar is no sensor target) ----
        static int SeenCount(List<GameObject> detected)
        {
            if (NerContext.Depth == 0 || _inst == null || _inst._in == null) return detected.Count;
            var x = _inst._in.Ext as X; return x != null && x.Seen && Now - x.SeenAt < CreatureRules.SightSeconds ? 1 : 0;
        }
        static IEnumerable<CodeInstruction> SightTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            SightSites = 0; var count = AccessTools.PropertyGetter(typeof(List<GameObject>), "Count");
            foreach (var i in instructions)
            {
                if (i.opcode == OpCodes.Callvirt && (i.operand as MethodInfo) == count) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(NerCreatures), "SeenCount"); SightSites++; }
                yield return i;
            }
        }

        // ---- simulator: whose turn ----
        static bool UpdatePrefix(object __instance, ref bool __state)
        {
            __state = false;
            if (NerWorld.IsObserved(__instance)) { _skipped++; return false; }
            var s = _inst; NerEntity e; var c = __instance as Component;
            if (s == null || c == null || !s._byIid.TryGetValue(c.GetInstanceID(), out e)) return true;
            try { s.Before(e, ref __state); } catch (Exception ex) { s.W.Log.Warn("CREATURE " + e + " target choice failed (" + ex.Message + ")"); }
            return true;
        }

        void Before(NerEntity e, ref bool entered)
        {
            var x = Xof(e); byte me = W.Me, other = W.Other; double now = Now;
            if (x.Sort == Sort.Priest && x.CaughtBy != 0 && CreatureRules.CaptureOver(x.CaughtLife, W.Enc.LifeOf(x.CaughtBy), now - x.CaughtAt)) Release(e, x);
            var ps = NerContext.LocalPs(W) as Component; var avatar = W.Players.AvatarTransform;
            if (ps == null) return;
            bool otherOk = e.Local && W.TeammateHere && avatar != null && !W.Players.RemoteDown;
            byte target = x.CaughtBy == other && otherOk ? other : x.CaughtBy == me ? me
                : CreatureRules.Target(x.Target, x.Sort == Sort.Priest && _pChase(e.Native), me, !DeathSync.LocalDown, Vector3.Distance(e.T.position, ps.transform.position), other, otherOk, otherOk ? Vector3.Distance(e.T.position, avatar.position) : 0f);
            if (target != x.Target) { if (x.Target != 0) _switches++; x.Target = target; }
            if (target != other || NerContext.Depth > 0 || !NerContext.Enter(W, e, other, x.Flags, null, null)) return;
            entered = true; _in = e; _remoteRuns++;
            _setPsLit(ps, x.Lit);
            _pmb = _psPmb(ps); _pmbSwapped = _pmb != null;
            if (_pmbSwapped) { _pmbMoving = _pmbMove(_pmb); _setPmbMove(_pmb, W.Players.Teammate().Speed > 0.2f); }
            if (x.Sort == Sort.Mannequin) { _mannPlayer = _mPlayer(e.Native); _setMPlayer(e.Native, avatar); }
        }

        static void UpdateFinalizer(object __instance, bool __state)
        {
            var s = _inst; var c = __instance as Component; NerEntity e;
            if (s == null || c == null || !s._byIid.TryGetValue(c.GetInstanceID(), out e)) return;
            if (__state)
            {
                if (s._pmbSwapped) { s._setPmbMove(s._pmb, s._pmbMoving); s._pmbSwapped = false; s._pmb = null; }
                if (s._mannPlayer != null) { s._setMPlayer(e.Native, s._mannPlayer); s._mannPlayer = null; }
                s._in = null; NerContext.Exit(s.W);
            }
            if (e.Observed) return;
            try { s.After(e, __state); } catch (Exception ex) { s.W.Log.Warn("CREATURE " + e + " update failed (" + ex.Message + ")"); }
        }

        void After(NerEntity e, bool remote)
        {
            var x = Xof(e);
            if (x.Sort == Sort.Priest)
            {
                if (x.CaughtBy == 0 && _pCaught(e.Native))
                {
                    x.CaughtBy = x.Target != 0 ? x.Target : W.Me; x.CaughtLife = W.Enc.LifeOf(x.CaughtBy); x.CaughtAt = Now; _captures++;
                    W.Log.Info("CREATURE " + e + " caught P" + x.CaughtBy + " (life " + x.CaughtLife + ")");
                }
                if (remote) Muffle(e, x, true);
            }
            else if (x.Sort == Sort.Mannequin && _mCan(e.Native) && W.TeammateHere)
            {   // free for its target: the other player may still be looking at it
                var viewer = remote ? NerContext.LocalPs(W) as Component : (Component)W.Players.AvatarTransform; if (viewer == null) return;
                float limit = _mAngle(e.Native), a = Vector3.Angle(e.T.position - viewer.transform.position, viewer.transform.forward);
                if (!CreatureRules.MannequinHeld(float.MaxValue, true, a, limit)) return;
                _setMCan(e.Native, false); _setMSees(e.Native, true); if (x.Agent != null) _setMaxSpeed(x.Agent, 0f);
            }
        }

        // The encounter is over (the caught player went down / left): the original values of a fresh exploration round.
        void Release(NerEntity e, X x)
        {
            byte by = x.CaughtBy; x.CaughtBy = 0; x.Target = 0; x.Seen = false;
            if (!_pCaught(e.Native)) return;
            _setCaught(e.Native, false); _setAnger(e.Native, 0f); _setAngered(e.Native, 0f); _setSeesTimer(e.Native, 0f);
            if (x.Agent != null) x.Agent.enabled = true;
            _explore(e.Native); _releases++;
            W.Log.Info("CREATURE " + e + " explores again (capture of P" + by + " over)");
        }

        // Presentation for THIS PC's player (the original evaluated it for the target / not at all on the observer).
        void Muffle(NerEntity e, X x, bool simulator)
        {
            double now = Now; if (now - x.MuffleAt < 0.5) return; x.MuffleAt = now;
            var ps = NerContext.LocalPs(W) as Component; var ceiling = _pCeiling(e.Native); if (ps == null || ceiling == null || !e.Go.activeInHierarchy) return;
            _ceilPulse(ceiling); bool was = _pMuted(e.Native);
            if (CreatureRules.Muffled(ps.transform.position.y - e.T.position.y, _psInside(ps), (bool)_obstructed.Invoke(ceiling, null))) _muted(e.Native); else _normal(e.Native);
            if (simulator) _setMuted(e.Native, was);   // hearing input of the decision for the target
        }

        // ---- crowbar ----
        static bool AttackedPrefix(object __instance)
        {
            var s = _inst; var c = __instance as Component; NerEntity e;
            if (s == null || c == null || !NerWorld.IsObserved(__instance) || !s._byIid.TryGetValue(c.GetInstanceID(), out e)) return true;
            s.W.SendAction(e, NerActionKind.Knockout, 0, 0f, e.T.position, 0); s._attacks++;
            return false;   // the simulating PC runs the original; the swap to the imp comes back with the state
        }

        // ---- masks ----
        void OpenAltar(string why)
        {
            var b = _altar as MonoBehaviour; if (b == null || !b.enabled) return;
            var ps = NerContext.LocalPs(W);   // CheckForMasks.CheckForMask, effect part
            var anim = _aAnim.GetValue(b) as Animation; if (anim != null) anim.Play();
            if (ps != null) { _shake(ps, 0.2f); _shakeTime(ps, 0.1f); }
            var go = _aActivate.GetValue(b) as GameObject; if (go != null) go.SetActive(true);
            b.StartCoroutine((IEnumerator)_aMessage.Invoke(b, null)); b.enabled = false; _altars++;
            W.Log.Info("CREATURE masks placed (" + why + "): original reward and mannequins activated here");
        }

        // ---- registry ----
        public override void LeaveRegion() { _byIid.Clear(); _altar = null; _scene = 0; _in = null; }

        public override void Scan(int region, double now)
        {
            if (region != HeistRegions.Mansion) return;
            var scene = SceneManager.GetSceneByName(Regions.ExpectedScene(region)); if (!scene.IsValid() || !scene.isLoaded || scene.handle == _scene) return;
            _byIid.Clear(); _altar = null;
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var c in root.GetComponentsInChildren(_priest, true)) Add(c, Sort.Priest);
                foreach (var c in root.GetComponentsInChildren(_imp, true)) Add(c, Sort.Imp);
                foreach (var c in root.GetComponentsInChildren(_mann, true)) Add(c, Sort.Mannequin);
                if (_altar == null) _altar = root.GetComponentInChildren(_masks, true);
            }
            _scene = scene.handle;
        }

        void Add(Component c, Sort sort)
        {
            var e = W.Register(this, NerKind.Creature, NerPaths.Hash(c.transform), c); if (e == null) return;
            if (e.Ext == null || !_byIid.ContainsKey(c.GetInstanceID())) { var had = e.Ext as X; e.Ext = Make(c, sort); if (had != null) ((X)e.Ext).AgentWas = had.AgentWas; }
            _byIid[c.GetInstanceID()] = e;
        }
        X Make(Component c, Sort sort)
        {
            var a = (sort == Sort.Priest ? _pAgent(c) : sort == Sort.Imp ? _iAgent(c) : _mAgent(c)) as Behaviour;
            return new X { Sort = sort, Clips = new NerClips(sort == Sort.Priest ? _pAnim(c) : sort == Sort.Imp ? _iAnim(c) : null), Agent = a, AgentWas = a != null && a.enabled };
        }
        // Register can gate / apply a record before Add stored the data: resolved from the native then
        X Xof(NerEntity e) { var x = e.Ext as X; if (x == null) e.Ext = x = Make(e.Native, _priest.IsInstanceOfType(e.Native) ? Sort.Priest : _imp.IsInstanceOfType(e.Native) ? Sort.Imp : Sort.Mannequin); return x; }

        // ---- simulator: state ----
        public override bool Read(NerEntity e, out NerState s)
        {
            var x = Xof(e); ushort f = 0; uint clip; ushort nt; byte peace = 0;
            if (e.Go.activeInHierarchy) f |= NerFlags.Active;
            if (x.Sort == Sort.Priest)
            {
                if (_pChase(e.Native)) f |= (ushort)(CreatureBits.Chasing | NerFlags.Alert); if (_pRage(e.Native)) f |= CreatureBits.Rage; if (_pCaught(e.Native)) f |= CreatureBits.Caught; if (_pSees(e.Native)) f |= CreatureBits.SeesPlayer;
                peace = (byte)Mathf.Clamp(_pAnger(e.Native) * 10f, 0f, 255f);
            }
            x.Clips.Dominant(out clip, out nt); var p = e.T.position;
            s = new NerState { Kind = e.Kind, Id = NerKinds.IdOf(e.Key), Flags = (ushort)(f | (x.Agent == null ? 0 : NerTransfer.Navigation(x.Agent.enabled))), X = p.x, Y = p.y, Z = p.z, Yaw = NerInterp.PackYaw(e.T.eulerAngles.y),
                Clip = clip, ClipTime = nt, Peace = peace, Engaged = (f & NerFlags.Alert) != 0 ? x.Target : (byte)0 };
            return true;
        }

        public override void SetObserved(NerEntity e, bool observed)
        {
            var x = Xof(e);
            if (observed) { if (x.Agent != null) { x.AgentWas = x.Agent.enabled; x.Agent.enabled = false; } x.Clips.Current = 0; x.Target = 0; x.CaughtBy = 0; x.Seen = false; x.Sent = false; return; }
            if (x.Agent != null) x.Agent.enabled = NerTransfer.Restore(e.HasState ? e.Rx.Flags : (ushort)0, x.AgentWas);
            if (x.Sort == Sort.Priest && _pCaught(e.Native)) { x.CaughtBy = W.Me; Release(e, x); }   // a capture this PC did not decide
        }

        public override void TakeOver(NerEntity e, NerRecord rec)
        {
            var x = Xof(e); Snap(e, rec.State); Activate(e, x, rec.State, true); _takeovers++;
            if (x.Sort != Sort.Priest) return;
            _setCaught(e.Native, false); _explore(e.Native); _setAnger(e.Native, rec.State.Peace / 10f);   // the original raises a chase again from the anger and its sight
        }

        static void Snap(NerEntity e, NerState s) { e.T.SetPositionAndRotation(new Vector3(s.X, s.Y, s.Z), Quaternion.Euler(0f, NerInterp.UnpackYaw(s.Yaw), 0f)); }

        void Activate(NerEntity e, X x, NerState s, bool first)
        {
            bool active = s.Has(NerFlags.Active);
            if (x.Sort == Sort.Mannequin) { if (active && !e.Go.activeInHierarchy) OpenAltar("P" + W.Other + "'s PC"); return; }
            if (e.Go.activeSelf == active) return;
            if (!active && !first && x.Sort == Sort.Priest)
            {   // PriestAI.WasAttacked on the simulating PC: the flash belongs to the swap
                var scare = _pScare(e.Native); var go = scare as GameObject ?? (scare is Component ? ((Component)scare).gameObject : null);
                if (go != null) { go.transform.position = e.T.position; go.SetActive(true); }
            }
            e.Go.SetActive(active);
        }

        // ---- observer ----
        public override void Apply(NerEntity e, NerState s, NerDecision d, bool first)
        {
            var x = Xof(e);
            if (first) { Snap(e, s); x.Clips.Play(s.Clip, s.ClipTime, true); }
            Activate(e, x, s, first);
            if (x.Sort != Sort.Priest) return;
            bool rage = s.Has(CreatureBits.Rage); var src = _pRageSrc(e.Native) as AudioSource;
            if (rage && !first && !x.Sent && src != null && e.Go.activeInHierarchy) src.Play();
            x.Sent = rage;
        }

        public override void Present(NerEntity e, Vector3 pos, float yawDeg, float dt)
        {
            var x = Xof(e); if (!e.Go.activeInHierarchy) return;
            e.T.SetPositionAndRotation(pos, Quaternion.Euler(0f, yawDeg, 0f));
            // ImpAI cross-fades every frame: a finished attack clip starts again (it carries the HURT PLAYER object)
            if (x.Sort == Sort.Imp && x.Clips.Anim != null && !x.Clips.Anim.isPlaying) x.Clips.Current = 0;
            x.Clips.Play(e.Rx.Clip, e.Rx.ClipTime, false);
            if (x.Sort != Sort.Priest) return;
            var pain = _pPain(e.Native) as AudioSource; bool chase = e.Rx.Has(CreatureBits.Rage) && e.Rx.Has(CreatureBits.Chasing);
            if (pain != null) pain.volume = Mathf.Lerp(pain.volume, chase ? 0.8f : 0f, chase ? dt : dt / 4f);   // PriestAI.Update, first lines
            Muffle(e, x, false);
        }

        public override void Frame(double now, float dt)
        {
            if (_byIid.Count == 0 || W.Role != NerRole.Observer || now < _nextSight) return;
            _nextSight = now + 0.1;
            var ps = NerContext.LocalPs(W) as Component; if (ps == null) return;
            foreach (var kv in _byIid)
            {
                var e = kv.Value; if (!e.Alive || !e.Observed || !e.HasState) continue; var x = Xof(e);
                if (x.Sort == Sort.Mannequin)
                {   // this PC's own mask sensor was first
                    if (e.Go.activeInHierarchy && !e.Rx.Has(NerFlags.Active) && now - x.GateAt > 2.0) { x.GateAt = now; W.SendAction(e, NerActionKind.Gate, 0, 0f, e.T.position, 0); }
                    continue;
                }
                if (x.Sort != Sort.Priest || !e.Go.activeInHierarchy) continue;
                _setDoorDelay(e.Native, false);   // the original timer runs in the skipped Update
                bool seen = false; var ray = _pRay(e.Native) as Behaviour; var sensor = _pSensor(e.Native);
                bool front = !DeathSync.LocalDown && Vector3.Angle(ps.transform.position - e.T.position, e.T.forward) <= 90f;
                if (ray != null) ray.enabled = front;
                if (front && sensor != null) { _pulse(sensor); var l = _detected.Invoke(sensor, null) as ICollection; seen = l != null && l.Count > 0; }
                if (seen == x.Seen && (!seen || now - x.SentAt < 0.25)) continue;
                x.Seen = seen; x.SentAt = now; _sights++;
                W.SendAction(e, seen ? NerActionKind.Seen : NerActionKind.Lost, _psLit(ps) ? CreatureBits.Lit : 0, 0f, ps.transform.position, NerContext.LocalFlags(W));
            }
        }

        // ---- simulator: reports of the other PC ----
        public override void OnAction(NerEntity e, NerAction a)
        {
            var x = Xof(e);
            switch (a.Kind)
            {
                case NerActionKind.Seen: x.Seen = true; x.SeenAt = Now; x.Lit = (a.Arg & CreatureBits.Lit) != 0; x.Flags = a.Flags; break;
                case NerActionKind.Lost: x.Seen = false; x.Lit = (a.Arg & CreatureBits.Lit) != 0; x.Flags = a.Flags; break;
                case NerActionKind.Knockout: if (x.Sort == Sort.Priest && e.Go.activeInHierarchy) { _attacked(e.Native); _attacks++; W.Log.Info("CREATURE " + e + " hit by P" + a.Sender + ": original WasAttacked"); } break;
                case NerActionKind.Gate: OpenAltar("P" + a.Sender + "'s PC"); break;
            }
        }

        public override void OnConsequence(NerConsequence c) { NerEntity e; if (W.TryEntity(c.Key, out e)) NerContext.ApplyConsequence(W, c, e, null); }

        public override int Check(NerEntity e, List<string> problems)
        {
            var x = Xof(e); if (e.Observed && x.Agent != null && x.Agent.enabled) problems.Add(e + ": observed but its RichAI agent is enabled");
            return 1;
        }

        public override string Stats
        {
            get
            {
                return "creatures " + _byIid.Count + " updatesSkipped " + _skipped + " remoteRuns " + _remoteRuns + " targetSwitches " + _switches + " captures " + _captures + " released " + _releases + " sightReports " + _sights
                    + " attacks " + _attacks + " altar " + _altars + " takeovers " + _takeovers + " (psTransformSites " + PsSites + ", sightSites " + SightSites + ")";
            }
        }

        public override void Dispose() { if (ReferenceEquals(_inst, this)) _inst = null; if (_h != null) { _h.UnpatchSelf(); _h = null; } PsSites = 0; }
    }
}
