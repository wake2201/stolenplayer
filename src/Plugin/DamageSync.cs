// W9 (WP13.2) vehicle damage by ORIGINAL impact replay (rules + verified IL: src/Shared/Lives.cs DamageLog header).
//   Holder (the PC simulating the car): EVP.VehicleDamage.ProcessImpact postfix reads the impact the original just deformed
//     with (VehicleController.m_sumImpactPosition / m_sumImpactVelocity, still set inside onImpact - HandleImpacts zeroes them
//     only afterwards) and reports it (host: direct commit; Player 2: proposal "w9dmg"). The first report of a fresh car
//     binding (scene load = original meshes) starts a new generation.
//   Host: accepts a report only from the car's committed holder; the bounded log "w9dmgLog" (arg = car id) is committed.
//   Observer: for every bound car it does not simulate, new log entries are replayed by setting those two original fields and
//     calling the original ProcessImpact (then zeroing them like HandleImpacts IL_00e0..IL_00f6); another generation or a
//     window gap first calls the original RestoreMeshes / RestoreColliders / RestoreNodes. Collision costs stay with the
//     original (CarController.OnCollisionEnter charges only while the local player sits inside) - never on the observer.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class DamageSync : IDisposable
    {
        static DamageSync _inst; static bool _replaying;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly VehicleSync _veh; readonly bool _host;
        Harmony _h; Type _vdT, _vcT;
        Func<object, object> _vdVehicle; FieldInfo _sumPos, _sumVel, _minVel; MethodInfo _process, _restoreM, _restoreC, _restoreN;
        sealed class CarState { public Component Car; public Component Vd; public bool Shown; public byte Gen; public int Seq; public bool MyGen, WasSim; public int Logged; }
        double _nextStats; long _lastStatSum = -1, _small;
        internal static bool Active { get { return _inst != null; } }
        readonly Dictionary<ushort, CarState> _cars = new Dictionary<ushort, CarState>();
        UnityEngine.Object _scene; double _nextPoll;
        long _reported, _replayed, _restores, _refused, _stale;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _h != null; } }

        public DamageSync(SessionNode node, InstanceLog log, WorldSync world, VehicleSync veh)
        {
            _node = node; _log = log; _world = world; _veh = veh; _host = node.Role == Role.Host;
            try
            {
                _vdT = AccessTools.TypeByName("EVP.VehicleDamage"); _vcT = AccessTools.TypeByName("EVP.VehicleController");
                _vdVehicle = Fast.Getter<object>(_vdT, "m_vehicle");
                _sumPos = _vcT != null ? AccessTools.Field(_vcT, "m_sumImpactPosition") : null; _sumVel = _vcT != null ? AccessTools.Field(_vcT, "m_sumImpactVelocity") : null;
                _process = _vdT != null ? AccessTools.Method(_vdT, "ProcessImpact", Type.EmptyTypes) : null;
                _minVel = _vdT != null ? AccessTools.Field(_vdT, "minVelocity") : null;
                _restoreM = _vdT != null ? AccessTools.Method(_vdT, "RestoreMeshes", Type.EmptyTypes) : null;
                _restoreC = _vdT != null ? AccessTools.Method(_vdT, "RestoreColliders", Type.EmptyTypes) : null;
                _restoreN = _vdT != null ? AccessTools.Method(_vdT, "RestoreNodes", Type.EmptyTypes) : null;
                if (_veh == null || _vdVehicle == null || _sumPos == null || _sumVel == null || _process == null || _restoreM == null || _restoreC == null || _restoreN == null
                    || _sumPos.FieldType != typeof(Vector3) || _sumVel.FieldType != typeof(Vector3))
                { _log.Warn("VDAMAGE EVP damage API incomplete: vehicle damage stays local"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.vdamage");
                _h.Patch(_process, null, new HarmonyMethod(AccessTools.Method(typeof(DamageSync), "ImpactPostfix")));
                if (_host) LifeSync.DamageHook = HostReport;
                _inst = this;
                _log.Info("VDAMAGE vehicle damage shared by original impact replay (EVP ProcessImpact; window " + DamageLog.MaxItems + " impacts per car, not persistent like the original)");
            }
            catch (Exception ex) { _log.Error("VDAMAGE init failed (damage stays local)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        // ---------------- holder ----------------
        static void ImpactPostfix(object __instance)
        {
            var i = _inst; if (i == null || _replaying) return;
            try { i.OnImpact(__instance as Component); } catch (Exception ex) { i._log.Warn("VDAMAGE impact report failed (" + ex.Message + ")"); }
        }

        void OnImpact(Component vd)
        {
            if (vd == null) return;
            var vc = _vdVehicle(vd); if (vc == null) return;
            var p = (Vector3)_sumPos.GetValue(vc); var v = (Vector3)_sumVel.GetValue(vc);
            CarState cs; ushort id;
            if (!Find(vd, out id, out cs)) return;
            bool simulated; Component car;
            if (!IsSimulated(id, out car, out simulated) || !simulated) return;   // observers never report (their EVP is paused)
            var hit = new DamageImpact { Pos = new Vec3(p.x, p.y, p.z), Vel = new Vec3(v.x, v.y, v.z) };
            if (!DamageLog.Valid(hit) || (v.x == 0f && v.y == 0f && v.z == 0f)) return;
            // W9.1 (WP5): the original deforms only above minVelocity (ProcessImpact IL_0006..IL_0026); smaller bumps would only
            // fill the 32-impact window without any visible change
            float mv = _minVel != null ? (float)_minVel.GetValue(vd) : 0f;
            if (v.sqrMagnitude <= mv * mv) { _small++; return; }
            if (cs.Logged < 5 || cs.Logged % 20 == 0)
                _log.Info("VDAMAGE " + (_host ? "Player 1" : "Player 2") + " holder impact on car " + id + " |v|=" + v.magnitude.ToString("0.0") + " at " + p + " -> " + (_host ? "commit" : "proposal to the host"));
            cs.Logged++;
            Send(id, cs, hit);
        }

        void Send(ushort id, CarState cs, DamageImpact hit)
        {
            DamageLog log; bool have = TryLog(id, out log);
            if (!cs.MyGen)
            {
                // continue the generation this car object already shows (handoff without a scene load), else a fresh one
                if (have && cs.Shown && cs.Gen == log.Gen) cs.MyGen = true;
                else { cs.Gen = have ? (byte)(log.Gen + 1) : (byte)1; cs.MyGen = true; cs.Shown = true; cs.Seq = 0; }
            }
            var d = new DamageReport { Car = id, Gen = cs.Gen, Hit = hit };
            _reported++;
            if (_host)
            {
                var code = HostApply(1, d);
                if (code != ProposalCode.Accepted) _refused++;
                return;
            }
            if (!_node.IsConnected) return;
            _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.Damage, Value = d.ToBytes() });
        }

        // ---------------- host ----------------
        ProposalCode HostReport(byte slot, byte[] v)
        {
            DamageReport d; if (!DamageReport.TryParse(v, out d)) return ProposalCode.Invalid;
            return HostApply(slot, d);
        }

        ProposalCode HostApply(byte slot, DamageReport d)
        {
            if (_veh.HolderOf(d.Car) != slot)   // only the simulating holder reports
            {
                _refused++;
                if (_refused <= 5) _log.Info("VDAMAGE impact of Player " + slot + " on car " + d.Car + " refused: committed holder is Player " + _veh.HolderOf(d.Car));
                return ProposalCode.NotAuthorized;
            }
            DamageLog log; bool have = TryLog(d.Car, out log);
            if (!have) log = new DamageLog();
            if (!log.Apply(d, have)) { _stale++; if (_stale <= 5) _log.Info("VDAMAGE impact of Player " + slot + " on car " + d.Car + " stale (gen " + d.Gen + ", log gen " + log.Gen + ")"); return ProposalCode.Stale; }
            _world.Host.CommitW9(d.Car, WorldKeys.DamageLog, log.Encode()); _world.FlushOutbox();
            return ProposalCode.Accepted;
        }

        bool TryLog(ushort id, out DamageLog log)
        {
            log = null;
            var e = _world.Registry.Get(StateScope.Session, id, WorldKeys.DamageLog);
            return e != null && DamageLog.TryDecode(e.Value, out log);
        }

        // ---------------- observer ----------------
        public void Update()
        {
            if (_h == null) return;
            var gm = _world.GameManagerObject;
            if (!ReferenceEquals(gm, _scene)) { _scene = gm; _cars.Clear(); }   // new car objects = original meshes
            if (gm == null || Now < _nextPoll) return;
            _nextPoll = Now + 0.25;
            if (Now >= _nextStats)
            {
                _nextStats = Now + 60;   // summary only when something changed (PERF lines are off in normal play)
                long sum = _reported + _replayed + _restores + _refused + _stale + _small;
                if (sum != _lastStatSum) { _lastStatSum = sum; _log.Info(Stats); }
            }
            for (int i = 0; i < _veh.CarCount; i++)
            {
                ushort id; Component car; bool simulated;
                if (!_veh.CarAt(i, out id, out car, out simulated)) continue;
                var cs = State(id, car); if (cs == null || cs.Vd == null) continue;
                if (simulated)
                {
                    // the holder's own deformation is the original one; a freshly loaded (clean) holder car with an old log
                    // starts a new, empty generation so the observers restore their originals too
                    DamageLog old;
                    if (!cs.MyGen && !cs.Shown && TryLog(id, out old) && old.Items.Count > 0) Send(id, cs, default(DamageImpact));
                    cs.WasSim = true;
                    continue;
                }
                cs.MyGen = false;          // after a handoff this PC is no longer the generation owner
                DamageLog log; if (!TryLog(id, out log)) continue;
                if (cs.WasSim) { cs.WasSim = false; cs.Shown = true; cs.Gen = log.Gen; cs.Seq = log.Seq; continue; }   // handed over: this object already shows its own impacts
                bool restore; int from = log.ReplayFrom(cs.Shown, cs.Gen, cs.Seq, out restore);
                if (restore) Restore(cs);
                if (from < log.Items.Count && (cs.Logged < 5 || cs.Logged % 20 == 0))
                    _log.Info("VDAMAGE observer replays " + (log.Items.Count - from) + " impact(s) on car " + id + " (gen " + log.Gen + " seq " + log.Seq + (restore ? ", originals restored first" : "") + ")");
                if (from < log.Items.Count) cs.Logged++;
                for (int k = from; k < log.Items.Count; k++) Replay(cs, log.Items[k]);
                cs.Shown = true; cs.Gen = log.Gen; cs.Seq = log.Seq;
            }
        }

        CarState State(ushort id, Component car)
        {
            CarState cs;
            if (_cars.TryGetValue(id, out cs) && ReferenceEquals(cs.Car, car)) return cs;
            cs = new CarState { Car = car, Vd = car.GetComponentInChildren(_vdT, true) };
            if (cs.Vd == null) cs.Vd = car.GetComponentInParent(_vdT);
            _cars[id] = cs;
            // W9.1 (WP5) diagnostics: an original VehicleDamage that is missing / disabled / unbound deforms nothing on either PC
            var vdb = cs.Vd as Behaviour;
            _log.Info("VDAMAGE car " + id + " bound: VehicleDamage " + (cs.Vd == null ? "MISSING (no damage on this car)" : "enabled=" + (vdb != null && vdb.enabled) + " active=" + cs.Vd.gameObject.activeInHierarchy
                + " vehicle=" + (_vdVehicle(cs.Vd) != null) + " minVelocity=" + (_minVel != null ? ((float)_minVel.GetValue(cs.Vd)).ToString("0.0") : "?")));
            return cs;
        }

        bool Find(Component vd, out ushort id, out CarState cs)
        {
            id = 0; cs = null;
            for (int i = 0; i < _veh.CarCount; i++)
            {
                ushort cid; Component car; bool sim;
                if (!_veh.CarAt(i, out cid, out car, out sim)) continue;
                var s = State(cid, car);
                if (s != null && ReferenceEquals(s.Vd, vd)) { id = cid; cs = s; return true; }
            }
            return false;
        }

        bool IsSimulated(ushort id, out Component car, out bool simulated)
        {
            car = null; simulated = false;
            for (int i = 0; i < _veh.CarCount; i++) { ushort cid; if (_veh.CarAt(i, out cid, out car, out simulated) && cid == id) return true; }
            return false;
        }

        void Replay(CarState cs, DamageImpact h)
        {
            var vc = _vdVehicle(cs.Vd); if (vc == null) return;
            _replaying = true;
            try
            {
                _sumPos.SetValue(vc, new Vector3(h.Pos.X, h.Pos.Y, h.Pos.Z)); _sumVel.SetValue(vc, new Vector3(h.Vel.X, h.Vel.Y, h.Vel.Z));
                _process.Invoke(cs.Vd, null);
                _replayed++;
            }
            catch (Exception ex) { _log.Warn("VDAMAGE replay failed (" + ex.Message + ")"); }
            finally
            {
                try { _sumPos.SetValue(vc, Vector3.zero); _sumVel.SetValue(vc, Vector3.zero); } catch { }
                _replaying = false;
            }
        }

        void Restore(CarState cs)
        {
            try { _restoreM.Invoke(cs.Vd, null); _restoreC.Invoke(cs.Vd, null); _restoreN.Invoke(cs.Vd, null); _restores++; }
            catch (Exception ex) { _log.Warn("VDAMAGE restore failed (" + ex.Message + ")"); }
        }

        public string Stats { get { return "VDAMAGE_STATS reported " + _reported + " replayed " + _replayed + " restores " + _restores + " refused " + _refused + " stale " + _stale + " belowMinVelocity " + _small; } }

        public void Dispose()
        {
            if (ReferenceEquals(_inst, this)) _inst = null;
            if (_host && LifeSync.DamageHook == (Func<byte, byte[], ProposalCode>)HostReport) LifeSync.DamageHook = null;
            _cars.Clear();
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
