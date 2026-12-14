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
//   state: interpolated pose (+ pitch / roll for vehicles), original clip, siren sound + the two original lamp states
//   (CopCar.Update IL_0900..IL_0961), minimap colour (ShowIconColor: IconColor = minimapColor) and size (PolicemanAI.Update
//   IL_0052..IL_00a0: 8 while highlighted, not in hard mode, else 0), helicopter rotor sound.
// Officer ragdoll: the original ActivateRagdoll dereferences PS (bound in the gated OnEnable) and MyCar (set by the spawning car,
//   CopCar IL_0863) without null checks, so on an observed officer it would throw after spawning the ragdoll. Bridge mirroring
//   IL_0000..IL_00a2 there (onceRagdoll, Instantiate(ragdoll), AddForce(hitter.forward * 400) per rigidbody, Destroy) plus, for a
//   hit by THIS PC, its own consequence IL_00c2 (this PC's Police_Manager.PolicemanKilled) and a Ragdoll action to the owner, which
//   replays the original method inside the NerHits scope (its car drives away, its lists drop the officer, PolicemanKilled skipped).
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
        const ushort CarSiren = 0x0001, CarLights = 0x0002, CarMinimap = 0x0004, LightA = 8, LightB = 16, HeliRotor = 0x0001;

        sealed class P
        {
            public NerClips Clips; public Behaviour Agent; public bool AgentWas; public object Mini; public GameObject Lamp;
            public AudioSource Siren, Rotor; public GameObject[] Lights; public GameObject MiniObj; public bool ColorSet;
            // W11.4 (B2): an observed police car / helicopter body is moved kinematically in the physics step to the owner's pose (one
            // physical simulation per unit: no gravity / contact response of a second copy, real contact velocity for this PC's car)
            public Rigidbody Rb; public bool RbKinWas; public RigidbodyInterpolation RbInterpWas; public bool RbSaved; public Vector3 TP; public Quaternion TR; public bool HasT;
        }

        Type _copT, _carT, _heliT, _richT; Func<object, Animation> _copAnim; Func<object, bool> _copChase, _copSees, _copCaught, _copOnce, _carSirenOn; Func<object, object> _copMini, _carMiniIcon;
        Func<object, AudioSource> _carSiren, _heliSource; Func<object, GameObject[]> _carLights; Func<object, GameObject> _carMiniObj, _copRagdoll, _carPoliceman;
        Func<object, object> _pmWoman; Func<object, GameObject> _pmCar, _pmHeliPrefab; Func<object, GameObject> _flash; Func<object, Transform> _search; Action<object, bool> _copSetOnce; Action<object> _pmKilled;
        FieldInfo _miniColor, _copColor, _carColor; MethodInfo _copRagdollM;
        Func<object, float> _miniSize; Action<object, float> _setMiniSize;
        const ushort LampOn = 32, IconShown = 64;
        readonly Dictionary<int, NerEntity> _police = new Dictionary<int, NerEntity>();
        readonly List<NerEntity> _remote = new List<NerEntity>(16);
        readonly Dictionary<ushort, GameObject> _catalog = new Dictionary<ushort, GameObject>();
        Type _raycastT; long _raycastOff, _untagged;
        object _catalogPm; GameObject _holder; uint _serial; bool _repOk;
        long _ownRegistered, _remoteSpawned, _remoteMissing, _remoteDespawned, _ragLocal, _ragSent, _ragReplayed, _ragBridged, _leftCleared;
        static long _gated;

        void InstallReplication(Type pmT, Type copT, Type carT, Type heliT)
        {
            _copT = copT; _carT = carT; _heliT = heliT; _richT = AccessTools.TypeByName("Pathfinding.RichAI"); _raycastT = AccessTools.TypeByName("PoliceCarRaycast");
            var miniT = AccessTools.TypeByName("bl_MiniMapItem");
            if (carT == null || heliT == null || _richT == null || miniT == null) throw new Exception("police replication types not found");
            _copAnim = Fast.Getter<Animation>(copT, "anim"); _copChase = Fast.Getter<bool>(copT, "chase"); _copSees = Fast.Getter<bool>(copT, "sees_player"); _copCaught = Fast.Getter<bool>(copT, "caught");
            _copOnce = Fast.Getter<bool>(copT, "onceRagdoll"); _copSetOnce = Fast.Setter<bool>(copT, "onceRagdoll"); _copMini = Fast.Getter<object>(copT, "minimapItem");
            _copRagdoll = Fast.Getter<GameObject>(copT, "ragdoll"); _copColor = AccessTools.Field(copT, "minimapColor");
            _carSiren = Fast.Getter<AudioSource>(carT, "sirenSound"); _carLights = Fast.Getter<GameObject[]>(carT, "sirenLights"); _carSirenOn = Fast.Getter<bool>(carT, "sirensWorking");
            _carMiniObj = Fast.Getter<GameObject>(carT, "minimapObject"); _carMiniIcon = Fast.Getter<object>(carT, "minimapIcon"); _carColor = AccessTools.Field(carT, "minimapColor"); _carPoliceman = Fast.Getter<GameObject>(carT, "Policeman");
            _heliSource = Fast.Getter<AudioSource>(heliT, "copterSource");
            _pmWoman = Fast.Getter<object>(pmT, "policeWoman"); _pmCar = Fast.Getter<GameObject>(pmT, "PoliceCar"); _pmHeliPrefab = Fast.Getter<GameObject>(pmT, "helicopter"); _pmKilled = Fast.Call0(pmT, "PolicemanKilled");
            _miniColor = AccessTools.Field(miniT, "IconColor"); _miniSize = Fast.Getter<float>(miniT, "Size"); _setMiniSize = Fast.Setter<float>(miniT, "Size");
            _flash = Fast.Getter<GameObject>(copT, "flashlight"); _search = Fast.Getter<Transform>(heliT, "light_object");
            _copRagdollM = AccessTools.Method(copT, "ActivateRagdoll", new[] { typeof(Transform) });
            if (_raycastT == null || _richT == null || _copAnim == null || _copChase == null || _copSees == null || _copCaught == null || _copOnce == null || _copSetOnce == null || _copMini == null || _copRagdoll == null || _copColor == null
                || _carSiren == null || _carLights == null || _carSirenOn == null || _carMiniObj == null || _carMiniIcon == null || _carColor == null || _carPoliceman == null || _heliSource == null
                || _pmWoman == null || _pmCar == null || _pmHeliPrefab == null || _pmKilled == null || _miniColor == null || _miniSize == null || _setMiniSize == null || _flash == null || _search == null || _copRagdollM == null)
                throw new Exception("original police members for replication incomplete");
            var gate = new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "GatePrefix")); var gateEnum = new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "GateEnumPrefix"));
            foreach (var pair in new[] { new KeyValuePair<Type, string[]>(copT, CopRefused), new KeyValuePair<Type, string[]>(carT, CarRefused), new KeyValuePair<Type, string[]>(heliT, HeliRefused) })
                foreach (var m in pair.Value)
                {
                    bool installed = false;
                    foreach (var mi in AccessTools.GetDeclaredMethods(pair.Key))
                    {
                        if (mi.Name != m) continue;
                        if (mi.ReturnType == typeof(void)) _hr.Patch(mi, gate); else if (mi.ReturnType == typeof(IEnumerator)) _hr.Patch(mi, gateEnum); else continue;
                        installed = true;
                    }
                    if (!installed) throw new Exception("missing observer gate " + pair.Key.Name + "." + m);
                }
            _hr.Patch(AccessTools.Method(copT, "OnEnable", Type.EmptyTypes), postfix: new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "CopEnablePostfix")));
            _hr.Patch(_copRagdollM, new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "CopRagdollPrefix")), new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "CopRagdollPostfix")));
            _repOk = true;
        }

        void ObserverOnly(GameObject go)
        {
            if (go == null) return;
            foreach (var tr in go.GetComponentsInChildren<Transform>(true)) if (tr.CompareTag("Policeman") || tr.CompareTag("PoliceCar")) { tr.tag = "Untagged"; _untagged++; }
            if (_raycastT != null) foreach (var rc in go.GetComponentsInChildren(_raycastT, true)) { var b = rc as Behaviour; if (b != null && b.enabled) { b.enabled = false; _raycastOff++; } }
        }

        // An entity of the other PC's pursuit: none of its original decision code runs here.
        static bool GatePrefix(object __instance)
        {
            bool observed = NerWorld.IsObserved(__instance);
            if (observed) _gated++;
            return !observed;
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
            if (kind == NerKind.Officer) { p.Clips = new NerClips(_copAnim(c)); p.Mini = _copMini(c); p.Lamp = _flash(c); }
            else if (kind == NerKind.PoliceCar) { p.Siren = _carSiren(c); p.Lights = _carLights(c); p.MiniObj = _carMiniObj(c); p.Mini = _carMiniIcon(c); }
            else { p.Rotor = _heliSource(c); var lamp = _search(c); if (lamp != null) p.Lamp = lamp.gameObject; }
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
                if (e.Kind == NerKind.PoliceCar) s.Aux = (ushort)((p.Siren != null && p.Siren.isPlaying ? CarSiren : 0) | (_carSirenOn(o) ? CarLights : 0) | (p.MiniObj != null && p.MiniObj.activeSelf ? CarMinimap : 0)
                    | (p.Lights != null && p.Lights.Length >= 2 && p.Lights[0] != null && p.Lights[0].activeSelf ? LightA : 0)
                    | (p.Lights != null && p.Lights.Length >= 2 && p.Lights[1] != null && p.Lights[1].activeSelf ? LightB : 0));
                else s.Aux = (ushort)(p.Rotor != null && p.Rotor.isPlaying ? HeliRotor : 0);
            }
            if (p.Lamp != null && p.Lamp.activeSelf) s.Aux |= LampOn;
            if (e.Kind == NerKind.Officer && p.Mini != null && _miniSize(p.Mini) == 8f) s.Aux |= IconShown;
            s.Flags = f;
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
            ObserverOnly(go);   // CodenameAI.CallOffPolice IL_001c / IL_005d: FindGameObjectWithTag must find THIS PC's own officer / car; PoliceCarRaycast catches THIS PC's player (GetTazed): never from the other PC's police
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
            else if (p.RbSaved) { p.Rb.isKinematic = p.RbKinWas; p.Rb.interpolation = p.RbInterpWas; p.RbSaved = false; p.HasT = false; }   // exact original state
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
            bool lamp = (s.Aux & LampOn) != 0;
            if (p.Lamp != null && p.Lamp.activeSelf != lamp) p.Lamp.SetActive(lamp);
            if (e.Kind == NerKind.Officer && p.Mini != null) _setMiniSize(p.Mini, (s.Aux & IconShown) != 0 ? 8f : 0f);
            bool active = s.Has(NerFlags.Active); if (e.Go.activeSelf != active && (active || e.Go.activeInHierarchy)) e.Go.SetActive(active);
            if (e.Kind == NerKind.PoliceCar)
            {
                if (p.Lights != null && p.Lights.Length >= 2)
                    for (int i = 0; i < 2; i++)
                    {
                        bool on = (s.Aux & (i == 0 ? LightA : LightB)) != 0;
                        if (p.Lights[i] != null && p.Lights[i].activeSelf != on) p.Lights[i].SetActive(on);
                    }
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
                return;
            }
            var rot = Quaternion.Euler(NerTrafficRules.Pitch(e.Rx.Clip), yawDeg, NerTrafficRules.Roll(e.Rx.Clip));
            if (p.Rb != null && p.Rb.isKinematic && p.RbSaved) { p.TP = pos; p.TR = rot; if (!p.HasT) { p.HasT = true; p.Rb.position = pos; p.Rb.rotation = rot; e.T.SetPositionAndRotation(pos, rot); } }
            else e.T.SetPositionAndRotation(pos, rot);

        }

        void ReplicationFrame(double now, float dt)
        {
            if (!_repOk) return;
            var pm = LocalPm();
            // the owner left this region (or the session ended): its pursuit entities are no longer here
            if (_remote.Count > 0 && !W.TeammateHere)
            {
                W.PoliceLeft();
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
            _remote.Clear(); _police.Clear();
            if (_holder != null) { UnityEngine.Object.Destroy(_holder); _holder = null; }
        }

        public override string Stats
        {
            get
            {
                return LifeStats + " | replication own " + _ownRegistered + " remote shown " + _remoteSpawned + " (now " + _remote.Count + ") missing " + _remoteMissing + " despawned " + _remoteDespawned + " leftCleared " + _leftCleared
                    + " gatedCalls " + _gated + " ragdolls own " + _ragLocal + " sent " + _ragSent + " replayed " + _ragReplayed + " bridged " + _ragBridged + " raycastOff " + _raycastOff + " untagged " + _untagged + (_repOk ? "" : " (replication OFF)");
            }
        }
    }
}
