// W11.4 phase 2 tests: one physical authority per vehicle (generation, momentum, velocity-aware observer), drive diagnostics,
// passenger recovery, observed police bodies. 0.38.3 run: host 2937 `VEHICLE_GROUND Ranger role=observer ... clearance=3,254 ...
// miss=1338`, host 2946..2977 `passenger exit: no free spot beside the seat` x9, client 2089 driver clearance 2,492.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LiteNetLib.Utils;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W114Tests
{
    static void Phase2()
    {
        Run("P2.01 snapshot v2 (protocol 62): authority generation + ORIGINAL body velocity / angular velocity round trip, clamped, NaN-safe; a 0.38.3 payload (no generation / velocity) is rejected as malformed", SnapshotV2);
        Run("P2.02 authority generation: host commits vgen BEFORE the record on every holder change only (register / place / claim / release / take-over), the view mirrors it; a snapshot of an older generation is StaleAuthority (0.38.3 filter accepted it: negative control)", AuthorityGeneration);
        Run("P2.03 handover momentum: fresh sample of an earlier / the committed generation -> pose advanced by its age + velocity kept; stale / missing / later-generation sample -> at rest; 0.38.3 ExitObserved zeroed the velocity of every handover (negative control); production path", HandoverMomentum);
        Run("P2.04 observer path: velocity-aware (Hermite) interpolation follows the holder's curve closer than the chord, bounded extrapolation on late packets, velocity-less samples (heavy objects / pre-v2) stay exactly linear", ObserverInterpolation);
        Run("P2.05 passenger exit: 0.38.3 replay (car stopped, no normal spot x9) -> recovery from the 2nd attempt; moving valid car stays; broken replica (no ground below / stream stale / holder gone / destroyed) -> recovery even while it reported motion; joint journey stays; candidate ring seat side first; production validates ground, capsule and line of sight", PassengerRecovery);
        Run("P2.06 production: holder streams generation + original velocity, receiver filters by the view's generation, handover uses HandoverExit, observed police bodies kinematic + MovePosition in the physics step (self-test), drive diagnostics compare against the baseline (timeScale, fixedDeltaTime, kinematic, wheel colliders, EVP limits)", VehicleProductionScan);
        Run("P2.07 original IL behind the diagnostics: EVP.VehicleController inputs / limits / m_paused / m_referenceBody exist; the only timeScale writers outside menus are EVP.SceneTools (slowTime hotkey) and PlayerTimeEffector (also fixedDeltaTime); CarUpgrades / RefreshDrift are the original drive-force / friction writers", DriveIl);
        Run("P2.08 slow motion after re-entry - root cause: CarController.Update calls PauseCar (drag 3) while the player is caught / tazed / gassed in a running car and 1.27c has no inverse (single player reloads the checkpoint); the in-place multiplayer respawn kept drag 3. Bridge restores the recorded drag once the caught state ended", PauseCarDrag);
    }

    static VehicleSnapshot Snap(ushort id, uint seq, uint ms, float x, float vx, uint gen)
    {
        return new VehicleSnapshot { Id = id, Seq = seq, TimeMs = ms, Region = 99, Pos = new Vec3(x, 10f, 0f), Rot = new Quat(0, 0, 0, 1), Flags = VehicleStateFlags.Moving | VehicleStateFlags.Driven, Fuel = 10f, Gen = gen, Vel = new Vec3(vx, 0f, 0f) };
    }

    static VehicleSnapshot RoundTrip(VehicleSnapshot s)
    {
        var w = new NetDataWriter(); s.Write(w); var r = new NetDataReader(w.CopyData());
        Expect(r.GetByte() == (byte)MsgType.VehicleState, "type byte");
        VehicleSnapshot o; Expect(VehicleSnapshot.TryRead(r, out o), "snapshot must parse"); return o;
    }

    static void SnapshotV2()
    {
        ushort id = VehicleIds.FromCarNr(0);
        var s = Snap(id, 5, 1000, 3f, 12.34f, 7); s.Vel = new Vec3(12.34f, -1.5f, 400f); s.AngVel = new Vec3(0.123f, -40f, float.NaN);
        var o = RoundTrip(s);
        Expect(o.Gen == 7 && Math.Abs(o.Vel.X - 12.34f) < 0.006f && Math.Abs(o.Vel.Y + 1.5f) < 0.006f && Math.Abs(o.Vel.Z - VehicleSnapshot.MaxVel) < 0.01f, "velocity round trip / clamp: " + o.Vel);
        Expect(Math.Abs(o.AngVel.X - 0.123f) < 0.0006f && Math.Abs(o.AngVel.Y + VehicleSnapshot.MaxAngVel) < 0.001f && o.AngVel.Z == 0f, "angular velocity round trip / clamp / NaN: " + o.AngVel);
        var w = new NetDataWriter(); s.Write(w);
        Expect(w.Length == VehicleSnapshot.WireSize, "size " + w.Length + " vs " + VehicleSnapshot.WireSize);
        // 0.38.3 payload: 39 bytes incl. type
        var old = new NetDataWriter(); var b = w.CopyData(); old.Put(b, 0, 39);
        var rr = new NetDataReader(old.CopyData()); rr.GetByte(); VehicleSnapshot x;
        Expect(!VehicleSnapshot.TryRead(rr, out x), "a 0.38.3 snapshot must not parse (protocol bump)");
        Info("wire " + VehicleSnapshot.WireSize + " B (0.38.3: 39 B), max " + VehicleSnapshot.MaxWireSize + " B");
    }

    static void AuthorityGeneration()
    {
        ushort ranger = VehicleIds.FromCarNr(0);
        var wh = new WorldHost(9) { FallbackHours = 12f };
        wh.SetPlayerRegion(1, 99, 0); wh.SetPlayerRegion(2, 99, 0);
        wh.Fleet.Register(ranger, 0, true, wh.Outbox); wh.Fleet.Place(ranger, 99, wh.Outbox);
        Expect(wh.Fleet.AuthGen(ranger) == 0, "no holder yet -> generation 0");
        wh.Outbox.Clear();
        wh.Fleet.ReassignHolders(s => RegionDirectory.RegionOf(wh.Reg, s), wh.Outbox);
        VehicleRecord r; wh.Fleet.TryGet(ranger, out r);
        Expect(r.Holder != 0 && wh.Fleet.AuthGen(ranger) == 1, "first holder -> generation 1 (holder P" + r.Holder + ")");
        int gi = wh.Outbox.FindIndex(e => e.Key == WorldKeys.VehicleGen), ri = wh.Outbox.FindIndex(e => e.Key == WorldKeys.Vehicle);
        Expect(gi >= 0 && ri > gi, "vgen committed before the record (same outbox)");
        byte h = r.Holder;
        wh.Fleet.Claim(ranger, h, 99, wh.Outbox); wh.Fleet.Release(ranger, h, wh.Outbox);
        Expect(wh.Fleet.AuthGen(ranger) == 1, "driver claim / release without a holder change keeps the generation");
        string why; byte other = (byte)(h == 1 ? 2 : 1);
        Expect(wh.Fleet.TakeOver(ranger, other, 99, true, 100, true, wh.Outbox, out why) == ProposalCode.Accepted, "take-over: " + why);
        Expect(wh.Fleet.AuthGen(ranger) == 2, "take-over -> generation 2");
        var view = new FleetView(); view.Refresh(wh.Reg);
        Expect(view.AuthGen(ranger) == 2, "view mirrors the generation");
        // filter: the previous holder's snapshot (gen 1) arriving late
        var f = new VehicleSnapshotFilter(); var late = Snap(ranger, 900, 5000, 0f, 0f, 1);
        Expect(new VehicleSnapshotFilter().Check(late, true, true, 99) == VehicleVerdict.Accept, "0.38.3 rule accepted the previous authority's snapshot (negative control)");
        Expect(f.Check(late, true, true, 99, view.AuthGen(ranger)) == VehicleVerdict.StaleAuthority, "older generation rejected");
        Expect(f.Check(Snap(ranger, 1, 5100, 0f, 0f, 2), true, true, 99, 2) == VehicleVerdict.Accept, "current generation accepted");
        Expect(f.Check(Snap(ranger, 2, 5150, 0f, 0f, 3), true, true, 99, 2) == VehicleVerdict.Accept, "a newer generation (receiver's view lagging) is accepted");
        Info("generations: first holder 1, take-over 2; late gen-1 snapshot -> StaleAuthority");
    }

    static void HandoverMomentum()
    {
        Expect(HandoverRules.UseMomentum(true, 0.08, 4, 5), "fresh sample of the previous generation");
        Expect(HandoverRules.UseMomentum(true, 0.08, 5, 5), "fresh sample of the committed generation (gen arrived with the record)");
        Expect(!HandoverRules.UseMomentum(true, 0.8, 4, 5) && !HandoverRules.UseMomentum(false, 0, 4, 5) && !HandoverRules.UseMomentum(true, 0.1, 6, 5) && !HandoverRules.UseMomentum(true, 0.1, 0, 5), "stale / missing / later / generation-less sample -> at rest");
        var p = HandoverRules.Advance(new Vec3(0, 0, 0), new Vec3(20, 0, 0), 0.1);
        Expect(Math.Abs(p.X - 2f) < 1e-4, "pose advanced by the sample age along its velocity");
        Expect(Math.Abs(HandoverRules.Advance(new Vec3(0, 0, 0), new Vec3(20, 0, 0), 5).X - 20f * (float)HandoverRules.MaxSampleAge) < 1e-3, "advance bounded");
        string vs = Src("Plugin", "VehicleSync.cs"), au = Src("Plugin", "VehicleSync.Authority.cs");
        string exit = Method(vs, "void ExitObserved(LocalCar lc)");
        Expect(exit.Contains("lc.Rb.velocity = Vector3.zero"), "ExitObserved itself still starts at rest (travel / non-handover paths) - the 0.38.3 handover went through it unchanged");
        string ho = Method(au, "void HandoverExit(LocalCar lc)");
        Expect(ho.IndexOf("lc.Follow.Newest(", StringComparison.Ordinal) < ho.IndexOf("ExitObserved(lc)", StringComparison.Ordinal), "the newest sample is captured before ExitObserved clears the buffer");
        Expect(ho.Contains("lc.Rb.velocity = new Vector3(s.Vel.X") && ho.Contains("lc.Rb.angularVelocity = new Vector3(s.AngVel.X") && ho.Contains("HandoverRules.UseMomentum("), "velocity / angular velocity restored after the exact state restore");
        Expect(Regex.IsMatch(vs, @"if \(lc\.Observed\) HandoverExit\(lc\); else ExitProxy\(lc\);"), "reconcile uses HandoverExit when this PC becomes the holder in place");
    }

    static void ObserverInterpolation()
    {
        // holder drives a circle of radius 20 m at 15 m/s, snapshots every 50 ms: the observer's path between two samples
        double R = 20, w = 15.0 / R; var buf = new VehiclePoseBuffer(); var lin = new VehiclePoseBuffer();
        Func<double, Vec3> at = t => new Vec3((float)(R * Math.Cos(w * t)), 0f, (float)(R * Math.Sin(w * t)));
        Func<double, Vec3> vel = t => new Vec3((float)(-R * w * Math.Sin(w * t)), 0f, (float)(R * w * Math.Cos(w * t)));
        for (int i = 0; i < 10; i++)
        {
            double t = i * 0.05; var s = new VehicleSnapshot { Id = 1, Seq = (uint)i + 1, TimeMs = (uint)(1000 + i * 50), Region = 99, Pos = at(t), Rot = new Quat(0, 0, 0, 1), Gen = 3, Vel = vel(t) };
            buf.Add(s, 10.0 + t); var s0 = s; s0.Gen = 0; lin.Add(s0, 10.0 + t);
        }
        double errH = 0, errL = 0; int n = 0;
        for (double q = 0.06; q < 0.40; q += 0.013)
        {
            VehiclePose a, b; double now = 10.0 + q + buf.InterpolationDelay;
            buf.Sample(now, out a); lin.Sample(now, out b);
            var truth = at(q); errH = Math.Max(errH, Vec3.Distance(a.Pos, truth)); errL = Math.Max(errL, Vec3.Distance(b.Pos, truth)); n++;
        }
        Expect(errH < errL * 0.25 && errH < 0.01, "Hermite max error " + errH.ToString("0.0000") + " m must be far below the chord's " + errL.ToString("0.0000") + " m");
        // velocity-less: exactly linear (heavy objects use Add(timeMs, pos, rot))
        var hb = new VehiclePoseBuffer(); hb.Add(1000, new Vec3(0, 0, 0), new Quat(0, 0, 0, 1), 5.0); hb.Add(1100, new Vec3(1, 0, 0), new Quat(0, 0, 0, 1), 5.1);
        VehiclePose hp; hb.Sample(5.05 + hb.InterpolationDelay, out hp);
        Expect(Math.Abs(hp.Pos.X - 0.5f) < 1e-4, "velocity-less samples stay linear: " + hp.Pos.X);
        // late packet: bounded extrapolation along the holder's velocity
        VehiclePose lp; buf.Sample(10.0 + 0.45 + buf.InterpolationDelay + 1.0, out lp);
        var last = at(0.45); var lastV = vel(0.45);
        Expect(Vec3.Distance(lp.Pos, new Vec3(last.X + lastV.X * (float)VehiclePoseBuffer.MaxExtrapolation, 0f, last.Z + lastV.Z * (float)VehiclePoseBuffer.MaxExtrapolation)) < 1e-3, "extrapolation bounded to " + VehiclePoseBuffer.MaxExtrapolation + " s");
        // inconsistent velocity -> chord
        var bad1 = Snap(1, 1, 0, 0f, 500f, 2); var bad2 = Snap(1, 2, 50, 1f, -500f, 2);
        Expect(Math.Abs(VehiclePoseBuffer.Interpolate(bad1, bad2, 0.05f, 0.5f).X - 0.5f) < 1e-4 || Vec3.Distance(VehiclePoseBuffer.Interpolate(bad1, bad2, 0.05f, 0.5f), new Vec3(0.5f, 10f, 0f)) <= VehiclePoseBuffer.HermiteMaxDeviation, "deviation bound");
        Info("circle 20 m @ 15 m/s, 20 Hz: max error Hermite " + errH.ToString("0.0000") + " m vs chord " + errL.ToString("0.0000") + " m (" + n + " samples)");
    }

    static void PassengerRecovery()
    {
        // 0.38.3 replay: the car stopped, the normal spot failed nine times -> the passenger stayed seated for good
        int fails = 0; ExitPath last = ExitPath.Stay; int attempt = 0;
        for (attempt = 1; attempt <= 9; attempt++) { last = ExitRecovery.Decide(false, false, false, false, fails); if (last != ExitPath.Stay) break; fails++; }
        Expect(last == ExitPath.Recovery && attempt == ExitRecovery.FailsBeforeRecovery + 1, "recovery from attempt " + (ExitRecovery.FailsBeforeRecovery + 1) + ", got " + last + " at " + attempt);
        Expect(ExitRecovery.Decide(false, true, false, true, 5) == ExitPath.Stay, "moving valid car: stays (original restriction)");
        Expect(ExitRecovery.Decide(true, false, true, true, 5) == ExitPath.Stay, "joint journey: stays");
        Expect(ExitRecovery.Decide(false, false, false, true, 0) == ExitPath.Normal, "normal spot used first");
        Expect(ExitRecovery.Decide(false, true, true, false, 0) == ExitPath.Recovery, "broken replica: recovery at once, even with motion reported");
        Expect(ExitRecovery.CarInvalid(true, true, 0.2, false) && ExitRecovery.CarInvalid(true, true, 3.5, true) && ExitRecovery.CarInvalid(true, false, 0.1, true) && ExitRecovery.CarInvalid(false, true, 0.1, true) && !ExitRecovery.CarInvalid(true, true, 0.2, true), "invalid replica conditions");
        var c = ExitRecovery.Candidates(-1f, 1f, -2.4f, 2.4f, -0.5f, -0.3f);
        Expect(c.Count == ExitRecovery.Margins.Length * ExitRecovery.PerRing && c[0].X < -1f && Math.Abs(c[0].Z + 0.3f) < 1e-4, "first candidate beside the seat on its side");
        Expect(c.Take(ExitRecovery.PerRing).All(v => v.X < -1f || v.X > 1f || v.Z < -2.4f || v.Z > 2.4f), "all candidates outside the car box");
        string au = Src("Plugin", "VehicleSync.Authority.cs"), vs = Src("Plugin", "VehicleSync.cs");
        string rec = Method(au, "bool FindRecoverySpot(");
        Expect(rec.Contains("GroundAt(c, player, out f)") && rec.Contains("OverlapCapsuleNonAlloc") && rec.Contains("RaycastNonAlloc(seatW") && rec.Contains("MaxSeatHeightDelta"), "recovery spot: validated ground, free capsule, clear line from the seat");
        string tr = Method(vs, "void TryExitRide(Ride t, UnityEngine.Object ps)");
        Expect(tr.Contains("ExitRecovery.Decide(") && tr.Contains("ExitRecovery.CarInvalid(") && tr.Contains("FindRecoverySpot("), "production exit uses the decision");
        Expect(!Regex.IsMatch(au + vs, @"lc\.Rb\.position\s*=\s*new Vector3\([^;]*GroundY"), "no ground clamp of the car");
    }

    static void VehicleProductionScan()
    {
        string vs = Src("Plugin", "VehicleSync.cs"), au = Src("Plugin", "VehicleSync.Authority.cs"), pol = Src("Plugin", "NerPolice.Replication.cs");
        string sf = Method(vs, "void StreamFrame(");
        Expect(sf.Contains("Gen = _view.AuthGen(lc.Id)") && sf.Contains("lc.Rb.velocity") && sf.Contains("lc.Rb.angularVelocity") && sf.Contains("DriveFrame(lc, driver != 0, driverChanged, now)"), "holder streams generation + original velocity, drive diagnostics");
        string om = Method(vs, "void OnMessage(NetPeer peer, byte type, NetPacketReader r)");
        Expect(om.Contains("_filter.Check(s, known, owns, _region, _view.AuthGen(s.Id))") && om.Contains("VehicleVerdict.StaleAuthority"), "receiver filters by the generation");
        Expect(Method(pol, "public override void FixedFrame(float dt)").Contains("p.Rb.MovePosition(p.TP)") && Method(pol, "public override void SetObserved(NerEntity e, bool observed)").Contains("p.Rb.isKinematic = p.RbKinWas"), "observed police bodies kinematic in the physics step, exact restore");
        Expect(Method(pol, "public override int Check(").Contains("observed but its rigidbody is dynamic"), "police self-test: no second simulation");
        string dr = Method(au, "void DriveReport(");
        foreach (var k in new[] { "Time.timeScale", "Time.fixedDeltaTime", "rb.isKinematic", "wheel colliders off", "EVP controller paused", "drive force", "max speed", "VEHICLE_DRIVE_ANOMALY" }) Expect(dr.Contains(k), "drive diagnostics: " + k);
        Expect(Src("Plugin", "VehicleSync.cs").Contains("+ ShopStats + StateStats + AuthorityStats"), "stats line");
    }

    static void DriveIl()
    {
        var evp = Types()["EVP.VehicleController"];
        foreach (var f in new[] { "maxDriveForce", "tireFriction", "maxBrakeForce", "maxSpeedForward", "throttleInput", "brakeInput", "handbrakeInput", "m_paused", "m_referenceBody" })
            Expect(FindField(evp, f) != null, "EVP.VehicleController." + f);
        var writers = new List<string>();
        foreach (var t in Types().Values) foreach (var m in t.Methods) { if (!m.HasBody) continue; foreach (var i in m.Body.Instructions) if (IsCall(i, "set_fixedDeltaTime")) writers.Add(t.Name + "." + m.Name); }
        Expect(writers.Count == 1 && writers[0] == "PlayerTimeEffector.OverrideTimeScale", "fixedDeltaTime writers: " + string.Join(", ", writers.ToArray()));
        var st = Body("EVP.SceneTools", "Update");
        Expect(st.Any(i => IsField(i, "slowTime")) && st.Any(i => IsCall(i, "set_timeScale")) && st.Any(i => IsField(i, "hotkeyTime")), "EVP.SceneTools slowTime hotkey writes timeScale");
        Expect(Body("CarUpgrades", "RefreshUpgradesOnCar").Any(i => IsField(i, "maxDriveForce")) && Body("CarController", "RefreshDrift").Any(i => IsField(i, "tireFriction")), "original drive force / friction writers");
    }
    // P2.08 slow motion after re-entry: root cause in the original IL + the bridge (0.38.4-QA kept drag 3 = negative control)
    static void PauseCarDrag()
    {
        var pc = Body("CarController", "PauseCar");
        Expect(pc.Any(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == 3f) && pc.Any(i => IsCall(i, "set_drag")), "PauseCar: thisRigid.drag = 3");
        var writers = new List<string>();
        foreach (var t in Types().Values) foreach (var m in t.Methods) { if (!m.HasBody) continue; foreach (var i in m.Body.Instructions) if (IsCall(i, "set_drag") && i.Operand is Mono.Cecil.MethodReference && ((Mono.Cecil.MethodReference)i.Operand).DeclaringType.Name == "Rigidbody") writers.Add(t.FullName + "." + m.Name); }
        writers.Sort();
        // every Rigidbody.drag writer of 1.27c; none but PauseCar touches a CarController body: unused legacy VehicleController, traffic AI cars,
        // pedestrians, dead bodies, grabbed props (GrabIt), RayFire fragments, the standard-asset FPS controller (not the player)
        var expected = new[] { "CarController.PauseCar", "DeadBody.Start", "Lightbug.GrabIt.GrabIt.Reset", "Lightbug.GrabIt.GrabIt.Set", "RayFire.RFPhysic.SetDrag", "SidewalkAI.Update",
            "TurnTheGameOn.SimpleTrafficSystem.AITrafficController.FixedUpdate", "TurnTheGameOn.SimpleTrafficSystem.AITrafficController.FixedUpdate",
            "UnityStandardAssets.Characters.FirstPerson.RigidbodyFirstPersonController.FixedUpdate", "UnityStandardAssets.Characters.FirstPerson.RigidbodyFirstPersonController.FixedUpdate", "UnityStandardAssets.Characters.FirstPerson.RigidbodyFirstPersonController.FixedUpdate",
            "VehicleController.Update" }.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        writers.Sort(StringComparer.Ordinal);
        Expect(writers.SequenceEqual(expected), "no original inverse of PauseCar (Rigidbody.drag writers: " + string.Join(", ", writers.ToArray()) + ")");
        var up = Body("CarController", "Update"); int k = up.FindIndex(i => IsCall(i, "PauseCar"));
        Expect(k > 6 && up.Skip(k - 12).Take(12).Any(i => IsField(i, "caughtUp")) && up.Skip(k - 12).Take(12).Any(i => IsField(i, "is_in_vehicle")) && up.Skip(k - 14).Take(14).Any(i => IsField(i, "engine_running")), "called while engine_running && caughtUp && is_in_vehicle");
        Expect(Types()["GameManager"].NestedTypes.Any(n => n.Name.StartsWith("<LoadWait>") && n.Methods.Any(m => m.HasBody && m.Body.Instructions.Any(i => IsCall(i, "PauseCar")))), "single player: PauseCar right before the checkpoint reload");
        var s = Src("Plugin", "VehicleSync.Authority.cs");
        var pre = Method(s, "static void PauseCarPrefix(object __instance)");
        Expect(pre.Contains("ContainsKey(rb)) return;") && pre.Contains("_pausedDrag[rb] = rb.drag"), "prefix records the drag BEFORE the first pause only");
        var undo = Method(s, "void UndoPauseCar(object ps)");
        Expect(undo.Contains("_psCaught(ps)") && undo.Contains("Time.timeScale <= 0f") && undo.Contains("DeathSync.LocalDown") && undo.Contains("kv.Key.drag = kv.Value") && undo.Contains("_pausedDrag.Clear()"), "restored once, only after the caught state ended");
        var v = Src("Plugin", "VehicleSync.cs");
        Expect(v.Contains("InstallPauseHook();") && v.Contains("UndoPauseCar(_gmPS(gm))") && v.Contains("DisposePauseHook();"), "wired");
    }
}
