// W10 phase 3: per-player police pursuit incidents + immediate arrest cleanup (rules / book / codec: src/Shared/Police.cs).
// The ORIGINAL Police_Manager of each PC keeps running the pursuit of its own player (verified 1.27c IL, see Police.cs). This
// class only observes it and, when that player is caught, ends exactly that pursuit at once:
//   Activate_Chase postfix     -> incident opened (target = this PC's slot, region, stars), sent reliably (MsgType 24).
//   AddNewStar postfix / 1 Hz  -> stars, officers, cars, helicopter recorded (spawned_cars entries, HelicopterAI.Start while
//                                 the incident is active), sent on change.
//   End_Chase prefix / postfix -> refused while an arrest is pending (no escape credit for a terminated pursuit); a genuine
//                                 original escape terminates the incident as Escaped (original cleanup, nothing removed).
//   GotCaught (DeathSync, first call of the episode) -> Terminate: generation invalidated, the pending original coroutine steps
//                                 (SpawnDelayPolice d__46, PolicemanKilledResponse d__42: MoveNext refused when started in an
//                                 older generation), the incident's officers (spawned_policemen entries whose MyCar is an
//                                 incident car or that registered during the incident), its cars (spawned_cars + recorded),
//                                 its helicopter removed (Destroy) and unregistered, spawnedCopsAmount 0 / spawnedHeli false,
//                                 then the termination is sent reliably. All in the same frame as the arrest - no delay.
//   Never touched: officers present before the incident opened (scene / permanent police), jail guards (AI isJailMan), other
//   NPCs, the other player's incident (it lives on the other PC; its remote record is only booked here).
// Cost: hooks run on original events only; while an incident is active one 1 Hz scan of the two original lists.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class PoliceIncidents : IDisposable
    {
        internal static PoliceIncidents Instance { get; private set; }
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world;
        readonly IncidentBook _book = new IncidentBook();
        readonly NetDataWriter _w = new NetDataWriter();
        Harmony _h; bool _ok;
        Func<object, object> _gmPS, _psPolice, _pmCops, _pmCars; Func<object, bool> _psChase, _pmHeli; Func<object, int> _pmStars;
        Action<object, int> _pmSetAmount; Action<object, bool> _pmSetHeli; Func<object, GameObject> _copCar;
        object _pm;                                                       // the Police_Manager the local incident belongs to
        uint _local; uint _epoch = 1; bool _arrestPending, _wasConnected;
        readonly IncidentEntities _ent = new IncidentEntities();   // W10.1: ownership + late arrivals (src/Shared/Police.cs)
        readonly HashSet<int> _carIds = new HashSet<int>();
        Type _carT; double _nextSweep; long _carsHooked, _lateCars, _lateOfficers, _copiesInList;
        readonly List<GameObject> _cars = new List<GameObject>(8), _helis = new List<GameObject>(2);
        readonly Dictionary<object, uint> _steps = new Dictionary<object, uint>(8);
        double _nextPoll;
        long _opened, _escaped, _terminated, _removedOfficers, _removedCars, _removedHelis, _stepsCancelled, _endChaseRefused, _sent, _recv, _ownRejected, _malformed;
        double _lastTermMs;
        static double Now { get { return Time.realtimeSinceStartup; } }

        public PoliceIncidents(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world;
            var gmT = AccessTools.TypeByName("GameManager"); var psT = AccessTools.TypeByName("PlayerScript"); var pmT = AccessTools.TypeByName("Police_Manager");
            var copT = AccessTools.TypeByName("PolicemanAI"); var heliT = AccessTools.TypeByName("HelicopterAI");
            if (gmT == null || psT == null || pmT == null || copT == null) { _log.Warn("POLICE incident API not found: arrests keep the W9 respawn cleanup only"); return; }
            _gmPS = Fast.Getter<object>(gmT, "PS"); _psPolice = Fast.Getter<object>(psT, "PoliceManager"); _psChase = Fast.Getter<bool>(psT, "isPoliceChase");
            _pmCops = Fast.Getter<object>(pmT, "spawned_policemen"); _pmCars = Fast.Getter<object>(pmT, "spawned_cars"); _pmStars = Fast.Getter<int>(pmT, "current_stars");
            _pmHeli = Fast.Getter<bool>(pmT, "spawnedHeli"); _pmSetHeli = Fast.Setter<bool>(pmT, "spawnedHeli"); _pmSetAmount = Fast.Setter<int>(pmT, "spawnedCopsAmount");
            _copCar = Fast.Getter<GameObject>(copT, "MyCar");
            var activate = AccessTools.Method(pmT, "Activate_Chase"); var star = AccessTools.Method(pmT, "AddNewStar", Type.EmptyTypes); var end = AccessTools.Method(pmT, "End_Chase", Type.EmptyTypes);
            var spawn = AccessTools.Method(pmT, "SpawnDelayPolice", Type.EmptyTypes); var killed = AccessTools.Method(pmT, "PolicemanKilledResponse", Type.EmptyTypes);
            if (_gmPS == null || _psPolice == null || _psChase == null || _pmCops == null || _pmCars == null || _pmStars == null || _pmHeli == null || _pmSetHeli == null || _pmSetAmount == null || _copCar == null
                || activate == null || star == null || end == null || spawn == null)
            { _log.Warn("POLICE incident fields / methods incomplete: arrests keep the W9 respawn cleanup only"); return; }
            try
            {
                _h = new Harmony("com.ts2mp.multiplayer.w10police");
                _h.Patch(activate, postfix: new HarmonyMethod(AccessTools.Method(typeof(PoliceIncidents), "ChasePostfix")));
                _h.Patch(star, postfix: new HarmonyMethod(AccessTools.Method(typeof(PoliceIncidents), "StarPostfix")));
                _h.Patch(end, new HarmonyMethod(AccessTools.Method(typeof(PoliceIncidents), "EndPrefix")), new HarmonyMethod(AccessTools.Method(typeof(PoliceIncidents), "EndPostfix")));
                int steps = 0;
                foreach (var m in new[] { spawn, killed })
                {
                    if (m == null) continue;
                    _h.Patch(m, postfix: new HarmonyMethod(AccessTools.Method(typeof(PoliceIncidents), "CoroutinePostfix")));
                    var nested = Nested(pmT, "<" + m.Name + ">");
                    var mn = nested != null ? AccessTools.Method(nested, "MoveNext") : null;
                    if (mn != null) { _h.Patch(mn, new HarmonyMethod(AccessTools.Method(typeof(PoliceIncidents), "StepPrefix"))); steps++; }
                }
                _carT = AccessTools.TypeByName("CopCar"); var carAwake = _carT != null ? AccessTools.Method(_carT, "Awake", Type.EmptyTypes) : null;
                if (carAwake != null) _h.Patch(carAwake, postfix: new HarmonyMethod(AccessTools.Method(typeof(PoliceIncidents), "CarAwakePostfix")));
                else _log.Warn("POLICE CopCar.Awake not found: cars of later stars (SpawnNewPoliceCar, in no original list) are not recorded");
                var heliStart = heliT != null ? AccessTools.Method(heliT, "Start", Type.EmptyTypes) : null;
                if (heliStart != null) _h.Patch(heliStart, postfix: new HarmonyMethod(AccessTools.Method(typeof(PoliceIncidents), "HeliPostfix")));
                // W10.4: End_Chase IL_006a StoryManager.CheckPoliceEscaped, IL_00ad / IL_00c7 AchievementManager.SetAchievement = escape credit;
                // skipped while a merged / borrowed pursuit is ended without credit (EndWithoutCredit).
                var esc = AccessTools.Method(AccessTools.TypeByName("StoryManager"), "CheckPoliceEscaped"); var ach = AccessTools.Method(AccessTools.TypeByName("AchievementManager"), "SetAchievement");
                foreach (var m in new[] { esc, ach }) if (m != null) _h.Patch(m, new HarmonyMethod(AccessTools.Method(typeof(PoliceIncidents), "NoCreditPrefix")));
                _endMethod = end; _creditHooks = (esc != null ? 1 : 0) + (ach != null ? 1 : 0);
                Instance = this; _ok = true;
                _node.MessageReceived += OnMessage;
                _log.Info("POLICE incidents ready: per-player pursuit incidents (reliable), immediate arrest cleanup (" + steps + "/2 original coroutine gates, every car recorded at CopCar.Awake: " + (carAwake != null) + ", late officers / cars of a terminated pursuit removed on arrival, helicopter " + (heliStart != null ? "tracked" : "NOT tracked") + ")");
            }
            catch (Exception ex) { _log.Error("POLICE incident hooks failed (W9 respawn cleanup only)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        static Type Nested(Type t, string prefix)
        {
            foreach (var n in t.GetNestedTypes(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)) if (n.Name.StartsWith(prefix, StringComparison.Ordinal)) return n;
            return null;
        }

        public bool Ready { get { return _ok; } }
        internal bool ArrestPending { get { return _arrestPending; } }
        internal IncidentBook Book { get { return _book; } }
        internal uint LocalIncident { get { return _local; } }

        // W10 phase 7 (PoliceReplica): the entities of this PC's active incident, from the original lists.
        internal void Entities(List<Component> officers, List<GameObject> cars, List<GameObject> helis)
        {
            officers.Clear(); cars.Clear(); helis.Clear();
            if (_local == 0 || _pm == null || !ReferenceEquals(_pm, LocalPm())) return;
            var cops = _pmCops(_pm) as IList;
            if (cops != null) foreach (var c in cops) { var cc = c as Component; if (cc != null && Owned(cc)) officers.Add(cc); }
            foreach (var g in _cars) if (g != null) cars.Add(g);
            foreach (var g in _helis) if (g != null) helis.Add(g);
        }

        internal object CurrentPm { get { return LocalPm(); } }
        byte Slot { get { return _world.LocalSlot; } }

        object LocalPm()
        {
            var gm = _world.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null;
            return ps != null ? _psPolice(ps) : null;
        }

        // ---- original hooks ----
        static void ChasePostfix(object __instance) { var p = Instance; if (p != null) try { p.OnChase(__instance); } catch (Exception ex) { p._log.Warn("POLICE chase hook (" + ex.Message + ")"); } }
        static void StarPostfix(object __instance) { var p = Instance; if (p != null) try { p.Poll(__instance, true); } catch { } }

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

        static bool _noCredit;
        System.Reflection.MethodInfo _endMethod; int _creditHooks; long _endedNoCredit;
        static bool NoCreditPrefix() { return !_noCredit; }

        // W10.4 merged vehicle pursuit: ends THIS PC's original pursuit without escape credit (story / achievements skipped), its
        // incident terminated with its officers / cars / helicopter removed at once (the holder PC simulates the vehicle pursuit).
        internal bool EndWithoutCredit(string why)
        {
            if (!_ok || _arrestPending || _endMethod == null) return false;
            var pm = LocalPm(); var ps = pm != null ? PsOf(pm) : null;
            if (ps == null || !_psChase(ps)) return false;
            if (_local == 0) OnChase(pm);
            EndLocal(IncidentState.Ended, true, why);
            _noCredit = true;
            try { _endMethod.Invoke(pm, null); } finally { _noCredit = false; }   // original UI / music / isPoliceChase cleanup
            _endedNoCredit++;
            return !_psChase(ps);
        }

        static void CoroutinePostfix(IEnumerator __result) { var p = Instance; if (p != null && __result != null) { if (p._steps.Count > 32) p._steps.Clear(); p._steps[__result] = p._epoch; } }

        static bool StepPrefix(object __instance, ref bool __result)
        {
            var p = Instance; uint e;
            if (p == null || !p._steps.TryGetValue(__instance, out e)) return true;
            if (PoliceRules.StepAllowed(e, p._epoch)) return true;
            p._steps.Remove(__instance); p._stepsCancelled++; __result = false;
            return false;   // the coroutine ends: no delayed spawn / re-alert of the terminated incident
        }

        static void HeliPostfix(object __instance)
        {
            var p = Instance; var c = __instance as Component; if (p == null || c == null || p._local == 0) return;
            PoliceIncident i; if (!p._book.TryGet(p._local, out i) || i.Terminal) return;
            if (p._pm != null && p._pmHeli(p._pm)) p._helis.Add(c.gameObject);
        }

        object PsOf(object pm) { var gm = _world.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null; return ps != null && ReferenceEquals(_psPolice(ps), pm) ? ps : null; }

        void OnChase(object pm)
        {
            var ps = PsOf(pm); if (ps == null || !_psChase(ps)) return;
            PoliceIncident cur;
            if (_book.TryActive(Slot, out cur)) { Poll(pm, true); return; }
            _pm = pm; _arrestPending = false;
            _carIds.Clear(); _cars.Clear(); _helis.Clear();
            var pre = new List<int>();
            var cops = _pmCops(pm) as IList;
            if (cops != null) foreach (var c in cops) { var u = c as UnityEngine.Object; if (u != null) pre.Add(u.GetInstanceID()); }
            _ent.Open(pre);
            var i = _book.Open(Slot, _world.LocalRegion, PoliceRules.Clamp(_pmStars(pm)));
            _local = i.Id; _opened++;
            _log.Info("POLICE_INCIDENT open " + i + " (original Activate_Chase; " + pre.Count + " officer(s) already in the scene are not part of it)");
            Send(i);
            _nextPoll = Now + 1.0;
        }

        // Records the incident's entities from the original lists; sends when the summary changed.
        void Poll(object pm, bool force)
        {
            if (_local == 0 || pm == null || !ReferenceEquals(pm, _pm)) return;
            PoliceIncident i; if (!_book.TryGet(_local, out i) || i.Terminal) return;
            var cars = _pmCars(pm) as IList;
            if (cars != null) foreach (var c in cars) { var cc = c as Component; if (cc != null) AddCar(cc.gameObject); }
            int officers = 0; var cops = _pmCops(pm) as IList;
            if (cops != null) foreach (var c in cops) if (Owned(c as Component)) officers++;
            int liveCars = 0; foreach (var g in _cars) if (g != null) liveCars++;
            bool heli = false; foreach (var g in _helis) if (g != null) heli = true;
            PoliceIncident ch;
            if (_book.Change(_local, PoliceRules.Clamp(_pmStars(pm)), PoliceRules.Clamp(officers), PoliceRules.Clamp(liveCars), heli, out ch)) Send(ch);
        }

        void AddCar(GameObject g) { if (g != null && _carIds.Add(g.GetInstanceID())) { _cars.Add(g); _ent.CarCreated(g.GetInstanceID()); } }

        // W10.1: CopCar.Awake runs inside every original car creation (SpawnDelayPolice's first car AND SpawnNewPoliceCar of
        // AddNewStar / NewHouseCalled, whose cars are in no list). Recorded while this player's pursuit is active; created
        // between the arrest and the respawn (or for a terminated pursuit) -> removed at once, it never reaches the player.
        static void CarAwakePostfix(object __instance)
        {
            var p = Instance; var c = __instance as Component; if (p == null || c == null) return;
            try { p.OnCarCreated(c.gameObject); } catch (Exception ex) { p._log.Warn("POLICE car hook (" + ex.Message + ")"); }
        }

        void OnCarCreated(GameObject car)
        {
            var pm = LocalPm(); if (pm == null) return;
            PoliceIncident i;
            if (_local != 0 && ReferenceEquals(pm, _pm) && _book.TryGet(_local, out i) && !i.Terminal) { _carsHooked++; AddCar(car); return; }
            if (_ent.CarCreated(car.GetInstanceID()) == EntityDecision.RemoveLate)
            {
                _lateCars++; UnityEngine.Object.Destroy(car);
                _log.Info("POLICE late car of a terminated pursuit removed on arrival (created during the caught screen / after the arrest; it would have spawned an officer for the next pursuit)");
            }
        }

        // W10.1: officers that show up after the arrest (before the respawn) or belong to a car of a terminated pursuit are
        // removed from spawned_policemen + destroyed; stripped copies of the other player's police never belong in the list.
        // Runs 1 Hz while there is something to watch (arrest pending, dead cars known); a few list entries per pass.
        void Sweep(object pm, string why)
        {
            var cops = pm != null ? _pmCops(pm) as IList : null; if (cops == null) return;
            int late = 0, copies = 0;
            for (int k = cops.Count - 1; k >= 0; k--)
            {
                var cop = cops[k] as Component;
                if (cop == null) { cops.RemoveAt(k); continue; }
                if (cop.gameObject.name.StartsWith(PoliceReplica.CopyPrefix, StringComparison.Ordinal)) { cops.RemoveAt(k); copies++; continue; }
                var car = _copCar(cop);
                if (_ent.Officer(cop.GetInstanceID(), car != null ? car.GetInstanceID() : 0) != EntityDecision.RemoveLate) continue;
                cops.RemoveAt(k); UnityEngine.Object.Destroy(cop.gameObject); late++;
            }
            _lateOfficers += late; _copiesInList += copies;
            if (late > 0 || copies > 0) _log.Info("POLICE " + why + ": " + late + " late officer(s) of a terminated pursuit removed" + (copies > 0 ? ", " + copies + " police copy entr(ies) dropped from the original list" : ""));
        }

        bool Owned(Component cop)
        {
            if (cop == null) return false;
            var car = _copCar(cop);
            return _ent.Owned(cop.GetInstanceID(), car != null ? car.GetInstanceID() : 0);
        }

        // ---- arrest / end ----
        // DeathSync.OnCaughtBegin (first GotCaught of the episode). Terminates this player's incident and removes its entities now.
        internal void OnCaught(int reason, bool police)
        {
            if (!_ok) return;
            var pm = LocalPm();
            var ps = pm != null ? PsOf(pm) : null;
            bool chase = ps != null && _psChase(ps);
            PoliceIncident i;
            bool active = _local != 0 && _book.TryGet(_local, out i) && !i.Terminal && ReferenceEquals(pm, _pm);
            if (!active && chase && pm != null) { OnChase(pm); active = _local != 0; }   // pursuit that started before this session hooked it
            if (!active) _pm = pm;   // the pending arrest belongs to this scene's Police_Manager (a scene change clears it)
            _arrestPending = true; _ent.ArrestBegin();
            if (!active) return;
            EndLocal(PoliceRules.CaughtState(police), true, "GotCaught(" + reason + ")");
        }

        // DeathSync respawn finished (caught state undone): new pursuits are legitimate again.
        internal void OnRespawned()
        {
            if (!_ok) return;
            if (_local != 0) { PoliceIncident i; if (_book.TryGet(_local, out i) && !i.Terminal) EndLocal(IncidentState.Ended, true, "respawn"); }
            var pm = LocalPm(); if (pm != null && ReferenceEquals(pm, _pm)) Sweep(pm, "respawn");   // nothing of the old pursuit may meet the respawned player
            _arrestPending = false; _ent.Respawned();
        }

        void EndLocal(IncidentState state, bool remove, string why)
        {
            PoliceIncident i;
            if (_local == 0 || !_book.Terminate(_local, state, out i)) return;
            var t0 = Stopwatch.GetTimestamp();
            _epoch++;   // every pending original coroutine step of the incident is refused from now on
            int o = 0, c = 0, h = 0;
            if (remove && _pm != null && ReferenceEquals(_pm, LocalPm())) RemoveEntities(_pm, out o, out c, out h);
            _lastTermMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (state == IncidentState.Escaped) _escaped++; else _terminated++;
            _log.Info("POLICE_INCIDENT terminate " + i + " by " + why + (remove ? ": removed at once " + o + " officer(s), " + c + " car(s), " + h + " helicopter(s), pending spawns cancelled" : "") + " in " + _lastTermMs.ToString("0.00") + " ms");
            Send(i);
            _ent.Terminate(state != IncidentState.Escaped);   // arrest / end: late officers of these cars are removed on arrival; an escape keeps the original drive-away
            _local = 0; _carIds.Clear(); _cars.Clear(); _helis.Clear();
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

        // ---- network ----
        void Send(PoliceIncident i)
        {
            if (!_node.IsConnected) return;
            _w.Reset(); PoliceIncidentCodec.Write(_w, i);
            _node.Send(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable); _sent++;
        }

        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (type != (byte)MsgType.PoliceIncident || !_ok) return;
            _recv++;
            PoliceIncident i;
            if (!PoliceIncidentCodec.TryRead(r, out i)) { _malformed++; return; }
            if (i.Target == Slot) { _ownRejected++; return; }   // this PC is the only source of its own player's incidents
            var res = _book.Apply(i);
            if (res == IncidentApply.Accepted) _log.Info("POLICE_INCIDENT remote " + i);
            else if (res != IncidentApply.Duplicate) _log.Info("POLICE_INCIDENT remote " + i + " rejected (" + res + ")");
        }

        public void Update()
        {
            if (!_ok) return;
            bool conn = _node.IsConnected;
            if (conn != _wasConnected)
            {
                _wasConnected = conn;
                if (conn) { PoliceIncident i; if (_local != 0 && _book.TryGet(_local, out i) && !i.Terminal) Send(i); }
                else { int n = _book.DropSlot((byte)(Slot == 1 ? 2 : 1)); if (n > 0) _log.Info("POLICE_INCIDENT " + n + " remote incident(s) ended with the disconnect"); }
            }
            var pm = LocalPm();
            if (!ReferenceEquals(pm, _pm) && (_local != 0 || _arrestPending || _pm != null))
            {
                // scene change (jail / hideout / load): the original Police_Manager and its pursuit are gone with the scene
                if (_local != 0) EndLocal(IncidentState.Ended, false, "scene change");
                _arrestPending = false; _pm = pm; _steps.Clear(); _ent.SceneChanged();
                return;
            }
            if (_local != 0 && Now >= _nextPoll) { _nextPoll = Now + 1.0; Poll(pm, false); }
            if (_local == 0 && pm != null && Now >= _nextSweep) { _nextSweep = Now + 1.0; Sweep(pm, _arrestPending ? "caught screen" : "after the pursuit"); }
        }

        public string Stats
        {
            get
            {
                return "POLICE_STATS incidents opened " + _opened + " escaped " + _escaped + " endedNoCredit " + _endedNoCredit + " (credit hooks " + _creditHooks + "/2)" + " terminated " + _terminated + " removed officers " + _removedOfficers + " cars " + _removedCars
                    + " helis " + _removedHelis + " stepsCancelled " + _stepsCancelled + " endChaseRefused " + _endChaseRefused + " lastTerm " + _lastTermMs.ToString("0.00") + " ms sent " + _sent
                    + " recv " + _recv + " rejected " + _book.Rejected + " ownRejected " + _ownRejected + " malformed " + _malformed + " book " + _book.Count
                    + " carsAtAwake " + _carsHooked + " lateCars " + _lateCars + " lateOfficers " + _lateOfficers + " copiesDroppedFromList " + _copiesInList + (_arrestPending ? " (arrest pending)" : "");
            }
        }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            if (_ok) _node.MessageReceived -= OnMessage;
            _ok = false; _steps.Clear();
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
