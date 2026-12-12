// W10.3 / W10.4 / W10.5: civilian street traffic (wire / rules: src/Shared/Entities.cs lifecycle 31, src/Shared/WorldConsequences.cs
// ownership, src/Shared/TrafficFleet.cs variants / fleets / audit, NpcState layout for poses in MsgType 32). Original system:
// TurnTheGameOn.SimpleTrafficSystem (Assembly-CSharp 1.27c, Cecil): AITrafficController.Instance (static), carList
// (List<AITrafficCar>, index = assignedIndex), trafficPrefabs, usePooling.
//   Pooled controller (usePooling, FixedUpdate IL_120d): spawn = SpawnTraffic IL_01b5 GetCarFromPool -> EnableCar around the
//     LOCAL player (centerPoint), despawn = MoveCarToPool(index) out of the zone (FixedUpdate IL_13d4).
//   Fixed fleet (no pooling): AITrafficWaypointRoute.Start IL_0023 -> SpawnTrafficVehicles instantiates the ROUTE's
//     spawnTrafficVehicles[] (IL_00f9 / IL_01ce) and registers them (RegisterCar -> RegisterCarAI); no EnableCar, no pool,
//     the cars drive the whole region for the whole visit (0.37.4 MadisonSt: 4 cars, spawnMsgs 4 / despawnMsgs 0 in 4 min).
//
// W10.4 per-car ownership (kept for pooled controllers): each PC's ORIGINAL controller runs around its own player, every
//   activation gets an id (EnableCar postfix / first sight), MoveCarToPool despawns it -> reliable ordered lifecycle (31, sender =
//   this PC, generation = owner epoch), poses 10 Hz changed / 1 Hz all (32), digest every 5 s (35), full set on start / request
//   (36). Spawn gate: inside the region authority player's spawnZone the three GetCarFromPool callers are skipped and own cars
//   in that zone go back to the original pool.
// W10.5 (0.37.4 two-PC failure: copyFailed 4, replicated 0, unmapped 7514, digest "match"):
//   * variant = hash of the prefab NAME (TrafficVariants), resolved through a catalog of every original source (controller
//     trafficPrefabs + every route's spawnTrafficVehicles + RegisterCarRuntime), fallback = a same-named original instance of
//     this PC as template. 0.37.4 searched trafficPrefabs only: route cars were "variantUnknown" -> no copy anywhere.
//   * fixed fleet: ONE fleet per region, simulated by the region authority's PC; the other PC parks its own fleet with the
//     original MoveCarToPool while the authority's player is in the region (0.37.4 parked them by distance and they never came
//     back) and resumes it when that player leaves / this PC becomes the authority, every parked car taking the pose of a copy of
//     the same prefab (original EnableCar + the setters of AITrafficCar.ChangeToRouteWaypoint IL_000b..IL_00a7 for the nearest
//     waypoint ahead) - the street keeps its cars, no pop, no double fleet. Session end resumes the parked fleet where it was.
//   * physical audit: a copy counts only as a live visible object (active, enabled renderer); missing ones are rebuilt (bounded
//     retry) and the digest is compared with the HEALTHY copies (ReplicaAudit) - a missing replica is a mismatch even when the
//     books agree.
// Viewer: the teammate's cars as copies of the SAME original prefab (renderers, colliders, wheels, lights; every game script
//   stripped, untagged), kinematic rigidbody moved by MovePosition / MoveRotation in the physics step.
// Hits: this PC's driven car hitting a copy -> EntityHit Impulse to the owner (HitRouter), applied there once to the original
//   rigidbody + original SidewalkAI.PlayAngry.
// Cost: owner one pass over carList per 1 s + changed poses per 0.1 s; viewer one dictionary lookup per pose entry, one
// MovePosition per copy per physics step, audit every 2 s (one pass over the copies' cached renderers). Catalog / waypoint
// cache once per region start (FindObjectsOfType of the route type, logged with its cost). No per-frame allocation.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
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
        sealed class Copy { public uint Id; public ushort Variant; public GameObject Go; public Rigidbody Rb; public Renderer[] Rends; public Vector3 Target; public float Yaw; public bool HasTarget; public double RxAt; public TextMesh Concern; public byte ConcernCode; }
        struct Wp { public Vector3 Pos, Dir; public object Settings; public object Route; }

        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly PlayerSync _players;
        Type _detT; Func<object, float> _detConcern; Func<object, TextMesh> _detTxt; readonly Dictionary<int, Component> _detOf = new Dictionary<int, Component>(); long _concernSet;
        Harmony _h; bool _ok; Type _ctrlT, _swT, _routeT, _rcrT, _wpT; System.Reflection.FieldInfo _instF;
        Func<object, object> _carList, _prefabs, _gmPs, _carRoutes, _routeVehicles, _routeWps, _rcrPrefab; Func<object, float> _spawnZone; Func<object, bool> _usePooling;
        Action<object> _moveAll, _playAngry; Action<object, int> _moveToPool; MethodInfo _enableM;
        FieldInfo _wpSettingsF, _infoTransformF, _infoWaypointF, _setRouteF, _setIdxF, _setWpF, _setSpeedF; FieldInfo _routeInfoF;
        MethodInfo _mSpeed, _mCount, _mRoute, _mInfo, _mProgress, _mIndex, _mPos;
        bool _live; int _region = Regions.None;
        object _ctrl; double _nextCtrl, _nextSend, _nextBeat, _nextCheck, _nextGate, _nextDigest, _nextAudit;
        // owner
        readonly EntityLedger _ledger = new EntityLedger();
        readonly Dictionary<int, uint> _idOfCar = new Dictionary<int, uint>();      // car instance id -> entity id
        readonly Dictionary<uint, Component> _carOf = new Dictionary<uint, Component>();
        readonly List<NpcState> _out = new List<NpcState>(64);
        readonly Dictionary<uint, NpcState> _last = new Dictionary<uint, NpcState>();
        readonly List<EntityLife> _full = new List<EntityLife>(64);
        uint _lifeSeq, _snap; bool _sendFull; ushort _epoch;
        static bool _spawnBlocked; float _shareRadius = TrafficOwnerRules.DefaultShareRadius;
        // W10.5 catalog / fleet
        readonly TrafficCatalog<GameObject> _catalog = new TrafficCatalog<GameObject>();
        readonly List<Wp> _wps = new List<Wp>(256);
        bool _pooled = true; int _catCtrl, _catRoutes, _catRuntime;
        readonly Dictionary<int, ushort> _parked = new Dictionary<int, ushort>();   // fleet: carList index -> variant, parked by this mod
        readonly HashSet<uint> _claimed = new HashSet<uint>();                       // copy ids taken over by a resumed original
        // viewer
        readonly EntityBook _book = new EntityBook();
        readonly Dictionary<uint, Copy> _copies = new Dictionary<uint, Copy>();
        readonly SnapshotModel<NpcState> _model = new SnapshotModel<NpcState>(s => s.Hash);
        readonly List<NpcState> _rx = new List<NpcState>(64), _fresh = new List<NpcState>(64);
        readonly List<EntityLife> _lifeRx = new List<EntityLife>(64), _spawned = new List<EntityLife>(32), _despawned = new List<EntityLife>(32);
        readonly List<KindDigest> _dRx = new List<KindDigest>(2), _dMine = new List<KindDigest>(2);
        readonly DigestWatch _watch = new DigestWatch();
        readonly ReplicaAudit _audit = new ReplicaAudit();
        readonly List<uint> _bookIds = new List<uint>(64), _repair = new List<uint>(16);
        readonly TrafficOwnerGate _gate = new TrafficOwnerGate(); bool _teammateHere;
        GameObject _holder;
        readonly NetDataWriter _w = new NetDataWriter(), _scratch = new NetDataWriter(); readonly List<int> _ends = new List<int>(8);
        Func<NetDataWriter, bool> _sendFn; Func<SnapshotHeader, bool> _authFn; Func<uint, bool> _healthyFn, _claimedFn;
        readonly NpcDeviation _dev = new NpcDeviation();
        static long _suppressed; long _gatePooled, _lifeSent, _lifeRecv, _lifeRefused, _statesSent, _statesRecv, _statesApplied, _unmapped, _notOwner, _malformed, _copyFailedVariant, _copyFailedStrip, _copyInvisible, _templateCopies, _variantUnknown, _stripped, _fullSent, _missedEnable,
            _resyncServed, _resyncAsked, _digestSent, _digestRecv, _digestMismatch, _physMismatch, _impulsesApplied, _impulsesUnknown, _gateChanges, _parkedTotal, _resumed, _takeovers, _resumeFailed;
        int _copyLogs;
        static double Now { get { return Time.realtimeSinceStartup; } }

        public TrafficSync(SessionNode node, InstanceLog log, WorldSync world, PlayerSync players)
        {
            _node = node; _log = log; _world = world; _players = players;
            _ctrlT = AccessTools.TypeByName("TurnTheGameOn.SimpleTrafficSystem.AITrafficController");
            if (_ctrlT == null) { _log.Warn("TRAFFIC AITrafficController not found: street traffic stays per PC"); return; }
            _instF = AccessTools.Field(_ctrlT, "Instance");
            _carList = Fast.Getter<object>(_ctrlT, "carList"); _prefabs = Fast.Getter<object>(_ctrlT, "trafficPrefabs"); _moveAll = Fast.Call0(_ctrlT, "MoveAllCarsToPool");
            _spawnZone = Fast.Getter<float>(_ctrlT, "spawnZone"); _usePooling = Fast.Getter<bool>(_ctrlT, "usePooling"); _carRoutes = Fast.Getter<object>(_ctrlT, "carRouteList");
            _routeT = AccessTools.TypeByName("TurnTheGameOn.SimpleTrafficSystem.AITrafficWaypointRoute");
            _rcrT = AccessTools.TypeByName("TurnTheGameOn.SimpleTrafficSystem.RegisterCarRuntime");
            _wpT = AccessTools.TypeByName("TurnTheGameOn.SimpleTrafficSystem.AITrafficWaypoint");
            if (_routeT != null) { _routeVehicles = Fast.Getter<object>(_routeT, "spawnTrafficVehicles"); _routeWps = Fast.Getter<object>(_routeT, "waypointDataList"); _routeInfoF = AccessTools.Field(_routeT, "routeInfo"); }
            if (_rcrT != null) _rcrPrefab = Fast.Getter<object>(_rcrT, "aITrafficCarPrefab");
            BindResume();
            _swT = AccessTools.TypeByName("SidewalkAI"); _playAngry = _swT != null ? Fast.Call0(_swT, "PlayAngry") : null;
            _detT = AccessTools.TypeByName("SidewalkNPCDetect");   // W10.6: driver concern "!" (TrafficConcern)
            if (_detT != null) { _detConcern = Fast.Getter<float>(_detT, "concern"); _detTxt = Fast.Getter<TextMesh>(_detT, "ConcernTxt"); }
            if (_detConcern == null || _detTxt == null) _log.Warn("TRAFFIC SidewalkNPCDetect.concern / ConcernTxt not found: copies show no driver concern marker");
            var gm = AccessTools.TypeByName("GameManager"); _gmPs = gm != null ? Fast.Getter<object>(gm, "PS") : null;
            var enable = AccessTools.Method(_ctrlT, "EnableCar"); var pool = AccessTools.Method(_ctrlT, "MoveCarToPool", new[] { typeof(int) });
            _enableM = enable;
            if (_instF == null || _carList == null || _prefabs == null || _moveAll == null || enable == null || pool == null || _gmPs == null)
            { _log.Warn("TRAFFIC original traffic API incomplete (Instance / carList / trafficPrefabs / MoveAllCarsToPool / EnableCar / MoveCarToPool / GameManager.PS): street traffic stays per PC"); return; }
            if (_usePooling == null || _routeT == null || _routeVehicles == null) _log.Warn("TRAFFIC usePooling / AITrafficWaypointRoute.spawnTrafficVehicles not found: route cars cannot be catalogued (copies only from trafficPrefabs / same-named originals)");
            _moveToPool = (o, i) => pool.Invoke(o, new object[] { i });   // only on a gate change (rare): reflection is fine
            try
            {
                _h = new Harmony("com.ts2mp.multiplayer.w103traffic");
                int n = 0;
                // the three verified callers of GetCarFromPool (Cecil: SpawnTraffic IL_01b5, SpawnRandomFromPool.Update IL_0055, SpawnTypeFromPool.Update IL_005b)
                var spawnPx = new HarmonyMethod(AccessTools.Method(typeof(TrafficSync), "SpawnPrefix"));
                foreach (var tm in new[] { new[] { "TurnTheGameOn.SimpleTrafficSystem.AITrafficController", "SpawnTraffic" }, new[] { "TurnTheGameOn.SimpleTrafficSystem.SpawnRandomFromPool", "Update" }, new[] { "TurnTheGameOn.SimpleTrafficSystem.SpawnTypeFromPool", "Update" } })
                {
                    var tt = AccessTools.TypeByName(tm[0]); var mm = tt != null ? AccessTools.Method(tt, tm[1], Type.EmptyTypes) : null;
                    if (mm == null) { _log.Warn("TRAFFIC " + tm[0] + "." + tm[1] + " not found: that spawn path is not gated"); continue; }
                    _h.Patch(mm, spawnPx); n++;
                }
                _h.Patch(enable, postfix: new HarmonyMethod(AccessTools.Method(typeof(TrafficSync), "EnablePostfix"))); n++;
                _h.Patch(pool, new HarmonyMethod(AccessTools.Method(typeof(TrafficSync), "PoolPrefix"))); n++;
                _node.MessageReceived += OnMessage;
                Instance = this; _ok = true;
                _log.Info("TRAFFIC ready: pooled controllers - per-car owners around both players; fixed route fleets - one fleet per region simulated by the region authority (the other PC parks its own and takes the copies' poses on takeover); variant = prefab name hash (controller + route + runtime prefabs); copies audited as visible objects (" + n + " hooks, resume API " + (_mPos != null ? "ok" : "incomplete") + ")");
            }
            catch (Exception ex) { _log.Error("TRAFFIC hooks failed (street traffic stays per PC)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        // Original setters of AITrafficCar.ChangeToRouteWaypoint (IL_000b..IL_00a7; its first call, the waypoint's UnityEvent, is
        // left out: a resumed car has not reached that waypoint).
        void BindResume()
        {
            if (_wpT == null) return;
            _wpSettingsF = AccessTools.Field(_wpT, "onReachWaypointSettings");
            var infoT = AccessTools.TypeByName("TurnTheGameOn.SimpleTrafficSystem.CarAIWaypointInfo");
            var setT = AccessTools.TypeByName("TurnTheGameOn.SimpleTrafficSystem.AITrafficWaypointSettings");
            if (infoT != null) { _infoTransformF = AccessTools.Field(infoT, "_transform"); _infoWaypointF = AccessTools.Field(infoT, "_waypoint"); }
            if (setT != null) { _setRouteF = AccessTools.Field(setT, "parentRoute"); _setIdxF = AccessTools.Field(setT, "waypointIndexnumber"); _setWpF = AccessTools.Field(setT, "waypoint"); _setSpeedF = AccessTools.Field(setT, "speedLimit"); }
            _mSpeed = AccessTools.Method(_ctrlT, "Set_SpeedLimitArray"); _mCount = AccessTools.Method(_ctrlT, "Set_WaypointDataListCountArray"); _mRoute = AccessTools.Method(_ctrlT, "Set_WaypointRoute");
            _mInfo = AccessTools.Method(_ctrlT, "Set_RouteInfo"); _mProgress = AccessTools.Method(_ctrlT, "Set_RouteProgressArray"); _mIndex = AccessTools.Method(_ctrlT, "Set_CurrentRoutePointIndexArray"); _mPos = AccessTools.Method(_ctrlT, "Set_RoutePointPositionArray");
            if (_wpSettingsF == null || _infoTransformF == null || _infoWaypointF == null || _setRouteF == null || _setIdxF == null || _setWpF == null || _setSpeedF == null || _routeInfoF == null
                || _mSpeed == null || _mCount == null || _mRoute == null || _mInfo == null || _mProgress == null || _mIndex == null) _mPos = null;   // incomplete: resumed cars keep their own route point
        }

        public bool Ready { get { return _ok; } }
        internal bool IsObserver { get { return _live && _spawnBlocked; } }

        // ---- original hooks ----
        static bool SpawnPrefix()
        {
            if (!_spawnBlocked || Instance == null) return true;
            _suppressed++; return false;   // inside the authority player's traffic zone: no own activation (every GetCarFromPool caller skipped)
        }
        static void EnablePostfix(object __instance, int __0) { var s = Instance; if (s != null && s._live) s.OnEnabled(__instance, __0); }
        static void PoolPrefix(object __instance, int __0) { var s = Instance; if (s != null && s._live) s.OnPooled(__instance, __0); }

        Component CarAt(object ctrl, int index)
        {
            var list = _carList(ctrl) as IList; if (list == null || index < 0 || index >= list.Count) return null;
            return list[index] as Component;
        }

        void OnEnabled(object ctrl, int index)
        {
            var car = CarAt(ctrl, index); if (car == null) return;
            uint old; if (_idOfCar.TryGetValue(car.GetInstanceID(), out old)) { _ledger.Despawn(old); _carOf.Remove(old); _last.Remove(old); }   // pool reuse: a new life
            _parked.Remove(index);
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

        // W10.5: name hash (0.37.4: index in trafficPrefabs -> 0xFFFF for every route car)
        ushort VariantOf(Component car)
        {
            ushort v = TrafficVariants.Hash(TrafficVariants.BaseName(car.gameObject.name));
            if (!_catalog.Contains(v)) _variantUnknown++;   // still sent: the viewer can use a same-named original as template
            return v;
        }

        // ---- catalog (once per region start) ----
        void BuildCatalog()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _catalog.Clear(); _wps.Clear(); _catCtrl = _catRoutes = _catRuntime = 0;
            var arr = _ctrl != null ? _prefabs(_ctrl) as Array : null;
            if (arr != null) foreach (var o in arr) { var c = o as Component; if (c != null && _catalog.Add(c.gameObject.name, c.gameObject)) _catCtrl++; }
            if (_routeT != null)
            {
                foreach (var r in UnityEngine.Object.FindObjectsOfType(_routeT))
                {
                    var veh = _routeVehicles != null ? _routeVehicles(r) as Array : null;
                    if (veh != null) foreach (var o in veh) { var g = o as GameObject; if (g != null && _catalog.Add(g.name, g)) _catRoutes++; }
                    if (_mPos != null) CacheWaypoints(r);
                }
            }
            if (_rcrT != null && _rcrPrefab != null)
                foreach (var r in UnityEngine.Object.FindObjectsOfType(_rcrT)) { var c = _rcrPrefab(r) as Component; if (c != null && _catalog.Add(c.gameObject.name, c.gameObject)) _catRuntime++; }
            sw.Stop();
            _log.Info("TRAFFIC " + Regions.Name(_region) + ": " + (_pooled ? "pooled controller (per-car owners around both players)" : "fixed route fleet (usePooling off: one fleet per region, simulated by the region authority)")
                + ", catalog " + _catalog.Count + " prefab(s) (controller " + _catCtrl + ", routes " + _catRoutes + ", runtime " + _catRuntime + ", ambiguous " + _catalog.Ambiguous + ") [" + string.Join(", ", new List<string>(_catalog.Names).ToArray()) + "]"
                + ", waypoints " + _wps.Count + ", " + sw.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
        }

        void CacheWaypoints(object route)
        {
            var list = _routeWps(route) as IList; if (list == null) return;
            Vector3 prev = Vector3.zero; bool hasPrev = false; int first = _wps.Count;
            for (int i = 0; i < list.Count; i++)
            {
                var info = list[i]; var tr = _infoTransformF.GetValue(info) as Transform; var wp = _infoWaypointF.GetValue(info) as Component;
                if (tr == null || wp == null) { hasPrev = false; continue; }
                var p = tr.position;
                if (hasPrev && _wps.Count > first) { var w = _wps[_wps.Count - 1]; w.Dir = (p - prev).normalized; _wps[_wps.Count - 1] = w; }
                _wps.Add(new Wp { Pos = p, Dir = Vector3.zero, Settings = _wpSettingsF.GetValue(wp), Route = route });
                prev = p; hasPrev = true;
            }
            if (_wps.Count > first + 1) { var last = _wps[_wps.Count - 1]; last.Dir = _wps[_wps.Count - 2].Dir; _wps[_wps.Count - 1] = last; }
        }

        // nearest waypoint AHEAD of a pose (in front of the car and its segment running the same way), within 40 m
        bool NearestAhead(Vector3 pos, Vector3 fwd, out Wp best)
        {
            best = default(Wp); float bd = 40f * 40f; bool found = false;
            for (int i = 0; i < _wps.Count; i++)
            {
                var w = _wps[i]; var to = w.Pos - pos; float d = to.sqrMagnitude;
                if (d >= bd || Vector3.Dot(to, fwd) <= 0f || Vector3.Dot(w.Dir, fwd) < 0.3f) continue;
                bd = d; best = w; found = true;
            }
            return found;
        }

        // ---- per frame ----
        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            int region = _world.LocalRegion;
            if (region != _region) { Stop("region change"); _region = region; _ctrl = null; _nextCtrl = 0; }
            if (now >= _nextCtrl) { _nextCtrl = now + 1.0; var c = _instF.GetValue(null); _ctrl = (c as UnityEngine.Object) != null ? c : null; if (_ctrl != null) { float z = _spawnZone != null ? _spawnZone(_ctrl) : 0f; _shareRadius = z > 10f && z < 2000f ? z : TrafficOwnerRules.DefaultShareRadius; } }
            bool live = _node.IsConnected && _world.Synced && region != Regions.None && _ctrl != null;
            if (live != _live) { if (live) Start(); else Stop("no session / no AITrafficController"); }
            if (!_live) return;
            if (now >= _nextGate) { _nextGate = now + 0.5; Gate(); }
            OwnerTick(now);
            ViewerTick(now);
        }

        void Start()
        {
            _live = true; _epoch++; if (_epoch == 0) _epoch = 1;
            _ledger.Clear(); _idOfCar.Clear(); _carOf.Clear(); _last.Clear(); _parked.Clear(); _claimed.Clear();
            _pooled = _usePooling == null || _usePooling(_ctrl);
            BuildCatalog();
            _sendFull = true; _nextBeat = 0; _nextCheck = 0; _nextGate = 0; _nextDigest = Now + 1.0; _nextAudit = Now + 2.0;
            ResetViewer(); AskFull();
            _log.Info("TRAFFIC " + Regions.Name(_region) + ": owner epoch " + _epoch + " started (own original traffic, traffic zone " + _shareRadius.ToString("0") + " m), viewer of the teammate's cars");
        }

        void Stop(string why)
        {
            if (!_live) { _spawnBlocked = false; return; }
            if (_parked.Count > 0 && (_ctrl as UnityEngine.Object) != null && why != "region change") Resume("session end: own fleet resumed where it was parked");
            _live = false; _spawnBlocked = false;
            _ledger.Clear(); _idOfCar.Clear(); _carOf.Clear(); _last.Clear(); _parked.Clear(); _claimed.Clear();
            ResetViewer();
            _log.Info("TRAFFIC " + Regions.Name(_region) + ": stopped (" + why + ")");
        }

        void ResetViewer() { ClearCopies(); _book.Reset(null); _model.Reset(); _gate.Reset(); _watch.Reset(); _audit.Reset(); _claimed.Clear(); }

        // Spawn gate (0.5 s). Pooled: teammate in this region + this PC not the region authority + inside its traffic zone.
        // Fixed fleet: teammate in this region + this PC not the region authority (the authority's fleet covers the region).
        void Gate()
        {
            var tv = _players != null ? _players.Teammate() : default(TeammateView);
            bool here = tv.Connected && tv.HasData && tv.Present && tv.SameScene && tv.AgeSeconds < RespawnRules.MaxSnapshotAge;
            var auth = NpcAuthoritySync.Instance;
            bool authority = auth != null && auth.Known && auth.Region == _region ? auth.IsAuthority : _world.LocalSlot == 1;
            Vector3 me; float dist = float.MaxValue; var tf = new Vector3(tv.Feet.X, tv.Feet.Y, tv.Feet.Z);
            if (here && LocalPos(out me)) dist = Vector3.Distance(me, tf);
            bool allowed = TrafficFleetRules.OwnAllowed(_pooled, true, here, authority, dist, _shareRadius);
            if (_spawnBlocked == allowed) { _gateChanges++; _log.Info("TRAFFIC " + Regions.Name(_region) + ": own " + (_pooled ? "spawning " : "fleet ") + (allowed ? "ON (" + (here ? "region authority" : "teammate not in this region") + ")" : "PAUSED (" + (_pooled ? "inside the region authority player's traffic zone, " + dist.ToString("0") + " m" : "the region authority's fleet drives here") + ")")); }
            _spawnBlocked = !allowed;
            if (allowed && _parked.Count > 0) Resume(here ? "this PC became the region authority: copies taken over" : "the authority player left the region: copies taken over");   // before the viewer reset (needs the copies' poses)
            if (_teammateHere && !here) ResetViewer();   // the teammate left this region: its cars are gone here
            _teammateHere = here;
            if (!allowed) Park(tf);
        }

        void Park(Vector3 teammateFeet)
        {
            var list = _carList(_ctrl) as IList; if (list == null) return;
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var car = list[i] as Component; if (car == null || !car.gameObject.activeInHierarchy) continue;
                if (!TrafficFleetRules.ParkOwnCar(_pooled, false, Vector3.Distance(car.transform.position, teammateFeet), _shareRadius)) continue;
                ushort v = TrafficVariants.Hash(TrafficVariants.BaseName(car.gameObject.name));
                try { _moveToPool(_ctrl, i); _gatePooled++; n++; if (!_pooled) { _parked[i] = v; _parkedTotal++; } }   // original pool path (PoolPrefix despawns the id)
                catch (Exception ex) { _log.Warn("TRAFFIC MoveCarToPool failed: " + ex.Message); return; }
            }
            if (n > 0 && !_pooled) _log.Info("TRAFFIC " + Regions.Name(_region) + ": " + n + " own fleet car(s) parked with the original MoveCarToPool (the region authority's fleet is shown as copies), parked now " + _parked.Count);
        }

        // Fixed fleet: every parked own car drives again (original EnableCar), taking the pose of an unclaimed copy of the same
        // prefab and the nearest waypoint ahead of it; copies taken over are removed here (claimed: no audit rebuild).
        void Resume(string why)
        {
            var list = _carList(_ctrl) as IList; var routes = _carRoutes != null ? _carRoutes(_ctrl) as IList : null;
            if (list == null || routes == null || _enableM == null) { _log.Warn("TRAFFIC resume impossible (carList / carRouteList / EnableCar): " + _parked.Count + " parked car(s) stay parked"); return; }
            var parked = new List<KeyValuePair<int, ushort>>(); foreach (var kv in _parked) parked.Add(kv);
            var copies = new List<KeyValuePair<uint, ushort>>();
            foreach (var kv in _copies) if (Healthy(kv.Key) && !_claimed.Contains(kv.Key)) copies.Add(new KeyValuePair<uint, ushort>(kv.Key, kv.Value.Variant));
            var pairs = TrafficFleetRules.PairTakeover(parked, copies);
            int ok = 0, took = 0, routed = 0;
            foreach (var p in parked)
            {
                var car = p.Key < list.Count ? list[p.Key] as Component : null;
                if (car == null || car.gameObject.activeSelf || p.Key >= routes.Count) continue;
                uint cid; Copy c = null; bool take = pairs.TryGetValue(p.Key, out cid) && _copies.TryGetValue(cid, out c) && c.Go != null;
                try
                {
                    if (take)
                    {
                        var pos = c.Rb != null ? c.Rb.position : c.Go.transform.position; var rot = c.Rb != null ? c.Rb.rotation : c.Go.transform.rotation;
                        car.transform.SetPositionAndRotation(pos, rot);
                        var rb = car.GetComponent<Rigidbody>(); if (rb != null) { rb.position = pos; rb.rotation = rot; }
                        RemoveCopy(cid); _claimed.Add(cid); took++;
                    }
                    _enableM.Invoke(_ctrl, new object[] { p.Key, routes[p.Key] });   // original: isActiveNL, SetActive(true), route, StartDriving (EnablePostfix -> new id)
                    if (take && RouteFrom(p.Key, car.transform)) routed++;
                    ok++;
                }
                catch (Exception ex) { _resumeFailed++; _log.Warn("TRAFFIC resume of car #" + p.Key + " failed: " + ex.Message); }
            }
            _parked.Clear(); _resumed += ok; _takeovers += took;
            _log.Info("TRAFFIC " + Regions.Name(_region) + ": " + why + " - " + ok + " own fleet car(s) driving again (original EnableCar), " + took + " at a copy's pose, " + routed + " routed to the nearest waypoint ahead");
        }

        bool RouteFrom(int index, Transform t)
        {
            Wp w; if (_mPos == null || !NearestAhead(t.position, t.forward, out w)) return false;
            var route = _setRouteF.GetValue(w.Settings); var wp = _setWpF.GetValue(w.Settings); int idx = (int)_setIdxF.GetValue(w.Settings); float speed = (float)_setSpeedF.GetValue(w.Settings);
            if (route == null || wp == null) return false;
            _mRoute.Invoke(_ctrl, new object[] { index, route });
            _mInfo.Invoke(_ctrl, new object[] { index, _routeInfoF.GetValue(route) });
            _mSpeed.Invoke(_ctrl, new object[] { index, speed });
            _mCount.Invoke(_ctrl, new object[] { index });
            _mProgress.Invoke(_ctrl, new object[] { index, (float)(idx - 1) });
            _mIndex.Invoke(_ctrl, new object[] { index, idx, wp });
            _mPos.Invoke(_ctrl, new object[] { index });
            return true;
        }

        bool LocalPos(out Vector3 p)
        {
            p = Vector3.zero; var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) as Component : null;
            if (ps == null) return false; p = ps.transform.position; return true;
        }

        void OwnerTick(double now)
        {
            if (now >= _nextCheck) { _nextCheck = now + 1.0; Reconcile(); }   // cars activated before the owner started / without EnableCar
            FlushLife();
            if (now >= _nextDigest) { _nextDigest = now + TrafficOwnerRules.DigestSeconds; SendDigest(); }
            if (now < _nextSend) return;
            _nextSend = now + NpcStateRules.SendSeconds;
            bool beat = now >= _nextBeat; if (beat) _nextBeat = now + NpcStateRules.HeartbeatSeconds;
            _out.Clear();
            foreach (var kv in _carOf)
            {
                var car = kv.Value; if (car == null) continue;
                var t = car.transform; var p = t.position;
                var s = new NpcState { Hash = kv.Key, X = p.x, Y = p.y, Z = p.z, Yaw = NpcStateRules.Yaw(t.eulerAngles.y), Flags = NpcState.Active, Peace = ConcernOf(car) };
                NpcState last; if (!beat && _last.TryGetValue(kv.Key, out last) && !NpcStateRules.Changed(last, s)) continue;
                _last[kv.Key] = s; _out.Add(s);
            }
            if (_out.Count == 0) return;
            if (_sendFn == null) _sendFn = w => _node.TrySend(w, DeliveryMethod.Unreliable, SessionNode.ChannelState);
            var res = SnapshotStream.Send(_node, _w, _scratch, _ends, MsgType.TrafficState, _region, _epoch, _world.LocalSlot, ++_snap, _out, NpcStateCodec.PutEntry, _sendFn, null);
            _statesSent += res.Sent;
            if (!res.Planned || res.Refused > 0) _nextBeat = 0;
        }

        // W10.6: the original driver's concern code (component looked up once per car instance; pooled cars keep theirs)
        byte ConcernOf(Component car)
        {
            if (_detConcern == null) return TrafficConcern.None;
            Component d; int key = car.GetInstanceID();
            if (!_detOf.TryGetValue(key, out d)) { if (_detOf.Count > 512) _detOf.Clear(); d = car.GetComponentInChildren(_detT, true); _detOf[key] = d; }
            if (d == null) return TrafficConcern.None;
            try { return TrafficConcern.Code(_detConcern(d)); } catch { return TrafficConcern.None; }
        }

        // Active original cars without an id get one; ids whose car is gone / inactive are despawned. A parked fleet (gate
        // closed) gets no ids: Gate parks those cars first (W10.5: no announce-then-despawn flash of a fleet that is parked).
        void Reconcile()
        {
            var list = _carList(_ctrl) as IList; if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                var car = list[i] as Component; if (car == null) continue;
                bool active = car.gameObject.activeInHierarchy;
                uint id; bool has = _idOfCar.TryGetValue(car.GetInstanceID(), out id);
                if (active && !has) { if (!_pooled && _spawnBlocked) continue; SpawnCar(car); _missedEnable++; }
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
                _w.Reset(); EntityLifeCodec.Write(_w, _region, _epoch, _world.LocalSlot, ++_lifeSeq, flags, list, from, k);
                if (_node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable)) _lifeSent++; else _lifeRefused++;
                from += k;
            } while (from < n);
        }

        void SendDigest()
        {
            _dMine.Clear(); var d = new KindDigest { Kind = EntityKind.TrafficCar }; foreach (var kv in _ledger.Active) d.Add(kv.Key); _dMine.Add(d);
            _w.Reset(); EntityDigests.Write(_w, MsgType.TrafficDigest, _region, _epoch, _world.LocalSlot, _dMine);
            if (_node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable)) _digestSent++;
        }

        void ViewerTick(double now)
        {
            float dt = Time.deltaTime;
            foreach (var c in _copies.Values) if (c.Go != null && c.Rb == null && c.HasTarget) CopyMotion.Blend(c.Go.transform, c.Target, c.Yaw, dt);   // no rigidbody: plain transform blend
            if (now >= _nextAudit) { _nextAudit = now + ReplicaAudit.RetrySeconds; Audit(now); }
        }

        // W10.5 physical audit: every book entry must be a live, visible copy; missing ones are rebuilt (bounded retry).
        void Audit(double now)
        {
            if (_book.Count == 0 && _copies.Count == 0) return;
            _bookIds.Clear(); foreach (var kv in _book.All) if (kv.Value.Kind == EntityKind.TrafficCar) _bookIds.Add(kv.Key);
            if (_healthyFn == null) { _healthyFn = Healthy; _claimedFn = id => _claimed.Contains(id); }
            _repair.Clear();
            long gaveUp = _audit.GaveUp;
            _audit.Evaluate(_bookIds, _healthyFn, _claimedFn, now, _repair);
            foreach (var id in _repair)
            {
                EntityBook.Rec r; if (!_book.TryGet(id, out r)) continue;
                Copy c; if (_copies.TryGetValue(id, out c) && c.HasTarget && c.Go != null) { r.X = c.Target.x; r.Y = c.Target.y; r.Z = c.Target.z; }
                MakeCopy(new EntityLife { Op = EntityLife.Spawn, Kind = r.Kind, Id = id, Variant = r.Variant, X = r.X, Y = r.Y, Z = r.Z, Yaw = r.Yaw });
            }
            if (_audit.GaveUp > gaveUp) _log.Warn("TRAFFIC_AUDIT " + Regions.Name(_region) + ": " + (_audit.GaveUp - gaveUp) + " car(s) of P" + _theirSlot + " still without a visible copy after " + ReplicaAudit.MaxAttempts + " attempts (see the TRAFFIC copy failure lines): book " + _bookIds.Count + " healthy " + _audit.LastHealthy);
        }

        bool Healthy(uint id)
        {
            Copy c; if (!_copies.TryGetValue(id, out c) || c.Go == null || !c.Go.activeInHierarchy || c.Rends == null) return false;
            for (int i = 0; i < c.Rends.Length; i++) { var r = c.Rends[i]; if (r != null && r.enabled && r.gameObject.activeInHierarchy) return true; }
            return false;
        }

        // Physics step: copies with a (kinematic) rigidbody follow the stream through MovePosition / MoveRotation.
        public void FixedStep()
        {
            if (!_ok || _copies.Count == 0) return;
            float dt = Time.fixedDeltaTime;
            foreach (var c in _copies.Values) if (c.Rb != null && c.HasTarget) CopyMotion.Step(c.Rb, c.Target, c.Yaw, dt);
        }

        void AskFull()
        {
            _w.Reset(); TrafficResyncCodec.Write(_w, _region, _hasEpoch ? _theirEpoch : (ushort)0, _world.LocalSlot, _world.RemoteSlot != 0 ? _world.RemoteSlot : (byte)(_world.LocalSlot == 1 ? 2 : 1));
            if (_node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable)) _resyncAsked++;
        }

        // ---- messages ----
        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (!_ok) return;
            if (type == (byte)MsgType.TrafficResync) { OnResync(r); return; }
            if (type == (byte)MsgType.EntityLife) { OnLife(r); return; }
            if (type == (byte)MsgType.TrafficState) { OnStates(r); return; }
            if (type == (byte)MsgType.TrafficDigest) { OnDigest(r); return; }
        }

        void OnResync(NetPacketReader r)
        {
            int region; ushort epoch; byte who, owner;
            if (!TrafficResyncCodec.TryRead(r, out region, out epoch, out who, out owner)) { _malformed++; return; }
            if (!_live || region != _region || owner != _world.LocalSlot) return;
            _sendFull = true; _resyncServed++;
        }

        // Owner check of the viewer: the teammate's slot, this region, current or newer owner epoch (a newer epoch = the owner
        // restarted: everything of the old epoch is despawned by the book's period reset).
        bool OwnerOk(int region, byte sender, ushort epoch)
        {
            bool fresh;
            if (!_gate.Accept(_live, _world.LocalSlot, _region, region, sender, epoch, out fresh)) return false;
            if (fresh) { _model.Reset(); _claimed.Clear(); _audit.Reset(); }
            return true;
        }
        bool _hasEpoch { get { return _gate.Has; } }
        ushort _theirEpoch { get { return _gate.Epoch; } }
        byte _theirSlot { get { return _gate.Slot; } }

        void OnLife(NetPacketReader r)
        {
            _lifeRecv++;
            EntityLifeHeader h;
            if (!EntityLifeCodec.TryRead(r, out h, _lifeRx)) { _malformed++; return; }
            if (!OwnerOk(h.Region, h.Sender, h.Generation)) { _notOwner++; return; }
            _spawned.Clear(); _despawned.Clear();
            _book.Apply(h, _lifeRx, _spawned, _despawned);
            foreach (var e in _despawned) { RemoveCopy(e.Id); _claimed.Remove(e.Id); _audit.Forget(e.Id); }
            foreach (var e in _spawned) if (e.Kind == EntityKind.TrafficCar) { _audit.Forget(e.Id); MakeCopy(e); }
        }

        void OnStates(NetPacketReader r)
        {
            _statesRecv++;
            SnapshotHeader h;
            if (_authFn == null) _authFn = x => OwnerOk(x.Region, x.Sender, x.Generation);
            var rxr = SnapshotStream.ReceiveStates(r, _authFn, _model, _rx, _fresh, out h);
            if (rxr == SnapshotRx.Malformed) { _malformed++; return; }
            if (rxr == SnapshotRx.NotAuthority) { _notOwner++; return; }
            if (rxr == SnapshotRx.Stale) return;
            double now = Now;
            foreach (var s in _fresh)
            {
                Copy c; if (!_copies.TryGetValue(s.Hash, out c) || c.Go == null) { if (!_claimed.Contains(s.Hash)) _unmapped++; continue; }   // pose before its spawn (other channel) / copy not possible
                c.Target = new Vector3(s.X, s.Y, s.Z); c.Yaw = NpcStateRules.Degrees(s.Yaw); c.RxAt = now;
                byte code = TrafficConcern.Clamp(s.Peace);
                if (c.Concern != null && code != c.ConcernCode) { c.ConcernCode = code; ShowConcern(c.Concern, code); _concernSet++; }
                float d = Vector3.Distance(c.Go.transform.position, c.Target);
                if (!c.HasTarget || d > NpcStateRules.SnapDistance) { CopyMotion.Place(c.Go, c.Rb, c.Target, c.Yaw); c.HasTarget = true; } else _dev.Add(d, false);
                _statesApplied++;
            }
        }

        // W10.5: the owner's ids are compared with the HEALTHY copies (claimed = taken over here counts as present). A book that
        // agrees while copies are missing is a PHYSICAL mismatch: logged, repaired by the audit, no resync (the book is right).
        void OnDigest(NetPacketReader r)
        {
            _digestRecv++;
            int region; ushort epoch; byte sender;
            if (!EntityDigests.TryRead(r, out region, out epoch, out sender, _dRx)) { _malformed++; return; }
            if (!OwnerOk(region, sender, epoch)) return;
            _dMine.Clear(); var d = new KindDigest { Kind = EntityKind.TrafficCar }; foreach (var kv in _book.All) d.Add(kv.Key); _dMine.Add(d);
            int bad = EntityDigests.Compare(_dRx, _dMine, null);
            if (bad > 0) { _digestMismatch++; if (_digestMismatch <= 5 || _digestMismatch % 20 == 0) _log.Warn("TRAFFIC_DIGEST " + Regions.Name(region) + " P" + sender + " epoch " + epoch + ": MISMATCH " + (_dRx.Count > 0 ? _dRx[0].Count : 0) + "/" + d.Count + " (owner/book here)"); }
            else
            {
                _dMine.Clear(); var ph = new KindDigest { Kind = EntityKind.TrafficCar }; foreach (var kv in _book.All) if (Healthy(kv.Key) || _claimed.Contains(kv.Key)) ph.Add(kv.Key); _dMine.Add(ph);
                if (EntityDigests.Compare(_dRx, _dMine, null) > 0)
                {
                    _physMismatch++;
                    if (_physMismatch <= 5 || _physMismatch % 20 == 0) _log.Warn("TRAFFIC_DIGEST " + Regions.Name(region) + " P" + sender + " epoch " + epoch + ": PHYSICAL MISMATCH owner " + (_dRx.Count > 0 ? _dRx[0].Count : 0) + " / visible copies " + ph.Count + " (book " + d.Count + " agrees; the audit rebuilds the missing copies)");
                }
            }
            if (_watch.OnCompare(bad)) { _log.Warn("TRAFFIC_DIGEST 2 mismatches in a row: full set requested from P" + sender); AskFull(); }
        }

        // ---- owner: a hit on one of this PC's original cars, decided on the teammate's PC (HitRouter) ----
        internal bool ApplyImpulse(uint id, Vector3 impulse, Vector3 point)
        {
            Component car; if (!_carOf.TryGetValue(id, out car) || car == null) { _impulsesUnknown++; return false; }
            var rb = car.GetComponent<Rigidbody>();
            if (rb != null && !rb.isKinematic) rb.AddForceAtPosition(impulse, point, ForceMode.Impulse);
            if (_playAngry != null && _swT != null) { var sw = car.GetComponentInChildren(_swT); if (sw != null) { try { _playAngry(sw); } catch { } } }   // original reaction of the hit traffic car
            _impulsesApplied++;
            return true;
        }

        // ---- copies of the original prefabs ----
        // Source: the catalogued prefab of that name, else a same-named original car of this PC (instance template: same model,
        // every script stripped below). Failure reasons are counted and logged (first 8) with the variant / name.
        GameObject TemplateOf(ushort variant)
        {
            GameObject src; if (_catalog.TryGet(variant, out src) && src != null) return src;
            var list = _ctrl != null ? _carList(_ctrl) as IList : null; if (list == null) return null;
            foreach (var o in list) { var c = o as Component; if (c != null && TrafficVariants.Hash(TrafficVariants.BaseName(c.gameObject.name)) == variant) { _templateCopies++; return c.gameObject; } }
            return null;
        }

        void CopyFail(string why, EntityLife e)
        {
            if (_copyLogs++ < 8) _log.Warn("TRAFFIC copy of P" + _theirSlot + " car #" + e.Id + " (variant " + e.Variant.ToString("X4") + " '" + _catalog.NameOf(e.Variant) + "') failed: " + why + " | catalog " + _catalog.Count + " [" + string.Join(", ", new List<string>(_catalog.Names).ToArray()) + "]");
        }

        void MakeCopy(EntityLife e)
        {
            RemoveCopy(e.Id);
            var src = TemplateOf(e.Variant);
            if (src == null) { _copyFailedVariant++; CopyFail("no catalogued prefab and no same-named original on this PC", e); return; }
            if (_holder == null) { _holder = new GameObject("TS2MP traffic copies (inactive holder)"); _holder.SetActive(false); }
            var pos = new Vector3(e.X, e.Y, e.Z); var rot = Quaternion.Euler(0f, NpcStateRules.Degrees(e.Yaw), 0f);
            var go = UnityEngine.Object.Instantiate(src, pos, rot, _holder.transform);   // inactive parent: no Awake / OnEnable / RegisterCar
            TextMesh concern = null;   // W10.6: the copy's ConcernTxt, taken before SidewalkNPCDetect is stripped
            if (_detTxt != null) { var det = go.GetComponentInChildren(_detT, true); if (det != null) { try { concern = _detTxt(det); } catch { } } }
            int left = ReplicaCopy.Strip(go, ref _stripped);
            if (left > 0) { UnityEngine.Object.Destroy(go); _copyFailedStrip++; CopyFail(left + " game component(s) could not be removed", e); return; }
            if (concern != null) ShowConcern(concern, TrafficConcern.None);   // original Update with concern <= 1 (IL_015e): no marker
            go.name = CopyPrefix + " #" + e.Id;
            if (!go.activeSelf) go.SetActive(true);   // template of a parked / pooled original
            var rb = CopyMotion.Prepare(go);
            go.transform.SetParent(null, true);
            var rends = go.GetComponentsInChildren<Renderer>(true);
            var c = new Copy { Id = e.Id, Variant = e.Variant, Go = go, Rb = rb, Rends = rends, Target = pos, Yaw = NpcStateRules.Degrees(e.Yaw), HasTarget = true, RxAt = Now, Concern = concern };
            _copies[e.Id] = c;
            ReplicaIndex.Add(go, EntityKind.TrafficCar, e.Id, _theirSlot);
            if (!Healthy(e.Id)) { _copyInvisible++; CopyFail("copy created but not visible (active " + go.activeInHierarchy + ", renderers " + rends.Length + ")", e); }
            // no minimap marker on a copy: the original traffic marker (SidewalkNPCDetect.minimapItem, Size 30 only while that car is
            // alerted by THIS PC's player, SidewalkNPCDetect.Update IL_029f..IL_02bc) needs a per-PC discovery a copy cannot have
        }

        static void ShowConcern(TextMesh tm, byte code)
        {
            tm.text = TrafficConcern.Text(code);
            if (code == TrafficConcern.Green) tm.color = Color.green; else if (code == TrafficConcern.Yellow) tm.color = Color.yellow; else if (code == TrafficConcern.Red) tm.color = Color.red;
        }

        void RemoveCopy(uint id) { Copy c; if (!_copies.TryGetValue(id, out c)) return; _copies.Remove(id); if (c.Go != null) { ReplicaIndex.Remove(c.Go); UnityEngine.Object.Destroy(c.Go); } }
        void ClearCopies() { foreach (var c in _copies.Values) if (c.Go != null) { ReplicaIndex.Remove(c.Go); UnityEngine.Object.Destroy(c.Go); } _copies.Clear(); }

        internal const string CopyPrefix = "TS2MP traffic copy";

        // ---- diagnostics ----
        int HealthyCount() { int n = 0; foreach (var kv in _copies) if (Healthy(kv.Key)) n++; return n; }

        // F10 / SELFTEST: actual Unity objects - every announced car of the teammate is a visible copy (or taken over here) and
        // this PC's own fleet is not doubled (fixed fleet while the authority's player is here: no own car active).
        internal string SelfTest(out bool ok)
        {
            int book = 0, healthy = 0, claimed = 0;
            foreach (var kv in _book.All) { if (kv.Value.Kind != EntityKind.TrafficCar) continue; book++; if (_claimed.Contains(kv.Key)) claimed++; else if (Healthy(kv.Key)) healthy++; }
            int active = 0; var list = _ctrl != null ? _carList(_ctrl) as IList : null;
            if (list != null) foreach (var o in list) { var c = o as Component; if (c != null && c.gameObject.activeInHierarchy) active++; }
            bool doubled = !_pooled && _spawnBlocked && active > 0;
            ok = !_live || (healthy + claimed == book && !doubled);
            return "traffic live " + _live + " " + (_pooled ? "pooled" : "fleet") + " ownActive " + active + (_spawnBlocked ? " (parked/paused)" : "") + " teammateBook " + book + " visibleCopies " + healthy + " takenOver " + claimed + (doubled ? " DOUBLE FLEET" : "");
        }

        internal string Diag()
        {
            int originals = 0, active = 0;
            var list = _ctrl != null ? _carList(_ctrl) as IList : null;
            if (list != null) { originals = list.Count; foreach (var o in list) { var c = o as Component; if (c != null && c.gameObject.activeInHierarchy) active++; } }
            int missing = 0; foreach (var kv in _book.All) { Copy c; if (!_copies.TryGetValue(kv.Key, out c) || c.Go == null) missing++; }
            var s = "ENTITY TrafficCar live " + _live + " region " + Regions.Name(_region) + " controller " + (_ctrl != null) + " " + (_pooled ? "pooled" : "fleet") + " zone " + _shareRadius.ToString("0") + " m " + (_pooled ? "spawning " : "ownFleet ") + (_spawnBlocked ? "PAUSED" : "on") + " teammateHere " + _teammateHere
                + " catalog " + _catalog.Count + " (ctrl " + _catCtrl + " routes " + _catRoutes + " runtime " + _catRuntime + " ambiguous " + _catalog.Ambiguous + ")"
                + " | owner epoch " + _epoch + " originals " + originals + " activeOriginals " + active + " owned " + _ledger.Count + " spawnMsgs " + _ledger.Spawns + " despawnMsgs " + _ledger.Despawns + " lifeSent " + _lifeSent + " refused " + _lifeRefused + " fullSets " + _fullSent
                + " resyncServed " + _resyncServed + " statesSent " + _statesSent + " digestSent " + _digestSent + " gatePooled " + _gatePooled + " suppressedSpawns " + _suppressed + " gateChanges " + _gateChanges + " missedEnable " + _missedEnable + " variantNotCatalogued " + _variantUnknown
                + " parked " + _parked.Count + " (total " + _parkedTotal + ") resumed " + _resumed + " takeovers " + _takeovers + " resumeFailed " + _resumeFailed
                + " impulsesApplied " + _impulsesApplied + " impulsesUnknown " + _impulsesUnknown
                + " | viewer P" + (_hasEpoch ? _theirSlot.ToString() + " epoch " + _theirEpoch : "- epoch -") + " book " + _book.Count + " replicated " + _copies.Count + " visible " + HealthyCount() + " takenOver " + _claimed.Count + " missing " + missing + " spawns " + _book.Spawns + " despawns " + _book.Despawns + " fullSets " + _book.FullSets
                + " dupSpawns " + _book.DuplicateSpawns + " unknownDespawns " + _book.UnknownDespawns + " lifeRecv " + _lifeRecv + " statesRecv " + _statesRecv + " applied " + _statesApplied + " unmapped " + _unmapped + " notOwner " + _notOwner + " epochRefused " + _gate.EpochRefused
                + " stale " + _model.Stale + " malformed " + _malformed + " digestRecv " + _digestRecv + " digestMismatch " + _digestMismatch + " physicalMismatch " + _physMismatch + " resyncAsked " + _resyncAsked
                + " copyFailed " + (_copyFailedVariant + _copyFailedStrip) + " (variant " + _copyFailedVariant + " strip " + _copyFailedStrip + ") invisible " + _copyInvisible + " templates " + _templateCopies + " concernMarks " + _concernSet
                + " audit repairs " + _audit.Repairs + " gaveUp " + _audit.GaveUp + " " + _dev;
            _dev.Reset();
            return s;
        }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            if (_live && _parked.Count > 0 && (_ctrl as UnityEngine.Object) != null) { try { Resume("mod shutdown: own fleet resumed"); } catch { } }
            _spawnBlocked = false;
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

    // W10.4: physical motion of a vehicle / NPC copy. The root carries a kinematic, interpolated rigidbody moved with
    // MovePosition / MoveRotation in the physics step: PhysX then sees a moving kinematic body with a velocity and pushes a
    // dynamic car it touches like a solid moving object (0.37.3 teleported the transform: depenetration without velocity
    // lifted / launched the player's car - "floating after police impacts").
    internal static class CopyMotion
    {
        internal static Rigidbody Prepare(GameObject go)
        {
            var rb = go.GetComponent<Rigidbody>();
            if (rb == null && go.GetComponentInChildren<Collider>(true) == null) return null;   // nothing solid: transform blend
            if (rb == null) rb = go.AddComponent<Rigidbody>();
            rb.isKinematic = true; rb.useGravity = false; rb.interpolation = RigidbodyInterpolation.Interpolate;
            return rb;
        }

        internal static void Place(GameObject go, Rigidbody rb, Vector3 p, float yaw)
        {
            var q = Quaternion.Euler(0f, yaw, 0f);
            go.transform.SetPositionAndRotation(p, q);
            if (rb != null) { rb.position = p; rb.rotation = q; }
        }

        internal static void Step(Rigidbody rb, Vector3 target, float yaw, float dt)
        {
            var p = rb.position; float d = Vector3.Distance(p, target); float k = NpcStateRules.Blend(dt, d);
            if (d > 0.001f) rb.MovePosition(k >= 1f ? target : Vector3.Lerp(p, target, k));
            rb.MoveRotation(Quaternion.Slerp(rb.rotation, Quaternion.Euler(0f, yaw, 0f), k));
        }

        internal static void Blend(Transform t, Vector3 target, float yaw, float dt)
        {
            float d = Vector3.Distance(t.position, target); float k = NpcStateRules.Blend(dt, d);
            if (d > 0.001f) t.position = k >= 1f ? target : Vector3.Lerp(t.position, target, k);
            t.rotation = Quaternion.Slerp(t.rotation, Quaternion.Euler(0f, yaw, 0f), k);
        }
    }

    // W10.4: copy root -> (kind, network id, owner slot), so a collision of this PC's car with a copy can be routed to the
    // owner (HitRouter). Main thread only.
    internal static class ReplicaIndex
    {
        internal struct Ref { public EntityKind Kind; public uint Id; public byte Owner; }
        static readonly Dictionary<int, Ref> _byRoot = new Dictionary<int, Ref>();
        internal static void Add(GameObject root, EntityKind kind, uint id, byte owner) { if (root != null) _byRoot[root.GetInstanceID()] = new Ref { Kind = kind, Id = id, Owner = owner }; }
        internal static void Remove(GameObject root) { if (root != null) _byRoot.Remove(root.GetInstanceID()); }
        internal static bool TryFind(Transform hit, out Ref r)
        {
            r = default(Ref);
            for (var t = hit; t != null; t = t.parent) if (_byRoot.TryGetValue(t.gameObject.GetInstanceID(), out r)) return true;
            return false;
        }
        internal static int Count { get { return _byRoot.Count; } }
    }
}
