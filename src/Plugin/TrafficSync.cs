// W10.3 phase 4: civilian street traffic in the regional simulation (wire / rules: src/Shared/Entities.cs, NpcState layout
// for poses in MsgType 32). Original system: TurnTheGameOn.SimpleTrafficSystem (Assembly-CSharp 1.27c, Cecil):
//   AITrafficController.Instance (static), carList (List<AITrafficCar>, index = AITrafficCar.assignedIndex from
//   RegisterCarAI), trafficPrefabs (AITrafficCar[]); spawn = SpawnTraffic IL_01b5 GetCarFromPool -> EnableCar
//   (SetActive(true) + StartDriving) at a random available spawn point near the LOCAL player (centerPosition), also
//   SpawnRandomFromPool / SpawnTypeFromPool; despawn = MoveCarToPool(index) (StopDriving + SetActive(false), pool entry) from
//   FixedUpdate IL_13d4 (out of the active zone), SpawnStartupTraffic, ReturnToPoolOnTriggerEnter, AITrafficCar.MoveCarToPool.
// Authority PC (regional NPC authority): the ORIGINAL traffic runs. Every activation of an original car gets an entity id
//   (EnableCar postfix / first sight of an active car), every MoveCarToPool despawns it (prefix) -> reliable ordered
//   lifecycle messages (31, variant = index into trafficPrefabs by prefab name). Poses go out every 0.1 s (changed) /
//   1 s (all) as snapshot parts (32). A resync request (30) or a new observer gets a full set.
// Observer PC: its own traffic never spawns (the 3 callers of GetCarFromPool are skipped: counted "suppressed"), its active
//   original cars are sent to the pool by the original MoveAllCarsToPool once; the authority's cars appear as copies of the
//   SAME original prefab (trafficPrefabs[variant]: renderers, colliders, wheels, lights; every game script stripped, rigidbody
//   kinematic, untagged - the PoliceReplica rule), placed and blended from the stream, removed at their despawn.
// Handover observer -> authority: copies removed, the original traffic of this PC resumes (new cars from its pool around
//   this player) - traffic is NOT continuous across an authority change (INCOMPLETE, documented).
// Cost: authority one pass over carList per 0.1 s (~10-40 cars), lifecycle 22 B per spawn / despawn; observer one dictionary
// lookup per pose entry + pose blend per copy per frame. No per-frame allocation in steady state.
using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class TrafficSync : IDisposable
    {
        internal static TrafficSync Instance { get; private set; }
        enum Mode : byte { Off, Authority, Observer }
        sealed class Copy { public uint Id; public ushort Variant; public GameObject Go; public Vector3 Target; public float Yaw; public bool HasTarget; public double RxAt; }

        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world;
        Harmony _h; bool _ok; Type _ctrlT; System.Reflection.FieldInfo _instF;
        Func<object, object> _carList, _prefabs;
        Action<object> _moveAll;
        Mode _mode = Mode.Off; int _region = Regions.None; ushort _gen;
        object _ctrl; double _nextCtrl, _nextSend, _nextBeat, _nextCheck;
        // authority
        readonly EntityLedger _ledger = new EntityLedger();
        readonly Dictionary<int, uint> _idOfCar = new Dictionary<int, uint>();      // car instance id -> entity id
        readonly Dictionary<uint, Component> _carOf = new Dictionary<uint, Component>();
        readonly Dictionary<string, ushort> _variantOf = new Dictionary<string, ushort>();
        readonly List<NpcState> _out = new List<NpcState>(64);
        readonly Dictionary<uint, NpcState> _last = new Dictionary<uint, NpcState>();
        readonly List<EntityLife> _full = new List<EntityLife>(64);
        uint _lifeSeq, _snap; bool _sendFull;
        // observer
        readonly EntityBook _book = new EntityBook();
        readonly Dictionary<uint, Copy> _copies = new Dictionary<uint, Copy>();
        readonly SnapshotModel<NpcState> _model = new SnapshotModel<NpcState>(s => s.Hash);
        readonly List<NpcState> _rx = new List<NpcState>(64), _fresh = new List<NpcState>(64);
        readonly List<EntityLife> _lifeRx = new List<EntityLife>(64), _spawned = new List<EntityLife>(32), _despawned = new List<EntityLife>(32);
        GameObject _holder;
        readonly NetDataWriter _w = new NetDataWriter(), _scratch = new NetDataWriter(); readonly List<int> _ends = new List<int>(8);
        Func<NetDataWriter, bool> _sendFn; Func<SnapshotHeader, bool> _authFn;
        readonly NpcDeviation _dev = new NpcDeviation();
        static long _suppressed; long _pooledOnObserve, _lifeSent, _lifeRecv, _lifeRefused, _statesSent, _statesRecv, _statesApplied, _unmapped, _notAuthority, _malformed, _copyFailed, _variantUnknown, _stripped, _fullSent, _missedEnable;
        static double Now { get { return Time.realtimeSinceStartup; } }

        public TrafficSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world;
            _ctrlT = AccessTools.TypeByName("TurnTheGameOn.SimpleTrafficSystem.AITrafficController");
            if (_ctrlT == null) { _log.Warn("TRAFFIC AITrafficController not found: street traffic stays per PC"); return; }
            _instF = AccessTools.Field(_ctrlT, "Instance");
            _carList = Fast.Getter<object>(_ctrlT, "carList"); _prefabs = Fast.Getter<object>(_ctrlT, "trafficPrefabs"); _moveAll = Fast.Call0(_ctrlT, "MoveAllCarsToPool");
            var enable = AccessTools.Method(_ctrlT, "EnableCar"); var pool = AccessTools.Method(_ctrlT, "MoveCarToPool", new[] { typeof(int) });
            if (_instF == null || _carList == null || _prefabs == null || _moveAll == null || enable == null || pool == null)
            { _log.Warn("TRAFFIC original traffic API incomplete (Instance / carList / trafficPrefabs / MoveAllCarsToPool / EnableCar / MoveCarToPool): street traffic stays per PC"); return; }
            try
            {
                _h = new Harmony("com.ts2mp.multiplayer.w103traffic");
                int n = 0;
                // the three verified callers of GetCarFromPool (Cecil: SpawnTraffic IL_01b5, SpawnRandomFromPool.Update IL_0055, SpawnTypeFromPool.Update IL_005b)
                var spawnPx = new HarmonyMethod(AccessTools.Method(typeof(TrafficSync), "SpawnPrefix"));
                foreach (var tm in new[] { new[] { "TurnTheGameOn.SimpleTrafficSystem.AITrafficController", "SpawnTraffic" }, new[] { "TurnTheGameOn.SimpleTrafficSystem.SpawnRandomFromPool", "Update" }, new[] { "TurnTheGameOn.SimpleTrafficSystem.SpawnTypeFromPool", "Update" } })
                {
                    var tt = AccessTools.TypeByName(tm[0]); var mm = tt != null ? AccessTools.Method(tt, tm[1], Type.EmptyTypes) : null;
                    if (mm == null) { _log.Warn("TRAFFIC " + tm[0] + "." + tm[1] + " not found: that spawn path is not suppressed on the observer"); continue; }
                    _h.Patch(mm, spawnPx); n++;
                }
                _h.Patch(enable, postfix: new HarmonyMethod(AccessTools.Method(typeof(TrafficSync), "EnablePostfix"))); n++;
                _h.Patch(pool, new HarmonyMethod(AccessTools.Method(typeof(TrafficSync), "PoolPrefix"))); n++;
                _node.MessageReceived += OnMessage;
                Instance = this; _ok = true;
                _log.Info("TRAFFIC ready: the region's simulation authority runs the original street traffic and announces every car activation (MsgType 31) + poses (32); the observer suppresses its own traffic (" + n + " hooks)");
            }
            catch (Exception ex) { _log.Error("TRAFFIC hooks failed (street traffic stays per PC)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        public bool Ready { get { return _ok; } }
        internal bool IsObserver { get { return _mode == Mode.Observer; } }

        // ---- original hooks ----
        static bool SpawnPrefix()
        {
            var s = Instance; if (s == null || s._mode != Mode.Observer) return true;
            _suppressed++; return false;   // no own random traffic on the observer (every GetCarFromPool caller skipped)
        }
        static void EnablePostfix(object __instance, int __0) { var s = Instance; if (s != null && s._mode == Mode.Authority) s.OnEnabled(__instance, __0); }
        static void PoolPrefix(object __instance, int __0) { var s = Instance; if (s != null && s._mode == Mode.Authority) s.OnPooled(__instance, __0); }

        Component CarAt(object ctrl, int index)
        {
            var list = _carList(ctrl) as IList; if (list == null || index < 0 || index >= list.Count) return null;
            return list[index] as Component;
        }

        void OnEnabled(object ctrl, int index)
        {
            var car = CarAt(ctrl, index); if (car == null) return;
            uint old; if (_idOfCar.TryGetValue(car.GetInstanceID(), out old)) { _ledger.Despawn(old); _carOf.Remove(old); _last.Remove(old); }   // pool reuse: a new life
            SpawnCar(car);
        }

        void OnPooled(object ctrl, int index)
        {
            var car = CarAt(ctrl, index); if (car == null) return;
            uint id; if (!_idOfCar.TryGetValue(car.GetInstanceID(), out id)) return;
            _idOfCar.Remove(car.GetInstanceID()); _carOf.Remove(id); _last.Remove(id); _ledger.Despawn(id);
        }

        void SpawnCar(Component car)
        {
            var t = car.transform; var p = t.position;
            uint id = _ledger.Spawn(EntityKind.TrafficCar, VariantOf(car), p.x, p.y, p.z, NpcStateRules.Yaw(t.eulerAngles.y), car);
            _idOfCar[car.GetInstanceID()] = id; _carOf[id] = car;
        }

        ushort VariantOf(Component car)
        {
            string name = car.gameObject.name; int k = name.IndexOf("(Clone)", StringComparison.Ordinal); if (k >= 0) name = name.Substring(0, k);
            name = name.Trim();
            ushort v; if (_variantOf.TryGetValue(name, out v)) return v;
            var arr = _ctrl != null ? _prefabs(_ctrl) as Array : null;
            v = ushort.MaxValue;
            if (arr != null) for (int i = 0; i < arr.Length && i < ushort.MaxValue; i++) { var c = arr.GetValue(i) as Component; if (c != null && c.gameObject.name == name) { v = (ushort)i; break; } }
            if (v == ushort.MaxValue) _variantUnknown++;
            _variantOf[name] = v; return v;
        }

        // ---- per frame ----
        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            int region = _world.LocalRegion;
            if (region != _region) { SetMode(Mode.Off, "region change"); _region = region; _ctrl = null; _variantOf.Clear(); _nextCtrl = 0; }
            if (now >= _nextCtrl) { _nextCtrl = now + 1.0; var c = _instF.GetValue(null); _ctrl = (c as UnityEngine.Object) != null ? c : null; }
            var auth = NpcAuthoritySync.Instance;
            bool live = _node.IsConnected && _world.Synced && auth != null && auth.Known && auth.Region == region && region != Regions.None;
            var want = !live ? Mode.Off : auth.IsAuthority ? Mode.Authority : Mode.Observer;
            if (live && auth.Generation != _gen) { if (want == _mode) SetMode(Mode.Off, "new generation"); _gen = auth.Generation; }
            SetMode(want, live ? "committed regional authority" : "no session / authority record");
            if (_mode == Mode.Authority) AuthorityTick(now);
            else if (_mode == Mode.Observer) ObserverTick(now);
        }

        void SetMode(Mode m, string why)
        {
            if (m == _mode) return;
            var was = _mode; _mode = m;
            if (was == Mode.Authority) { _ledger.Clear(); _idOfCar.Clear(); _carOf.Clear(); _last.Clear(); }
            if (was == Mode.Observer) { ClearCopies(); _book.Reset(null); _model.Reset(); }
            if (m == Mode.Authority) { _sendFull = true; _nextBeat = 0; _nextCheck = 0; }
            if (m == Mode.Observer) { _nextCheck = 0; AskFull(NpcResyncCodec.ReasonJoin); }
            _log.Info("TRAFFIC " + Regions.Name(_region) + ": " + was + " -> " + m + " (" + why + (_ctrl == null ? ", no AITrafficController in this scene" : "") + ")");
        }

        void AuthorityTick(double now)
        {
            if (_ctrl == null) return;
            if (now >= _nextCheck) { _nextCheck = now + 1.0; Reconcile(); }   // cars activated before this PC became authority / without EnableCar
            FlushLife();
            if (now < _nextSend) return;
            _nextSend = now + NpcStateRules.SendSeconds;
            bool beat = now >= _nextBeat; if (beat) _nextBeat = now + NpcStateRules.HeartbeatSeconds;
            _out.Clear();
            foreach (var kv in _carOf)
            {
                var car = kv.Value; if (car == null) continue;
                var t = car.transform; var p = t.position;
                var s = new NpcState { Hash = kv.Key, X = p.x, Y = p.y, Z = p.z, Yaw = NpcStateRules.Yaw(t.eulerAngles.y), Flags = NpcState.Active };
                NpcState last; if (!beat && _last.TryGetValue(kv.Key, out last) && !NpcStateRules.Changed(last, s)) continue;
                _last[kv.Key] = s; _out.Add(s);
            }
            if (_out.Count == 0) return;
            if (_sendFn == null) _sendFn = w => _node.TrySend(w, DeliveryMethod.Unreliable, SessionNode.ChannelState);
            var res = SnapshotStream.Send(_node, _w, _scratch, _ends, MsgType.TrafficState, _region, _gen, _world.LocalSlot, ++_snap, _out, NpcStateCodec.PutEntry, _sendFn, null);
            _statesSent += res.Sent;
            if (!res.Planned || res.Refused > 0) _nextBeat = 0;
        }

        // Active original cars without an id get one; ids whose car is gone / inactive are despawned.
        void Reconcile()
        {
            var list = _carList(_ctrl) as IList; if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                var car = list[i] as Component; if (car == null) continue;
                bool active = car.gameObject.activeInHierarchy;
                uint id; bool has = _idOfCar.TryGetValue(car.GetInstanceID(), out id);
                if (active && !has) { SpawnCar(car); _missedEnable++; }
                else if (!active && has) { _idOfCar.Remove(car.GetInstanceID()); _carOf.Remove(id); _last.Remove(id); _ledger.Despawn(id); }
            }
            List<uint> gone = null;
            foreach (var kv in _carOf) if (kv.Value == null) (gone ?? (gone = new List<uint>())).Add(kv.Key);
            if (gone != null) foreach (var id in gone) { _carOf.Remove(id); _last.Remove(id); _ledger.Despawn(id); }
        }

        void FlushLife()
        {
            if (_sendFull)
            {
                _sendFull = false; _ledger.Queue.Clear();   // the full set already contains every pending spawn
                _ledger.FullSet(_full, (id, l) => { var c = l.Owner as Component; var p = c != null ? c.transform.position : Vector3.zero; return new EntityLife { X = p.x, Y = p.y, Z = p.z, Yaw = c != null ? NpcStateRules.Yaw(c.transform.eulerAngles.y) : (ushort)0 }; });
                SendLife(_full, true); _fullSent++; _nextBeat = 0;
                return;
            }
            if (_ledger.Queue.Count == 0) return;
            SendLife(_ledger.Queue, false); _ledger.Queue.Clear();
        }

        void SendLife(List<EntityLife> list, bool full)
        {
            int n = list.Count, from = 0;
            if (n == 0 && !full) return;
            do
            {
                int k = Math.Min(EntityLifeCodec.MaxPerMessage, n - from);
                byte flags = 0;
                if (full && from == 0) flags |= EntityLifeHeader.FullBegin;
                if (full && from + k >= n) flags |= EntityLifeHeader.FullEnd;
                _w.Reset(); EntityLifeCodec.Write(_w, _region, _gen, _world.LocalSlot, ++_lifeSeq, flags, list, from, k);
                if (_node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable)) _lifeSent++; else _lifeRefused++;
                from += k;
            } while (from < n);
        }

        void ObserverTick(double now)
        {
            if (now >= _nextCheck)
            {
                _nextCheck = now + 1.0;
                if (_ctrl != null && ActiveOriginals() > 0) { try { _moveAll(_ctrl); _pooledOnObserve++; } catch (Exception ex) { _log.Warn("TRAFFIC MoveAllCarsToPool failed: " + ex.Message); } }   // original: every own car back to the pool
            }
            float dt = Time.deltaTime;
            foreach (var c in _copies.Values)
            {
                if (c.Go == null || !c.HasTarget) continue;
                var t = c.Go.transform; float d = Vector3.Distance(t.position, c.Target); float k = NpcStateRules.Blend(dt, d);
                if (d > 0.001f) t.position = k >= 1f ? c.Target : Vector3.Lerp(t.position, c.Target, k);
                t.rotation = Quaternion.Slerp(t.rotation, Quaternion.Euler(0f, c.Yaw, 0f), k);
            }
        }

        int ActiveOriginals()
        {
            var list = _ctrl != null ? _carList(_ctrl) as IList : null; if (list == null) return 0;
            int k = 0; foreach (var o in list) { var c = o as Component; if (c != null && c.gameObject.activeInHierarchy) k++; }
            return k;
        }

        void AskFull(byte reason)
        {
            var auth = NpcAuthoritySync.Instance; if (auth == null) return;
            _w.Reset(); NpcResyncCodec.Write(_w, _region, auth.Generation, _world.LocalSlot, reason);
            _node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
        }

        // ---- messages ----
        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (!_ok) return;
            if (type == (byte)MsgType.NpcResync) { OnResync(r); return; }
            if (type == (byte)MsgType.EntityLife) { OnLife(r); return; }
            if (type == (byte)MsgType.TrafficState) { OnStates(r); return; }
        }

        void OnResync(NetPacketReader r)
        {
            int region; ushort gen; byte who, why;
            if (!NpcResyncCodec.TryRead(r, out region, out gen, out who, out why)) return;
            if (_mode != Mode.Authority || region != _region || gen != _gen) return;
            _sendFull = true;
        }

        bool AuthorityOk(int region, byte sender, ushort gen) { var a = NpcAuthoritySync.Instance; return _mode == Mode.Observer && a != null && a.Accept(region, sender, gen); }

        void OnLife(NetPacketReader r)
        {
            _lifeRecv++;
            EntityLifeHeader h;
            if (!EntityLifeCodec.TryRead(r, out h, _lifeRx)) { _malformed++; return; }
            if (!AuthorityOk(h.Region, h.Sender, h.Generation)) { _notAuthority++; return; }   // a former authority's late messages create / remove nothing
            _spawned.Clear(); _despawned.Clear();
            _book.Apply(h, _lifeRx, _spawned, _despawned);
            foreach (var e in _despawned) RemoveCopy(e.Id);
            foreach (var e in _spawned) if (e.Kind == EntityKind.TrafficCar) MakeCopy(e);
        }

        void OnStates(NetPacketReader r)
        {
            _statesRecv++;
            SnapshotHeader h;
            if (_authFn == null) _authFn = x => AuthorityOk(x.Region, x.Sender, x.Generation);
            var rxr = SnapshotStream.ReceiveStates(r, _authFn, _model, _rx, _fresh, out h);
            if (rxr == SnapshotRx.Malformed) { _malformed++; return; }
            if (rxr == SnapshotRx.NotAuthority) { _notAuthority++; return; }
            if (rxr == SnapshotRx.Stale) return;
            double now = Now;
            foreach (var s in _fresh)
            {
                Copy c; if (!_copies.TryGetValue(s.Hash, out c) || c.Go == null) { _unmapped++; continue; }   // pose before its spawn (other channel) / copy not possible
                c.Target = new Vector3(s.X, s.Y, s.Z); c.Yaw = NpcStateRules.Degrees(s.Yaw); c.RxAt = now;
                float d = Vector3.Distance(c.Go.transform.position, c.Target);
                if (!c.HasTarget) { c.Go.transform.SetPositionAndRotation(c.Target, Quaternion.Euler(0f, c.Yaw, 0f)); c.HasTarget = true; } else _dev.Add(d, d > NpcStateRules.SnapDistance);
                _statesApplied++;
            }
        }

        // ---- copies of the original prefabs ----
        void MakeCopy(EntityLife e)
        {
            RemoveCopy(e.Id);
            var arr = _ctrl != null ? _prefabs(_ctrl) as Array : null;
            var prefab = arr != null && e.Variant < arr.Length ? arr.GetValue(e.Variant) as Component : null;
            if (prefab == null) { _copyFailed++; return; }
            if (_holder == null) { _holder = new GameObject("TS2MP traffic copies (inactive holder)"); _holder.SetActive(false); }
            var pos = new Vector3(e.X, e.Y, e.Z); var rot = Quaternion.Euler(0f, NpcStateRules.Degrees(e.Yaw), 0f);
            var go = UnityEngine.Object.Instantiate(prefab.gameObject, pos, rot, _holder.transform);   // inactive parent: no Awake / OnEnable / RegisterCar
            int left = ReplicaCopy.Strip(go, ref _stripped);
            if (left > 0) { UnityEngine.Object.Destroy(go); _copyFailed++; return; }
            go.name = CopyPrefix + " #" + e.Id;
            go.transform.SetParent(null, true);
            _copies[e.Id] = new Copy { Id = e.Id, Variant = e.Variant, Go = go, Target = pos, Yaw = NpcStateRules.Degrees(e.Yaw), HasTarget = true, RxAt = Now };
            // no minimap marker on a copy: the original traffic marker (SidewalkNPCDetect.minimapItem, Size 30 only while that car is
            // alerted by THIS PC's player, SidewalkNPCDetect.Update IL_029f..IL_02bc) needs a per-PC discovery a copy cannot have
        }

        void RemoveCopy(uint id) { Copy c; if (!_copies.TryGetValue(id, out c)) return; _copies.Remove(id); if (c.Go != null) UnityEngine.Object.Destroy(c.Go); }
        void ClearCopies() { foreach (var c in _copies.Values) if (c.Go != null) UnityEngine.Object.Destroy(c.Go); _copies.Clear(); }

        internal const string CopyPrefix = "TS2MP traffic copy";

        // ---- registry / diagnostics ----
        internal void Digest(List<KindDigest> into)
        {
            var d = new KindDigest { Kind = EntityKind.TrafficCar };
            if (_mode == Mode.Authority) foreach (var kv in _ledger.Active) d.Add(kv.Key);
            else if (_mode == Mode.Observer) foreach (var kv in _book.All) d.Add(kv.Key);
            into.Add(d);
        }
        internal void ForceFull() { if (_mode == Mode.Authority) _sendFull = true; else if (_mode == Mode.Observer) AskFull(NpcResyncCodec.ReasonDigest); }

        internal string Diag()
        {
            int originals = 0, active = 0;
            var list = _ctrl != null ? _carList(_ctrl) as IList : null;
            if (list != null) { originals = list.Count; foreach (var o in list) { var c = o as Component; if (c != null && c.gameObject.activeInHierarchy) active++; } }
            int missing = 0; foreach (var kv in _book.All) { Copy c; if (!_copies.TryGetValue(kv.Key, out c) || c.Go == null) missing++; }
            var s = "ENTITY TrafficCar mode " + _mode + " region " + Regions.Name(_region) + " controller " + (_ctrl != null) + " originals " + originals + " activeOriginals " + active
                + " authoritative " + (_mode == Mode.Authority ? _ledger.Count : 0) + " replicated " + _copies.Count + " book " + _book.Count + " missing " + missing
                + " extraLocal " + (_mode == Mode.Observer ? active : 0) + " spawnMsgs " + (_mode == Mode.Authority ? _ledger.Spawns : _book.Spawns) + " despawnMsgs " + (_mode == Mode.Authority ? _ledger.Despawns : _book.Despawns)
                + " lifeSent " + _lifeSent + " lifeRecv " + _lifeRecv + " fullSets " + (_mode == Mode.Authority ? _fullSent : _book.FullSets) + " dupSpawns " + _book.DuplicateSpawns + " unknownDespawns " + _book.UnknownDespawns
                + " statesSent " + _statesSent + " statesRecv " + _statesRecv + " applied " + _statesApplied + " unmapped " + _unmapped + " notAuthority " + _notAuthority + " stale " + _model.Stale + " malformed " + _malformed
                + " suppressedLocalSpawns " + _suppressed + " pooledOnObserve " + _pooledOnObserve + " missedEnable " + _missedEnable + " copyFailed " + _copyFailed + " variantUnknown " + _variantUnknown + " " + _dev;
            _dev.Reset();
            return s;
        }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            if (_ok) _node.MessageReceived -= OnMessage;
            ClearCopies(); if (_holder != null) UnityEngine.Object.Destroy(_holder);
            _ok = false;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }

    // W10.3: a copy of an ORIGINAL prefab without behaviour (PoliceReplica rule): only UnityEngine components stay
    // (renderers, colliders, wheels, lights, audio), rigidbodies kinematic, every transform untagged.
    internal static class ReplicaCopy
    {
        internal static int Strip(GameObject go, ref long stripped)
        {
            foreach (var tr in go.GetComponentsInChildren<Transform>(true)) if (!tr.CompareTag("Untagged")) tr.tag = "Untagged";
            int left = 0;
            for (int pass = 0; pass < 3; pass++)
            {
                left = 0;
                var comps = go.GetComponentsInChildren<Component>(true);
                for (int i = comps.Length - 1; i >= 0; i--)
                {
                    var c = comps[i]; if (c == null || c is Transform) continue;
                    if (c is Rigidbody) { ((Rigidbody)c).isKinematic = true; continue; }
                    var t = c.GetType();
                    if (PoliceReplicaRules.KeepComponent(t.Assembly.GetName().Name, t.Name)) continue;
                    try { UnityEngine.Object.DestroyImmediate(c); stripped++; } catch { left++; }
                }
                if (left == 0) break;
            }
            return left;
        }
    }
}
