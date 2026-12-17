// W11.4 QA3 shared-seat safety + seat reliability. Only the simulator brakes. The host retains the seat until the
// existing passenger exit succeeds. No PS pursuit fields or body velocities are written.
// Seat reliability (0.38.4-QA3SEAT):
//   - tri-state occupants (SeatStatus): a CONFIRMED pursuit releases the passenger; an UNKNOWN state only blocks new seating.
//   - event-driven: NerEncounters.SeatStateChanged (original Activate_Chase on this PC, the teammate's reliable report) evaluates
//     at once instead of waiting for the next frame; the holder brakes on a confirmed pursuit before the host's latch arrives.
//   - the holder measures standstill on the original body (ExitStopGate, 0.1 s) and streams at 10 Hz while it holds a car for an
//     exit, so the passenger acts on a current acknowledgement (no second stationary wait, no 2 s parked heartbeat).
//   - SEATREL timing lines: per-PC monotonic Stopwatch offsets of every step of one release sequence.
using System;
using System.Diagnostics;
using HarmonyLib;
using TS2MP.Shared;

namespace TS2MP.Plugin
{
    internal sealed partial class VehicleSync
    {
        Harmony _seatHook;
        object _braking;
        LocalCar _stopCar;
        Action<object, float> _seatThrottle, _seatBrake;
        NerEncounters _seatEnc; Action _seatSub;
        bool _seatLive; SeatWanted _seatLast = SeatWanted.Clear;
        readonly ReleaseTimeline _rel = new ReleaseTimeline(Stopwatch.Frequency);
        public const double ExitFreshSeconds = 0.5, ExitStreamSeconds = 0.1, ReplicaSettled = 0.1;

        // Pair status for shared seats (both players). Unknown while the brake hook is missing (shared seating disabled).
        SeatWanted SeatState()
        {
            var n = NerWorld.Instance;
            if (_seatHook == null || n == null || _players == null) return SeatWanted.Unknown;
            EncounterState rep; bool known = n.Enc.TeammateReport(out rep);
            return SeatStatus.Combine(n.Enc.LocalSeat(), _players.RemoteSeatState(known, rep.Stars, rep.Active));
        }

        // New shared seating (entry, confirmation, joint seat): confirmed clear only.
        bool BothClear() { return SeatStatus.MayEnter(SeatState()); }

        void InstallSeatBrake()
        {
            try
            {
                BindDriveDiag();
                _seatThrottle = Fast.Setter<float>(_evpT, "throttleInput");
                _seatBrake = Fast.Setter<float>(_evpT, "brakeInput");
                if (_seatThrottle == null || _seatBrake == null || _evpThrottle == null || _evpBrakeIn == null || _drivetrain == null)
                    throw new InvalidOperationException("EVP inputs unavailable");
                var hook = new Harmony("com.ts2mp.multiplayer.w114seat");
                hook.Patch(AccessTools.Method(_evpT, "FixedUpdate", Type.EmptyTypes),
                    new HarmonyMethod(AccessTools.Method(typeof(VehicleSync), "BrakePrefix")),
                    new HarmonyMethod(AccessTools.Method(typeof(VehicleSync), "BrakePostfix")));
                _seatHook = hook;
            }
            catch (Exception ex) { _log.Error("PASSENGER shared entry disabled, EVP brake hook failed", ex); }
        }

        // NerWorld is created per session: follow its encounter book (subscription released in Dispose / on a new world).
        void SeatSubscribe()
        {
            var n = NerWorld.Instance; var enc = n != null ? n.Enc : null;
            if (ReferenceEquals(enc, _seatEnc)) return;
            SeatUnsubscribe();
            if (enc == null) return;
            _seatSub = OnSeatStateChanged;
            enc.SeatStateChanged += _seatSub;
            _seatEnc = enc;
        }
        void SeatUnsubscribe()
        {
            if (_seatEnc != null && _seatSub != null) _seatEnc.SeatStateChanged -= _seatSub;
            _seatEnc = null; _seatSub = null;
        }
        void OnSeatStateChanged()
        {
            if (!_seatLive) return;   // only while the fleet scene is bound (the same gate as the per-frame call)
            EnsureView();
            SeatSafetyFrame();
        }

        // EVP.VehicleController.FixedUpdate IL_0028 / 0043 consumes these inputs.
        // Leave steering, contact, suspension and braking forces to the original controller.
        object _claimBrake;
        struct Pedals { public bool Applied; public float Gas, Brake; }
        static void BrakePrefix(object __instance, out Pedals __state)
        {
            __state = default(Pedals);
            var v = Current;
            if (v == null || (!ReferenceEquals(__instance, v._braking) && !ReferenceEquals(__instance, v._claimBrake))) return;
            __state.Gas = v._evpThrottle(__instance);
            __state.Brake = v._evpBrakeIn(__instance);
            __state.Applied = true;
            v._seatThrottle(__instance, 0f);
            v._seatBrake(__instance, 1f);
        }
        static void BrakePostfix(object __instance, Pedals __state)
        {
            var v = Current;
            if (!__state.Applied || v == null) return;
            v._seatThrottle(__instance, __state.Gas);
            v._seatBrake(__instance, __state.Brake);
        }

