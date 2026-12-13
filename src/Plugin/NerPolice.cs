// W11 NER adapter: police (officers / police cars / helicopter of a pursuit).
// Ownership: a pursuit entity belongs to the PC whose ORIGINAL Police_Manager spawned it (its player's personal pursuit; the
// region lease does not move it). That PC simulates it with the original code and streams it; the other PC shows it.
// Local pursuit lifecycle (ported unchanged from 0.37.6 PoliceIncidents; its MsgType 24 wire part is retired - the entities
// themselves are replicated now):
//   Activate_Chase postfix -> this player's pursuit opened (officers already in the scene are not part of it).
//   End_Chase prefix / postfix -> refused while an arrest is pending (no escape credit for a terminated pursuit).
//   GotCaught (DeathSync, first call of the episode) -> the pending original coroutine steps (SpawnDelayPolice d__46,
//     PolicemanKilledResponse d__42) refused from now on (epoch), the pursuit's officers / cars / helicopter removed at once
//     (Destroy + original lists), spawnedCopsAmount 0 / spawnedHeli false.
//   EndWithoutCredit (WantedShare merged vehicle pursuit): original End_Chase with the escape credit (StoryManager.
//     CheckPoliceEscaped, AchievementManager.SetAchievement) skipped.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NerPolice : NerAdapter
    {
        internal static NerPolice Instance { get; private set; }
        Harmony _h; bool _lifeOk;
        Func<object, object> _gmPS, _psPolice, _pmCops, _pmCars; Func<object, bool> _psChase, _pmHeli; Func<object, int> _pmStars;
        Action<object, int> _pmSetAmount; Action<object, bool> _pmSetHeli; Func<object, GameObject> _copCar;
        object _pm; bool _active, _arrestPending; uint _epoch = 1, _pursuitNo;
        readonly PursuitEntities _ent = new PursuitEntities();
        readonly HashSet<int> _carIds = new HashSet<int>();
        readonly List<GameObject> _cars = new List<GameObject>(8), _helis = new List<GameObject>(2);
        readonly Dictionary<object, uint> _steps = new Dictionary<object, uint>(8);
        System.Reflection.MethodInfo _endMethod; int _creditHooks; static bool _noCredit;
        double _nextSweep;
        long _opened, _escaped, _terminated, _removedOfficers, _removedCars, _removedHelis, _stepsCancelled, _endChaseRefused, _endedNoCredit, _carsHooked, _lateCars, _lateOfficers; double _lastTermMs;
        static double Now { get { return Time.realtimeSinceStartup; } }

        public override string Name { get { return "police"; } }
        public override NerKind[] Kinds { get { return new[] { NerKind.Officer, NerKind.PoliceCar, NerKind.Helicopter }; } }
        public override bool Regional { get { return false; } }

        public NerPolice()
        {
            var gmT = AccessTools.TypeByName("GameManager"); var psT = AccessTools.TypeByName("PlayerScript"); var pmT = AccessTools.TypeByName("Police_Manager");
            var copT = AccessTools.TypeByName("PolicemanAI"); var heliT = AccessTools.TypeByName("HelicopterAI");
            if (gmT == null || psT == null || pmT == null || copT == null) throw new Exception("police types not found");
            _gmPS = Fast.Getter<object>(gmT, "PS"); _psPolice = Fast.Getter<object>(psT, "PoliceManager"); _psChase = Fast.Getter<bool>(psT, "isPoliceChase");
            _pmCops = Fast.Getter<object>(pmT, "spawned_policemen"); _pmCars = Fast.Getter<object>(pmT, "spawned_cars"); _pmStars = Fast.Getter<int>(pmT, "current_stars");
            _pmHeli = Fast.Getter<bool>(pmT, "spawnedHeli"); _pmSetHeli = Fast.Setter<bool>(pmT, "spawnedHeli"); _pmSetAmount = Fast.Setter<int>(pmT, "spawnedCopsAmount");
            _copCar = Fast.Getter<GameObject>(copT, "MyCar");
            var activate = AccessTools.Method(pmT, "Activate_Chase"); var end = AccessTools.Method(pmT, "End_Chase", Type.EmptyTypes);
            var spawn = AccessTools.Method(pmT, "SpawnDelayPolice", Type.EmptyTypes); var killed = AccessTools.Method(pmT, "PolicemanKilledResponse", Type.EmptyTypes);
            if (_gmPS == null || _psPolice == null || _psChase == null || _pmCops == null || _pmCars == null || _pmStars == null || _pmHeli == null || _pmSetHeli == null || _pmSetAmount == null || _copCar == null
                || activate == null || end == null || spawn == null)
                throw new Exception("police fields / methods incomplete");
            _h = new Harmony("com.ts2mp.multiplayer.w11police");
            try
            {
                _h.Patch(activate, postfix: new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "ChasePostfix")));
                _h.Patch(end, new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "EndPrefix")), new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "EndPostfix")));
                foreach (var m in new[] { spawn, killed })
                {
                    if (m == null) continue;
                    _h.Patch(m, postfix: new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "CoroutinePostfix")));
                    var nested = Nested(pmT, "<" + m.Name + ">");
                    var mn = nested != null ? AccessTools.Method(nested, "MoveNext") : null;
                    if (mn != null) _h.Patch(mn, new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "StepPrefix")));
                }
                var carT = AccessTools.TypeByName("CopCar"); var carAwake = carT != null ? AccessTools.Method(carT, "Awake", Type.EmptyTypes) : null;
                if (carT != null) { _carDriveAway = AccessTools.Method(carT, "DriveAway", Type.EmptyTypes); _carAway = Fast.Getter<bool>(carT, "drivingAway"); if (_carAway == null) _carDriveAway = null; }
                if (carAwake != null) _h.Patch(carAwake, postfix: new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "CarAwakePostfix")));
                var heliStart = heliT != null ? AccessTools.Method(heliT, "Start", Type.EmptyTypes) : null;
                if (heliStart != null) _h.Patch(heliStart, postfix: new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "HeliPostfix")));
                var esc = AccessTools.Method(AccessTools.TypeByName("StoryManager"), "CheckPoliceEscaped"); var ach = AccessTools.Method(AccessTools.TypeByName("AchievementManager"), "SetAchievement");
                foreach (var m in new[] { esc, ach }) if (m != null) _h.Patch(m, new HarmonyMethod(AccessTools.Method(typeof(NerPolice), "NoCreditPrefix")));
                _endMethod = end; _creditHooks = (esc != null ? 1 : 0) + (ach != null ? 1 : 0);
                _lifeOk = true;
                _initTypes = new[] { pmT, copT, carT, heliT };
                Instance = this;
            }
            catch { _h.UnpatchSelf(); _h = null; throw; }
        }

        // W11.4 (B1): replication, perception, eligibility and handover need the world (W.Enc, W.Log) and are installed after
        // Attach, all on their own Harmony id: a failure unpatches every replication hook (atomic), drops the subscription,
        // is logged with the stack and keeps the adapter NOT READY (SELFTEST FAIL) - never a silent local-only police.
        Type[] _initTypes; Harmony _hr; Action<byte> _lifeEndedSub; string _repFailure;
        public override void Initialize()
        {
            if (W == null) throw new InvalidOperationException("police adapter initialized before attach");
            if (_initTypes == null) throw new InvalidOperationException("police adapter constructed without its original types");
            _hr = new Harmony("com.ts2mp.multiplayer.w11police.replication");
            try
            {
                InstallReplication(_initTypes[0], _initTypes[1], _initTypes[2], _initTypes[3]);
                _repFailure = null;
            }
            catch (Exception ex)
            {
                RollbackReplication();
                _repFailure = ex.GetType().Name + ": " + ex.Message;
                W.Log.Error("NER police replication NOT installed, every replication hook rolled back: pursuit units of either PC are not shared (SELFTEST fails)", ex);
            }
        }

        void RollbackReplication()
        {
            try { if (_hr != null) _hr.UnpatchSelf(); } catch (Exception ex) { if (W != null) W.Log.Error("NER police replication rollback failed", ex); }
            if (_lifeEndedSub != null && W != null && W.Enc != null) W.Enc.RemoteLifeEnded -= _lifeEndedSub;
            _lifeEndedSub = null; _repOk = false; _handOk = false; _copB = _carB = null; _copA = _carA = null; _psSitesCop = _psSitesCar = 0;
        }

        public override Readiness Ready()
        {
            var r = new Readiness("police");
            r.Require("lifecycle", _lifeOk).Require("replication", _repOk)
             .Require("perception", _copB != null && _carB != null && _psSitesCop > 0 && _psSitesCar > 0)
             .Require("eligibility", _copB != null && _copB.Disengage != null && _carB != null && _carB.Disengage != null && _lifeEndedSub != null)
             .Require("handover", _handOk);
            r.Error = _repFailure;
            return r;
        }

        static Type Nested(Type t, string prefix)
        {
            foreach (var n in t.GetNestedTypes(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)) if (n.Name.StartsWith(prefix, StringComparison.Ordinal)) return n;
            return null;
        }

        internal bool ArrestPending { get { return _arrestPending; } }
        internal bool PursuitActive { get { return _active; } }

        object LocalPm() { var gm = W != null ? W.World.GameManagerObject : null; var ps = gm != null ? _gmPS(gm) : null; return ps != null ? _psPolice(ps) : null; }
        object PsOf(object pm) { var gm = W.World.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null; return ps != null && ReferenceEquals(_psPolice(ps), pm) ? ps : null; }

        // ---- original hooks ----
        static void ChasePostfix(object __instance) { var p = Instance; if (p != null) try { p.OnChase(__instance); } catch (Exception ex) { p.W.Log.Warn("POLICE chase hook (" + ex.Message + ")"); } }

        static bool EndPrefix(object __instance, out bool __state)
        {
            __state = false; var p = Instance; if (p == null) return true;
            if (!PoliceRules.EndChaseAllowed(p._arrestPending)) { p._endChaseRefused++; return false; }
            try { var ps = p.PsOf(__instance); __state = ps != null && p._psChase(ps); } catch { }
            return true;
        }

        static void EndPostfix(object __instance, bool __state)
        {
            var p = Instance; if (p == null || !__state) return;
            try { var ps = p.PsOf(__instance); if (ps != null && !p._psChase(ps)) p.EndLocal(IncidentState.Escaped, false, "original End_Chase (escape)"); } catch { }
        }

        static bool NoCreditPrefix() { return !_noCredit; }

        // WantedShare merged / borrowed vehicle pursuit: ends THIS PC's original pursuit without escape credit.
        internal bool EndWithoutCredit(string why)
        {
            if (!_lifeOk || _arrestPending || _endMethod == null) return false;
            var pm = LocalPm(); var ps = pm != null ? PsOf(pm) : null;
            if (ps == null || !_psChase(ps)) return false;
            if (!_active) OnChase(pm);
            EndLocal(IncidentState.Ended, true, why);
            _noCredit = true;
            try { _endMethod.Invoke(pm, null); } finally { _noCredit = false; }   // original UI / music / isPoliceChase cleanup
            _endedNoCredit++;
            return !_psChase(ps);
        }

        // W11.1 (WantedShare / UnifiedPursuit, separation with no personal stars): ends THIS PC's pursuit by the original path only -
        // End_Chase (isPoliceChase false, UI, music) with the escape credit skipped; the officers / cars / helicopter are NOT removed:
        // the original units react to the ended pursuit themselves (0.38.0 EndWithoutCredit destroyed them, B8). Pending spawn steps of
        // the pursuit are refused (epoch); late units of its cars are not removed (markDead false).
        internal bool LeaveWithoutCredit(string why)
        {
            if (!_lifeOk || _arrestPending || _endMethod == null) return false;
            var pm = LocalPm(); var ps = pm != null ? PsOf(pm) : null;
            if (ps == null || !_psChase(ps)) return false;
            if (!_active) OnChase(pm);
            EndLocal(IncidentState.Ended, false, why, false);
            _noCredit = true;
            try { _endMethod.Invoke(pm, null); } finally { _noCredit = false; }
            _endedNoCredit++; _left++;
            return !_psChase(ps);
        }

        // W11.1 separation above the personal level: `count` of this PC's own pursuit cars leave by the original CopCar.DriveAway
        // (spawnedCopsAmount - 1, leave point, One_Police_Less = the original star decrement). Credit hooks are skipped meanwhile
        // (One_Police_Less reaching 0 calls End_Chase).
        internal int SendCarsAway(int count)
        {
            if (!_lifeOk || count <= 0 || _carDriveAway == null) return 0;
            var pm = LocalPm(); var list = pm != null ? _pmCars(pm) as IList : null; if (list == null) return 0;
            var cars = new List<Component>(); foreach (var o in list) { var c = o as Component; if (c != null && !NerWorld.IsObserved(c) && !_carAway(c)) cars.Add(c); }
            int sent = 0;
            _noCredit = true;
            try { for (int i = cars.Count - 1; i >= 0 && sent < count; i--) { _carDriveAway.Invoke(cars[i], null); sent++; } }
            catch (Exception ex) { W.Log.Warn("POLICE DriveAway failed (" + ex.Message + ")"); }
            finally { _noCredit = false; }
            _sentAway += sent;
            return sent;
        }

        // W11.1 helicopter budget (WantedShare.HeliGate)
        internal bool OwnHelicopterAlive { get { foreach (var g in _helis) if (g != null) return true; return false; } }
        internal bool TeammateHelicopterAlive { get { foreach (var e in _remote) if (e.Kind == NerKind.Helicopter && e.Alive) return true; return false; } }
        internal bool HeliFlag(object pm) { return _pmHeli(pm); }
        internal void SetHeliFlag(object pm, bool v) { _pmSetHeli(pm, v); }
        System.Reflection.MethodInfo _carDriveAway; Func<object, bool> _carAway; long _left, _sentAway;

        static void CoroutinePostfix(IEnumerator __result) { var p = Instance; if (p != null && __result != null) { if (p._steps.Count > 32) p._steps.Clear(); p._steps[__result] = p._epoch; } }

        static bool StepPrefix(object __instance, ref bool __result)
        {
            var p = Instance; uint e;
            if (p == null || !p._steps.TryGetValue(__instance, out e)) return true;
            if (PoliceRules.StepAllowed(e, p._epoch)) return true;
            p._steps.Remove(__instance); p._stepsCancelled++; __result = false;
            return false;   // the coroutine ends: no delayed spawn / re-alert of the terminated pursuit
        }

        static void HeliPostfix(object __instance)
        {
            var p = Instance; var c = __instance as Component; if (p == null || c == null) return;
            if (NerWorld.IsObserved(c)) return;
            if (p._active && p._pm != null && p._pmHeli(p._pm)) p._helis.Add(c.gameObject);
            try { p.OnOwnHelicopter(c); } catch (Exception ex) { p.W.Log.Warn("NER police helicopter hook (" + ex.Message + ")"); }
        }

        void OnChase(object pm)
        {
            var ps = PsOf(pm); if (ps == null || !_psChase(ps)) return;
            if (_active) { Poll(pm); return; }
            _pm = pm; _arrestPending = false; _active = true; _pursuitNo++;
            W.Enc.PursuitOpened("original Activate_Chase, pursuit #" + _pursuitNo);   // W11.3 (G1)
            _carIds.Clear(); _cars.Clear(); _helis.Clear();
            var pre = new List<int>();
            var cops = _pmCops(pm) as IList;
            if (cops != null) foreach (var c in cops) { var u = c as UnityEngine.Object; if (u != null) pre.Add(u.GetInstanceID()); }
            _ent.Open(pre); _opened++;
            W.Log.Info("POLICE pursuit #" + _pursuitNo + " of P" + W.Me + " opened at " + PoliceRules.Clamp(_pmStars(pm)) + " star(s) (original Activate_Chase; " + pre.Count + " officer(s) already in the scene are not part of it)");
        }

        void Poll(object pm)
        {
            if (!_active || pm == null || !ReferenceEquals(pm, _pm)) return;
            var cars = _pmCars(pm) as IList;
            if (cars != null) foreach (var c in cars) { var cc = c as Component; if (cc != null) AddCar(cc.gameObject); }
        }

        void AddCar(GameObject g) { if (g != null && _carIds.Add(g.GetInstanceID())) { _cars.Add(g); _ent.CarCreated(g.GetInstanceID()); } }

        static void CarAwakePostfix(object __instance)
        {
            var p = Instance; var c = __instance as Component; if (p == null || c == null) return;
            if (NerWorld.IsObserved(c) || NerPolice.Spawning) return;   // the other PC's police car shown here
            try { p.OnCarCreated(c.gameObject); if (c != null) p.OnOwnCar(c); } catch (Exception ex) { p.W.Log.Warn("POLICE car hook (" + ex.Message + ")"); }
        }

        void OnCarCreated(GameObject car)
        {
            var pm = LocalPm(); if (pm == null) return;
            if (_active && ReferenceEquals(pm, _pm)) { _carsHooked++; AddCar(car); return; }
            if (_ent.CarCreated(car.GetInstanceID()) == EntityDecision.RemoveLate)
            {
                _lateCars++; UnityEngine.Object.Destroy(car);
                W.Log.Info("POLICE late car of a terminated pursuit removed on arrival (created during the caught screen / after the arrest)");
            }
        }

        void Sweep(object pm, string why)
        {
            var cops = pm != null ? _pmCops(pm) as IList : null; if (cops == null) return;
            int late = 0, foreign = 0;
            for (int k = cops.Count - 1; k >= 0; k--)
            {
                var cop = cops[k] as Component;
                if (cop == null) { cops.RemoveAt(k); continue; }
                if (NerWorld.IsObserved(cop)) { cops.RemoveAt(k); foreign++; continue; }   // the other PC's officer never belongs to this PC's lists
                var car = _copCar(cop);
                if (_ent.Officer(cop.GetInstanceID(), car != null ? car.GetInstanceID() : 0) != EntityDecision.RemoveLate) continue;
                cops.RemoveAt(k); UnityEngine.Object.Destroy(cop.gameObject); late++;
            }
            _lateOfficers += late;
            if (late > 0 || foreign > 0) W.Log.Info("POLICE " + why + ": " + late + " late officer(s) of a terminated pursuit removed" + (foreign > 0 ? ", " + foreign + " entr(ies) of the other PC's police dropped from the original list" : ""));
        }

        bool Owned(Component cop)
        {
            if (cop == null) return false;
            var car = _copCar(cop);
            return _ent.Owned(cop.GetInstanceID(), car != null ? car.GetInstanceID() : 0);
        }

        // DeathSync.OnCaughtBegin (first GotCaught of the episode): ends this player's pursuit and removes its entities now.
        internal void OnCaught(int reason, bool police)
        {
            if (!_lifeOk) return;
            var pm = LocalPm(); var ps = pm != null ? PsOf(pm) : null;
            bool chase = ps != null && _psChase(ps);
            if (!(_active && ReferenceEquals(pm, _pm)) && chase && pm != null) OnChase(pm);
            bool active = _active && ReferenceEquals(pm, _pm);
            if (!active) _pm = pm;
            _arrestPending = true; _ent.ArrestBegin();
            if (!active) return;
            EndLocal(PoliceRules.CaughtState(police), true, "GotCaught(" + reason + ")", true, HandTarget());
        }

        internal void OnRespawned()
        {
            if (!_lifeOk) return;
            if (_active) EndLocal(IncidentState.Ended, true, "respawn");
            var pm = LocalPm(); if (pm != null && ReferenceEquals(pm, _pm)) Sweep(pm, "respawn");
            _arrestPending = false; _ent.Respawned();
        }

        void EndLocal(IncidentState state, bool remove, string why, bool markDead = true, byte handTo = 0)
        {
            if (!_active) return;
            _active = false;
            var t0 = Stopwatch.GetTimestamp();
            _epoch++;   // every pending original coroutine step of the pursuit is refused from now on
            int o = 0, c = 0, h = 0;
            bool handed = false;
            if (remove && _pm != null && ReferenceEquals(_pm, LocalPm())) { if (handTo != 0) { HandOver(_pm, handTo, out o, out c, out h); handed = true; } else RemoveEntities(_pm, out o, out c, out h); }
            _lastTermMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (state == IncidentState.Escaped) _escaped++; else _terminated++;
            W.Log.Info("POLICE pursuit #" + _pursuitNo + " of P" + W.Me + " " + state + " by " + why + (handed ? ": " + o + " officer(s), " + c + " car(s) HANDED to P" + handTo + " (still pursued; same entities keep pursuing it), " + h + " helicopter(s) removed, pending spawns cancelled" : remove ? ": removed at once " + o + " officer(s), " + c + " car(s), " + h + " helicopter(s), pending spawns cancelled" : "") + " in " + _lastTermMs.ToString("0.00") + " ms");
            _ent.Terminate(markDead && state != IncidentState.Escaped);
            _carIds.Clear(); _cars.Clear(); _helis.Clear();
        }

        void RemoveEntities(object pm, out int officers, out int cars, out int helis)
        {
            officers = 0; cars = 0; helis = 0;
            var carList = _pmCars(pm) as IList;
            if (carList != null) foreach (var x in carList) { var cc = x as Component; if (cc != null) AddCar(cc.gameObject); }
            var cops = _pmCops(pm) as IList;
            if (cops != null)
                for (int k = cops.Count - 1; k >= 0; k--)
                {
                    var cop = cops[k] as Component;
                    if (cop == null) { cops.RemoveAt(k); continue; }
                    if (!Owned(cop)) continue;
                    cops.RemoveAt(k); UnityEngine.Object.Destroy(cop.gameObject); officers++;
                }
            if (carList != null)
                for (int k = carList.Count - 1; k >= 0; k--) { var cc = carList[k] as Component; if (cc == null || _carIds.Contains(cc.gameObject.GetInstanceID())) carList.RemoveAt(k); }
            foreach (var g in _cars) if (g != null) { UnityEngine.Object.Destroy(g); cars++; }
            foreach (var g in _helis) if (g != null) { UnityEngine.Object.Destroy(g); helis++; }
            _pmSetAmount(pm, 0); _pmSetHeli(pm, false);
            _removedOfficers += officers; _removedCars += cars; _removedHelis += helis;
        }

        string _repError;

        public override void Frame(double now, float dt)
        {
            if (_repError != null) { W.Log.Error(_repError); _repError = null; }
            PerceptionPoll(now);
            if (!_lifeOk) return;
            var pm = LocalPm();
            if (!ReferenceEquals(pm, _pm) && (_active || _arrestPending || _pm != null))
            {
                if (_active) EndLocal(IncidentState.Ended, false, "scene change");
                _arrestPending = false; _pm = pm; _steps.Clear(); _ent.SceneChanged();
            }
            else if (_active && now >= _nextSweep) { _nextSweep = now + 1.0; Poll(pm); }
            else if (!_active && pm != null && now >= _nextSweep) { _nextSweep = now + 1.0; Sweep(pm, _arrestPending ? "caught screen" : "after the pursuit"); }
            ReplicationFrame(now, dt);
        }

        string LifeStats
        {
            get
            {
                return "pursuits opened " + _opened + " escaped " + _escaped + " endedNoCredit " + _endedNoCredit + " leftNoCredit " + _left + " carsSentAway " + _sentAway + " (credit hooks " + _creditHooks + "/2) terminated " + _terminated + " removed officers " + _removedOfficers + " cars " + _removedCars
                    + " helis " + _removedHelis + " stepsCancelled " + _stepsCancelled + " endChaseRefused " + _endChaseRefused + " lastTerm " + _lastTermMs.ToString("0.00") + " ms carsAtAwake " + _carsHooked + " lateCars " + _lateCars + " lateOfficers " + _lateOfficers + (_arrestPending ? " (arrest pending)" : "");
            }
        }

        public override void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            _steps.Clear(); DisposeReplication();
            RollbackReplication(); _hr = null;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
