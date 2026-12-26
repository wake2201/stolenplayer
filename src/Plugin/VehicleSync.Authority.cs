// W11.4 phase 2: one physical authority per car, momentum across a handover, drive-state diagnostics and passenger recovery.
//  - The holder streams its ORIGINAL Rigidbody velocity / angular velocity and the host-committed authority generation
//    (FleetBook.AuthGen) with every snapshot; observers reject snapshots of an older generation (VehicleSnapshotFilter).
//  - A handover in place (this PC becomes the holder of a car it observed) restores the exact saved body / EVP / wheel state
//    (ExitObserved) and then continues the previous holder's newest fresh sample: pose advanced by its age, velocity kept
//    (0.38.3 zeroed it). Stale / missing samples start at rest from the committed pose, as before.
//  - Drive diagnostics: on every driver change and every 10 s while this PC drives, the car's actual original state (Time,
//    Rigidbody, EVP controller limits / inputs, wheel colliders and contact) is logged and compared with the baseline taken when
//    this PC first drove it; a divergence (e.g. a body left kinematic, wheel colliders off, timeScale / fixedDeltaTime changed,
//    drive force / friction changed outside the original CarUpgrades / RefreshDrift) is logged as VEHICLE_DRIVE_ANOMALY.
//  - Passenger exit: ExitRecovery decides normal / recovery / stay; the recovery spot is validated ground + free capsule + a
//    clear line from the seat.
using System;
using System.Collections.Generic;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class VehicleSync
    {
        long _staleAuth, _handoverMomentum, _handoverAtRest, _exitRecoveries, _exitRecoveryFailed, _driveAnomalies;

        // ---------------------------------------------------------------- handover
        // Called instead of ExitObserved when this PC becomes the holder of a car it observed (handoff in place).
        void HandoverExit(LocalCar lc)
        {
            VehicleSnapshot s; double senderT; bool has = lc.Follow.Newest(out s, out senderT);
            double age = has ? Now - lc.Follow.LocalTimeOf(senderT) : -1;
            uint gen = _view.AuthGen(lc.Id);
            ExitObserved(lc);   // exact saved Rigidbody / EVP / wheel collider / collider / input state
            if (lc.Rb == null || lc.Rb.isKinematic) { _handoverAtRest++; return; }
            if (!HandoverRules.UseMomentum(has, age, s.Gen, gen))
            {
                _handoverAtRest++;
                _log.Info("VEHICLE " + CarName(lc.Id) + " handover: simulation starts at rest (" + (has ? "newest sample " + age.ToString("0.00") + " s old, gen " + s.Gen + " / " + gen : "no sample") + ")");
                return;
            }
            var p = HandoverRules.Advance(s.Pos, s.Vel, age);
            var pos = new Vector3(p.X, p.Y, p.Z); var rot = new Quaternion(s.Rot.X, s.Rot.Y, s.Rot.Z, s.Rot.W);
            lc.Rb.position = pos; lc.Rb.rotation = rot; lc.T.SetPositionAndRotation(pos, rot);
            lc.Rb.velocity = new Vector3(s.Vel.X, s.Vel.Y, s.Vel.Z); lc.Rb.angularVelocity = new Vector3(s.AngVel.X, s.AngVel.Y, s.AngVel.Z);
            _handoverMomentum++;
            _log.Info("VEHICLE " + CarName(lc.Id) + " handover: continues the previous holder's momentum (gen " + s.Gen + " -> " + gen + ", sample " + (age * 1000).ToString("0") + " ms old, speed " + lc.Rb.velocity.magnitude.ToString("0.0") + " m/s)");
        }

        // ---------------------------------------------------------------- caught-in-car drag (slow-motion root cause)
        // CarController.Update IL_0981..IL_09a7: while engine_running && PS.caughtUp && PS.is_in_vehicle, the original calls
        // PauseCar() (IL: thisRigid.drag = 3) on every running car, each frame. Nothing in 1.27c sets the drag back (the only
        // other Rigidbody.set_drag writer is the unused VehicleController.Update): single player always leaves the caught /
        // tazed / gassed state through GameManager.LoadCheckpoint -> scene reload, which recreates the car with its prefab drag
        // (GameManager.LoadWait IL_0039 calls PauseCar right before that reload). The multiplayer respawn (DeathSync) restores
        // the player in place WITHOUT a reload, so the car kept drag 3 and drove "in slow motion" after re-entry; a car observed
        // here carried the value through a handover (ExitObserved restores kinematic / interpolation, not drag).
        // Bridge: the prefix records each body's drag before its first PauseCar; once this PC's player is no longer caughtUp and
        // the game runs (the in-place equivalent of the reload) the recorded drag is restored exactly once.
        static Harmony _pauseHarmony; static VehicleSync _pauseOwner;
        static Func<object, Rigidbody> _ccRigid;
        readonly Dictionary<Rigidbody, float> _pausedDrag = new Dictionary<Rigidbody, float>();
        long _pauseNoted, _pauseUndone;

        void InstallPauseHook()
        {
            _pauseOwner = this;
            if (_pauseHarmony != null) return;
            try
            {
                var ct = AccessTools.TypeByName("CarController");
                var m = ct != null ? AccessTools.Method(ct, "PauseCar", Type.EmptyTypes) : null;
                _ccRigid = ct != null ? Fast.Getter<Rigidbody>(ct, "thisRigid") : null;
                if (m == null || _ccRigid == null) { _log.Warn("VEHICLE CarController.PauseCar / thisRigid not found: drag 3 after an in-place respawn is not undone"); return; }
                _pauseHarmony = new Harmony("com.ts2mp.multiplayer.w114pausecar");
                _pauseHarmony.Patch(m, prefix: new HarmonyMethod(AccessTools.Method(typeof(VehicleSync), "PauseCarPrefix")));
            }
            catch (Exception ex) { _log.Warn("VEHICLE PauseCar hook failed: " + ex.Message); }
        }

        static void PauseCarPrefix(object __instance)
        {
            var o = _pauseOwner; if (o == null) return;
            try
            {
                var rb = _ccRigid(__instance);
                if (rb == null || o._pausedDrag.ContainsKey(rb)) return;
                o._pausedDrag[rb] = rb.drag; o._pauseNoted++;
                o._log.Info("VEHICLE PauseCar on " + rb.name + " (player caught / tazed / gassed in a car): drag " + rb.drag.ToString("0.###") + " -> 3 recorded for the in-place respawn");
            }
            catch { }
        }

        // Update: restore once the local player left the caught state (no scene reload happened in between).
        void UndoPauseCar(object ps)
        {
            if (_pausedDrag.Count == 0 || ps == null || _psCaught == null || _psCaught(ps) || Time.timeScale <= 0f || DeathSync.LocalDown) return;
            foreach (var kv in _pausedDrag)
            {
                if (kv.Key == null) continue;   // destroyed by a real checkpoint reload: the prefab value is back already
                float was = kv.Key.drag; kv.Key.drag = kv.Value; _pauseUndone++;
                _log.Info("VEHICLE " + kv.Key.name + " drag " + was.ToString("0.###") + " -> " + kv.Value.ToString("0.###") + " restored after the in-place respawn (CarController.PauseCar has no inverse in 1.27c)");
            }
            _pausedDrag.Clear();
        }

        void DisposePauseHook() { if (ReferenceEquals(_pauseOwner, this)) _pauseOwner = null; _pausedDrag.Clear(); }

        // ---------------------------------------------------------------- drive diagnostics
        sealed class DriveDiag
        {
            public Component Evp; public WheelCollider[] Wheels; public bool Bound; public double Next;
            public bool HasBase; public float BaseForce, BaseFriction, BaseBrake, BaseMaxSpeed, BaseMass, BaseDrag, BaseAngDrag, BaseFdt;
            public string LastAnomaly;
        }
        readonly Dictionary<ushort, DriveDiag> _drive = new Dictionary<ushort, DriveDiag>();
        Type _evpT; Func<object, float> _evpForce, _evpFriction, _evpBrake, _evpMaxSpeed, _evpThrottle, _evpBrakeIn, _evpHandbrake; Func<object, bool> _evpPaused; Func<object, object> _evpRef; bool _diagBound;
        float _fdtAtStart = -1f;

        void BindDriveDiag()
        {
            if (_diagBound) return; _diagBound = true;
            _evpT = AccessTools.TypeByName("EVP.VehicleController");
            if (_evpT == null) return;
            _evpForce = Fast.Getter<float>(_evpT, "maxDriveForce"); _evpFriction = Fast.Getter<float>(_evpT, "tireFriction"); _evpBrake = Fast.Getter<float>(_evpT, "maxBrakeForce");
            _evpMaxSpeed = Fast.Getter<float>(_evpT, "maxSpeedForward"); _evpThrottle = Fast.Getter<float>(_evpT, "throttleInput"); _evpBrakeIn = Fast.Getter<float>(_evpT, "brakeInput");
            _evpHandbrake = Fast.Getter<float>(_evpT, "handbrakeInput"); _evpPaused = Fast.Getter<bool>(_evpT, "m_paused"); _evpRef = Fast.Getter<object>(_evpT, "m_referenceBody");
        }

        // StreamFrame, holder side: driverHere = this PC's player drives the car
        void DriveFrame(LocalCar lc, bool driverHere, bool driverChanged, double now)
        {
            if (!driverHere) return;
            if (_fdtAtStart < 0f) _fdtAtStart = Time.fixedDeltaTime;
            DriveDiag d; if (!_drive.TryGetValue(lc.Id, out d)) _drive[lc.Id] = d = new DriveDiag();
            if (!driverChanged && now < d.Next) return;
            d.Next = now + 10.0;
            try { DriveReport(lc, d, driverChanged ? "driver" : "periodic"); } catch (Exception ex) { _log.Warn("VEHICLE_DRIVE diagnostics failed (" + ex.Message + ")"); }
        }

        void DriveReport(LocalCar lc, DriveDiag d, string why)
        {
            BindDriveDiag();
            if (!d.Bound || d.Evp == null)
            {
                d.Bound = true;
                d.Evp = _evpT != null ? lc.Go.GetComponentInChildren(_evpT, true) : null;
                d.Wheels = lc.Go.GetComponentsInChildren<WheelCollider>(true);
            }
            var rb = lc.Rb; var e = d.Evp;
            int wOn = 0, wGround = 0; if (d.Wheels != null) foreach (var w in d.Wheels) if (w != null && w.enabled) { wOn++; if (w.isGrounded) wGround++; }
            float force = e != null && _evpForce != null ? _evpForce(e) : -1f, fric = e != null && _evpFriction != null ? _evpFriction(e) : -1f, brake = e != null && _evpBrake != null ? _evpBrake(e) : -1f, vmax = e != null && _evpMaxSpeed != null ? _evpMaxSpeed(e) : -1f;
            float thr = e != null && _evpThrottle != null ? _evpThrottle(e) : 0f, brk = e != null && _evpBrakeIn != null ? _evpBrakeIn(e) : 0f, hb = e != null && _evpHandbrake != null ? _evpHandbrake(e) : 0f;
            bool paused = e != null && _evpPaused != null && _evpPaused(e); var refBody = e != null && _evpRef != null ? _evpRef(e) as Component : null;
            int evpOn = 0, evpAll = 0; foreach (var bh in lc.Go.GetComponentsInChildren<Behaviour>(true)) { if (bh == null || bh.GetType().Namespace != "EVP") continue; evpAll++; if (bh.enabled) evpOn++; }
            string state = "ts=" + Time.timeScale.ToString("0.###") + " fdt=" + Time.fixedDeltaTime.ToString("0.####") + " maxDt=" + Time.maximumDeltaTime.ToString("0.###")
                + " | rb kin=" + (rb != null && rb.isKinematic) + " mass=" + (rb != null ? rb.mass.ToString("0") : "-") + " drag=" + (rb != null ? rb.drag.ToString("0.###") : "-") + " angDrag=" + (rb != null ? rb.angularDrag.ToString("0.###") : "-")
                + " cons=" + (rb != null ? rb.constraints.ToString() : "-") + " interp=" + (rb != null ? rb.interpolation.ToString() : "-") + " v=" + (rb != null ? rb.velocity.magnitude.ToString("0.0") : "-") + " m/s"
                + " | evp " + evpOn + "/" + evpAll + " on force=" + force.ToString("0") + " friction=" + fric.ToString("0.##") + " brake=" + brake.ToString("0") + " vmax=" + vmax.ToString("0.0") + " paused=" + paused
                + " input thr=" + thr.ToString("0.##") + " brk=" + brk.ToString("0.##") + " hb=" + hb.ToString("0.##") + " ref=" + (refBody != null ? refBody.name : "-")
                + " | wheels on " + wOn + "/" + (d.Wheels != null ? d.Wheels.Length : 0) + " grounded " + wGround + " | observed=" + lc.Observed + " paused-by-us=" + (lc.Paused != null ? lc.Paused.Count : 0);
            if (!d.HasBase && rb != null && !rb.isKinematic && Time.timeScale > 0f)
            {
                d.HasBase = true; d.BaseForce = force; d.BaseFriction = fric; d.BaseBrake = brake; d.BaseMaxSpeed = vmax; d.BaseMass = rb.mass; d.BaseDrag = rb.drag; d.BaseAngDrag = rb.angularDrag; d.BaseFdt = _fdtAtStart;
            }
            _log.Info("VEHICLE_DRIVE " + CarName(lc.Id) + " (" + why + ") " + state);
            var an = new List<string>(4);
            if (Time.timeScale > 0f && Math.Abs(Time.timeScale - 1f) > 0.01f && !SleepPresenter.Observing) an.Add("timeScale " + Time.timeScale.ToString("0.###"));
            if (d.HasBase && Math.Abs(Time.fixedDeltaTime - d.BaseFdt) > 1e-5f) an.Add("fixedDeltaTime " + Time.fixedDeltaTime.ToString("0.####") + " (session start " + d.BaseFdt.ToString("0.####") + ")");
            if (rb != null && rb.isKinematic) an.Add("rigidbody kinematic while driven here");
            if (lc.Observed || lc.Paused != null) an.Add("observer state still applied (paused components " + (lc.Paused != null ? lc.Paused.Count : 0) + ")");
            if (d.Wheels != null && wOn < d.Wheels.Length) an.Add("wheel colliders off " + (d.Wheels.Length - wOn));
            if (evpAll > 0 && evpOn == 0) an.Add("every EVP component disabled");
            if (paused) an.Add("EVP controller paused");
            if (d.HasBase && rb != null)
            {
                if (rb.mass < d.BaseMass - 0.5f ||   /* 0.1.11: more mass is the original cargo weight (VanHeavyItems: item_weight * 10) */ Math.Abs(rb.drag - d.BaseDrag) > 1e-3f || Math.Abs(rb.angularDrag - d.BaseAngDrag) > 1e-3f) an.Add("rigidbody mass / drag changed (base " + d.BaseMass.ToString("0") + " / " + d.BaseDrag.ToString("0.###") + " / " + d.BaseAngDrag.ToString("0.###") + ")");
                if (d.BaseForce >= 0 && force < d.BaseForce * 0.75f) an.Add("drive force " + force.ToString("0") + " below the base " + d.BaseForce.ToString("0"));
                if (d.BaseMaxSpeed >= 0 && vmax < d.BaseMaxSpeed * 0.75f) an.Add("max speed " + vmax.ToString("0.0") + " below the base " + d.BaseMaxSpeed.ToString("0.0"));
            }
            string a = an.Count > 0 ? string.Join("; ", an.ToArray()) : null;
            if (a != null && a != d.LastAnomaly) { _driveAnomalies++; _log.Warn("VEHICLE_DRIVE_ANOMALY " + CarName(lc.Id) + ": " + a + " | " + state); }
            d.LastAnomaly = a;
        }

        // ---------------------------------------------------------------- passenger exit recovery
        bool CarGroundBelow(LocalCar lc, Transform player)
        {
            if (lc.T == null) return false;
            var c = lc.T.position;
            int n = Physics.RaycastNonAlloc(c + Vector3.up * 1f, Vector3.down, _hits, 1f + ExitRecovery.MaxGroundBelowCar + 2f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var h = _hits[i]; if (h.collider == null) continue;
                if (h.collider.transform.IsChildOf(lc.T) || (player != null && h.collider.transform.IsChildOf(player))) continue;
                return true;
            }
            return false;
        }

        bool FindRecoverySpot(LocalCar lc, Transform player, out Vector3 feet)
        {
            feet = Vector3.zero;
            if (lc.T == null) return false;
            var seatW = lc.PassengerSeat.Valid ? lc.T.TransformPoint(new Vector3(lc.PassengerSeat.Pos.X, lc.PassengerSeat.Pos.Y, lc.PassengerSeat.Pos.Z)) : lc.T.position + Vector3.up;
            Bounds b = lc.HasBounds ? lc.LocalBounds : new Bounds(Vector3.zero, new Vector3(2f, 1.5f, 4.5f));
            var seatL = lc.T.InverseTransformPoint(seatW);
            foreach (var v in ExitRecovery.Candidates(b.min.x, b.max.x, b.min.z, b.max.z, seatL.x, seatL.z))
            {
                var c = lc.T.TransformPoint(new Vector3(v.X, 0f, v.Z)); c.y = seatW.y + 1.0f;
                Vector3 f;
                if (!GroundAt(c, player, out f)) continue;
                if (Math.Abs(f.y - seatW.y) > ExitRecovery.MaxSeatHeightDelta) continue;
                const float r = 0.35f;
                int n = Physics.OverlapCapsuleNonAlloc(f + Vector3.up * (r + 0.1f), f + Vector3.up * (1.8f - r), r, _cols, ~0, QueryTriggerInteraction.Ignore);
                bool blocked = false;
                for (int k = 0; k < n; k++) if (_cols[k] != null && !_cols[k].transform.IsChildOf(player)) { blocked = true; break; }
                if (blocked) continue;
                // a clear line from the seat to the spot's chest height (never through a wall); the car itself is ignored
                var to = f + Vector3.up * 1.0f; var dir = to - seatW; float len = dir.magnitude;
                bool wall = false;
                if (len > 0.01f)
                {
                    int m = Physics.RaycastNonAlloc(seatW, dir / len, _hits, len, ~0, QueryTriggerInteraction.Ignore);
                    for (int k = 0; k < m; k++) { var h = _hits[k]; if (h.collider == null || h.collider.transform.IsChildOf(lc.T) || h.collider.transform.IsChildOf(player)) continue; wall = true; break; }
                }
                if (wall) continue;
                feet = f; return true;
            }
            return false;
        }

        string AuthorityStats { get { return " | authority staleGen " + _staleAuth + " handover momentum/atRest " + _handoverMomentum + "/" + _handoverAtRest + " exitRecovery " + _exitRecoveries + " failed " + _exitRecoveryFailed + " driveAnomalies " + _driveAnomalies; } }
    }
}
