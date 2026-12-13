// W11 NER police replication: the officers, police cars and helicopter of a pursuit are simulated by the PC whose ORIGINAL
// Police_Manager spawned them (the only PC where the original police code targets that player: PolicemanAI.OnEnable IL_0012 binds
// that PC's PlayerScript, IL_0134 adds the officer to its Police_Manager.spawned_policemen). The other PC shows the SAME entities.
// Owner: PolicemanAI.OnEnable / CopCar.Awake / HelicopterAI.Start postfixes register the native (dynamic id owner << 24 | serial,
//   variant = prefab name hash) and announce it (Spawn event with the complete record); the original Destroy (arrest cleanup,
//   escape, ragdoll) ends it (hub: Despawn event). Pose / clip / siren / tilt go out in the NER stream.
// Observer: the ORIGINAL prefab from this PC's own Police_Manager (policeWoman, PoliceCar, helicopter, PoliceCar's CopCar.Policeman)
//   is instantiated under an inactive holder, registered as observed, its RichAI disabled, then activated: Awake / OnEnable / Start /
//   Update and every decision entry point of PolicemanAI / CopCar / HelicopterAI are skipped for it (no local pursuit list, no
//   was_police_stealth, no second simulation); colliders, renderers, minimap items and audio stay original. Presentation from the
//   state: interpolated pose (+ pitch / roll for vehicles), original clip, siren sound + the original 0.35 s light alternation
//   (CopCar.Update IL_0900..IL_0961), minimap colour (ShowIconColor: IconColor = minimapColor) and size (PolicemanAI.Update
//   IL_0052..IL_00a0: 8 while highlighted, not in hard mode, else 0), helicopter rotor sound.
// Officer ragdoll: the original ActivateRagdoll dereferences PS (bound in the gated OnEnable) and MyCar (set by the spawning car,
//   CopCar IL_0863) without null checks, so on an observed officer it would throw after spawning the ragdoll. Bridge mirroring
//   IL_0000..IL_00a2 there (onceRagdoll, Instantiate(ragdoll), AddForce(hitter.forward * 400) per rigidbody, Destroy) plus, for a
//   hit by THIS PC, its own consequence IL_00c2 (this PC's Police_Manager.PolicemanKilled) and a Ragdoll action to the owner, which
//   replays the original method inside the NerHits scope (its car drives away, its lists drop the officer, PolicemanKilled skipped).
// Pursuit targets (W11.2): officers / police cars perceive and target both players (NerActors, see InstallPerception); a
//   pursued player ranks above an innocent one; player-side calls (GetTazed, CarCompromised ...) run on the target's PC.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NerPolice
    {
        internal static bool Spawning;
        static readonly string[] CopRefused = { "Player_Is_Seen", "Player_Lost", "Player_Is_SeenChase", "Player_LostChase", "Player_In_Hear_Range", "Player_Out_Hear_Range", "NewHouse", "NewLocation",
            "StartCheckOut", "WasShot", "OnTriggerEnter", "SeenPlayer", "WasAlerted", "SendBackToCar", "PlaceTracker", "OnEnable", "Update", "ShowIconColor", "WearMask" };
        static readonly string[] CarRefused = { "Awake", "OnEnable", "Update", "PlayerIsSeen", "PlayerLost", "DriveToNewPlace", "StartCheckOut", "GoToPoint", "DriveAway", "MinimapEnable" };
        static readonly string[] HeliRefused = { "Start", "Update", "PlayerSeen" };
        const ushort CopChase = 0x0100, CopSees = 0x0200, CopCaught = 0x0400;
        const ushort CarSiren = 0x0001, CarLights = 0x0002, CarMinimap = 0x0004, HeliRotor = 0x0001;

        sealed class P
        {
            public NerClips Clips; public Behaviour Agent; public bool AgentWas; public object Mini; public object Highlight; public float NextMini; public float Size = -1f;
            public AudioSource Siren, Rotor; public GameObject[] Lights; public float Blink; public bool Alt; public GameObject MiniObj; public bool ColorSet;
            public readonly List<KeyValuePair<Transform, string>> Tags = new List<KeyValuePair<Transform, string>>(2); public readonly List<Behaviour> Raycasts = new List<Behaviour>(1);   // observer-only changes (restored on a W11.2 adoption)
            // W11.4 (B2): an observed police car / helicopter body is moved kinematically in the physics step to the owner's pose (one
            // physical simulation per unit: no gravity / contact response of a second copy, real contact velocity for this PC's car)
            public Rigidbody Rb; public bool RbKinWas; public RigidbodyInterpolation RbInterpWas; public bool RbSaved; public Vector3 TP; public Quaternion TR; public bool HasT;
        }

        Type _copT, _carT, _heliT, _richT; Func<object, Animation> _copAnim; Func<object, bool> _copChase, _copSees, _copCaught, _copOnce, _carSirenOn; Func<object, object> _copMini, _copHighlight, _carMiniIcon, _gmInv;
        Func<object, AudioSource> _carSiren, _heliSource; Func<object, GameObject[]> _carLights; Func<object, GameObject> _carMiniObj, _copRagdoll, _carPoliceman;
        Func<object, object> _pmWoman; Func<object, GameObject> _pmCar, _pmHeliPrefab; Func<object, bool> _invHard; Action<object, bool> _copSetOnce; Action<object> _pmKilled;
        FieldInfo _miniColor, _miniSize, _copColor, _carColor; MethodInfo _highlighted, _copRagdollM;
        readonly Dictionary<int, NerEntity> _police = new Dictionary<int, NerEntity>();
        readonly List<NerEntity> _remote = new List<NerEntity>(16);
        readonly Dictionary<ushort, GameObject> _catalog = new Dictionary<ushort, GameObject>();
        Type _raycastT; long _raycastOff, _untagged;
        object _catalogPm; GameObject _holder; uint _serial; bool _repOk, _hard; float _now;
        long _ownRegistered, _remoteSpawned, _remoteMissing, _remoteDespawned, _ragLocal, _ragSent, _ragReplayed, _ragBridged, _leftCleared;
        static long _gated;

        void InstallReplication(Type pmT, Type copT, Type carT, Type heliT)
        {
            _copT = copT; _carT = carT; _heliT = heliT; _richT = AccessTools.TypeByName("Pathfinding.RichAI"); _raycastT = AccessTools.TypeByName("PoliceCarRaycast");
            var miniT = AccessTools.TypeByName("bl_MiniMapItem"); var invT = AccessTools.TypeByName("Inventory"); var psT = AccessTools.TypeByName("PlayerScript"); var hlT = AccessTools.TypeByName("HighlightPlus.HighlightEffect");
            if (carT == null || heliT == null || _richT == null || miniT == null) throw new Exception("police replication types not found");
            _copAnim = Fast.Getter<Animation>(copT, "anim"); _copChase = Fast.Getter<bool>(copT, "chase"); _copSees = Fast.Getter<bool>(copT, "sees_player"); _copCaught = Fast.Getter<bool>(copT, "caught");
            _copOnce = Fast.Getter<bool>(copT, "onceRagdoll"); _copSetOnce = Fast.Setter<bool>(copT, "onceRagdoll"); _copMini = Fast.Getter<object>(copT, "minimapItem"); _copHighlight = Fast.Getter<object>(copT, "highlight");
            _copRagdoll = Fast.Getter<GameObject>(copT, "ragdoll"); _copColor = AccessTools.Field(copT, "minimapColor");
            _carSiren = Fast.Getter<AudioSource>(carT, "sirenSound"); _carLights = Fast.Getter<GameObject[]>(carT, "sirenLights"); _carSirenOn = Fast.Getter<bool>(carT, "sirensWorking");
            _carMiniObj = Fast.Getter<GameObject>(carT, "minimapObject"); _carMiniIcon = Fast.Getter<object>(carT, "minimapIcon"); _carColor = AccessTools.Field(carT, "minimapColor"); _carPoliceman = Fast.Getter<GameObject>(carT, "Policeman");
            _heliSource = Fast.Getter<AudioSource>(heliT, "copterSource");
            _pmWoman = Fast.Getter<object>(pmT, "policeWoman"); _pmCar = Fast.Getter<GameObject>(pmT, "PoliceCar"); _pmHeliPrefab = Fast.Getter<GameObject>(pmT, "helicopter"); _pmKilled = Fast.Call0(pmT, "PolicemanKilled");
            _miniColor = AccessTools.Field(miniT, "IconColor"); _miniSize = AccessTools.Field(miniT, "Size");
            _gmInv = psT != null ? Fast.Getter<object>(psT, "invScript") : null; _invHard = invT != null ? Fast.Getter<bool>(invT, "isHardMode") : null;
            _highlighted = hlT != null ? AccessTools.PropertyGetter(hlT, "highlighted") : null;
            _copRagdollM = AccessTools.Method(copT, "ActivateRagdoll", new[] { typeof(Transform) });
            if (_copAnim == null || _copChase == null || _copSees == null || _copCaught == null || _copOnce == null || _copSetOnce == null || _copMini == null || _copRagdoll == null || _copColor == null
                || _carSiren == null || _carLights == null || _carSirenOn == null || _carMiniObj == null || _carMiniIcon == null || _carColor == null || _carPoliceman == null || _heliSource == null
                || _pmWoman == null || _pmCar == null || _pmHeliPrefab == null || _pmKilled == null || _miniColor == null || _miniSize == null || _copRagdollM == null)
                throw new Exception("original police members for replication incomplete");
            var gate = new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "GatePrefix")); var gateEnum = new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "GateEnumPrefix"));
            foreach (var pair in new[] { new KeyValuePair<Type, string[]>(copT, CopRefused), new KeyValuePair<Type, string[]>(carT, CarRefused), new KeyValuePair<Type, string[]>(heliT, HeliRefused) })
                foreach (var m in pair.Value)
                    foreach (var mi in AccessTools.GetDeclaredMethods(pair.Key))
                    {
                        if (mi.Name != m) continue;
                        if (mi.ReturnType == typeof(void)) _hr.Patch(mi, gate); else if (mi.ReturnType == typeof(IEnumerator)) _hr.Patch(mi, gateEnum);
                    }
            _hr.Patch(AccessTools.Method(copT, "OnEnable", Type.EmptyTypes), postfix: new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "CopEnablePostfix")));
            _hr.Patch(_copRagdollM, new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "CopRagdollPrefix")), new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "CopRagdollPostfix")));
            InstallPerception(copT, carT); InstallHandover(pmT, carT);
            if (_psSitesCop <= 0 || _psSitesCar <= 0) throw new Exception("PS.transform context sites not found (PolicemanAI.Update " + _psSitesCop + ", CopCar.Update / GetClosestLeavePoint " + _psSitesCar + ")");
            _repOk = true;
        }

        // W11.2 (T1 / T2 / D4): officers and police cars perceive and target both players (NerActors). An observed copy's sensor
        // callbacks (Player_Is_Seen / Player_Lost / Player_In_Hear_Range / Player_Out_Hear_Range, CopCar.PlayerIsSeen / PlayerLost)
        // are this PC's player perceived: forwarded to the owning PC (0.38.1 refused them). The owner records both players, runs
        // the callbacks for the selected target and PolicemanAI.Update / CopCar.Update in the target's context (player = avatar,
        // PS.transform: PolicemanAI.Update IL_0b54 / IL_0b93 / IL_0f66, CopCar.Update IL_035e / IL_03ed, GetClosestLeavePoint IL_000e;
        // GetTazed IL_1139 / PlaySpotted / isSeenByNPC / CarCompromised -> consequences on the target's PC). A pursued player ranks
        // above an innocent one, so the units of either pursuit chase, taze and ram the pursued players.
        NerActors.Binding _copB, _carB; NerActors _copA, _carA; int _psSitesCop, _psSitesCar;
        static readonly string[] CopChaseNames = { "Player_Is_SeenChase", "Player_LostChase" };

        void InstallPerception(Type copT, Type carT)
        {
            Func<object, GameObject> cp = Fast.Getter<GameObject>(copT, "player"), kp = Fast.Getter<GameObject>(carT, "player");
            Action<object, GameObject> cps = Fast.Setter<GameObject>(copT, "player"), kps = Fast.Setter<GameObject>(carT, "player");
            Func<object, bool> carSees = Fast.Getter<bool>(carT, "sees_player"), carRam = Fast.Getter<bool>(carT, "driveAtPlayer");
            var seen = Fast.Call0(copT, "Player_Is_Seen"); var lost = Fast.Call0(copT, "Player_Lost"); var inH = Fast.Call0(copT, "Player_In_Hear_Range"); var outH = Fast.Call0(copT, "Player_Out_Hear_Range");
            var cSeen = Fast.Call0(carT, "PlayerIsSeen"); var cLost = Fast.Call0(carT, "PlayerLost");
            if (cp == null || cps == null || seen == null || lost == null || inH == null || outH == null || kp == null || kps == null || cSeen == null || cLost == null || carSees == null || carRam == null)
            throw new Exception("original police perception members incomplete (PolicemanAI player / sensor callbacks, CopCar player / PlayerIsSeen / PlayerLost / sees_player / driveAtPlayer)");
            _copB = new NerActors.Binding { Name = "officer", GetPlayer = cp, SetPlayer = cps, Busy = o => _copChase(o) || _copSees(o), Police = true, OwnBlocked = () => _arrestPending, Seen = seen, Lost = lost, InHear = inH, OutHear = outH,
                SeenNames = new[] { "Player_Is_Seen" }, LostNames = new[] { "Player_Lost" }, InHearNames = new[] { "Player_In_Hear_Range" }, OutHearNames = new[] { "Player_Out_Hear_Range" } };
            _carB = new NerActors.Binding { Name = "police car", GetPlayer = kp, SetPlayer = kps, Busy = o => carSees(o) || carRam(o), Police = true, OwnBlocked = () => _arrestPending, Seen = cSeen, Lost = cLost,
                SeenNames = new[] { "PlayerIsSeen" }, LostNames = new[] { "PlayerLost" } };
            InstallEligibility(copT, carT);
            _psSitesCop = NerContext.Patch(_hr, copT, "Update"); _psSitesCar = NerContext.Patch(_hr, carT, "Update", "GetClosestLeavePoint");
            var pre = new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "CtxUpdatePrefix")); var fin = new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "CtxUpdateFinalizer"));
            _hr.Patch(AccessTools.Method(copT, "Update", Type.EmptyTypes), pre, finalizer: fin);
            _hr.Patch(AccessTools.Method(carT, "Update", Type.EmptyTypes), pre, finalizer: fin);
            NerContext.InstallPlayerCalls(_hr);
        }

        // ---- W11.3 (G2) police eligibility: disengage / guard with the original state the units set ----
        // Officer (PolicemanAI): sees_player (Player_Is_Seen), seesPlayerChase (Update IL_05ee..IL_0669 sensorChase), tryShooting
        // (Update IL_0b0f, taser pose IL_0f14..IL_0f86), shot + taserObject + agent off (taser IL_1017..IL_1139, the fields
        // DeathSync.EndTaser releases), activelyFollowing (SeenPlayer IL_0065); no eligible target left -> original SendBackToCar
        // (AllBoolsFalse + return to the car). Car (CopCar): sees_player (PlayerIsSeen / PlayerLost), driveAtPlayer (ram, IL_02a3);
        // no eligible target left and no own pursuit -> original DriveAway.
        Action<object, bool> _copSetSeesChase, _copSetTry, _copSetShot; Func<object, bool> _copSeesChase, _copTry, _copShot; Action<object, float> _copSetFollow;
        Func<object, object> _copTaser, _copAgent; Action<object> _copSendBack, _carAwayCall, _carLost; Action<object, bool> _carSetRam; Func<object, bool> _carRam;
        long _taseRefused;
        void InstallEligibility(Type copT, Type carT)
        {
            _copSeesChase = Fast.Getter<bool>(copT, "seesPlayerChase"); _copSetSeesChase = Fast.Setter<bool>(copT, "seesPlayerChase");
            _copTry = Fast.Getter<bool>(copT, "tryShooting"); _copSetTry = Fast.Setter<bool>(copT, "tryShooting");
            _copShot = Fast.Getter<bool>(copT, "shot"); _copSetShot = Fast.Setter<bool>(copT, "shot"); _copSetFollow = Fast.Setter<float>(copT, "activelyFollowing");
            _copTaser = Fast.Getter<object>(copT, "taserObject"); _copAgent = Fast.Getter<object>(copT, "agent");
            _copSendBack = Fast.Call0(copT, "SendBackToCar"); _carAwayCall = Fast.Call0(carT, "DriveAway"); _carLost = Fast.Call0(carT, "PlayerLost");
            _carRam = Fast.Getter<bool>(carT, "driveAtPlayer"); _carSetRam = Fast.Setter<bool>(carT, "driveAtPlayer");
            bool copOk = _copSeesChase != null && _copSetSeesChase != null && _copTry != null && _copSetTry != null && _copShot != null && _copSetShot != null && _copTaser != null && _copAgent != null;
            bool carOk = _carRam != null && _carSetRam != null && _carLost != null;
            if (copOk) { _copB.Disengage = CopDisengage; _copB.Guard = CopGuard; }
            if (carOk) { _carB.Disengage = CarDisengage; _carB.Guard = CarGuard; }
            if (!copOk || !carOk) throw new Exception("original police eligibility members incomplete (officer " + copOk + ", car " + carOk + ")");
            if (W.Enc == null) throw new InvalidOperationException("encounter book not ready before the police eligibility hooks");
            _lifeEndedSub = p => { if (_copA != null) _copA.LifeEnded(p); if (_carA != null) _carA.LifeEnded(p); };
            W.Enc.RemoteLifeEnded += _lifeEndedSub;
        }

        void CopGuard(object o)
        {
            if (_copSeesChase(o)) _copSetSeesChase(o, false);
            if (_copTry(o)) _copSetTry(o, false);
            if (_copShot(o)) ReleaseTaser(o);
        }
        void ReleaseTaser(object o)
        {
            _copSetShot(o, false);
            var t = _copTaser(o) as GameObject; if (t != null) t.SetActive(false);
            var a = _copAgent(o) as Behaviour; if (a != null) a.enabled = true;
        }
        void CopDisengage(object o, bool none)
        {
            _copSetSeesChase(o, false); _copSetTry(o, false); if (_copShot(o)) ReleaseTaser(o);
            if (_copSetFollow != null) _copSetFollow(o, 0f);
            if (none && _copSendBack != null && !OwnChase()) _copSendBack(o);   // the original return path
        }
        void CarGuard(object o) { if (_carRam(o)) _carSetRam(o, false); }
        bool OwnChase() { var pm = LocalPm(); var ps = pm != null ? PsOf(pm) : null; return ps != null && _psChase(ps); }
        void CarDisengage(object o, bool none)
        {
            _carLost(o); _carSetRam(o, false);
            if (none && _carAwayCall != null && !OwnChase()) _carAwayCall(o);
        }

        // PlayerScript.GetTazed by an officer / police car of this PC on this PC's player (outside a replicated consequence, which
        // was validated against the encounter on arrival): refused unless this player is pursued (E1 / E2)
        internal bool RefuseTaser(Transform by)
        {
            if (by == null || NerWorld.ApplyingConsequence || NerContext.Depth > 0 || _copT == null) return false;
            var cop = by.GetComponent(_copT); var car = cop == null && _carT != null ? by.GetComponentInParent(_carT) : null;
            if (cop == null && car == null) return false;   // guards, residents, mob, priest: not pursuit-bound
            if (NerContext.LocalPursued(W) && !DeathSync.LocalDown) return false;
            _taseRefused++;
            if (_taseRefused <= 10 || _taseRefused % 25 == 0) W.Log.Info("POLICE taser of '" + by.name + "' on P" + W.Me + " refused: P" + W.Me + " has no active pursuit (" + _taseRefused + " refused)");
            try { if (cop != null) CopDisengage(cop, true); else CarDisengage(car, true); } catch { }
            return true;
        }

        NerActors ActorsOf(NerKind k)
        {
            if (W == null) return null;
            if (k == NerKind.Officer) { if (_copA == null && _copB != null) _copA = new NerActors(W, _copB); return _copA; }
            if (k == NerKind.PoliceCar) { if (_carA == null && _carB != null) _carA = new NerActors(W, _carB); return _carA; }
            return null;
        }

        NerEntity PoliceOf(object o) { var c = o as Component; NerEntity e; return c != null && _police.TryGetValue(c.GetInstanceID(), out e) ? e : null; }

        static void CtxUpdatePrefix(object __instance, ref bool __state)
        {
            __state = false; var p = Instance; if (p == null || NerContext.Depth > 0 || NerWorld.IsObserved(__instance)) return;
            var e = p.PoliceOf(__instance); if (e == null || !e.Local) return;
            var a = p.ActorsOf(e.Kind); if (a != null) { __state = a.UpdateEnter(e); if (!__state) a.GuardOwn(e); }   // W11.3 (G2)
        }
        static void CtxUpdateFinalizer(bool __state) { if (__state) NerContext.Exit(NerWorld.Instance); }

        // gate of an observed unit / own perception callbacks of an owned unit
        bool Perception(object o, string m, bool observed)
        {
            bool chase = Array.IndexOf(CopChaseNames, m) >= 0;
            var e = PoliceOf(o); if (e == null) return !observed;
            var a = ActorsOf(e.Kind); if (a == null) return !observed;
            if (observed) { if (!chase) a.Forward(e, m); return false; }
            if (!chase && a.KindOf(m) == null) return true;
            return a.OwnCallback(e, m);
        }

        void PerceptionPoll(double now) { if (_copA != null) _copA.Poll(now); if (_carA != null) _carA.Poll(now); }

        public override void OnConsequence(NerConsequence c)
        {
            NerEntity e; if (W.TryEntity(c.Key, out e)) NerContext.ApplyConsequence(W, c, e, null);
        }

        string PerceptionStats { get { return " | perception psTransformSites officer " + _psSitesCop + " car " + _psSitesCar + " officers " + (_copA != null ? _copA.Stats : "-") + " cars " + (_carA != null ? _carA.Stats : "-"); } }

        // An entity of the other PC's pursuit: none of its original decision code runs here.
        static bool GatePrefix(object __instance, MethodBase __originalMethod)
        {
            var p = Instance; bool observed = NerWorld.IsObserved(__instance);
            if (observed) _gated++;
            if (p == null || p._copB == null) return !observed;
            try { return p.Perception(__instance, __originalMethod.Name, observed); } catch { return !observed; }
        }
        static bool GateEnumPrefix(object __instance, ref IEnumerator __result) { if (!NerWorld.IsObserved(__instance)) return true; _gated++; __result = Empty(); return false; }
        static IEnumerator Empty() { yield break; }

        // ---- owner: own pursuit entities ----
        static void CopEnablePostfix(object __instance)
        {
            var p = Instance; var c = __instance as Component; if (p == null || c == null || NerWorld.IsObserved(c) || Spawning) return;
            try { p.RegisterOwn(NerKind.Officer, c); } catch (Exception ex) { p.W.Log.Warn("NER police officer hook (" + ex.Message + ")"); }
        }
        void OnOwnCar(Component c) { RegisterOwn(NerKind.PoliceCar, c); }
        void OnOwnHelicopter(Component c) { RegisterOwn(NerKind.Helicopter, c); }

        void RegisterOwn(NerKind kind, Component c)
        {
            if (!_repOk || W == null || W.Me == 0 || W.Region == Regions.None) return;
            if (_police.ContainsKey(c.GetInstanceID())) return;
            var e = W.Register(this, kind, NerKinds.DynamicId(W.Me, ++_serial & 0xFFFFFFu), c);
            if (e == null) return;
            e.Ext = MakeP(kind, c); _police[c.GetInstanceID()] = e; _ownRegistered++;
            W.Emit(e, NerEventKind.Spawn, 0, 0f, c.transform.position, W.RecordOf(e));
        }

        P MakeP(NerKind kind, Component c)
        {
            var p = new P { Agent = c.GetComponent(_richT) as Behaviour };
            if (kind == NerKind.Officer) { p.Clips = new NerClips(_copAnim(c)); p.Mini = _copMini(c); p.Highlight = _copHighlight != null ? _copHighlight(c) : null; }
            else if (kind == NerKind.PoliceCar) { p.Siren = _carSiren(c); p.Lights = _carLights(c); p.MiniObj = _carMiniObj(c); p.Mini = _carMiniIcon(c); }
            else p.Rotor = _heliSource(c);
            return p;
        }

        static P Pof(NerEntity e) { return e.Ext as P; }

        public override uint Variant(NerEntity e) { return e.Go != null ? VariantOf(e.Go.name) : 0u; }
        static ushort VariantOf(string n) { int k = n.IndexOf("(Clone)", StringComparison.Ordinal); if (k >= 0) n = n.Substring(0, k); uint h = NerHash.Of(n.Trim()); return (ushort)((h >> 16) ^ (h & 0xFFFF)); }

        public override void Scan(int region, double now) { }

        public override bool Read(NerEntity e, out NerState s)
        {
            s = default(NerState);
            var p = Pof(e); if (p == null) return false;
            var o = e.Native; var t = e.T; var pos = t.position; var a = t.eulerAngles;
            ushort f = 0; if (e.Go.activeInHierarchy) f |= NerFlags.Active;
            s = new NerState { Kind = e.Kind, Id = NerKinds.IdOf(e.Key), X = pos.x, Y = pos.y, Z = pos.z, Yaw = NerInterp.PackYaw(a.y) };
            if (e.Kind == NerKind.Officer)
            {
                bool chase = _copChase(o), sees = _copSees(o), caught = _copCaught(o);
                if (chase) f |= CopChase; if (sees) f |= CopSees; if (caught) f |= CopCaught; if (chase || sees) f |= NerFlags.Alert;
                if (p.Agent != null && p.Agent.enabled) f |= NerFlags.Moving;
                uint clip; ushort nt; p.Clips.Dominant(out clip, out nt); s.Clip = clip; s.ClipTime = nt;
            }
            else
            {
                s.Clip = NerTrafficRules.PackTilt(a.x, a.z);
                if (e.Kind == NerKind.PoliceCar) s.Aux = (ushort)((p.Siren != null && p.Siren.isPlaying ? CarSiren : 0) | (_carSirenOn(o) ? CarLights : 0) | (p.MiniObj != null && p.MiniObj.activeSelf ? CarMinimap : 0));
                else s.Aux = (ushort)(p.Rotor != null && p.Rotor.isPlaying ? HeliRotor : 0);
            }
            s.Flags = f;
            var act = ActorsOf(e.Kind); if (act != null) s.Engaged = act.Target(e);   // W11.2: the player this unit pursues (survivor budget, diagnostics)
            return true;
        }

        // ---- observer: the other PC's pursuit entities on this PC's original prefabs ----
        public override NerEntity Spawn(NerRecord rec, byte owner)
        {
            if (!_repOk) return null;
            var kind = rec.State.Kind; var prefab = Prefab((ushort)rec.Variant);
            if (prefab == null) { _remoteMissing++; W.Log.Warn("NER police: no original prefab of variant " + rec.Variant.ToString("X4") + " (" + kind + ") in this PC's Police_Manager for P" + owner + "'s entity"); return null; }
            if (_holder == null) { _holder = new GameObject("TS2MP police holder"); _holder.SetActive(false); }
            var s = rec.State; var pos = new Vector3(s.X, s.Y, s.Z); var rot = kind == NerKind.Officer ? Quaternion.Euler(0f, NerInterp.UnpackYaw(s.Yaw), 0f) : Rot(s);
            var go = UnityEngine.Object.Instantiate(prefab, pos, rot, _holder.transform);   // inactive: Awake / OnEnable not yet run
            var c = go.GetComponent(kind == NerKind.Officer ? _copT : kind == NerKind.PoliceCar ? _carT : _heliT);
            if (c == null) { UnityEngine.Object.Destroy(go); _remoteMissing++; return null; }
            var p = MakeP(kind, c);
            ObserverOnly(go, p);   // CodenameAI.CallOffPolice IL_001c / IL_005d: FindGameObjectWithTag must find THIS PC's own officer / car; PoliceCarRaycast catches THIS PC's player (GetTazed): never from the other PC's police
            var e = W.RegisterRemote(this, kind, s.Id, c, owner);   // observed before activation: its original Awake / OnEnable / Start are skipped
            e.Ext = p; SetObserved(e, true);
            Spawning = true;
            try { go.transform.SetParent(null, true); if (!go.activeSelf) go.SetActive(true); }
            finally { Spawning = false; }
            _police[c.GetInstanceID()] = e; _remote.Add(e); _remoteSpawned++;
            var col = kind == NerKind.Officer ? _copColor : kind == NerKind.PoliceCar ? _carColor : null;
            if (p.Mini != null && col != null) { _miniColor.SetValue(p.Mini, (Color)(Color32)col.GetValue(c)); p.ColorSet = true; }
            if (p.Rotor != null && !p.Rotor.isPlaying) p.Rotor.Play();
            W.Log.Info("NER police: P" + owner + "'s " + kind + " " + NerKinds.Name(e.Key) + " shown here on the original prefab '" + prefab.name + "' (observed: original decision code skipped)");
            return e;
        }

        GameObject Prefab(ushort variant)
        {
            var pm = LocalPm();
            if (pm != null && !ReferenceEquals(pm, _catalogPm))
            {
                _catalogPm = pm; _catalog.Clear();
                var woman = _pmWoman(pm) as Component; var car = _pmCar(pm); var heli = _pmHeliPrefab(pm);
                if (woman != null) _catalog[VariantOf(woman.gameObject.name)] = woman.gameObject;
                if (car != null) { _catalog[VariantOf(car.name)] = car; var cc = car.GetComponentInChildren(_carT, true); var man = cc != null ? _carPoliceman(cc) : null; if (man != null) _catalog[VariantOf(man.name)] = man; }
                if (heli != null) _catalog[VariantOf(heli.name)] = heli;
            }
            GameObject g; return _catalog.TryGetValue(variant, out g) ? g : null;
        }

        static Quaternion Rot(NerState s) { return Quaternion.Euler(NerTrafficRules.Pitch(s.Clip), NerInterp.UnpackYaw(s.Yaw), NerTrafficRules.Roll(s.Clip)); }

        public override void SetObserved(NerEntity e, bool observed)
        {
            var p = Pof(e); if (p == null) return;
            if (p.Agent != null)
            {
                if (observed) { p.AgentWas = p.Agent.enabled; p.Agent.enabled = false; }
                else p.Agent.enabled = p.AgentWas || p.Agent.enabled;
            }
            if (e.Kind == NerKind.Officer || e.Go == null) return;
            if (p.Rb == null) p.Rb = e.Go.GetComponent<Rigidbody>();
            if (p.Rb == null) return;
            if (observed)
            {
                if (!p.RbSaved) { p.RbKinWas = p.Rb.isKinematic; p.RbInterpWas = p.Rb.interpolation; p.RbSaved = true; }
                if (!p.Rb.isKinematic) { p.Rb.velocity = Vector3.zero; p.Rb.angularVelocity = Vector3.zero; }
                p.Rb.isKinematic = true; p.Rb.interpolation = RigidbodyInterpolation.Interpolate; p.HasT = false;
            }
            else if (p.RbSaved) { p.Rb.isKinematic = p.RbKinWas; p.Rb.interpolation = p.RbInterpWas; p.RbSaved = false; p.HasT = false; }   // exact original state (adoption)
        }

        // W11.4: observed police cars / helicopters with a body follow in the physics step (as NerTraffic does)
        public override void FixedFrame(float dt)
        {
            if (!_repOk) return;
            foreach (var kv in _police)
            {
                var e = kv.Value; if (!e.Observed || !e.Alive) continue;
                var p = Pof(e); if (p == null || p.Rb == null || !p.HasT || !p.Rb.isKinematic) continue;
                if ((p.Rb.position - p.TP).sqrMagnitude > NerPresentation.SnapDistance * NerPresentation.SnapDistance) { p.Rb.position = p.TP; p.Rb.rotation = p.TR; continue; }
                p.Rb.MovePosition(p.TP); p.Rb.MoveRotation(p.TR);
            }
        }

        public override void Despawn(NerEntity e)
        {
            Drop(e);
            if (e.Go != null) UnityEngine.Object.Destroy(e.Go);
            _remoteDespawned++;
        }

        void Drop(NerEntity e) { if (e.Iid != 0) _police.Remove(e.Iid); _remote.Remove(e); }

        public override void Apply(NerEntity e, NerState s, NerDecision d, bool first)
        {
            var p = Pof(e); if (p == null) return;
            bool active = s.Has(NerFlags.Active); if (e.Go.activeSelf != active && (active || e.Go.activeInHierarchy)) e.Go.SetActive(active);
            if (e.Kind == NerKind.PoliceCar)
            {
                bool siren = (s.Aux & CarSiren) != 0;
                if (p.Siren != null && siren != p.Siren.isPlaying) { if (siren) p.Siren.Play(); else p.Siren.Stop(); }
                if (p.MiniObj != null) { bool mo = (s.Aux & CarMinimap) != 0; if (p.MiniObj.activeSelf != mo) p.MiniObj.SetActive(mo); }
            }
            else if (e.Kind == NerKind.Helicopter && p.Rotor != null) { bool rotor = (s.Aux & HeliRotor) != 0; if (rotor != p.Rotor.isPlaying) { if (rotor) p.Rotor.Play(); else p.Rotor.Stop(); } }
            if (first)
            {
                e.T.SetPositionAndRotation(new Vector3(s.X, s.Y, s.Z), e.Kind == NerKind.Officer ? Quaternion.Euler(0f, NerInterp.UnpackYaw(s.Yaw), 0f) : Rot(s));
                if (p.Clips != null) p.Clips.Play(s.Clip, s.ClipTime, true);
            }
        }

        public override void Present(NerEntity e, Vector3 pos, float yawDeg, float dt)
        {
            var p = Pof(e); if (p == null || !e.Go.activeInHierarchy) return;
            if (e.Kind == NerKind.Officer)
            {
                e.T.SetPositionAndRotation(pos, Quaternion.Euler(0f, yawDeg, 0f));
                p.Clips.Play(e.Rx.Clip, e.Rx.ClipTime, false);
                if (p.Mini != null && _now >= p.NextMini)
                {
                    p.NextMini = _now + 0.25f;
                    bool hl = false; try { hl = p.Highlight != null && _highlighted != null && (bool)_highlighted.Invoke(p.Highlight, null); } catch { }
                    float size = !_hard && hl ? 8f : 0f;   // PolicemanAI.Update IL_0052..IL_00a0
                    if (size != p.Size) { p.Size = size; _miniSize.SetValue(p.Mini, size); }
                }
                return;
            }
            var rot = Quaternion.Euler(NerTrafficRules.Pitch(e.Rx.Clip), yawDeg, NerTrafficRules.Roll(e.Rx.Clip));
            if (p.Rb != null && p.Rb.isKinematic && p.RbSaved) { p.TP = pos; p.TR = rot; if (!p.HasT) { p.HasT = true; p.Rb.position = pos; p.Rb.rotation = rot; e.T.SetPositionAndRotation(pos, rot); } }
            else e.T.SetPositionAndRotation(pos, rot);
            if (e.Kind == NerKind.PoliceCar && p.Lights != null && p.Lights.Length >= 2 && (e.Rx.Aux & CarLights) != 0)
            {
                p.Blink += dt; if (p.Blink <= 0.35f) return;   // CopCar.Update IL_0900..IL_0961: alternate the two siren lights every 0.35 s
                p.Blink = 0f; p.Alt = !p.Alt;
                if (p.Lights[0] != null) p.Lights[0].SetActive(p.Alt); if (p.Lights[1] != null) p.Lights[1].SetActive(!p.Alt);
            }
        }

        void ReplicationFrame(double now, float dt)
        {
            if (!_repOk) return;
            _now = (float)now;
            var pm = LocalPm(); var gm = W.World.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null; var inv = ps != null && _gmInv != null ? _gmInv(ps) : null;
            _hard = inv != null && _invHard != null && _invHard(inv);
            // the owner left this region (or the session ended): its pursuit entities are no longer here
            if (_remote.Count > 0 && !W.TeammateHere)
            {
                foreach (var e in _remote.ToArray()) { W.Unregister(e); Despawn(e); _leftCleared++; }
                W.Log.Info("NER police: the teammate's pursuit entities removed here (teammate not in this region)");
            }
            if (_holder != null && pm == null) { UnityEngine.Object.Destroy(_holder); _holder = null; }
            if (now >= _nextPrune && _police.Count > 0)   // own entities the original code destroyed (the hub announced their despawn)
            {
                _nextPrune = now + 5.0; _prune.Clear();
                foreach (var kv in _police) if (!kv.Value.Alive) _prune.Add(kv.Key);
                foreach (var k in _prune) _police.Remove(k);
            }
        }
        double _nextPrune; readonly List<int> _prune = new List<int>(8);

        // ---- officer ragdoll ----
        static NerEntity _hitCop; static Vector3 _hitFwd;

        static bool CopRagdollPrefix(object __instance, Transform __0)
        {
            _hitCop = null;
            var p = Instance; var c = __instance as Component; if (p == null || c == null || !p._repOk) return true;
            NerEntity e; if (!p._police.TryGetValue(c.GetInstanceID(), out e)) return true;
            var fwd = __0 != null ? __0.forward : c.transform.forward;
            if (!e.Observed) { if (!NerHits.Active && !p._copOnce(c)) { _hitCop = e; _hitFwd = fwd; } return true; }   // own officer: the original runs
            try { p.BridgeRagdoll(e, fwd, !NerHits.Active); } catch (Exception ex) { p.W.Log.Warn("NER police ragdoll bridge failed: " + ex.Message); }
            return false;
        }

        static void CopRagdollPostfix()
        {
            var p = Instance; var e = _hitCop; _hitCop = null; if (p == null || e == null) return;
            p._ragLocal++;
            p.W.Emit(e, NerEventKind.Ragdoll, (NerFlags.Active | NerFlags.Ragdoll) | (p.W.Me << 16) | (NerHits.Yaw256(_hitFwd) << 24), 0f, e.T != null ? e.T.position : Vector3.zero);
            p.W.Log.Info("NER police officer " + e + " ragdolled here (original ActivateRagdoll): ragdoll event to the teammate");
        }

        // Mirrors PolicemanAI.ActivateRagdoll IL_0000..IL_00a2 on an observed officer (+ IL_00c2 for this PC's own hit).
        void BridgeRagdoll(NerEntity e, Vector3 fwd, bool localHit)
        {
            var o = e.Native; if (_copOnce(o)) return;
            _copSetOnce(o, true);
            var rag = _copRagdoll(o);
            if (rag != null) { var inst = UnityEngine.Object.Instantiate(rag, e.T.position, e.T.rotation); foreach (var rb in inst.GetComponentsInChildren<Rigidbody>()) rb.AddForce(fwd * 400f); }
            if (localHit)
            {
                var pm = LocalPm(); if (pm != null) _pmKilled(pm);   // this player's own escalation for hitting an officer (original IL_00c2)
                W.SendAction(e, NerActionKind.Ragdoll, W.Me, 0f, fwd, 0); _ragSent++;
                W.Log.Info("NER police officer " + e + " of P" + e.Owner + " hit here: ragdoll shown (original ragdoll prefab), this player's PolicemanKilled, action to its owner");
            }
            _ragBridged++;
            var go = e.Go;
            W.Unregister(e); Drop(e);
            UnityEngine.Object.Destroy(go);
        }

        public override void OnAction(NerEntity e, NerAction a)
        {
            if (NerAction.Perception(a.Kind)) { var pa = ActorsOf(e.Kind); if (pa != null && e.Alive) pa.OnAction(e, a); return; }   // W11.2: the other player perceived by this unit
            RagdollAction(e, a);
        }
        void RagdollAction(NerEntity e, NerAction a)
        {
            if (a.Kind != NerActionKind.Ragdoll || e.Kind != NerKind.Officer || !e.Alive || _copOnce(e.Native)) return;
            var fwd = new Vector3(a.X, a.Y, a.Z); var native = e.Native; var proxy = NerHits.Proxy(e.T.position, fwd);
            NerHits.Run(W, () => _copRagdollM.Invoke(native, new object[] { proxy }));   // original: its car drives away, lists drop it; PolicemanKilled skipped
            _ragReplayed++;
            W.Emit(e, NerEventKind.Ragdoll, (NerFlags.Active | NerFlags.Ragdoll) | (a.Sender << 16) | (NerHits.Yaw256(fwd) << 24), 0f, e.T != null ? e.T.position : Vector3.zero);
            W.Log.Info("NER police officer " + e + " hit on P" + a.Sender + "'s PC: original ActivateRagdoll replayed here (escalation stays with the hitter)");
        }

        public override void OnEvent(NerEntity e, NerEvent ev)
        {
            if (ev.Kind == NerEventKind.Handover) { if (e.Kind == NerKind.Officer || e.Kind == NerKind.PoliceCar) Adopt(e, ev); return; }
            if (ev.Kind != NerEventKind.Ragdoll || e.Kind != NerKind.Officer || !e.Observed || !e.Alive) return;
            BridgeRagdoll(e, NerHits.Forward((byte)((ev.Arg >> 24) & 0xFF)), false);
        }

        public override int Check(NerEntity e, List<string> problems)
        {
            var p = Pof(e); if (p == null) { problems.Add(e + ": police entity without bindings"); return 1; }
            if (e.Observed && p.Agent != null && p.Agent.enabled) problems.Add(e + ": observed police entity with an enabled RichAI (would drive / walk on its own)");
            if (e.Observed && e.Kind == NerKind.Officer && p.Mini != null && !p.ColorSet) problems.Add(e + ": observed officer without its original minimap colour");
            if (e.Observed && e.Kind != NerKind.Officer && p.Rb != null && !p.Rb.isKinematic) problems.Add(e + ": observed but its rigidbody is dynamic (two physics simulations)");
            return 1;
        }

        void DisposeReplication()
        {
            foreach (var e in _remote.ToArray()) { try { if (e.Go != null) UnityEngine.Object.Destroy(e.Go); } catch { } }
            _remote.Clear(); _police.Clear(); if (_copA != null) _copA.Clear(); if (_carA != null) _carA.Clear();
            if (_holder != null) { UnityEngine.Object.Destroy(_holder); _holder = null; }
        }

        public override string Stats
        {
            get
            {
                return LifeStats + " | replication own " + _ownRegistered + " remote shown " + _remoteSpawned + " (now " + _remote.Count + ") missing " + _remoteMissing + " despawned " + _remoteDespawned + " leftCleared " + _leftCleared
                    + " gatedCalls " + _gated + " ragdolls own " + _ragLocal + " sent " + _ragSent + " replayed " + _ragReplayed + " bridged " + _ragBridged + " raycastOff " + _raycastOff + " untagged " + _untagged + (_repOk ? "" : " (replication OFF)") + PerceptionStats + HandoverStats;
            }
        }
    }
}
