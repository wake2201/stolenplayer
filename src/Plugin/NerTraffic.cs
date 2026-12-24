// W11 NER adapter: street traffic (TurnTheGameOn.SimpleTrafficSystem) with its drivers. Every car is an ORIGINAL car of this PC.
// Original facts (Cecil, 1.27c): AITrafficController.Instance drives every registered car from native lists (Set_IsDrivingArray
//   IL_0000..: motor / brake / steer; Set_CanProcess) in FixedUpdate jobs. Route fleets: AITrafficWaypointRoute.Start IL_0023 ->
//   SpawnTrafficVehicles instantiates spawnTrafficVehicles[] in array order and RegisterCar(route) (sets assignedIndex, startRoute,
//   rb) - MadisonSt 4 cars, usePooling off (0.37.4 / 0.37.6 logs). Pooled controllers (usePooling): SpawnTraffic ->
//   GetCarFromPool(route) (isDisabledNL false, rigidbody non-kinematic, EnableCar(index, route) -> StartDriving, trafficPool.RemoveAt)
//   around the local player; MoveCarToPool(index) returns a car. The driver is a SidewalkAI (isCar, carScript) child that stops /
//   restarts its car (IL_0a06..IL_0a97), plays its anger and switches car_lights; StopDriving with goToStartOnStop teleports the car
//   to its route start (IL_0000..IL_00a3), so the observer stops a car through the controller (Set_IsDrivingArray / Set_CanProcess).
// Simulator: the original controller drives; pose (yaw interpolated, pitch / roll in Clip), speed, lights go out in the NER stream.
// Observer: the same original car (route fleet: same route + rank; pooled: a car of the same prefab from this PC's OWN pool,
//   taken the way GetCarFromPool takes one) stopped through the controller, rigidbody kinematic, moved by MovePosition /
//   MoveRotation in the physics step (solid for this PC's player and car); its driver's decision code is gated (NerPedestrians).
//   This PC's pooled spawning is skipped while it observes the region; the controller cannot pool an observed car.
// Takeover: the car continues from the record's pose with the original controller (route to the nearest waypoint ahead with the
//   setters of AITrafficCar.ChangeToRouteWaypoint IL_000b..IL_00a7, isDriving / canProcess on, velocity = recorded speed).
// Impacts: this PC's driven car hitting an observed car (CarController.OnCollisionEnter, driver PC only IL_0001, >= 7 m/s IL_007a)
//   -> Impulse action; the simulator applies the finite-mass share once to the ORIGINAL rigidbody and plays the driver's original
//   PlayAngry. The driver's concern marker (SidewalkNPCDetect) keeps running on both PCs: it perceives only that PC's own player and
//   calls the police on that player alone (per-player perception, no shared state).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class NerTraffic : NerAdapter
    {
        static NerTraffic _inst;
        static readonly HashSet<int> _drivers = new HashSet<int>();
        internal static bool DriverObserved(object o) { var u = o as UnityEngine.Object; return _drivers.Count != 0 && (object)u != null && _drivers.Contains(u.GetInstanceID()); }

        sealed class X
        {
            public Rigidbody Rb; public bool KinWas, Gated; public Component Driver; public GameObject Lights; public int Index = -1; public bool Pooled; public ushort Variant;
            public Vector3 P; public Quaternion R; public bool HasTarget; public double LastImpulse;
            // NPCQA2: original wheel meshes (observer roll / steer) and the driver's marker key (observer, written on change)
            public Component Car; public TWheel[] Wheels; public bool WheelsBound; public Vector3 WheelLast; public bool WheelHasPos; public float Steer, SteerTarget; public int MarkKey = -1;
        }
        struct Wp { public Vector3 Pos, Dir; public object Settings; }
        sealed class TWheel { public Transform T; public WheelCollider Col; public Quaternion RestRel; public Vector3 AxleL, UpL; public float Radius, Spin; public bool Front; }

        Harmony _h;
        Type _ctrlT, _carT, _routeT, _swT; FieldInfo _instF, _isDisabledF;
        Func<object, object> _carList, _carRoutes, _pool, _rbList, _startRoute, _routeWps, _poolPrefab; Func<object, bool> _usePooling, _isCar, _sitting; Func<object, int> _assigned, _poolIndex;
        Func<object, GameObject> _carLights; Action<object> _playAngry;
        Func<object, object> _wheelsOf, _drvSprite, _drvGm, _gmEx, _gmQ; Func<object, Transform> _wMesh; Func<object, WheelCollider> _wCol; Func<object, float> _drvPeace; bool _wheelOk, _markOk; long _wheelFrames, _marks;   // NPCQA2
        MethodInfo _setDriving, _setProcess, _enableCar, _moveToPool, _mSpeed, _mCount, _mRoute, _mInfo, _mProgress, _mIndex, _mPos;
        FieldInfo _wpSettingsF, _infoTransformF, _infoWaypointF, _setRouteF, _setIdxF, _setWpF, _setSpeedF, _routeInfoF;
        object _ctrl; bool _pooled; uint _serial; static bool _own;   // _own: this adapter calls an original pool method itself
        readonly Dictionary<int, NerEntity> _byIid = new Dictionary<int, NerEntity>();     // car instance id
        readonly Dictionary<int, NerEntity> _byBody = new Dictionary<int, NerEntity>();    // rigidbody game object instance id (impacts)
        readonly List<NerEntity> _mine = new List<NerEntity>(32);
        readonly Dictionary<object, uint> _rank = new Dictionary<object, uint>();
        readonly List<Wp> _wps = new List<Wp>(256); bool _wpsBuilt;
        long _registered, _fleet, _pooledCars, _spawnsSkipped, _poolRefused, _spawnedFromPool, _poolMissing, _despawned, _takeovers, _routed, _impulsesSent, _impulsesApplied, _gated, _released, _strays;
        static double Now { get { return Time.realtimeSinceStartup; } }

        public override string Name { get { return "traffic"; } }
        public override NerKind[] Kinds { get { return new[] { NerKind.TrafficCar }; } }

        public NerTraffic()
        {
            const string ns = "TurnTheGameOn.SimpleTrafficSystem.";
            _ctrlT = AccessTools.TypeByName(ns + "AITrafficController"); _carT = AccessTools.TypeByName(ns + "AITrafficCar"); _routeT = AccessTools.TypeByName(ns + "AITrafficWaypointRoute");
            _swT = AccessTools.TypeByName("SidewalkAI"); var poolT = AccessTools.TypeByName(ns + "AITrafficPoolEntry");
            if (_ctrlT == null || _carT == null || _routeT == null || _swT == null || poolT == null) throw new Exception("traffic types not found");
            _instF = AccessTools.Field(_ctrlT, "Instance"); _isDisabledF = AccessTools.Field(_ctrlT, "isDisabledNL");
            _carList = Fast.Getter<object>(_ctrlT, "carList"); _carRoutes = Fast.Getter<object>(_ctrlT, "carRouteList"); _pool = Fast.Getter<object>(_ctrlT, "trafficPool"); _rbList = Fast.Getter<object>(_ctrlT, "rigidbodyList");
            _usePooling = Fast.Getter<bool>(_ctrlT, "usePooling");
            _startRoute = Fast.Getter<object>(_carT, "startRoute"); _assigned = Fast.Getter<int>(_carT, "<assignedIndex>k__BackingField");
            _routeWps = Fast.Getter<object>(_routeT, "waypointDataList"); _routeInfoF = AccessTools.Field(_routeT, "routeInfo");
            _poolIndex = Fast.Getter<int>(poolT, "assignedIndex"); _poolPrefab = Fast.Getter<object>(poolT, "trafficPrefab");
            _isCar = Fast.Getter<bool>(_swT, "isCar"); _carLights = Fast.Getter<GameObject>(_swT, "car_lights"); _playAngry = Fast.Call0(_swT, "PlayAngry");
            // NPCQA2 (optional): wheel meshes of the car, the driver's peace / original marker sprite (SidewalkAI.Update IL_00ae / IL_0e5f)
            _wheelsOf = Fast.Getter<object>(_carT, "_wheels"); var wT = AccessTools.TypeByName(ns + "AITrafficCarWheels");
            if (wT != null) { _wMesh = Fast.Getter<Transform>(wT, "meshTransform"); _wCol = Fast.Getter<WheelCollider>(wT, "collider"); }
            _drvPeace = Fast.Getter<float>(_swT, "peace_amount"); _drvSprite = Fast.Getter<object>(_swT, "exclamation_sprite"); _drvGm = Fast.Getter<object>(_swT, "GM");
            var gmT = AccessTools.TypeByName("GameManager"); if (gmT != null) { _gmEx = Fast.Getter<object>(gmT, "exclamationIcon"); _gmQ = Fast.Getter<object>(gmT, "exclamationQuestion"); }
            _wheelOk = _wheelsOf != null && _wMesh != null && _wCol != null; _markOk = _drvPeace != null && _drvSprite != null && _drvGm != null && _gmEx != null && _gmQ != null;
            _setDriving = AccessTools.Method(_ctrlT, "Set_IsDrivingArray", new[] { typeof(int), typeof(bool) }); _setProcess = AccessTools.Method(_ctrlT, "Set_CanProcess", new[] { typeof(int), typeof(bool) });
            _enableCar = AccessTools.Method(_ctrlT, "EnableCar", new[] { typeof(int), _routeT }); _moveToPool = AccessTools.Method(_ctrlT, "MoveCarToPool", new[] { typeof(int) });
            if (_instF == null || _carList == null || _carRoutes == null || _pool == null || _rbList == null || _usePooling == null || _startRoute == null || _assigned == null || _routeWps == null || _routeInfoF == null
                || _poolIndex == null || _poolPrefab == null || _isCar == null || _carLights == null || _playAngry == null || _setDriving == null || _setProcess == null || _enableCar == null || _moveToPool == null || _isDisabledF == null)
                throw new Exception("original traffic members incomplete");
            BindResume();
            _h = new Harmony("com.ts2mp.multiplayer.w11traffic");
            try
            {
                // the three verified callers of GetCarFromPool (SpawnTraffic IL_01b5, SpawnRandomFromPool.Update IL_0055, SpawnTypeFromPool.Update IL_005b)
                var spawnPx = new HarmonyMethod(AccessTools.Method(typeof(NerTraffic), "SpawnPrefix"));
                foreach (var tm in new[] { new[] { ns + "AITrafficController", "SpawnTraffic" }, new[] { ns + "SpawnRandomFromPool", "Update" }, new[] { ns + "SpawnTypeFromPool", "Update" } })
                {
                    var tt = AccessTools.TypeByName(tm[0]); var mm = tt != null ? AccessTools.Method(tt, tm[1], Type.EmptyTypes) : null;
                    if (mm != null) _h.Patch(mm, spawnPx);
                }
                var fleet = AccessTools.Method(_routeT, "SpawnTrafficVehicles", Type.EmptyTypes);   // W11.2 (D7): the same route car is the same model on both PCs
                if (fleet != null) _h.Patch(fleet, new HarmonyMethod(AccessTools.Method(typeof(NerTraffic), "FleetPrefix")), finalizer: new HarmonyMethod(AccessTools.Method(typeof(NerTraffic), "FleetFinalizer")));
                else throw new Exception("AITrafficWaypointRoute.SpawnTrafficVehicles not found");
                _h.Patch(_enableCar, postfix: new HarmonyMethod(AccessTools.Method(typeof(NerTraffic), "EnablePostfix")));
                _h.Patch(_moveToPool, new HarmonyMethod(AccessTools.Method(typeof(NerTraffic), "PoolPrefix")));
                var cc = AccessTools.TypeByName("CarController");
                var hit = cc != null ? AccessTools.Method(cc, "OnCollisionEnter", new[] { typeof(Collision) }) : null; _sitting = cc != null ? Fast.Getter<bool>(cc, "is_sitting_inside") : null;
                if (hit != null && _sitting != null) _h.Patch(hit, postfix: new HarmonyMethod(AccessTools.Method(typeof(NerTraffic), "CollisionPostfix")));
                _inst = this;
            }
            catch { _h.UnpatchSelf(); _h = null; throw; }
        }

        // Setters of AITrafficCar.ChangeToRouteWaypoint IL_000b..IL_00a7 (its first call, the waypoint's UnityEvent, is left out: the
        // car has not reached that waypoint).
        void BindResume()
        {
            const string ns = "TurnTheGameOn.SimpleTrafficSystem.";
            var wpT = AccessTools.TypeByName(ns + "AITrafficWaypoint"); var infoT = AccessTools.TypeByName(ns + "CarAIWaypointInfo"); var setT = AccessTools.TypeByName(ns + "AITrafficWaypointSettings");
            if (wpT != null) _wpSettingsF = AccessTools.Field(wpT, "onReachWaypointSettings");
            if (infoT != null) { _infoTransformF = AccessTools.Field(infoT, "_transform"); _infoWaypointF = AccessTools.Field(infoT, "_waypoint"); }
            if (setT != null) { _setRouteF = AccessTools.Field(setT, "parentRoute"); _setIdxF = AccessTools.Field(setT, "waypointIndexnumber"); _setWpF = AccessTools.Field(setT, "waypoint"); _setSpeedF = AccessTools.Field(setT, "speedLimit"); }
            _mSpeed = AccessTools.Method(_ctrlT, "Set_SpeedLimitArray"); _mCount = AccessTools.Method(_ctrlT, "Set_WaypointDataListCountArray"); _mRoute = AccessTools.Method(_ctrlT, "Set_WaypointRoute");
            _mInfo = AccessTools.Method(_ctrlT, "Set_RouteInfo"); _mProgress = AccessTools.Method(_ctrlT, "Set_RouteProgressArray"); _mIndex = AccessTools.Method(_ctrlT, "Set_CurrentRoutePointIndexArray"); _mPos = AccessTools.Method(_ctrlT, "Set_RoutePointPositionArray");
            if (_wpSettingsF == null || _infoTransformF == null || _infoWaypointF == null || _setRouteF == null || _setIdxF == null || _setWpF == null || _setSpeedF == null
                || _mSpeed == null || _mCount == null || _mRoute == null || _mInfo == null || _mProgress == null || _mIndex == null) _mPos = null;   // incomplete: a taken-over car keeps its own route point
        }

        object Ctrl() { var c = _instF.GetValue(null); var u = c as UnityEngine.Object; return (object)u != null && u != null ? c : null; }
        bool ObservesRegion { get { return W != null && W.Role == NerRole.Observer; } }

        // ---- original hooks ----
        static bool SpawnPrefix()
        {
            var s = _inst; if (s == null || _own || !s.ObservesRegion) return true;
            s._spawnsSkipped++; return false;   // the simulator's pooled traffic is shown here; this PC spawns none of its own
        }

        static void EnablePostfix(object __instance, int __0)
        {
            var s = _inst; if (s == null || _own) return;
            try { s.OnEnabled(__instance, __0); } catch (Exception ex) { s.W.Log.Warn("NER traffic EnableCar hook: " + ex.Message); }
        }

        static bool PoolPrefix(object __instance, int __0)
        {
            var s = _inst; if (s == null || _own) return true;
            try { return s.OnPool(__instance, __0); } catch (Exception ex) { s.W.Log.Warn("NER traffic MoveCarToPool hook: " + ex.Message); return true; }
        }

        Component CarAt(object ctrl, int index) { var list = _carList(ctrl) as IList; return list != null && index >= 0 && index < list.Count ? list[index] as Component : null; }

        void OnEnabled(object ctrl, int index)
        {
            if (W.Region == Regions.None || !_usePooling(ctrl)) return;
            var car = CarAt(ctrl, index); if (car == null) return;
            NerEntity old; if (_byIid.TryGetValue(car.GetInstanceID(), out old)) Drop(old, true);   // a pooled car's new life
            RegisterPooled(ctrl, car);
        }

        bool OnPool(object ctrl, int index)
        {
            var car = CarAt(ctrl, index); if (car == null) return true;
            NerEntity e; if (!_byIid.TryGetValue(car.GetInstanceID(), out e)) return true;
            if (e.Observed) { _poolRefused++; return false; }   // the simulator's car: the local controller (distance to THIS player) does not pool it
            Drop(e, true); _despawned++;
            return true;
        }

        // ---- scan / registry ----
        public override void LeaveRegion()
        {
            _byIid.Clear(); _drivers.Clear(); _mine.Clear(); _byBody.Clear(); _wpsBuilt = false; _wps.Clear(); _rank.Clear();
        }

        public override void Scan(int region, double now)
        {
            var ctrl = Ctrl(); if (ctrl == null) return;
            if (!ReferenceEquals(ctrl, _ctrl)) { _ctrl = ctrl; _wpsBuilt = false; _wps.Clear(); _rank.Clear(); }
            _pooled = _usePooling(ctrl);
            var list = _carList(ctrl) as IList; if (list == null) return;
            bool ranked = false;   // 0.1.10: route paths are hashed only for a scan that finds an unregistered car (registered cars keep their id)
            for (int i = 0; i < list.Count; i++)
            {
                var car = list[i] as Component; if (car == null) continue;
                NerEntity e; if (_byIid.TryGetValue(car.GetInstanceID(), out e) && e.Alive) continue;
                if (_pooled)
                {
                    if (!car.gameObject.activeSelf) continue;
                    if (ObservesRegion) { Own(() => _moveToPool.Invoke(ctrl, new object[] { _assigned(car) })); _strays++; continue; }   // left over from this PC's own simulation
                    RegisterPooled(ctrl, car);
                    continue;
                }
                if (!ranked) { Ranks(list); ranked = true; }
                uint fid; if (!_rank.TryGetValue(car, out fid) || fid == 0) continue;
                e = W.Register(this, NerKind.TrafficCar, fid, car);
                if (e != null) { Bind(e, car, false, i); _fleet++; }
            }
        }

        // Fleet id of each car (W11.1: NerTrafficRules.Assign - rank among the cars with the same route KEY, by full route hash then
        // assignedIndex = the order SpawnTrafficVehicles registered them; 0.38.0 ranked per route object, so two routes sharing a key could get one id).
        readonly List<Component> _fc = new List<Component>(); readonly List<uint> _fh = new List<uint>(); readonly List<int> _fa = new List<int>();
        void Ranks(IList list)
        {
            _rank.Clear(); _fc.Clear(); _fh.Clear(); _fa.Clear();
            foreach (var o in list) { var car = o as Component; if (car == null) continue; var r = _startRoute(car) as Component; if (r == null) continue; _fc.Add(car); _fh.Add(NerPaths.Hash(r.transform)); _fa.Add(_assigned(car)); }
            var ids = new uint[_fc.Count]; NerTrafficRules.Assign(_fh, _fa, ids);
            for (int k = 0; k < ids.Length; k++) _rank[_fc[k]] = ids[k];
        }

        void RegisterPooled(object ctrl, Component car)
        {
            if (ObservesRegion || W.Me == 0) return;
            var e = W.Register(this, NerKind.TrafficCar, NerKinds.DynamicId(W.Me, ++_serial), car);
            if (e == null) return;
            Bind(e, car, true, _assigned(car)); _pooledCars++;
            if (e.Local) W.Emit(e, NerEventKind.Spawn, 0, 0f, car.transform.position, W.RecordOf(e));
        }

        void Bind(NerEntity e, Component car, bool pooled, int index)
        {
            var x = e.Ext as X;
            if (x == null)
            {
                x = new X { Rb = car.GetComponent<Rigidbody>(), Pooled = pooled, Index = index, Variant = VariantOf(car), Car = car };
                foreach (var sw in car.GetComponentsInChildren(_swT, true)) { bool d; try { d = _isCar(sw); } catch { d = false; } if (d) { x.Driver = sw; x.Lights = _carLights(sw); break; } }
                e.Ext = x;
            }
            _byIid[car.GetInstanceID()] = e; if (x.Rb != null) _byBody[x.Rb.gameObject.GetInstanceID()] = e;
            if (!_mine.Contains(e)) _mine.Add(e);
            if (e.Observed)
            {
                Gate(e, x, true);
                if (e.HasState) Apply(e, e.Rx, default(NerDecision), true);
            }
            _registered++;
        }

        static ushort VariantOf(Component car)
        {
            string n = car.gameObject.name; int k = n.IndexOf("(Clone)", StringComparison.Ordinal); if (k >= 0) n = n.Substring(0, k);
            uint h = NerHash.Of(n.Trim()); return (ushort)((h >> 16) ^ (h & 0xFFFF));
        }

        void Drop(NerEntity e, bool despawnEvent)
        {
            if (e.Local && despawnEvent) W.Emit(e, NerEventKind.Despawn, 0, 0f, e.T != null ? e.T.position : Vector3.zero);
            Forget(e); W.Unregister(e);
        }

        void Forget(NerEntity e)
        {
            var x = e.Ext as X;
            if (e.Iid != 0) _byIid.Remove(e.Iid);
            if (x != null && x.Rb != null) _byBody.Remove(x.Rb.gameObject.GetInstanceID());
            if (x != null && x.Driver != null) _drivers.Remove(x.Driver.GetInstanceID());
            _mine.Remove(e);
        }


        // ---- W11.2 (D7) fleet model identity ----
        // AITrafficWaypointRoute.SpawnTrafficVehicles IL_001d..IL_004d picks each fleet car's prefab with Random.Range(0,
        // AITrafficController.trafficPrefabs.Length) (and IL_009a its spawn point): independently on each PC, so the same route car
        // (same fleet id) could be another model with another collider on the other PC. The original method now runs with Unity's
        // random generator seeded from the route's scene path (NerPaths.Hash, identical on both PCs; NerTrafficRules.FleetSeed), so
        // both PCs pick the same prefabs and spawn points from their identical prefab arrays in the original code; the global
        // random state is restored afterwards (nothing else in the game changes its sequence). Installed only with a session
        // (NerWorld exists): single player keeps the original randomness.
        static long _fleetSeeded; long _modelMismatch; readonly HashSet<ulong> _mismatchKeys = new HashSet<ulong>();
        static void FleetPrefix(object __instance, out UnityEngine.Random.State __state)
        {
            __state = UnityEngine.Random.state;
            var c = __instance as Component; if (c == null) return;
            UnityEngine.Random.InitState(NerTrafficRules.FleetSeed(NerPaths.Hash(c.transform)));
            _fleetSeeded++;
        }
        static void FleetFinalizer(UnityEngine.Random.State __state) { UnityEngine.Random.state = __state; }
        static X Xof(NerEntity e) { return e.Ext as X; }
        public override uint Variant(NerEntity e) { var x = Xof(e); return x != null ? x.Variant : 0u; }

        // ---- simulator ----
        public override bool Read(NerEntity e, out NerState s)
        {
            s = default(NerState);
            var x = Xof(e); if (x == null) return false;
            var t = e.T; var p = t.position; var a = t.eulerAngles;
            float speed = x.Rb != null ? x.Rb.velocity.magnitude : 0f;
            ushort f = 0; if (e.Go.activeInHierarchy) f |= NerFlags.Active; if (speed > 0.5f) f |= NerFlags.Moving;
            ushort aux = 0; if (x.Lights != null && x.Lights.activeSelf) aux |= NerTrafficBits.AuxLights; if (x.Pooled) aux |= NerTrafficBits.AuxPooled; if (speed > 0.5f) aux |= NerTrafficBits.AuxDriving;
            aux = NerTrafficBits.PackSteer(aux, SimSteer(x));   // NPCQA2
            byte peace = 255; if (_markOk && x.Driver != null) { try { peace = NerConvert.Peace(_drvPeace(x.Driver)); } catch { } }
            s = new NerState { Kind = e.Kind, Id = NerKinds.IdOf(e.Key), Flags = f, X = p.x, Y = p.y, Z = p.z, Yaw = NerInterp.PackYaw(a.y), Clip = NerTrafficRules.PackTilt(a.x, a.z), ClipTime = NerTrafficRules.Speed(speed), Aux = aux, Peace = peace };
            return true;
        }

        public override void SetObserved(NerEntity e, bool observed)
        {
            var x = Xof(e); if (x == null) return;
            Gate(e, x, observed);
            if (!observed) Resume(e, x);
        }

        void Gate(NerEntity e, X x, bool on)
        {
            var ctrl = _ctrl ?? Ctrl();
            if (on)
            {
                if (x.Driver != null) _drivers.Add(x.Driver.GetInstanceID());
                if (!x.Gated && x.Rb != null) x.KinWas = x.Rb.isKinematic;
                x.Gated = true;
                if (x.Rb != null) { if (!x.Rb.isKinematic) { x.Rb.velocity = Vector3.zero; x.Rb.angularVelocity = Vector3.zero; } x.Rb.isKinematic = true; x.Rb.interpolation = RigidbodyInterpolation.Interpolate; }
                if (ctrl != null && x.Index >= 0) { _setDriving.Invoke(ctrl, new object[] { x.Index, false }); _setProcess.Invoke(ctrl, new object[] { x.Index, false }); }
                x.HasTarget = false; _gated++;
                return;
            }
            if (x.Driver != null) _drivers.Remove(x.Driver.GetInstanceID());
            if (x.Gated && x.Rb != null) x.Rb.isKinematic = x.KinWas;
            x.Gated = false; _released++;
        }

        // The original controller continues this car: processing + driving on, routed to the nearest waypoint ahead, at the record's speed.
        void Resume(NerEntity e, X x)
        {
            var ctrl = _ctrl ?? Ctrl(); if (ctrl == null || x.Index < 0 || !e.Go.activeInHierarchy) return;
            if (RouteFrom(ctrl, x.Index, e.T)) _routed++;
            _setProcess.Invoke(ctrl, new object[] { x.Index, true }); _setDriving.Invoke(ctrl, new object[] { x.Index, true });
            if (x.Rb != null && e.HasState) x.Rb.velocity = e.T.forward * NerTrafficRules.Speed(e.Rx.ClipTime);
        }

        public override void TakeOver(NerEntity e, NerRecord rec)
        {
            var x = Xof(e); if (x == null) return;
            var s = rec.State; var pos = new Vector3(s.X, s.Y, s.Z); var rot = Rot(s);
            e.T.SetPositionAndRotation(pos, rot); if (x.Rb != null) { x.Rb.position = pos; x.Rb.rotation = rot; }
            e.Rx = s; e.HasState = true; _takeovers++;
        }

        static Quaternion Rot(NerState s) { return Quaternion.Euler(NerTrafficRules.Pitch(s.Clip), NerInterp.UnpackYaw(s.Yaw), NerTrafficRules.Roll(s.Clip)); }

        bool RouteFrom(object ctrl, int index, Transform t)
        {
            if (_mPos == null) return false;
            if (!_wpsBuilt) BuildWaypoints();
            Wp w; if (!NearestAhead(t.position, t.forward, out w)) return false;
            var route = _setRouteF.GetValue(w.Settings); var wp = _setWpF.GetValue(w.Settings); int idx = (int)_setIdxF.GetValue(w.Settings); float speed = (float)_setSpeedF.GetValue(w.Settings);
            if (route == null || wp == null) return false;
            _mRoute.Invoke(ctrl, new object[] { index, route });
            _mInfo.Invoke(ctrl, new object[] { index, _routeInfoF.GetValue(route) });
            _mSpeed.Invoke(ctrl, new object[] { index, speed });
            _mCount.Invoke(ctrl, new object[] { index });
            _mProgress.Invoke(ctrl, new object[] { index, (float)(idx - 1) });
            _mIndex.Invoke(ctrl, new object[] { index, idx, wp });
            _mPos.Invoke(ctrl, new object[] { index });
            return true;
        }

        void BuildWaypoints()
        {
            _wpsBuilt = true; _wps.Clear();
            foreach (var r in UnityEngine.Object.FindObjectsOfType(_routeT))
            {
                var list = _routeWps(r) as IList; if (list == null) continue;
                int first = _wps.Count; Vector3 prev = Vector3.zero; bool hasPrev = false;
                for (int i = 0; i < list.Count; i++)
                {
                    var info = list[i]; var tr = _infoTransformF.GetValue(info) as Transform; var wp = _infoWaypointF.GetValue(info) as Component;
                    if (tr == null || wp == null) { hasPrev = false; continue; }
                    var p = tr.position;
                    if (hasPrev && _wps.Count > first) { var w = _wps[_wps.Count - 1]; w.Dir = (p - prev).normalized; _wps[_wps.Count - 1] = w; }
                    _wps.Add(new Wp { Pos = p, Dir = Vector3.zero, Settings = _wpSettingsF.GetValue(wp) }); prev = p; hasPrev = true;
                }
                if (_wps.Count > first + 1) { var last = _wps[_wps.Count - 1]; last.Dir = _wps[_wps.Count - 2].Dir; _wps[_wps.Count - 1] = last; }
            }
        }

        // nearest waypoint AHEAD of a pose (in front of the car, segment running the same way), within 40 m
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

        // ---- observer ----
        public override void Apply(NerEntity e, NerState s, NerDecision d, bool first)
        {
            var x = Xof(e); if (x == null) return;
            if (x.Lights != null) { bool on = (s.Aux & NerTrafficBits.AuxLights) != 0; if (x.Lights.activeSelf != on) x.Lights.SetActive(on); }
            if (_markOk && x.Driver != null) DriverMarker(x, s.Peace);   // NPCQA2
            x.SteerTarget = NerTrafficBits.Steer(s.Aux);
            if (!first) return;
            NerRecord rec; if (!x.Pooled && W.TryRecord(e.Key, out rec) && rec.Variant != 0 && rec.Variant != x.Variant && _mismatchKeys.Add(e.Key)) { _modelMismatch++; W.Log.Warn("NER traffic: fleet car " + e + " is model " + x.Variant.ToString("X4") + " here but " + rec.Variant.ToString("X4") + " on the simulating PC (route spawned before the seeded roll; pose and collisions follow the simulator)"); }
            var pos = new Vector3(s.X, s.Y, s.Z); var rot = Rot(s);
            e.T.SetPositionAndRotation(pos, rot); if (x.Rb != null) { x.Rb.position = pos; x.Rb.rotation = rot; }
            x.P = pos; x.R = rot; x.HasTarget = true;
        }

        public override void Present(NerEntity e, Vector3 pos, float yawDeg, float dt)
        {
            var x = Xof(e); if (x == null) return;
            x.P = pos; x.R = Quaternion.Euler(NerTrafficRules.Pitch(e.Rx.Clip), yawDeg, NerTrafficRules.Roll(e.Rx.Clip)); x.HasTarget = true;
            if (x.Rb == null) e.T.SetPositionAndRotation(x.P, x.R);
            if (_wheelOk) WheelFrame(x, dt);   // NPCQA2
        }

        // ---- NPCQA2: observer wheels and driver marker ----
        // AITrafficCarWheelJob.Execute IL_0000..IL_000c places a car's wheel meshes only while its canProcess is on; the observer
        // turns it off (the controller must not drive the car) and the kinematic body gives the WheelColliders no rotation, so in
        // alpha.2 the wheels stood still on the observing PC. Same mirror as the observed player car (VehicleSync.WheelFrame):
        // roll from the forward distance the shown car travelled, front wheels steered to the simulator's collider angle.
        void BindWheels(X x)
        {
            x.WheelsBound = true;
            if (!_wheelOk || x.Car == null) return;
            var list = new List<TWheel>(4);
            try
            {
                var arr = _wheelsOf(x.Car) as IList; if (arr == null) return;
                var car = x.Car.transform; var inv = Quaternion.Inverse(car.rotation);
                foreach (var w in arr)
                {
                    if (w == null) continue;
                    var t = _wMesh(w); var col = _wCol(w); if (t == null || col == null) continue;
                    var ct = col.transform;
                    list.Add(new TWheel { T = t, Col = col, RestRel = inv * t.rotation, AxleL = inv * ct.right, UpL = inv * ct.up, Radius = Mathf.Max(0.05f, col.radius * Mathf.Abs(ct.lossyScale.y)), Front = car.InverseTransformPoint(ct.position).z > 0f });
                }
            }
            catch { list.Clear(); }
            x.Wheels = list.Count > 0 ? list.ToArray() : null;
        }

        // the simulator's steer: the angle the controller gave the steering (front) WheelColliders (FixedUpdate IL_0d60 / IL_0e0f)
        float SimSteer(X x)
        {
            if (!x.WheelsBound) BindWheels(x);
            var ws = x.Wheels; if (ws == null) return 0f;
            float best = 0f;
            for (int i = 0; i < ws.Length; i++) { var c = ws[i].Col; if (c == null) continue; float a = c.steerAngle; if (Mathf.Abs(a) > Mathf.Abs(best)) best = a; }
            return best;
        }

        void WheelFrame(X x, float dt)
        {
            if (!x.WheelsBound) BindWheels(x);
            var ws = x.Wheels; if (ws == null) return;
            var rot = x.R; float d = x.WheelHasPos ? Vector3.Dot(x.P - x.WheelLast, rot * Vector3.forward) : 0f;
            x.WheelLast = x.P; x.WheelHasPos = true;
            x.Steer = NerWheelRules.SteerToward(x.Steer, x.SteerTarget, dt);
            for (int i = 0; i < ws.Length; i++)
            {
                var w = ws[i]; if (w.T == null) continue;
                w.Spin = NerWheelRules.Roll(w.Spin, d, w.Radius);
                w.T.rotation = rot * (Quaternion.AngleAxis(w.Front ? x.Steer : 0f, w.UpL) * Quaternion.AngleAxis(w.Spin, w.AxleL) * w.RestRel);
            }
            _wheelFrames++;
        }

        // The driver's SidewalkAI.Update is gated on the observer (NerPedestrians), so its marker block (IL_00ae icon: exclamation
        // below 140 peace, question mark otherwise; IL_0e5f..IL_0eae sprite on with colour (204, peace, 0) below 250, off above) never
        // ran and the sprite kept whatever state it had - in alpha.2 every observed traffic driver showed a permanent "!". The same
        // original rule (NerPedestrianRules.Marker) on the simulator's driver peace, written only when it changes.
        void DriverMarker(X x, byte peace)
        {
            var m = NerPedestrianRules.Marker(peace);
            if (m.Key == x.MarkKey) return;
            x.MarkKey = m.Key;
            try
            {
                var o = x.Driver; var sr = _drvSprite(o) as SpriteRenderer; if (sr == null) return;
                var gm = _drvGm(o); var icon = gm != null ? (m.Alert ? _gmEx(gm) : _gmQ(gm)) as Sprite : null; if (icon != null && sr.sprite != icon) sr.sprite = icon;
                sr.enabled = m.SpriteOn; if (m.SpriteOn) sr.color = new Color32(204, m.Green, 0, 255);
                _marks++;
            }
            catch { }
        }

        public override void FixedFrame(float dt)
        {
            for (int i = 0; i < _mine.Count; i++)
            {
                var e = _mine[i]; var x = Xof(e);
                if (!e.Observed || x == null || !x.HasTarget || x.Rb == null || !e.Alive) continue;
                if ((x.Rb.position - x.P).sqrMagnitude > NerPresentation.SnapDistance * NerPresentation.SnapDistance) { x.Rb.position = x.P; x.Rb.rotation = x.R; continue; }
                x.Rb.MovePosition(x.P); x.Rb.MoveRotation(x.R);
            }
        }

        // ---- dynamic (pooled) cars of the simulator: a car of the same prefab from this PC's own pool ----
        public override NerEntity Spawn(NerRecord rec, byte owner)
        {
            uint id = rec.State.Id; if (NerTrafficRules.IsFleetId(id)) return null;   // route fleet: bound by the scan
            var ctrl = Ctrl(); if (ctrl == null || !_usePooling(ctrl)) { _poolMissing++; return null; }
            var pool = _pool(ctrl) as IList; var routes = _carRoutes(ctrl) as IList; if (pool == null || routes == null) { _poolMissing++; return null; }
            for (int i = 0; i < pool.Count; i++)
            {
                var entry = pool[i]; int index = _poolIndex(entry);
                var car = CarAt(ctrl, index); if (car == null || car.gameObject.activeSelf || VariantOf(car) != (ushort)rec.Variant) continue;
                object route = index < routes.Count ? routes[index] : null; if (route == null) route = _startRoute(car); if (route == null) continue;
                // original GetCarFromPool IL_0050..IL_00bd for this entry
                var nl = _isDisabledF.GetValue(ctrl); nl.GetType().GetMethod("set_Item").Invoke(nl, new object[] { index, false });
                var rbs = _rbList(ctrl) as IList; var rb = rbs != null && index < rbs.Count ? rbs[index] as Rigidbody : null; if (rb != null) rb.isKinematic = false;
                var s = rec.State; car.transform.SetPositionAndRotation(new Vector3(s.X, s.Y, s.Z), Rot(s));
                Own(() => _enableCar.Invoke(ctrl, new object[] { index, route }));
                pool.RemoveAt(i);
                var e = W.RegisterRemote(this, NerKind.TrafficCar, id, car, owner);
                Bind(e, car, true, index);
                _spawnedFromPool++;
                return e;
            }
            _poolMissing++;
            W.Log.Warn("NER traffic: no free pooled car of variant " + rec.Variant.ToString("X4") + " in this PC's pool for P" + owner + "'s car " + id.ToString("X8") + " (shown after the next spawn of that variant)");
            return null;
        }

        public override void Despawn(NerEntity e)
        {
            var x = Xof(e); var ctrl = _ctrl ?? Ctrl();
            Forget(e);
            if (x != null && x.Pooled && ctrl != null && x.Index >= 0 && e.Go != null && e.Go.activeSelf) { if (x.Rb != null) x.Rb.isKinematic = false; Own(() => _moveToPool.Invoke(ctrl, new object[] { x.Index })); _despawned++; }
        }

        static void Own(Action a) { bool was = _own; _own = true; try { a(); } finally { _own = was; } }

        // ---- impacts ----
        static void CollisionPostfix(object __instance, Collision __0)
        {
            var s = _inst; if (s == null || __0 == null) return;
            try { s.OnCollision(__instance, __0); } catch (Exception ex) { s.W.Log.Warn("NER traffic impact routing failed: " + ex.Message); }
        }

        void OnCollision(object car, Collision c)
        {
            if (_byBody.Count == 0 || !_sitting(car) || c.rigidbody == null) return;
            NerEntity e; if (!_byBody.TryGetValue(c.rigidbody.gameObject.GetInstanceID(), out e) || !e.Observed || !e.HasState) return;
            if (c.relativeVelocity.magnitude < NerTrafficRules.MinImpactSpeed) return;
            var x = Xof(e); double now = Now; if (x == null || now - x.LastImpulse < NerTrafficRules.ImpulseGapSeconds) return;
            x.LastImpulse = now;
            var me = (car as Component) != null ? ((Component)car).GetComponent<Rigidbody>() : null; float mass = me != null ? me.mass : 1000f;
            Vector3 point = c.contactCount > 0 ? c.GetContact(0).point : c.transform.position;
            Vector3 dir = point - (me != null ? me.worldCenterOfMass : point); dir.y = 0f; if (dir.sqrMagnitude < 1e-4f) dir = c.relativeVelocity; dir.Normalize();
            W.SendAction(e, NerActionKind.Impulse, 0, mass, dir * c.impulse.magnitude, 0); _impulsesSent++;
        }

        public override void OnAction(NerEntity e, NerAction a)
        {
            if (a.Kind != NerActionKind.Impulse) return;
            var x = Xof(e); if (x == null || x.Rb == null || x.Rb.isKinematic) return;
            var j = new Vector3(a.X, a.Y, a.Z) * NerTrafficRules.Share(a.F, x.Rb.mass);
            x.Rb.AddForce(j, ForceMode.Impulse); _impulsesApplied++;
            if (x.Driver != null) _playAngry(x.Driver);   // the original driver reaction (anger car prefab once)
        }

        public override int Check(NerEntity e, List<string> problems)
        {
            var x = Xof(e); if (x == null) { problems.Add(e + ": traffic car without bindings"); return 1; }
            if (e.Observed && x.Rb != null && !x.Rb.isKinematic) problems.Add(e + ": observed but its rigidbody is dynamic (two physics simulations)");
            if (e.Observed && x.Driver != null && !_drivers.Contains(x.Driver.GetInstanceID())) problems.Add(e + ": observed but its driver's decision code is not gated");
            return 1;
        }

        public override string Stats
        {
            get
            {
                return "traffic " + _mine.Count + " car(s) (" + (_pooled ? "pooled controller" : "route fleet") + "; fleet " + _fleet + " pooled " + _pooledCars + ", fleet rolls seeded " + _fleetSeeded + ", model mismatches " + _modelMismatch + ") drivers gated " + _drivers.Count + " gates " + _gated + " released " + _released
                    + " spawnsSkipped " + _spawnsSkipped + " poolRefused " + _poolRefused + " fromPool " + _spawnedFromPool + " poolMissing " + _poolMissing + " despawned " + _despawned + " strays " + _strays
                    + " takeovers " + _takeovers + " routed " + _routed + " impulses sent " + _impulsesSent + " applied " + _impulsesApplied + " wheelFrames " + _wheelFrames + " driverMarks " + _marks + (_wheelOk ? "" : " (wheel members missing)") + (_markOk ? "" : " (driver marker members missing)");
            }
        }

        public override void Dispose()
        {
            foreach (var e in _mine.ToArray()) { var x = Xof(e); if (x != null && e.Observed && e.Alive) { Gate(e, x, false); Resume(e, x); } }
            _drivers.Clear(); _mine.Clear(); _byIid.Clear(); _byBody.Clear();
            if (ReferenceEquals(_inst, this)) _inst = null;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
