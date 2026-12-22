// 0.1.8 cooperative theft of the stealable campaign cars, Unity side (facts, rules, record: src/Shared/TheftParts.cs).
//   LockedCarDoor.BeginDrill, PlayerScript.CarAlarmEnable   prefix: the part is reserved on the host before the original minigame starts
//   DrillingCarDoor.QuitDrill, PlayerScript.CarAlarmDisable postfix: the part is free again
//   LockedCarDoor.UnlockDoor, CarAlarm.AlarmDisarmed, SteeringWheel.Unlock_And_Run_Car / _PDA postfix: finished step, committed by the host
//   CarController.TriggerAlarm postfix: the other PC shows the same alarm (lights, sound) without a second NPC alert
// The ignition needs no reservation: it is played on the driver seat, and that seat is already a host-committed lease.
// The other PC runs the same original step (UnlockDoor, AlarmDisarmed) or writes what the original step writes (ignition flags + tag).
// Cost: two integer compares per frame; the cars are read only after a committed change or when a building was (de)activated.
using System;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class TheftSync : IDisposable
    {
        static TheftSync _inst; static bool _applying;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly VehicleSync _veh; readonly bool _host; readonly Harmony _h; readonly bool _ok;
        static Func<object, object> _doorCar, _alarmCar, _wheelCar, _carDoor, _carAlarm, _carWheel, _drillDoor, _mgCar, _gmPs, _psMinigame; static Func<object, bool> _hasAlarm, _cables, _pda, _drilling, _flashing, _caught, _inVehicle, _lockpicking;
        static Func<object, float> _drillStatus; static Func<object, GameObject> _carLight; static Func<object, AudioSource> _carHorn; static Func<object, Transform> _lieDown;
        static Action<object, bool> _setHasAlarm, _setCables, _setPda, _setFlashing; static Action<object> _beginDrill, _unlockDoor, _disarm, _quitDrill, _alarmDisable; static Action<object, Transform> _alarmEnable;
        static Type _drillT;
        TheftBook _book = new TheftBook(); readonly byte[] _seen = new byte[8]; bool _haveSeen; uint _head = uint.MaxValue, _epoch, _rev = uint.MaxValue; int _version = -1;
        sealed class Ask { public uint Id; public int Car; public TheftPart Part; public object Target; public Transform Lie; public Vector3 From; public double At; }
        Ask _ask; int _heldCar = -1; TheftPart _heldPart; long _steps, _shown, _refused;

        public bool Ready { get { return _ok; } }
        static double Now { get { return Time.realtimeSinceStartup; } }
        bool Live { get { return _node.IsConnected && _world.Synced; } }

        public TheftSync(SessionNode node, InstanceLog log, WorldSync world, VehicleSync veh)
        {
            _node = node; _log = log; _world = world; _veh = veh; _host = node.Role == Role.Host; _h = new Harmony("ts2mp.theft");
            var car = AccessTools.TypeByName("CarController"); var door = AccessTools.TypeByName("LockedCarDoor"); var alarm = AccessTools.TypeByName("CarAlarm"); var wheel = AccessTools.TypeByName("SteeringWheel");
            _drillT = AccessTools.TypeByName("DrillingCarDoor"); var mg = AccessTools.TypeByName("CarAlarmMinigame"); var ps = AccessTools.TypeByName("PlayerScript"); var gm = AccessTools.TypeByName("GameManager");
            if (veh == null || car == null || door == null || alarm == null || wheel == null || _drillT == null || mg == null || ps == null || gm == null) { _log.Warn("THEFT original types not found: locks, alarms and ignitions of stealable cars stay per PC"); return; }
            _doorCar = Fast.Getter<object>(door, "otherCarSc"); _alarmCar = Fast.Getter<object>(alarm, "car_controller"); _wheelCar = Fast.Getter<object>(wheel, "car_controller"); _lieDown = Fast.Getter<Transform>(alarm, "lie_down_transform");
            _carDoor = Fast.Getter<object>(car, "locked_door_script"); _carAlarm = Fast.Getter<object>(car, "alarm_script"); _carWheel = Fast.Getter<object>(car, "steering_wheel_script"); _drillDoor = Fast.Getter<object>(_drillT, "saveDoorScript"); _mgCar = Fast.Getter<object>(mg, "car_controller");
            _gmPs = Fast.Getter<object>(gm, "PS"); _psMinigame = Fast.Getter<object>(ps, "CarAlarmMinigame"); _caught = Fast.Getter<bool>(ps, "caughtUp"); _inVehicle = Fast.Getter<bool>(ps, "is_in_vehicle"); _lockpicking = Fast.Getter<bool>(ps, "isLockpicking");
            _hasAlarm = Fast.Getter<bool>(car, "has_alarm"); _setHasAlarm = Fast.Setter<bool>(car, "has_alarm"); _flashing = Fast.Getter<bool>(car, "alarm_flashing"); _setFlashing = Fast.Setter<bool>(car, "alarm_flashing");
            _carLight = Fast.Getter<GameObject>(car, "main_light_object"); _carHorn = Fast.Getter<AudioSource>(car, "alarm_source");
            _cables = Fast.Getter<bool>(wheel, "minigame_cables_active"); _setCables = Fast.Setter<bool>(wheel, "minigame_cables_active"); _pda = Fast.Getter<bool>(wheel, "minigame_pda_active"); _setPda = Fast.Setter<bool>(wheel, "minigame_pda_active");
            _drilling = Fast.Getter<bool>(_drillT, "isDrilling"); _drillStatus = Fast.Getter<float>(_drillT, "status");
            _beginDrill = Fast.Call0(door, "BeginDrill"); _unlockDoor = Fast.Call0(door, "UnlockDoor"); _disarm = Fast.Call0(alarm, "AlarmDisarmed"); _quitDrill = Fast.Call0(_drillT, "QuitDrill"); _alarmDisable = Fast.Call0(ps, "CarAlarmDisable"); _alarmEnable = Fast.Call<Transform>(ps, "CarAlarmEnable");
            foreach (var o in new object[] { _doorCar, _alarmCar, _wheelCar, _lieDown, _carDoor, _carAlarm, _carWheel, _drillDoor, _mgCar, _gmPs, _psMinigame, _caught, _inVehicle, _lockpicking, _hasAlarm, _setHasAlarm, _flashing, _setFlashing, _carLight, _carHorn,
                _cables, _setCables, _pda, _setPda, _drilling, _drillStatus, _beginDrill, _unlockDoor, _disarm, _quitDrill, _alarmDisable, _alarmEnable })
                if (o == null) { _log.Warn("THEFT original members not found: locks, alarms and ignitions of stealable cars stay per PC"); return; }
            _inst = this;
            P(door, "BeginDrill", "DrillPre", null); P(_drillT, "QuitDrill", null, "DrillEnd"); P(door, "UnlockDoor", "UnlockPre", "UnlockPost");
            P(ps, "CarAlarmEnable", "AlarmPre", null); P(ps, "CarAlarmDisable", null, "AlarmEnd"); P(alarm, "AlarmDisarmed", null, "DisarmPost");
            P(wheel, "Unlock_And_Run_Car", null, "IgnitionPost"); P(wheel, "Unlock_And_Run_Car_PDA", null, "IgnitionPost"); P(car, "TriggerAlarm", null, "TriggerPost");
            if (_host) W933Router.Theft = HostProposal; else W933Router.TheftResult = OnResult;
            _ok = true; _log.Info("THEFT shared: door locks, alarms and ignitions of the stealable cars (host-committed)");
        }

        void P(Type t, string m, string pre, string post)
        {
            var o = AccessTools.Method(t, m); if (o == null) throw new MissingMethodException(t.Name, m);
            _h.Patch(o, pre != null ? new HarmonyMethod(typeof(TheftSync), pre) : null, post != null ? new HarmonyMethod(typeof(TheftSync), post) : null);
        }

        public void Dispose() { if (_inst == this) { _inst = null; W933Router.Theft = null; W933Router.TheftResult = null; } _h.UnpatchSelf(); }

        // ---------------- original hooks ----------------
        static bool DrillPre(object __instance)
        {
            var i = _inst; if (i == null || _applying) return true;
            try { return i.Begin(i._veh.StolenIndexOf(_doorCar(__instance)), TheftPart.Door, __instance, null); } catch (Exception ex) { i._log.Error("THEFT drill hook failed (original runs)", ex); return true; }
        }
        static bool AlarmPre(object __instance, Transform lieDownT)
        {
            var i = _inst; if (i == null || _applying) return true;
            try { var a = lieDownT != null ? i.CarOfAlarm(lieDownT) : -1; return i.Begin(a, TheftPart.Alarm, __instance, lieDownT); } catch (Exception ex) { i._log.Error("THEFT alarm hook failed (original runs)", ex); return true; }
        }
        static void DrillEnd(object __instance) { var i = _inst; if (i != null && !_applying && _drillStatus(__instance) < 100f) i.End(TheftPart.Door); }   // 100 = UnlockDoor follows
        static void AlarmEnd() { var i = _inst; if (i != null && !_applying) i.End(TheftPart.Alarm); }
        static void UnlockPre(object __instance, ref int __state) { var i = _inst; __state = i == null || _applying ? 0 : i._veh.StolenIndexOf(_doorCar(__instance)) + 1; }
        static void UnlockPost(int __state) { if (__state > 0 && _inst != null) _inst.Done(__state - 1, TheftBits.DoorOpen); }
        static void DisarmPost(object __instance) { var i = _inst; if (i != null && !_applying) i.Done(i._veh.StolenIndexOf(_alarmCar(__instance)), TheftBits.AlarmOff); }
        static void IgnitionPost(object __instance) { var i = _inst; if (i != null && !_applying) i.Done(i._veh.StolenIndexOf(_wheelCar(__instance)), TheftBits.Ignition); }
        static void TriggerPost(object __instance) { var i = _inst; if (i == null || _applying) return; int c = i._veh.StolenIndexOf(__instance); if (c >= 0) i.Step(new TheftRequest { Op = TheftOp.AlarmSound, Car = (byte)c }); }

        int CarOfAlarm(Transform lie)
        {
            for (int k = 0; k < _veh.StolenCount; k++) { int c; Component car; if (!_veh.StolenAt(k, out c, out car)) continue; var a = _carAlarm(car); if ((UnityEngine.Object)a != null && ReferenceEquals(_lieDown(a), lie)) return c; }
            return -1;
        }

        // true = the original minigame starts now
        bool Begin(int car, TheftPart part, object target, Transform lie)
        {
            if (car < 0 || (!_host && !Live)) return true;                          // not a shared stealable car / no session
            var q = new TheftRequest { Op = TheftOp.Reserve, Car = (byte)car, Value = (byte)part };
            if (_host)
            {
                string why; var code = _world.Host.TheftStep(1, q, _world.Clock, out why); _world.FlushOutbox();
                bool ok = code == ProposalCode.Accepted || code == ProposalCode.Unchanged; if (ok) { _heldCar = car; _heldPart = part; } else Refused(q, code, why);
                return ok;
            }
            if (_ask != null && Now - _ask.At < 3.0) return false;                  // one request at a time (repeated E ignored)
            var ps = Player(); if (ps == null) return false;
            _ask = new Ask { Car = car, Part = part, Target = target, Lie = lie, From = ps.transform.position, At = Now };
            _ask.Id = Send(q); return false;
        }

        void End(TheftPart part)
        {
            if (_heldCar < 0 || _heldPart != part) return; int car = _heldCar; _heldCar = -1;
            Step(new TheftRequest { Op = TheftOp.Release, Car = (byte)car, Value = (byte)part });
        }

        void Done(int car, TheftBits bit)
        {
            if (car < 0) return; _steps++;
            if (_heldCar == car && (bit == TheftBits.DoorOpen && _heldPart == TheftPart.Door || bit == TheftBits.AlarmOff && _heldPart == TheftPart.Alarm)) _heldCar = -1;   // the finished step ends the reservation
            Step(new TheftRequest { Op = TheftOp.Done, Car = (byte)car, Value = (byte)bit });
        }

        void Step(TheftRequest q)
        {
            if (_host) { string why; var code = _world.Host.TheftStep(1, q, _world.Clock, out why); _world.FlushOutbox(); Log(1, q, code, why); }
            else if (Live) Send(q);
        }

        uint Send(TheftRequest q) { return _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.TheftReport, Value = q.ToBytes() }); }
        void Log(byte slot, TheftRequest q, ProposalCode code, string why) { if (q.Op == TheftOp.Done || code != ProposalCode.Accepted && code != ProposalCode.Unchanged) _log.Info("THEFT P" + slot + " " + q + " -> " + code + (why != null ? " (" + why + ")" : "")); }
        void Refused(TheftRequest q, ProposalCode code, string why) { if (_refused++ < 50) _log.Info("THEFT " + q + " not possible: " + code + (why != null ? " (" + why + ")" : "")); }

        ProposalCode HostProposal(byte slot, StateEntry p)
        {
            TheftRequest q; if (!TheftRequest.TryParse(p.Value, out q)) return ProposalCode.Invalid;
            string why; var code = _world.Host.TheftStep(slot, q, _world.Clock, out why); Log(slot, q, code, why); return code;
        }

        // ---------------- Player 2: the reserved minigame starts after the host's answer ----------------
        bool OnResult(uint id, ProposalCode code)
        {
            var a = _ask; if (a == null || a.Id != id) return false; _ask = null;
            var q = new TheftRequest { Op = TheftOp.Reserve, Car = (byte)a.Car, Value = (byte)a.Part };
            if (code != ProposalCode.Accepted && code != ProposalCode.Unchanged) { Refused(q, code, null); return true; }
            _heldCar = a.Car; _heldPart = a.Part;
            var ps = Player();
            bool still = ps != null && (UnityEngine.Object)a.Target != null && Now - a.At < 3.0 && (ps.transform.position - a.From).sqrMagnitude < 2.25f && !_caught(ps) && !_inVehicle(ps) && !_lockpicking(ps) && !MenuPause.Blocked;
            if (!still) { _log.Info("THEFT " + q + " granted, but the player moved on: released"); End(a.Part); return true; }
            _applying = true;                                                       // our own continuation of the held original call
            try { if (a.Part == TheftPart.Door) _beginDrill(a.Target); else _alarmEnable(a.Target, a.Lie); }
            finally { _applying = false; }
            return true;
        }

        Component Player() { var gm = _world.GameManagerObject; return gm != null ? _gmPs(gm) as Component : null; }

        // ---------------- both PCs: committed state onto the original objects ----------------
        public void Update()
        {
            if (!_ok) return; var reg = _world.Registry; if (reg == null || !_world.Synced) { _haveSeen = false; return; }
            bool head = reg.HeadRev != _head || reg.Epoch != _epoch;
            if (!head && _version == _veh.StolenVersion) return;
            bool cars = _version != _veh.StolenVersion; _version = _veh.StolenVersion; _head = reg.HeadRev; _epoch = reg.Epoch;
            var e = reg.Get(StateScope.Session, 0, WorldKeys.TheftKey); if (e == null || (e.Rev == _rev && !cars)) return;
            TheftBook b; if (!TheftBook.TryParse(e.Value, out b)) return; _rev = e.Rev; _book = b; Apply();
        }

        void Apply()
        {
            bool live = _haveSeen; _haveSeen = true;                               // no alarm replay on join / reconnect
            for (int k = 0; k < _veh.StolenCount; k++)
            {
                int c; Component car; if (!_veh.StolenAt(k, out c, out car)) continue; var bits = _book.Bits(c);
                try
                {
                    if ((bits & TheftBits.AlarmOff) != 0 && _hasAlarm(car)) RemoteDisarm(car, c);   // before the door: UnlockDoor triggers an armed alarm
                    if ((bits & TheftBits.DoorOpen) != 0 && (UnityEngine.Object)_carDoor(car) != null) RemoteUnlock(car, c);
                    if ((bits & TheftBits.Ignition) != 0) RemoteIgnition(car, c);
                    if (live && _book.Sounds(c) != _seen[c] && !_flashing(car)) RemoteAlarm(car, c);
                }
                catch (Exception ex) { _log.Error("THEFT " + StolenCarCatalog.All[c].Name + " " + bits + " could not be shown", ex); }
            }
            for (int c = 0; c < _seen.Length; c++) _seen[c] = _book.Sounds(c);
        }

        void RemoteDisarm(Component car, int c)
        {
            var a = _carAlarm(car); if ((UnityEngine.Object)a == null) return;
            _applying = true;
            try
            {
                var ps = Player(); var go = ps != null ? _psMinigame(ps) as GameObject : null; var mg = go != null && go.activeInHierarchy ? go.GetComponent("CarAlarmMinigame") : null;
                if (mg != null && ReferenceEquals(_mgCar(mg), car)) { _alarmDisable(ps); _heldCar = -1; }
                _disarm(a);
            }
            finally { _applying = false; }
            Shown(c, "alarm disarmed");
        }

        // The original UnlockDoor without its alarm branch (the actor's PC already ran it, including the NPC alert).
        void RemoteUnlock(Component car, int c)
        {
            var d = _carDoor(car); if (_doorCar(d) == null) return; bool alarm = _hasAlarm(car);
            _applying = true;
            try
            {
                var drill = UnityEngine.Object.FindObjectOfType(_drillT);
                if (drill != null && _drilling(drill) && ReferenceEquals(_drillDoor(drill), d)) { _quitDrill(drill); _heldCar = -1; }
                _setHasAlarm(car, false); _unlockDoor(d);
            }
            finally { _setHasAlarm(car, alarm); _applying = false; }
            Shown(c, "door unlocked");
        }

        // SteeringWheel.Unlock_And_Run_Car without the engine start (engine state belongs to the simulating PC).
        void RemoteIgnition(Component car, int c)
        {
            var w = _carWheel(car); if ((UnityEngine.Object)w == null || (!_cables(w) && !_pda(w))) return;
            _setCables(w, false); _setPda(w, false); ((Component)w).gameObject.tag = "SteeringWheel"; Shown(c, "ignition bypassed");
        }

        // CarController.TriggerAlarm IL without PlayerScript.AlertNPCsOnPossesion; CarController.Update ends the flashing.
        void RemoteAlarm(Component car, int c)
        {
            var l = _carLight(car); if (l != null) l.SetActive(true); _setFlashing(car, true); var s = _carHorn(car); if (s != null) s.Play(); Shown(c, "alarm sounding");
        }

        void Shown(int c, string what) { _shown++; _log.Info("THEFT " + StolenCarCatalog.All[c].Name + ": " + what + " (done by the other player)"); }

        public string Stats { get { return "THEFT " + _book + " | own steps " + _steps + " shown " + _shown + " refused " + _refused; } }
    }
}
