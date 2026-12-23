// 0.1.8 stealable campaign cars as shared vehicles (ids VehicleIds.StolenBase + catalog index; host rules: WorldHost.SetStolenCars).
// The ORIGINAL region-scene CarController is used on both PCs: the holder simulates it, the other PC presents it kinematic (observed mode of the
// permanent cars) with the same seat, door, stream, wanted and safe-exit code. Different from a permanent car:
//   - the object belongs to its building: it is presented while that building is active here; once the car was moved or is driven it is
//     detached from the building like CarController.EnterVehicle IL_0001 does (transform.SetParent(null));
//   - GameManager.Car, the fuel tank, storage, hideout layout and travel never refer to it (the original also burns the player's one tank);
//   - it is never deactivated here: a delivered car is hidden by StolenCarSync, exactly like CarController.Start does after a reload.
// Cost: one scene search per region load, then one pass over at most three cars per second; everything else runs in the existing loops.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class VehicleSync
    {
        static Type _stolenCarT; static Func<object, bool> _isStealable; static Func<object, string> _stolenName;
        UnityEngine.Object _stolenGm; double _nextStolen, _followHomeAt = -1; int _stolenTries;
        internal int StolenVersion { get; private set; }                          // bound cars or their activity changed (TheftSync)

        static bool ResolveStolen()
        {
            if (_isStealable != null) return true;
            _stolenCarT = AccessTools.TypeByName("CarController"); if (_stolenCarT == null) return false;
            _stolenName = Fast.Getter<string>(_stolenCarT, "car_name"); _isStealable = Fast.Getter<bool>(_stolenCarT, "is_stealable");
            return _isStealable != null && _stolenName != null;
        }

        void StolenFrame(double now, UnityEngine.Object gm, int region)
        {
            if (!TravelRules.StealRegion(region) || now < _nextStolen) return;
            _nextStolen = now + 1.0;
            if (!ReferenceEquals(_stolenGm, gm)) { BindStolen(gm, region); return; }
            for (int i = 0; i < _local.Count; i++)
            {
                var lc = _local[i]; if (!VehicleIds.IsStolen(lc.Id) || lc.Car == null || lc.Active == lc.WasActive) continue;
                lc.WasActive = lc.Active; StolenActive(lc); _reconcile = true; StolenVersion++;
            }
        }

        void BindStolen(UnityEngine.Object gm, int region)
        {
            if (!ResolveStolen()) { _stolenGm = gm; _log.Warn("STOLEN original members not found: stealable cars stay per PC"); return; }
            int expected = 0, found = 0; foreach (var c in StolenCarCatalog.All) if (c.Region == region) expected++;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_stolenCarT, true))
            {
                var car = o as Component; if (car == null || _isPlayerCar(car) || !_isStealable(car)) continue;
                var c = StolenCarCatalog.Find(_stolenName(car)); if (c == null || c.Region != region) continue;
                ushort id = VehicleIds.FromStolen(c.Index); bool dup = false; foreach (var l in _local) if (l.Id == id) dup = true;
                found++; if (dup) continue;
                var lc = new LocalCar { Id = id, Kind = VehicleIds.StolenKind(c.Index), Field = "stolen", Car = car, Go = car.gameObject, T = car.transform, Rb = car.GetComponent<Rigidbody>(), Unlocked = false, Placed = true };
                lc.WasActive = lc.Active; lc.Origin = lc.T.position; StolenActive(lc); _local.Add(lc);
                _log.Info("STOLEN bound " + c.Name + " (vehicle " + id + ", '" + lc.Go.name + "', original carNr " + _carNr(car) + (lc.Active ? "" : ", building inactive") + ")");
            }
            if (found < expected && ++_stolenTries < 5) return;                    // the region scene may still be activating its objects
            _stolenGm = gm; _stolenTries = 0; ProbeSeats(); _reconcile = true; StolenVersion++; _viewRev = uint.MaxValue;
            if (found < expected) _log.Info("STOLEN " + found + " of " + expected + " original cars exist in " + Regions.Name(region));
        }

        void StolenActive(LocalCar lc) { if (lc.Active) try { _startVoid(lc.Car); } catch (Exception ex) { _log.Warn("STOLEN StartVoid failed for " + CarName(lc.Id) + ": " + ex.Message); } }   // guarded by the original's startCalled

        // Passenger seat of a car without an original associate seat (seven of eight): the driver anchor mirrored to the other front seat.
        void StolenPassengerSeat(LocalCar lc, bool hasSit, Vec3 sit, Quat sitRot, Dictionary<int, Vec3> adjust)
        {
            int index = VehicleIds.StolenIndex(lc.Id); if (index < 0 || lc.HasPassengerRoot || !SeatRules.HasMirroredSeat(index, hasSit, sit) || !lc.Seat.Valid) return;
            lc.PassengerSeat = SeatRules.Mirrored(lc.Seat); lc.HasPassengerRoot = true;
            Vec3 d; adjust.TryGetValue(lc.Kind, out d);                             // config PassengerSeatAdjust, key 224 + catalog index
            lc.PassengerRootPos = new Vec3(-sit.X + d.X, sit.Y + d.Y, sit.Z + d.Z); lc.PassengerRootRot = sitRot;
        }

        void ReconcileStolen(LocalCar lc, VehicleRecord r, int region, UnityEngine.Object ps, Component cur)
        {
            if (r.Region != region)
            {   // delivered (or not yet known): the driver's trip home and StolenCarSync own the object now
                if (lc.Observed) ExitObserved(lc);
                if (lc.Mine || lc.Pres != CarPresentation.Hidden) _log.Info("STOLEN " + CarName(lc.Id) + " is no longer shared here (" + r + ")");
                lc.Mine = false; lc.ExitRequested = false; lc.Pres = CarPresentation.Hidden; return;
            }
            bool mine = r.Holder == _me; uint gen = _view.AuthGen(lc.Id);
            if (mine != lc.Mine || gen != lc.StopGeneration) { lc.StopGeneration = gen; lc.StopGate.Reset(); lc.StopFlagSent = false; }
            if (mine != lc.Mine)
            {
                _log.Info("STOLEN " + CarName(lc.Id) + (mine ? " now simulated here (" : " not simulated here (") + r + ")");
                lc.Policy.Reset(); lc.Park.Reset(); lc.Latch.Reset(); lc.Remote.Clear(); lc.Mine = mine;
            }
            if (r.Holder == 0) return;                                             // holder assignment in flight
            Detach(lc, r, region);
            if (mine)
            {
                if (lc.Observed) HandoverExit(lc);
                lc.Pres = CarPresentation.Real; return;
            }
            if (lc.Active && ReferenceEquals(cur, lc.Car) && _sitting(lc.Car))
            {
                if (!lc.ExitRequested) { lc.ExitRequested = true; _log.Warn("STOLEN " + CarName(lc.Id) + " must be released (" + r + "): leaving it first"); _exitNow(lc.Car); }
                return;
            }
            lc.ExitRequested = false;
            if (!lc.Active) return;                                                // its building is not active on this PC and the car still stands in it
            if (!lc.Observed) { EnterObserved(lc, region, ps); _log.Info("STOLEN " + CarName(lc.Id) + " observed (" + r + ")"); }
            lc.Pres = CarPresentation.RemoteVisual;
        }

        // A car that was moved or is being driven no longer depends on its building being active here.
        void Detach(LocalCar lc, VehicleRecord r, int region)
        {
            if (lc.Detached || lc.T == null) return;
            ParkRecord p; bool pose = _view.TryGetPark(lc.Id, out p) && p.HasPose && p.Region == region; var at = new Vector3(p.Pos.X, p.Pos.Y, p.Pos.Z);
            if (r.Driver == 0 && (!pose || (at - lc.Origin).sqrMagnitude < 4f)) return;
            bool was = lc.Active; lc.Detached = true;
            if (lc.T.parent != null) lc.T.SetParent(null, true);
            if (!lc.Go.activeSelf) lc.Go.SetActive(true);
            if (was) return;
            if (pose)
            {
                var rot = new Quaternion(p.Rot.X, p.Rot.Y, p.Rot.Z, p.Rot.W); lc.T.SetPositionAndRotation(at, rot);
                if (lc.Rb != null) { lc.Rb.position = at; lc.Rb.rotation = rot; if (!lc.Rb.isKinematic) { lc.Rb.velocity = Vector3.zero; lc.Rb.angularVelocity = Vector3.zero; } }
            }
            lc.WasActive = true; StolenActive(lc); StolenVersion++;
            _log.Info("STOLEN " + CarName(lc.Id) + " taken out of its inactive building (" + r + ")");
        }

        // ---- delivery ----
        // Host, before the original trip home of Player 1 starts / after every change of the committed delivery book.
        internal void StolenDelivered(int index) { if (_host && _world.Host != null) { _world.Host.StolenDelivered(index, _world.Clock); _world.FlushOutbox(); } }
        internal void StolenBook(StolenCarBook b) { if (_host && _world.Host != null) _world.Host.SetStolenCars(b, _world.Clock); }

        // The seated passenger of a delivered car: out of the seat, then the same original trip home (GameManager.SelectHideout, a scripted
        // transition without a travel request, like the driver's own delivery).
        void FollowDelivery(double now, UnityEngine.Object gm)
        {
            if (_ride != null && _ride.Stage == RideStage.Seated && VehicleIds.IsStolen(_ride.Id))
            {
                VehicleRecord r; if (!Rec(_ride.Id, out r) || r.Region != Regions.None) return;
                _log.Info("STOLEN " + CarName(_ride.Id) + " was delivered by the driver: the passenger comes along to the hideout");
                ForceExitRide("the stolen car was delivered", false); _followHomeAt = now + 0.25; return;
            }
            if (_followHomeAt < 0 || now < _followHomeAt) return;
            _followHomeAt = -1; MethodInfo m; var ps = _gmPS(gm);
            if (ps == null || _psOpened(ps) || _psCaught(ps) || _psInVehicle(ps) || !TravelHooks.SelectByDest.TryGetValue(TravelRules.Hideout, out m)) { _log.Info("STOLEN trip home of the passenger not possible right now: stays in the region on foot"); return; }
            try { m.Invoke(gm, null); } catch (Exception ex) { _log.Error("STOLEN trip home of the passenger failed (stays in the region on foot)", ex); }
        }

        // ---- TheftSync ----
        internal int StolenCount { get { return _local.Count; } }
        internal bool StolenAt(int i, out int index, out Component car)
        {
            index = -1; car = null; if (i < 0 || i >= _local.Count) return false; var lc = _local[i];
            if (!VehicleIds.IsStolen(lc.Id) || lc.Car == null || !lc.Active) return false; index = VehicleIds.StolenIndex(lc.Id); car = lc.Car; return true;
        }
        internal int StolenIndexOf(object car) { if (car != null) for (int i = 0; i < _local.Count; i++) if (ReferenceEquals(_local[i].Car, car)) return VehicleIds.StolenIndex(_local[i].Id); return -1; }
    }
}
