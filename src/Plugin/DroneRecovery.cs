// W7.2 / W8 Part 5: crashed-drone recovery (story14 / index 18 two-PC test: after the signal was lost Player 2 could not pick
// its drone up again).
// Original (verified 1.27c IL, DroneManager.ActivateDrone IL_051f..IL_05e5): deactivation out of signal range ->
//   Instantiate(assigned_drone_script.drop_object, droneObj.position, identity) + SetActive + Pickupable.drone_icon on, then
//   UnassignDrone and warning "you_lost_drone"; item_amount is NOT restored (in range: IL_054c item_amount + 1, weight).
//   The lost drone is that runtime Pickupable; its original pickup (Pickupable.<PickingItem> -> DronePickedUp -> AssignDrone)
//   gives it back.
// Cause: WorldLootSync's v0.16.1 Player-2 rule refuses every runtime object outside the scene catalog ("a local pickup would
//   duplicate the reward"), so Player 2's own crashed drone stayed on the ground forever.
// Fix (bridge only, the original pickup / assign run unchanged):
//   - prefix / postfix on ActivateDrone detect exactly that branch (active before, assigned before, unassigned after) and
//     remember the instantiated Pickupable (item_ID = the drone item, at the drone position) by instance id;
//   - WorldLootSync.AllowPick lets Player 2 pick up exactly that object (LocalOwnDrop: it exists only on its own PC, the
//     other player never sees it, so no duplicate is possible); the original pickup destroys it -> exactly once;
//   - Player 2's inventory report keeps counting the lost drone as owned while it lies there (as during a flight, W6B.1), so a
//     disconnect / crash / restart before the pickup never loses it from the host-owned record (the next restore puts it in
//     the backpack); W9: when the world copy disappears without a pickup, only a DEATH transition (Home / Jail) returns it once
//     (a death never removes the owned drone); a voluntary scene change loses it like the original (no repair bypass).
//   Player 1 (host) keeps the original rule unchanged (its pickups were never refused; its save is the original's).
// Cost: two field reads per ActivateDrone call (player action), one OverlapSphere on a loss, one alive check per second.
using System;
using System.Collections;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class DroneRecovery : IDisposable
    {
        internal static DroneRecovery Instance;
        readonly InstanceLog _log; readonly bool _host; Harmony _h; bool _ok;
        static Func<object, bool> _dmActivated; static Func<object, object> _dmAssigned, _dmDroneObj, _dmPS;
        static Func<object, int> _itemId, _itemAmount, _pickId; static Action<object, int> _setItemAmount; static Func<object, float> _itemWeight;
        static Func<object, float> _psWeight; static Action<object, float> _psSetWeight;
        static Type _pickT;
        // the pending lost drone of THIS player (at most one: one assigned drone)
        int _lostObj; GameObject _lostGo; object _lostItem, _lostPs; int _lostItemId; double _nextCheck;
        // ActivateDrone call state (prefix -> postfix)
        bool _preActive; object _preItem; Vector3 _prePos;
        long _losses, _recovered, _returned, _missed, _abandoned; bool _downSeen;

        public bool Ready { get { return _ok; } }

        public DroneRecovery(InstanceLog log, bool host)
        {
            _log = log; _host = host;
            try
            {
                var dm = AccessTools.TypeByName("DroneManager"); var it = AccessTools.TypeByName("ItemID"); var ps = AccessTools.TypeByName("PlayerScript"); _pickT = AccessTools.TypeByName("Pickupable");
                var act = dm != null ? AccessTools.Method(dm, "ActivateDrone", Type.EmptyTypes) : null;
                _dmActivated = Fast.Getter<bool>(dm, "activated"); _dmAssigned = Fast.Getter<object>(dm, "assigned_drone_script"); _dmDroneObj = Fast.Getter<object>(dm, "droneObj"); _dmPS = Fast.Getter<object>(dm, "PS");
                _itemId = Fast.Getter<int>(it, "item_ID"); _itemAmount = Fast.Getter<int>(it, "item_amount"); _setItemAmount = Fast.Setter<int>(it, "item_amount"); _itemWeight = Fast.Getter<float>(it, "item_weight");
                _psWeight = Fast.Getter<float>(ps, "currentWeight"); _psSetWeight = Fast.Setter<float>(ps, "currentWeight");
                _pickId = _pickT != null ? Fast.Getter<int>(_pickT, "item_ID") : null;
                _psPassing = Fast.Getter<bool>(ps, "passingTimeOn"); _psPmb = Fast.Getter<object>(ps, "PMB"); _psWarn = Fast.Getter<object>(ps, "warningSpawner");
                var wst = AccessTools.TypeByName("WarningTextSpawner"); _spawnWarning = wst != null ? AccessTools.Method(wst, "SpawnWarning", new[] { typeof(string) }) : null;
                if (act == null || _dmActivated == null || _dmAssigned == null || _dmDroneObj == null || _dmPS == null || _itemId == null || _itemAmount == null || _setItemAmount == null
                    || _itemWeight == null || _psWeight == null || _psSetWeight == null || _pickId == null)
                { _log.Warn("DRONE recovery API incomplete: a crashed drone keeps the original / v0.16.1 pickup rules"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.dronerecovery");
                _h.Patch(act, new HarmonyMethod(AccessTools.Method(typeof(DroneRecovery), "ActPrefix")), new HarmonyMethod(AccessTools.Method(typeof(DroneRecovery), "ActPostfix")));
                _ok = true; Instance = this;
                _log.Info("DRONE crash recovery ready (" + (_host ? "host: original rules, diagnostics only" : "Player 2: own crashed drone pickable exactly once, counted as owned until then") + ")");
            }
            catch (Exception ex) { _log.Error("DRONE recovery init failed (original rules)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        static bool Alive(object o) { var u = o as UnityEngine.Object; return u != null && u; }

        // W9.1 (WP6): the original refuses a launch while PS.is_in_vehicle (ActivateDrone IL_00b3..IL_0103, not yet activated,
        // not passing time, PMB enabled -> WarningTextSpawner.SpawnWarning("cant_launch_drone_location"), return). A
        // multiplayer passenger never has is_in_vehicle (VehicleSync seats it on the original car without CarController
        // entry), so the same refusal is applied while VehicleSync reports a ride (requested / granted / seated / exiting):
        // same warning, same conditions, nothing consumed, no drone camera. Landing an already active drone is untouched.
        internal static Func<bool> PassengerRiding;
        static Func<object, bool> _psPassing; static Func<object, object> _psPmb, _psWarn; static System.Reflection.MethodInfo _spawnWarning;
        static long _passengerRefusals;

        static bool PassengerRefuses(object dm)
        {
            var ride = PassengerRiding; if (ride == null || !ride()) return false;
            if (_dmActivated(dm)) return false;   // an active drone may still be landed / ended (original deactivation path)
            var ps = _dmPS(dm);
            if (ps == null) return false;
            bool passing = _psPassing != null && _psPassing(ps);
            var pmb = _psPmb != null ? _psPmb(ps) as Behaviour : null;
            if (!passing && pmb != null && pmb.enabled)
            {
                var ws = _psWarn != null ? _psWarn(ps) : null;
                if (ws != null && _spawnWarning != null) { try { _spawnWarning.Invoke(ws, new object[] { "cant_launch_drone_location" }); } catch { } }
            }
            _passengerRefusals++;
            var d = Instance; if (d != null) d._log.Info("DRONE launch refused while riding as passenger (original in-vehicle rule, warning 'cant_launch_drone_location'; nothing consumed)");
            return true;
        }

        static bool ActPrefix(object __instance)
        {
            var d = Instance; if (d == null) return true;
            try { if (PassengerRefuses(__instance)) { d._preItem = null; d._preActive = false; return false; } } catch (Exception ex) { d._log.Warn("DRONE passenger check failed (" + ex.Message + ")"); }
            try
            {
                d._preActive = _dmActivated(__instance); d._preItem = _dmAssigned(__instance);
                var go = _dmDroneObj(__instance) as GameObject; d._prePos = go != null ? go.transform.position : Vector3.zero;
            }
            catch { d._preActive = false; d._preItem = null; }
            return true;
        }

        static void ActPostfix(object __instance)
        {
            var d = Instance; if (d == null) return;
            try
            {
                if (!DroneRecoveryRules.IsLoss(d._preActive, Alive(d._preItem), _dmActivated(__instance), Alive(_dmAssigned(__instance)))) return;
                d.OnLoss(__instance);
            }
            catch (Exception ex) { d._log.Error("DRONE loss detection failed", ex); }
            finally { d._preItem = null; }
        }

        void OnLoss(object dm)
        {
            _losses++;
            int id = _itemId(_preItem);
            GameObject found = null; float best = float.MaxValue;
            foreach (var c in Physics.OverlapSphere(_prePos, 3f, ~0, QueryTriggerInteraction.Collide))
            {
                var p = c != null ? c.GetComponentInParent(_pickT) as Component : null;
                if (p == null || _pickId(p) != id) continue;
                float dd = (p.transform.position - _prePos).sqrMagnitude;
                if (dd < best) { best = dd; found = p.gameObject; }
            }
            if (found == null)
                foreach (var o in UnityEngine.Object.FindObjectsOfType(_pickT))
                {
                    var p = o as Component; if (p == null || _pickId(p) != id) continue;
                    float dd = (p.transform.position - _prePos).sqrMagnitude;
                    if (dd < 25f && dd < best) { best = dd; found = p.gameObject; }
                }
            if (found == null) { _missed++; _log.Warn("DRONE lost (signal) item " + id + ": the original drop object was not found near " + _prePos + " (original rules apply)"); return; }
            _lostObj = found.GetComponent(_pickT).GetInstanceID(); _lostGo = found; _lostItem = _preItem; _lostItemId = id; _lostPs = _dmPS(dm);
            _log.Info("DRONE lost (signal) item " + id + " at " + _prePos + " in its fall at " + found.transform.position + ": original drop object '" + found.name + "' remembered"
                + (_host ? " (host)" : " - counted as owned until it is shared or picked up"));
            // W9.1 (WP7): the same original object becomes a shared world item (both PCs see it, either player recovers it once)
            var wis = WorldItemSync.Instance; string why = "shared dropped items inactive";
            if (wis != null && wis.RegisterLostDrone(found.GetComponent(_pickT), _preItem, out why)) { _shared++; if (_host) Clear(); }
            else _log.Info("DRONE crashed drone item " + id + " NOT shared (" + why + "): only its owner can pick it up (W9 rule)");
        }

        // WorldLootSync.AllowPick (Player 2): the remembered lost drone of this PC.
        internal bool IsOwnLostDrone(Component pick) { return !_host && _ok && pick != null && _lostGo != null && pick.GetInstanceID() == _lostObj; }

        internal void NotePicked(Component pick)
        {
            if (!IsOwnLostDrone(pick)) return;
            _recovered++;
            _log.Info("DRONE crashed drone item " + _lostItemId + " picked up again by its owner (original pickup / DronePickedUp)");
            Clear();
        }

        // Player2Sync.Capture: the lost drone still lying in this world counts as owned (like a flight).
        internal int PendingLostItem { get { return !_host && _lostGo != null ? _lostItemId : 0; } }

        public void Update()
        {
            if (!_ok || _lostItem == null) return;
            // W9 (WP14.2): was the player down (death / arrest episode) while the copy was still lying here? Then a following
            // scene change is the death transition (Home / Jail) - a death never removes the owned drone. Alive with the copy
            // present clears it again (a respawn in place leaves the drone where it fell).
            if (DeathSync.LocalDown) _downSeen = true; else if (_lostGo != null) _downSeen = false;
            if (Time.realtimeSinceStartup < _nextCheck) return;
            _nextCheck = Time.realtimeSinceStartup + 1.0;
            if (_lostGo != null) return;                       // still lying there
            // the world copy is gone: picked up (the coroutine destroys it after NotePicked) or the scene unloaded
            if (_host) { Clear(); return; }
            if (!Alive(_lostItem)) { Clear(); return; }
            if (!_downSeen)
            {
                // W9 (WP14.2): a voluntary scene change leaves the lost drone behind exactly like the original (ActivateDrone
                // out of range never restores item_amount; the runtime drop object dies with its scene). It is no longer
                // counted as owned (PendingLostItem 0) -> the next inventory report removes it from the host-owned record.
                _abandoned++;
                _log.Info("DRONE crashed drone item " + _lostItemId + " left behind by a voluntary scene change: lost like the original (no free return)");
                Clear();
                return;
            }
            // death transition: mirror the original "in range" branch once (IL_054c..IL_0577) so the backpack equals the record
            _setItemAmount(_lostItem, _itemAmount(_lostItem) + 1);
            if (Alive(_lostPs)) _psSetWeight(_lostPs, _psWeight(_lostPs) + _itemWeight(_lostItem));
            _returned++;
            _log.Info("DRONE crashed drone item " + _lostItemId + " not picked up before a DEATH transition (Home / Jail): returned to the backpack once (a death never removes the owned drone)");
            Clear();
        }

        // WorldItemSync: the host answered Player 2's crashed-drone registration (accepted: the world owns it now)
        internal void SharedRegistered(bool ok)
        {
            if (!ok || _lostGo == null) return;
            _log.Info("DRONE crashed drone item " + _lostItemId + " handed to the shared world registry: no longer counted in Player 2's backpack until someone recovers it");
            Clear();
        }
        long _shared;

        void Clear() { _lostObj = 0; _lostGo = null; _lostItem = null; _lostPs = null; _lostItemId = 0; _downSeen = false; }

        public string Stats { get { return "DRONE_STATS losses " + _losses + " shared " + _shared + " passengerRefusals " + _passengerRefusals + " recovered " + _recovered + " returned " + _returned + " abandoned " + _abandoned + " notFound " + _missed + (_lostGo != null ? " (one lying)" : ""); } }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