        void RelMark(ushort car, ReleaseMark m, long ticks, string detail)
        {
            double ms = _rel.Mark(car, m, ticks);
            if (ms >= 0) _log.Info("SEATREL " + CarName(car) + " " + m + " +" + ms.ToString("0.0") + " ms" + (detail != null ? " (" + detail + ")" : ""));
        }
        void RelEnd(string why)
        {
            if (!_rel.Open) return;
            _log.Info("SEATREL " + CarName(_rel.Car) + " sequence " + why + ": " + _rel.Summary());
            _rel.Reset();
        }

        void SeatSafetyFrame()
        {
            SeatSubscribe();
            long ticks = Stopwatch.GetTimestamp();
            bool computed = false; SeatWanted state = SeatWanted.Clear;
            LocalCar pick = null; int best = -1; bool need = false;
            for (int i = 0; i < _local.Count; i++)
            {
                var car = _local[i];
                VehicleRecord r;
                if (!Rec(car.Id, out r) || r.Region != _world.LocalRegion || r.Passenger == 0 || r.Reserved || JointHolds(car.Id) || (_hasTrip && _trip.Active && _trip.Car == car.Id)) continue;
                // The cached view avoids allocating StateEntry keys while a ride is clear.
                if (!computed) { state = SeatState(); computed = true; }
                bool release = r.ReleaseRider;
                if (!release && !SeatStatus.MustRelease(state)) continue;   // clear or unknown: an unknown state never evicts
                need = true;
                long at = _seatEnc != null && _seatEnc.ChangedAt != 0 && ticks - _seatEnc.ChangedAt < 2 * Stopwatch.Frequency ? _seatEnc.ChangedAt : ticks;
                if (!_rel.Has(ReleaseMark.Wanted)) RelMark(car.Id, ReleaseMark.Wanted, release ? ticks : at, release ? "release already committed" : "confirmed pursuit");
                if (_host && !release && _world.Host.Fleet.CheckOccupancy(car.Id, _world.Host.Outbox))
                {
                    _world.FlushOutbox();
                    release = true;
                    RelMark(car.Id, ReleaseMark.Latched, Stopwatch.GetTimestamp(), "host committed ReleaseRider");
                    _log.Info("PASSENGER host requested safe release of " + CarName(car.Id));
                }
                if (release && !_rel.Has(ReleaseMark.LatchSeen)) RelMark(car.Id, ReleaseMark.LatchSeen, Stopwatch.GetTimestamp(), "ReleaseRider in the committed record");
                bool cand = car.Mine && !car.IsProxy && car.Active && car.Car != null && !r.PassengerPending && _drivetrain != null;
                int rank = StopPick.Rank(cand, release, r.Driver == _me);
                if (rank > best) { best = rank; pick = car; }
            }
            if (computed && state != _seatLast) { _log.Info("PASSENGER occupants " + _seatLast + " -> " + state + (state == SeatWanted.Unknown ? " (new shared seating blocked, nobody removed)" : "")); _seatLast = state; }
            object braking = pick != null ? _drivetrain(pick.Car) : null;
            _stopCar = braking != null ? pick : null;
            if (!ReferenceEquals(braking, _braking))
            {
                if (braking != null) { RelMark(pick.Id, ReleaseMark.Brake, Stopwatch.GetTimestamp(), "native EVP service brake, throttle 0"); _log.Info("PASSENGER controlled stop for safe exit of " + CarName(pick.Id)); }
                else _log.Info("PASSENGER controlled stop ended");
            }
            _braking = braking;
            if (!need && _rel.Open && _ride == null)
            {
                if (_rel.Has(ReleaseMark.LatchSeen)) RelMark(_rel.Car, ReleaseMark.SeatFreed, Stopwatch.GetTimestamp(), null);
                RelEnd(_rel.Has(ReleaseMark.LatchSeen) ? "complete (holder)" : "cancelled before a release was committed");
            }
        }

        // The simulator acknowledged a standstill for the exit (its original body, ExitStopGate) in a current snapshot, and this
        // PC's replica has reached that pose: one stationary check, measured where the car is simulated.
        bool HolderStopped(LocalCar lc, double now)
        {
            return lc.Remote.ExitStopped && lc.FollowRecv >= 0 && now - lc.FollowRecv < ExitFreshSeconds && lc.T != null
                && UnityEngine.Vector3.Distance(lc.T.position, new UnityEngine.Vector3(lc.Remote.LastPos.X, lc.Remote.LastPos.Y, lc.Remote.LastPos.Z)) < ReplicaSettled;
        }
    }
}
