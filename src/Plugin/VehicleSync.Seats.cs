// W11.4 QA3. Only the simulator brakes. The host retains the seat until the
// existing passenger exit succeeds. No PS pursuit fields or body velocities are written.
using System;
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

        bool BothClear()
        {
            var n = NerWorld.Instance;
            return _seatHook != null && !DeathSync.LocalDown && n != null && n.Enc.SeatsClear()
                && _players != null && _players.RemoteSeatClear();
        }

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

        // EVP.VehicleController.FixedUpdate IL_0028 / 0043 consumes these inputs.
        // Leave steering, contact, suspension and braking forces to the original controller.
        struct Pedals { public bool Applied; public float Gas, Brake; }
        static void BrakePrefix(object __instance, out Pedals __state)
        {
            __state = default(Pedals);
            var v = Current;
            if (v == null || !ReferenceEquals(__instance, v._braking)) return;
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

        void SeatSafetyFrame()
        {
            object braking = null;
            _stopCar = null;
            for (int i = 0; i < _local.Count; i++)
            {
                var car = _local[i];
                VehicleRecord r;
                if (!Rec(car.Id, out r) || r.Region != _world.LocalRegion || r.Passenger == 0 || r.Reserved || JointHolds(car.Id) || (_hasTrip && _trip.Active && _trip.Car == car.Id)) continue;
                // The cached view avoids allocating StateEntry keys while a ride is clear.
                if (!r.ReleaseRider && BothClear()) continue;
                if (_host && !r.ReleaseRider && _world.Host.Fleet.CheckOccupancy(car.Id, _world.Host.Outbox))
                {
                    _world.FlushOutbox();
                    _log.Info("PASSENGER host requested safe release of " + CarName(car.Id));
                }
                if (!car.Mine || car.IsProxy || !car.Active || car.Car == null || r.PassengerPending || _drivetrain == null) continue;
                braking = _drivetrain(car.Car);
                if (r.ReleaseRider && braking != null) _stopCar = car;
            }
            if (!ReferenceEquals(braking, _braking))
                _log.Info(braking == null ? "PASSENGER controlled stop ended" : "PASSENGER controlled stop for safe exit");
            _braking = braking;
        }
    }
}
