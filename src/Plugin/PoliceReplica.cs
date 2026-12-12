// W10 phase 7: one shared visible police world (rules: src/Shared/Police.cs PoliceReplicaRules; wire: NpcStateCodec layout,
// MsgType 28). A pursuit is simulated by the ORIGINAL Police_Manager on its target's PC (PoliceIncidents). That PC streams
// the incident's entities 10 Hz (changed ones, all every 1 s): officers (spawned_policemen entries owned by the incident:
// pose + dominant clip of PolicemanAI.anim), cars (spawned_cars + recorded: pose + CopCar.sirensWorking), helicopter (pose).
// The other PC shows them as copies of the SAME original prefabs of its own Police_Manager (policeWoman, PoliceCar,
// helicopter): instantiated under an inactive holder (no Awake / OnEnable of game scripts), every game / pathfinding script
// removed (PolicemanAI, CopCar, HelicopterAI, RichAI, sensors, minimap items: the copy never acts, never registers in
// spawned_policemen, never perceives or tasers this PC's player), rigidbodies kinematic, then activated: renderers,
// colliders, the original Animation and audio remain. Copies are destroyed at once when the incident is terminated (book),
// when an entity is unseen for 2.5 s (the original removed it), or on a region change. Late packets of a terminated
// incident never respawn copies (PoliceReplicaRules.Accept: only the sender's ACTIVE incident).
// Cost: owner 10 Hz reads of the incident's few entities; copy spawn = one component strip per entity (event); observer pose
// blend per copy per frame. Traffic 13 + 24 B per changed entity per 0.1 s.
using System;
using System.Collections.Generic;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class PoliceReplica : IDisposable
    {
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly PoliceIncidents _inc;
        Func<object, Animation> _copAnim; Func<object, bool> _carSiren; Func<object, GameObject[]> _carLights; Func<object, AudioSource> _carSound;
        Func<object, GameObject> _pmCar, _pmHeli; Func<object, object> _pmWoman; Type _copT, _carT;
        bool _ok;
        // owner
        readonly List<Component> _officers = new List<Component>(8); readonly List<GameObject> _cars = new List<GameObject>(8), _helis = new List<GameObject>(2);
        readonly Dictionary<int, int> _index = new Dictionary<int, int>();
        readonly Dictionary<uint, NpcState> _last = new Dictionary<uint, NpcState>();
        readonly Dictionary<uint, GameObject> _byId = new Dictionary<uint, GameObject>();   // W10.4: entity id -> original (impulses routed here)
        readonly Dictionary<int, KeyValuePair<AnimationState[], uint[]>> _clips = new Dictionary<int, KeyValuePair<AnimationState[], uint[]>>();
        readonly List<NpcState> _out = new List<NpcState>(16), _rx = new List<NpcState>(16);
        readonly NetDataWriter _w = new NetDataWriter();
        uint _streamIncident, _seq; double _nextSend, _nextBeat;
        // observer
        sealed class Copy { public uint Id, Incident; public byte Kind; public GameObject Go; public Animation Anim; public AudioSource Siren; public GameObject[] Lights; public bool SirenOn; public Rigidbody Rb; public bool Placed; public Vector3 Target; public float Yaw; public uint Clip, ShownClip; public double SeenAt; public Dictionary<uint, string> Names; }
        readonly Dictionary<uint, Copy> _copies = new Dictionary<uint, Copy>();
        readonly List<uint> _drop = new List<uint>(8);
        readonly SnapshotModel<NpcState> _model = new SnapshotModel<NpcState>(s => s.Hash);   // W10.1.2: per-entity newest snapshot
        readonly List<NpcState> _fresh = new List<NpcState>(16); readonly List<int> _ends = new List<int>(2); readonly NetDataWriter _scratch = new NetDataWriter(); Func<NetDataWriter, bool> _sendFn; int _largest; long _partRefused;
        GameObject _holder; int _region = Regions.None; double _nextCheck;
        long _sent, _sentBytes, _recv, _accepted, _refused, _spawned, _despawnedTerm, _despawnedUnseen, _stripped, _malformed;
        static double Now { get { return Time.realtimeSinceStartup; } }

        public PoliceReplica(SessionNode node, InstanceLog log, WorldSync world, PoliceIncidents incidents)
        {
            _node = node; _log = log; _world = world; _inc = incidents;
            _copT = AccessTools.TypeByName("PolicemanAI"); _carT = AccessTools.TypeByName("CopCar"); var pm = AccessTools.TypeByName("Police_Manager");
            _copAnim = Fast.Getter<Animation>(_copT, "anim"); _carSiren = Fast.Getter<bool>(_carT, "sirensWorking"); _carLights = Fast.Getter<GameObject[]>(_carT, "sirenLights"); _carSound = Fast.Getter<AudioSource>(_carT, "sirenSound");
            _pmCar = Fast.Getter<GameObject>(pm, "PoliceCar"); _pmHeli = Fast.Getter<GameObject>(pm, "helicopter"); _pmWoman = Fast.Getter<object>(pm, "policeWoman"); _copRagdoll = Fast.Getter<GameObject>(_copT, "ragdoll");
            if (_inc == null || _copAnim == null || _carSiren == null || _carLights == null || _carSound == null || _pmCar == null || _pmHeli == null || _pmWoman == null)
            { _log.Warn("POLICECOPY original police prefab fields not found: the teammate's pursuit stays invisible on this PC"); return; }
            _node.MessageReceived += OnMessage;
            _ok = true;
            _log.Info("POLICECOPY ready: the teammate's incident officers / cars / helicopter shown as stripped copies of the original prefabs (MsgType 28)");
        }

        public bool Ready { get { return _ok; } }

        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            int region = _world.LocalRegion;
            if (region != _region) { DespawnAll("region change"); _region = region; _model.Reset(); }
            if (_node.IsConnected && region != Regions.None && _inc.LocalIncident != 0 && now >= _nextSend) { _nextSend = now + NpcStateRules.SendSeconds; Stream(now); }
            if (_copies.Count == 0) return;
            if (!_node.IsConnected) { DespawnAll("disconnected"); return; }
            if (now >= _nextCheck) { _nextCheck = now + 0.2; CheckDespawn(now); }
            Present(Time.deltaTime);
        }

        // ---- owner ----
        void Stream(double now)
        {
            uint inc = _inc.LocalIncident;
            if (inc != _streamIncident) { _streamIncident = inc; _index.Clear(); _last.Clear(); _clips.Clear(); _byId.Clear(); _nextBeat = 0; }
            _inc.Entities(_officers, _cars, _helis);
            bool beat = now >= _nextBeat; if (beat) _nextBeat = now + NpcStateRules.HeartbeatSeconds;
            _out.Clear();
            foreach (var o in _officers) Add(inc, o.gameObject, PoliceReplicaRules.Officer, ClipOf(o), beat);
            foreach (var c in _cars) { var cc = c.GetComponent(_carT); Add(inc, c, (byte)(PoliceReplicaRules.Car | (cc != null && _carSiren(cc) ? PoliceReplicaRules.Siren : 0)), 0, beat); }
            foreach (var h in _helis) Add(inc, h, PoliceReplicaRules.Heli, 0, beat);
            if (_out.Count == 0) return;
            // W10.1.2: one snapshot number per tick, parts bounded by GetMaxSinglePacketSize (same path as MsgType 25)
            int limit = _node.MaxSinglePacket(DeliveryMethod.Unreliable);
            if (!SnapshotParts.Plan(_scratch, _out, NpcStateCodec.PutEntry, limit, _ends)) { _partRefused++; _nextBeat = 0; return; }
            if (_sendFn == null) _sendFn = w => _node.TrySend(w, DeliveryMethod.Unreliable, SessionNode.ChannelState);
            int refused = 0, largest = 0;
            int ok = SnapshotParts.Send(_w, MsgType.PoliceState, _world.LocalRegion, PoliceReplicaRules.Generation(inc), _world.LocalSlot, ++_seq, _out, NpcStateCodec.PutEntry, _ends, _sendFn, ref largest, ref refused, null);
            _sent += ok; _sentBytes += (long)ok * largest; if (largest > _largest) _largest = largest;
            if (refused > 0) { _partRefused += refused; _nextBeat = 0; }
        }

        void Add(uint inc, GameObject go, byte flags, uint clip, bool beat)
        {
            if (go == null || !go.activeInHierarchy) return;
            int k = go.GetInstanceID(), idx;
            if (!_index.TryGetValue(k, out idx)) { idx = _index.Count; _index[k] = idx; }
            var p = go.transform.position;
            var s = new NpcState { Hash = PoliceReplicaRules.EntityId(inc, idx), X = p.x, Y = p.y, Z = p.z, Yaw = NpcStateRules.Yaw(go.transform.eulerAngles.y), Clip = clip, Flags = flags };
            _byId[s.Hash] = go;
            NpcState last;
            if (!beat && _last.TryGetValue(s.Hash, out last) && !NpcStateRules.Changed(last, s)) return;
            _last[s.Hash] = s; _out.Add(s);
        }

        uint ClipOf(Component cop)
        {
            int k = cop.GetInstanceID(); KeyValuePair<AnimationState[], uint[]> c;
            if (!_clips.TryGetValue(k, out c))
            {
                var anim = _copAnim(cop); var st = new List<AnimationState>(); if (anim != null) foreach (AnimationState s in anim) st.Add(s);
                var h = new uint[st.Count]; for (int i = 0; i < h.Length; i++) h[i] = NpcStateRules.ClipHash(st[i] != null ? st[i].name : null);
                c = new KeyValuePair<AnimationState[], uint[]>(st.ToArray(), h); _clips[k] = c;
            }
            uint clip = 0; float best = 0f;
            for (int i = 0; i < c.Key.Length; i++) { var s = c.Key[i]; if (s == null || !s.enabled) continue; if (s.weight > best) { best = s.weight; clip = c.Value[i]; } }
            return clip;
        }

        // ---- observer ----
        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (type != (byte)MsgType.PoliceState || !_ok) return;
            _recv++;
            SnapshotHeader h;
            if (!NpcStateCodec.TryRead(r, out h, _rx)) { _malformed++; return; }
            int region = h.Region; ushort gen = h.Generation; byte sender = h.Sender;
            PoliceIncident inc = default(PoliceIncident); bool active = sender != _world.LocalSlot && _inc.Book.TryActive(sender, out inc);
            if (!PoliceReplicaRules.Accept(active, active ? PoliceReplicaRules.Generation(inc.Id) : (ushort)0, gen, _world.LocalRegion, region)) { _refused++; return; }
            if (_model.Accept(h, _rx, _fresh) == 0) return;
            _accepted++;
            double now = Now;
            foreach (var s in _fresh)
            {
                if (!PoliceReplicaRules.ValidKind(s.Flags)) continue;
                Copy c;
                if (!_copies.TryGetValue(s.Hash, out c)) { c = Spawn(s, inc.Id); if (c == null) continue; _copies[s.Hash] = c; }
                c.Target = new Vector3(s.X, s.Y, s.Z); c.Yaw = NpcStateRules.Degrees(s.Yaw); c.Clip = s.Clip; c.SeenAt = now;
                if (!c.Placed || Vector3.Distance(c.Go.transform.position, c.Target) > NpcStateRules.SnapDistance) { CopyMotion.Place(c.Go, c.Rb, c.Target, c.Yaw); c.Placed = true; }
                bool siren = (s.Flags & PoliceReplicaRules.Siren) != 0;
                if (siren != c.SirenOn) { c.SirenOn = siren; if (c.Lights != null) foreach (var l in c.Lights) if (l != null) l.SetActive(siren); if (c.Siren != null) { if (siren) c.Siren.Play(); else c.Siren.Stop(); } }
            }
        }

        Copy Spawn(NpcState s, uint incident)
        {
            var pm = _inc.CurrentPm; if (pm == null) return null;
            byte kind = PoliceReplicaRules.Kind(s.Flags);
            GameObject prefab = kind == PoliceReplicaRules.Officer ? ((_pmWoman(pm) as Component) != null ? ((Component)_pmWoman(pm)).gameObject : null) : kind == PoliceReplicaRules.Car ? _pmCar(pm) : _pmHeli(pm);
            if (prefab == null) return null;
            if (_holder == null) { _holder = new GameObject("TS2MP police copies (inactive holder)"); _holder.SetActive(false); }
            var pos = new Vector3(s.X, s.Y, s.Z); var rot = Quaternion.Euler(0f, NpcStateRules.Degrees(s.Yaw), 0f);
            var go = UnityEngine.Object.Instantiate(prefab, pos, rot, _holder.transform);   // inactive parent: no Awake / OnEnable of game scripts
            var c = new Copy { Id = s.Hash, Incident = incident, Kind = kind, Go = go, Target = pos, Yaw = NpcStateRules.Degrees(s.Yaw), SeenAt = Now };
            var cop = kind == PoliceReplicaRules.Officer ? go.GetComponent(_copT) : null;
            if (cop != null) c.Anim = _copAnim(cop);
            var car = kind == PoliceReplicaRules.Car ? go.GetComponent(_carT) : null;
            if (car != null) { c.Lights = _carLights(car); c.Siren = _carSound(car); }
            Strip(go);
            int leftover = GameScripts(go);
            if (leftover > 0)
            {
                // W10.1: a copy that still carries a game script could act on its own (a second police) - never shown
                UnityEngine.Object.Destroy(go); _stripFailed++;
                _log.Warn("POLICECOPY copy of P" + IncidentIds.Slot(incident) + "'s incident #" + IncidentIds.Seq(incident) + " discarded: " + leftover + " game script(s) survived stripping (no acting duplicate)");
                return null;
            }
            go.name = CopyPrefix + " (P" + IncidentIds.Slot(incident) + " incident #" + IncidentIds.Seq(incident) + ")";
            go.transform.SetParent(null, true);
            // W10.6: the police prefabs are stored inactive - the originals activate every instance right after Instantiate
            // (Police_Manager.SpawnNewPoliceCar IL_00bb / helicopter IL_010f, SpawnDelayPolice IL_008d / IL_0138, CopCar.Update
            // officer IL_08c0). 0.37.5 never did: every copy stayed invisible (SELFTEST "policeCopies 2 visible 0 placed 0").
            if (!go.activeSelf) go.SetActive(true);
            if (kind == PoliceReplicaRules.Car) c.Rb = CopyMotion.Prepare(go);   // W10.4: solid moving car (MovePosition), never a transform teleport into the player's car
            ReplicaIndex.Add(go, kind == PoliceReplicaRules.Officer ? EntityKind.PoliceOfficer : kind == PoliceReplicaRules.Car ? EntityKind.PoliceCar : EntityKind.Helicopter, s.Hash, IncidentIds.Slot(incident));
            if (c.Lights != null) foreach (var l in c.Lights) if (l != null) l.SetActive(false);
            if (c.Siren != null) c.Siren.Stop();
            if (c.Anim != null) { c.Names = new Dictionary<uint, string>(); foreach (AnimationState st in c.Anim) if (st != null) c.Names[NpcStateRules.ClipHash(st.name)] = st.name; }
            _spawned++;
            _log.Info("POLICECOPY " + (kind == PoliceReplicaRules.Officer ? "officer" : kind == PoliceReplicaRules.Car ? "car" : "helicopter") + " of P" + IncidentIds.Slot(incident) + "'s incident #" + IncidentIds.Seq(incident) + " shown (original prefab, scripts stripped)");
            return c;
        }

        internal const string CopyPrefix = "TS2MP police copy";
        long _stripFailed;
        static int GameScripts(GameObject go)
        {
            int k = 0;
            foreach (var c in go.GetComponentsInChildren<Component>(true)) { if (c == null || c is Transform || c is Rigidbody) continue; var t = c.GetType(); if (!PoliceReplicaRules.KeepComponent(t.Assembly.GetName().Name, t.Name)) k++; }
            return k;
        }

        // Tags too: original code finds police by tag (CodenameAI.CallOffPolice FindGameObjectWithTag -> GetComponent<PolicemanAI>()),
        // a stripped copy must never be found there.
        void Strip(GameObject go)
        {
            foreach (var tr in go.GetComponentsInChildren<Transform>(true)) if (!tr.CompareTag("Untagged")) tr.tag = "Untagged";
            for (int pass = 0; pass < 3; pass++)
            {
                int left = 0;
                var comps = go.GetComponentsInChildren<Component>(true);
                for (int i = comps.Length - 1; i >= 0; i--)
                {
                    var c = comps[i]; if (c == null || c is Transform) continue;
                    var t = c.GetType();
                    if (c is Rigidbody) { ((Rigidbody)c).isKinematic = true; continue; }
                    if (PoliceReplicaRules.KeepComponent(t.Assembly.GetName().Name, t.Name)) continue;
                    try { UnityEngine.Object.DestroyImmediate(c); _stripped++; } catch { left++; }   // RequireComponent order: next pass
                }
                if (left == 0) break;
            }
        }

        void Present(float dt)
        {
            foreach (var c in _copies.Values)
            {
                if (c.Go == null) continue;
                if (c.Rb == null) CopyMotion.Blend(c.Go.transform, c.Target, c.Yaw, dt);   // cars: FixedStep
                if (c.Anim != null && c.Clip != c.ShownClip) { string n; if (c.Names != null && c.Names.TryGetValue(c.Clip, out n)) c.Anim.CrossFade(n, 0.2f); c.ShownClip = c.Clip; }
            }
        }

        // W10.4: car copies follow the stream in the physics step (kinematic MovePosition).
        public void FixedStep()
        {
            if (!_ok || _copies.Count == 0) return;
            float dt = Time.fixedDeltaTime;
            foreach (var c in _copies.Values) if (c.Rb != null && c.Go != null) CopyMotion.Step(c.Rb, c.Target, c.Yaw, dt);
        }

        // W10.4 owner: the teammate's driven car hit the copy of one of this PC's incident cars (HitRouter) - impulse once on the original.
        internal bool ApplyImpulse(EntityHit h)
        {
            GameObject go; if (!_byId.TryGetValue(h.Id, out go) || go == null) return false;
            var rb = go.GetComponent<Rigidbody>(); if (rb == null || rb.isKinematic) return false;
            rb.AddForceAtPosition(new Vector3(h.Ax, h.Ay, h.Az), new Vector3(h.Px, h.Py, h.Pz), ForceMode.Impulse); _impulses++;
            return true;
        }
        long _impulses, _ragOwner, _ragCopy, _ragUnknown;

        // W10.4 owner: entity id of one of this PC's streamed incident officers (0 = not part of the streamed incident).
        internal uint OfficerId(object policemanAI)
        {
            var c = policemanAI as Component; int idx;
            if (c == null || _streamIncident == 0 || _streamIncident != _inc.LocalIncident || !_index.TryGetValue(c.gameObject.GetInstanceID(), out idx)) return 0;
            return PoliceReplicaRules.EntityId(_streamIncident, idx);
        }

        // W10.4: a ragdoll of an incident officer decided on the other PC.
        //   Owner (the original officer is here): the ORIGINAL PolicemanAI.ActivateRagdoll (Instantiate(ragdoll), AddForce(hitter.forward
        //     * 400), spawned_policemen.Remove, Destroy, MyCar DriveAway, Police_Manager.PolicemanKilled) under the replay scope.
        //   Viewer (a stripped copy is here): the copy is replaced by the original ragdoll prefab of PolicemanAI.ragdoll with the same
        //     force the original applies (IL_002e..IL_0055: Instantiate at the officer pose, every rigidbody AddForce(forward * 400)).
        internal bool ReplayOfficer(EntityHit h)
        {
            var fwd = new Vector3(h.Ax, h.Ay, h.Az);
            GameObject go;
            if (_byId.TryGetValue(h.Id, out go) && go != null)
            {
                var cop = go.GetComponent(_copT); var m = cop != null ? AccessTools.Method(_copT, "ActivateRagdoll", new[] { typeof(Transform) }) : null;
                if (m == null) { _ragUnknown++; return false; }
                var proxy = HitRouter.Proxy(new Vector3(h.Px, h.Py, h.Pz), fwd);
                HitRouter.Replaying = true;
                try { m.Invoke(cop, new object[] { proxy }); } finally { HitRouter.Replaying = false; }
                _ragOwner++;
                _log.Info("POLICECOPY officer " + h.Id.ToString("X8") + " hit on P" + h.Sender + "'s PC: original ActivateRagdoll replayed on this PC's officer");
                return true;
            }
            if (CopyRagdoll(h.Id, fwd)) return true;
            _ragUnknown++; return false;
        }

        internal bool CopyRagdoll(uint id, Vector3 forward)
        {
            Copy c; if (!_copies.TryGetValue(id, out c) || c.Go == null || c.Kind != PoliceReplicaRules.Officer) return false;
            var pm = _inc.CurrentPm; var woman = pm != null ? _pmWoman(pm) as Component : null;
            var prefab = woman != null && _copRagdoll != null ? _copRagdoll(woman) : null;
            var t = c.Go.transform;
            if (prefab != null)
            {
                var rag = UnityEngine.Object.Instantiate(prefab, t.position, t.rotation);
                foreach (var rb in rag.GetComponentsInChildren<Rigidbody>()) rb.AddForce(forward * 400f);
            }
            ReplicaIndex.Remove(c.Go); UnityEngine.Object.Destroy(c.Go); _copies.Remove(id); _ragCopy++;
            _log.Info("POLICECOPY officer copy " + id.ToString("X8") + " ragdolled (original ragdoll prefab " + (prefab != null) + ")");
            return true;
        }
        Func<object, GameObject> _copRagdoll;

        void CheckDespawn(double now)
        {
            _drop.Clear();
            foreach (var kv in _copies)
            {
                var c = kv.Value; PoliceIncident i;
                bool terminal = !_inc.Book.TryGet(c.Incident, out i) || i.Terminal;
                if (c.Go == null || PoliceReplicaRules.Despawn(terminal, now - c.SeenAt))
                {
                    if (terminal) _despawnedTerm++; else _despawnedUnseen++;
                    if (c.Go != null) { ReplicaIndex.Remove(c.Go); UnityEngine.Object.Destroy(c.Go); }
                    _drop.Add(kv.Key);
                }
            }
            foreach (var k in _drop) _copies.Remove(k);
            if (_drop.Count > 0) _log.Info("POLICECOPY " + _drop.Count + " copy(ies) removed (" + _despawnedTerm + " by incident end / " + _despawnedUnseen + " unseen so far), " + _copies.Count + " left");
        }

        void DespawnAll(string why)
        {
            if (_copies.Count == 0) return;
            foreach (var c in _copies.Values) if (c.Go != null) { ReplicaIndex.Remove(c.Go); UnityEngine.Object.Destroy(c.Go); }
            _log.Info("POLICECOPY " + _copies.Count + " copy(ies) removed (" + why + ")");
            _copies.Clear();
        }

        // W10.5 F10 / SELFTEST, W10.6: a copy counts as VERIFIED only when it is active in the scene, has an enabled renderer
        // of a visible mesh, was placed and stands within PoliceReplicaRules.VerifyDistance of the authority's streamed pose -
        // an instantiated but inactive / unplaced / stale copy is reported separately, never as visible
        internal string SelfTest(out bool ok)
        {
            int active = 0, visible = 0, placed = 0, verified = 0;
            foreach (var c in _copies.Values)
            {
                if (c.Go == null || !c.Go.activeInHierarchy) continue;
                active++;
                bool vis = false;
                foreach (var r in c.Go.GetComponentsInChildren<Renderer>()) if (r.enabled && r.gameObject.activeInHierarchy) { vis = true; break; }
                if (vis) visible++;
                if (c.Placed) placed++;
                if (PoliceReplicaRules.Verified(true, vis, c.Placed, Vector3.Distance(c.Go.transform.position, c.Target))) verified++;
            }
            ok = verified == _copies.Count;
            return "policeCopies " + _copies.Count + " active " + active + " visible " + visible + " placed " + placed + " verified " + verified + " localIncident " + (_inc != null ? _inc.LocalIncident : 0u);
        }

        public string Stats
        {
            get
            {
                return "POLICECOPY_STATS copies " + _copies.Count + " spawned " + _spawned + " removed term " + _despawnedTerm + " unseen " + _despawnedUnseen + " stripped " + _stripped + " stripFailed " + _stripFailed
                    + " sent " + _sent + " (" + _sentBytes + " B) recv " + _recv + " accepted " + _accepted + " refused " + _refused + " stale " + _model.Stale + " malformed " + _malformed + " largest " + _largest + " B partRefused " + _partRefused + " impulsesApplied " + _impulses + " ragdolls owner " + _ragOwner + " copy " + _ragCopy + " unknown " + _ragUnknown;
            }
        }

        public void Dispose()
        {
            if (_ok) _node.MessageReceived -= OnMessage;
            DespawnAll("shutdown");
            if (_holder != null) UnityEngine.Object.Destroy(_holder);
            _ok = false;
        }
    }
}
