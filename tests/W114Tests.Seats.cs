// W11.4 QA3SEAT seat reliability and exit latency (0.38.4-QA3SEAT, protocol 66).
// QA3 (c32b4e3) behaviour is kept as negative controls: a stale / missing report evicted the passenger, the release waited for the
// holder's 0.5 s motion latch plus the observer's 1.0 s stationary window, a parked car streamed every 2 s against a 2 s freshness
// window, the driver lease was retried once, the last checked car was braked.
using System;
using System.Linq;
using TS2MP.Shared;

static partial class W114Tests
{
    static readonly SeatWanted[] AllSeat = { SeatWanted.Clear, SeatWanted.Unknown, SeatWanted.Wanted };

    static void SeatUnknown()
    {
        // every source combination of the teammate's two reports
        for (int m = 0; m < 1 << 8; m++)
        {
            bool bookKnown = (m & 1) != 0, bookActive = (m & 2) != 0, fresh = (m & 4) != 0, scene = (m & 8) != 0, chase = (m & 16) != 0, down = (m & 32) != 0;
            int bookStars = (m & 64) != 0 ? 2 : 0, snapStars = (m & 128) != 0 ? 1 : 0;
            var s = SeatStatus.Remote(bookKnown, bookStars, bookActive, fresh, scene, snapStars, chase, down);
            bool confirmed = (bookKnown && (bookStars > 0 || bookActive)) || (fresh && scene && (snapStars > 0 || chase));
            bool known = bookKnown && fresh && scene && !down;
            var want = confirmed ? SeatWanted.Wanted : known ? SeatWanted.Clear : SeatWanted.Unknown;
            Expect(s == want, "remote report table " + m + ": " + s + " != " + want);
        }
        Expect(SeatStatus.Remote(true, 0, false, false, true, 3, true, false) == SeatWanted.Unknown, "a stale snapshot claiming a pursuit is unknown, never a pursuit");
        Expect(SeatStatus.Remote(false, 0, false, true, true, 0, false, false) == SeatWanted.Unknown, "no reliable report yet: unknown");
        Expect(SeatStatus.Remote(true, 0, false, true, true, 0, false, true) == SeatWanted.Unknown, "caught screen: unknown");
        foreach (var a in AllSeat) foreach (var b in AllSeat)
        {
            var c = SeatStatus.Combine(a, b);
            Expect(c == SeatStatus.Combine(b, a), "symmetric");
            Expect(c == (a == SeatWanted.Wanted || b == SeatWanted.Wanted ? SeatWanted.Wanted : a == SeatWanted.Unknown || b == SeatWanted.Unknown ? SeatWanted.Unknown : SeatWanted.Clear), "combine table");
            Expect(SeatStatus.MayEnter(c) == (c == SeatWanted.Clear) && SeatStatus.MustRelease(c) == (c == SeatWanted.Wanted), "entry / release rule");
        }
        Expect(SeatStatus.Of(false, 3, true) == SeatWanted.Unknown && SeatStatus.Of(true, 0, false) == SeatWanted.Clear && SeatStatus.Of(true, 1, false) == SeatWanted.Wanted, "own status");

        // host fleet, both driver roles: a seated ride survives an unknown state; only a confirmed pursuit latches the release
        for (byte driver = 1; driver <= 2; driver++)
        {
            var w = Driving(driver); byte rider = (byte)(3 - driver);
            var state = SeatWanted.Clear; w.Fleet.Occupants = () => state;
            Expect(RideOp(w, rider, 1, 1) == ProposalCode.Accepted && RideOp(w, rider, 2, 2) == ProposalCode.Accepted, "clear shared journey");
            state = SeatWanted.Unknown;
            VehicleRecord r;
            Expect(!w.Fleet.CheckOccupancy(1, w.Outbox), "unknown: no release committed");
            Expect(w.Fleet.TryGet(1, out r) && !r.ReleaseRider && r.Passenger == rider, "unknown never evicts");
            Expect(RideOp(w, rider, 2, 3) == ProposalCode.Unchanged, "seated confirmation (joint arrival) survives an unknown state");
            // QA3 negative control: MayShare false latched the release (BothClear() was false for a stale stream)
            Expect(w.Fleet.TryGet(1, out r) && !w.Fleet.MayShare(r) && !SeatStatus.MustRelease(state), "QA3 evicted here (MayShare false), QA3SEAT does not");
            state = SeatWanted.Wanted;
            Expect(w.Fleet.CheckOccupancy(1, w.Outbox) && w.Fleet.TryGet(1, out r) && r.ReleaseRider && r.Passenger == rider, "confirmed pursuit latches once");
            Expect(RideOp(w, rider, 2, 4) == ProposalCode.NotAuthorized, "a committed release refuses a late seated confirmation");
            state = SeatWanted.Clear;
            Expect(w.Fleet.TryGet(1, out r) && r.ReleaseRider, "release kept until the real exit");
            Expect(RideOp(w, rider, 0, 5) == ProposalCode.Accepted && w.Fleet.TryGet(1, out r) && !r.ReleaseRider && r.Passenger == 0, "exit clears the latch");

            // new shared seating under unknown: refused (reserve) / not confirmed (pending)
            var w2 = Driving(driver); var st2 = SeatWanted.Unknown; w2.Fleet.Occupants = () => st2;
            Expect(RideOp(w2, rider, 1, 1) == ProposalCode.Busy, "unknown blocks a new reservation");
            st2 = SeatWanted.Clear;
            Expect(RideOp(w2, rider, 1, 2) == ProposalCode.Accepted, "clear reserves");
            st2 = SeatWanted.Unknown;
            Expect(!w2.Fleet.CheckOccupancy(1, w2.Outbox) && RideOp(w2, rider, 2, 3) == ProposalCode.NotAuthorized, "unknown: pending seat kept but not confirmed");
        }
        string seats = Src("Plugin", "VehicleSync.Seats.cs"), fleet = Src("Shared", "Vehicles.cs"), enc = Src("Plugin", "NerEncounters.cs");
        Expect(seats.Contains("if (!release && !SeatStatus.MustRelease(state)) continue;") && !seats.Contains("BothClear()) continue;"), "production: only a confirmed pursuit starts the stop");
        Expect(fleet.Contains("r.ReleaseRider || !SeatStatus.MustRelease(OccupantState)) return false;") && fleet.Contains("public bool MayShare(VehicleRecord r) { return !r.ReleaseRider && SeatStatus.MayEnter(OccupantState); }"), "production: host fleet tri-state");
        Expect(enc.Contains("if (DeathSync.LocalDown) return SeatWanted.Unknown;") && enc.Contains("if (pm == null) return SeatWanted.Unknown;"), "production: own unresolved / caught = unknown");
        Expect(Method(Src("Plugin", "VehicleSync.cs"), "void JointFrame(").Contains("if (occ == SeatWanted.Unknown && !timedOut) return;"), "joint arrival waits on unknown instead of recovering");
    }

    static void SeatRelease()
    {
        const double dt = 1.0 / 60;
        // braking from 8 m/s to a standstill in 1.2 s, then parked
        var gate = new ExitStopGate(); var latch = new MotionLatch();
        double stillAt = -1, gateAt = -1, latchAt = -1;
        for (int f = 0; f < 240; f++)
        {
            double now = f * dt; float v = (float)Math.Max(0, 8 - now * (8 / 1.2));
            if (v < ExitStopGate.StillSpeed && stillAt < 0) stillAt = now;
            if (gate.Update(v, now) && gateAt < 0) gateAt = now;
            if (!latch.Update(v, now) && latchAt < 0 && now > 0.1) latchAt = now;
        }
        Expect(gateAt >= stillAt + ExitStopGate.Dwell - 1e-9 && gateAt <= stillAt + ExitStopGate.Dwell + dt + 1e-9, "holder acknowledges 0.1 s after the standstill");
        // QA3: Moving latch off (0.5 s below 0.15 m/s) + observer Remote.Stopped (1.0 s without movement) before the release
        double qa3 = latchAt + 1.0;
        Expect(qa3 - stillAt >= 1.4 && gateAt - stillAt <= 0.12, "QA3 waited >= 1.4 s after the standstill (" + (qa3 - stillAt).ToString("0.00") + " s), QA3SEAT 0.1 s");
        var parked = new ExitStopGate(); parked.Update(0f, 10.0); parked.Update(0f, 12.0);
        Expect(parked.Still(12.0), "a car already parked acknowledges at once");
        parked.Update(0.5f, 12.01); Expect(!parked.Update(0f, 12.02) && !parked.Still(12.05), "a nudge restarts the dwell");

        // stationary release pipeline, good network (one-way 30 ms, 60 fps): host latches, holder streams the stop at 10 Hz
        const double oneWay = 0.030;
        var pol = new VehicleSendPolicy { HeartbeatSeconds = 0.1 };
        var pos = new Vec3(1, 0, 1); var rot = new Quat(0, 0, 0, 1);
        pol.ShouldSend(0, pos, rot, VehicleStateFlags.EngineOn, 97);   // earlier parked heartbeat
        double latchSeen = 0.0 + oneWay, ackSent = -1;
        for (int f = 0; f < 60 && ackSent < 0; f++)
        {
            double now = 0.05 + f * dt;   // first frame after the latch arrived at the holder
            if (now < latchSeen) continue;
            if (pol.ShouldSend(now, pos, rot, VehicleStateFlags.EngineOn | VehicleStateFlags.StoppedForExit, 97)) ackSent = now;
        }
        double release = ackSent + oneWay + dt;   // observer acts in the next frame (no further stationary window)
        Expect(ackSent >= 0 && release <= 0.2, "stationary release initiated within 200 ms (" + (release * 1000).ToString("0") + " ms)");
        // the acknowledgement stays current: >= 9 snapshots per second while the car is held for the exit
        int sends = 0; for (int f = 0; f < 60; f++) if (pol.ShouldSend(1.0 + f * dt, pos, rot, VehicleStateFlags.EngineOn | VehicleStateFlags.StoppedForExit, 97)) sends++;
        Expect(sends >= 9, "10 Hz stop stream (" + sends + ")");
        // QA3 negative control: parked heartbeat 2 s against a 2.0 s freshness window -> stale gaps every cycle
        var q = new VehicleSendPolicy(); double last = -1, arrives = -1; int staleFrames = 0, sent = 0;
        for (int f = 0; f < 600; f++)
        {
            double now = f * dt;
            if (q.ShouldSend(now, pos, rot, VehicleStateFlags.EngineOn, 97)) arrives = now + oneWay + (++sent % 2) * 0.025;   // 25 ms jitter
            if (arrives >= 0 && now >= arrives) { last = arrives; arrives = -1; }
            if (last >= 0 && !(now - last < 2.0)) staleFrames++;   // QA3 RideFrame: FollowRecv must be younger than 2.0 s
        }
        Expect(staleFrames > 0, "QA3 parked stream fell out of its 2.0 s freshness window");

        // which car the holder brakes
        Expect(StopPick.Rank(false, true, true) == -1 && StopPick.Rank(true, true, false) > StopPick.Rank(true, false, true) && StopPick.Rank(true, false, true) > StopPick.Rank(true, false, false), "release first, then the own driven car");

        // timeline
        var tl = new ReleaseTimeline(1000);
        Expect(tl.Mark(7, ReleaseMark.Wanted, 100) == 0 && tl.Mark(7, ReleaseMark.Latched, 103) == 3 && tl.Mark(7, ReleaseMark.Latched, 200) == -1 && tl.Car == 7, "offsets, one mark each");
        Expect(tl.Summary() == "Wanted +0.0 ms, Latched +3.0 ms" && tl.Ms(ReleaseMark.Latched) == 3 && !tl.Has(ReleaseMark.Brake), "summary");
        tl.Reset(); Expect(!tl.Open && tl.Ms(ReleaseMark.Wanted) == -1, "reset");

        string vs = Src("Plugin", "VehicleSync.cs"), seats = Src("Plugin", "VehicleSync.Seats.cs");
        string stream = Method(vs, "void StreamFrame(");
        Expect(stream.Contains("bool still = lc.StopGate.Update(speed, now);") && stream.Contains("lc.Policy.HeartbeatSeconds = holding ? ExitStreamSeconds : 2.0;") && !stream.Contains("!moving && speed < 0.1f"), "production: holder gate + stop stream, QA3 latch gone");
        Expect(seats.Contains("ExitFreshSeconds = 0.5, ExitStreamSeconds = 0.1") && seats.Contains("int rank = StopPick.Rank(cand, release, r.Driver == _me);") && seats.Contains("if (rank > best) { best = rank; pick = car; }"), "production: freshness, stop pick");
        Expect(Method(vs, "void RideFrame(").Contains("bool stopped = r.ReleaseRider ? holderStopped :") && !Method(vs, "void RideFrame(").Contains("t.Car.Remote.ExitStopped && t.Car.Remote.Stopped(now)"), "production: no second stationary window");
        Expect(Method(vs, "void TryExitRide(").Contains("FindExitSpot(lc, psc.transform, out feet, out spot)") && Method(vs, "void TryExitRide(").Contains("FindRecoverySpot(") && Method(vs, "void TryExitRide(").Contains("ExitRecovery.Decide("), "ground / clearance / recovery checks unchanged");
        foreach (var m in Enum.GetValues(typeof(ReleaseMark)).Cast<ReleaseMark>().Where(x => x != ReleaseMark.Count))
            Expect((vs + seats).Contains("ReleaseMark." + m), "timing mark in production: " + m);
        Expect(seats.Contains("new ReleaseTimeline(Stopwatch.Frequency)"), "monotonic high-resolution clock");
        // original 1.27c: the inputs the brake substitutes and the pursuit edge the notification follows
        var fu = Body("EVP.VehicleController", "FixedUpdate");
        Expect(fu.Any(i => i.Offset == 0x43 && IsField(i, "brakeInput")) && fu.Any(i => IsField(i, "throttleInput")), "EVP FixedUpdate reads throttleInput / brakeInput");
        Expect(Body("Police_Manager", "Activate_Chase").Any(i => i.Offset == 0xad && IsField(i, "isPoliceChase")), "Activate_Chase sets isPoliceChase (IL_00ad)");
    }

    static void SeatPaths()
    {
        // driver lease: Busy while the passenger's release is pending, committed after the exit (any number of refusals)
        for (byte driver = 1; driver <= 2; driver++)
        {
            var w = Driving(driver); byte rider = (byte)(3 - driver);
            var state = SeatWanted.Clear; w.Fleet.Occupants = () => state;
            Expect(RideOp(w, rider, 1, 1) == ProposalCode.Accepted && RideOp(w, rider, 2, 2) == ProposalCode.Accepted, "shared ride");
            state = SeatWanted.Wanted; w.Fleet.CheckOccupancy(1, w.Outbox);
            w.Fleet.Release(1, driver, w.Outbox);   // driver got out and back in while the passenger still sits
            var retry = new ClaimRetry(); double now = 0; int busy = 0; bool committed = false;
            for (int k = 0; k < 40 && !committed; k++, now += 0.25)
            {
                if (k == 0 || retry.Due(now))
                {
                    var code = w.Fleet.Claim(1, driver, 97, w.Outbox);
                    if (code == ProposalCode.Busy) { busy++; retry.Busy(now); }
                    else { committed = code == ProposalCode.Accepted; retry.Clear(); }
                }
                if (k == 12) RideOp(w, rider, 0, 3);   // validated passenger exit
            }
            VehicleRecord r;
            Expect(committed && busy >= 3 && w.Fleet.TryGet(1, out r) && r.Driver == driver, "lease committed after " + busy + " refusals (QA3 retried once and stayed uncommitted)");
        }
        foreach (ProposalCode result in Enum.GetValues(typeof(ProposalCode)))
            Expect(ClaimRetry.Refused(result) == ((byte)result > 1), "retry " + result);
        var fleet = Driving(2); VehicleRecord live;
        fleet.Fleet.TryGet(1, out live);
        Expect(ClaimRetry.Committed(2, live, 97) && !ClaimRetry.Committed(1, live, 97), "only committed driver may drive");
        fleet.Fleet.Release(1, 2, fleet.Outbox);
        Expect(fleet.Fleet.Claim(1, 2, 98, fleet.Outbox) == ProposalCode.NotAuthorized && fleet.Fleet.TryGet(1, out live) && !ClaimRetry.Committed(2, live, 97), "wrong region refusal blocks throttle");
        var cr = new ClaimRetry();
        Expect(!cr.Pending && !cr.Due(5), "idle");
        cr.Busy(1.0); Expect(cr.ShouldLog && !cr.Due(1.2) && cr.Due(1.5), "interval");
        for (int i = 0; i < 8; i++) cr.Busy(2.0); Expect(!cr.ShouldLog && cr.Tries == 9, "quiet between log lines"); cr.Busy(2.0); Expect(cr.ShouldLog, "every 10th logged");

        string vs = Src("Plugin", "VehicleSync.cs"), enc = Src("Plugin", "NerEncounters.cs"), seats = Src("Plugin", "VehicleSync.Seats.cs");
        Expect(Method(vs, "void StreamFrame(").Contains("lc.Claim.Due(now) && lc.DriverClaim == 0") && !vs.Contains("RetryAfterExit"), "production: retry until committed");
        Expect(Method(vs, "bool OnProposalResult(").Contains("if (code == ProposalCode.Busy && lc.LastDriver == _me) ClaimBusy(lc,"), "production: every client Busy schedules a retry");
        Expect(Method(vs, "void Reconcile(").Contains("lc.StopGate.Reset()") && Method(vs, "void DriverChange(").Contains("ClaimRetry.Refused(code)") && Method(vs, "bool OnProposalResult(").Contains("ClaimRetry.Refused(code)") && seats.Contains("v._claimBrake"), "holder change and both refusal paths wired");
        string allow = Method(vs, "public bool AllowEnterVehicle(");
        Expect(allow.Contains("if (Rec(lc.Id, out seat) && seat.Passenger != 0 && (seat.ReleaseRider || !BothClear()))") && !allow.Contains("if (!Rec(lc.Id, out seat)) return false;\n            if (seat.Passenger"), "production: a synchronizing record does not block the original entry");
        string ride = Method(vs, "void RideFrame(");
        Expect(ride.Contains("SeatInteraction(now, t, ps, ui, releasing);") && !ride.Contains("(!JointHolds(t.Id) && !BothClear())"), "production: the original E exit stays available while waiting for the release");
        Expect(Method(vs, "void SeatInteraction(").Contains("if (exitOnly) { if (PassengerInteraction.Seated(sp) == SeatAction.Exit) TryExitRide(t, ps); return; }"), "production: release pending = exit only");
        Expect(Method(enc, "internal void PursuitOpened(").Contains("Flush();") && Method(enc, "internal void PursuitOpened(").Contains("Notify();") && Method(enc, "internal void OnMessage(").Contains("Notify();"), "production: event-driven wanted edges (own Activate_Chase, teammate report)");
        Expect(seats.Contains("enc.SeatStateChanged += _seatSub;") && Method(seats, "void OnSeatStateChanged(").Contains("SeatSafetyFrame();") && Method(vs, "public void Dispose(").Contains("SeatUnsubscribe();"), "production: subscription evaluates at once and is released");
        Expect(Src("Plugin", "NerPolice.cs").Contains("W.Enc.PursuitOpened(\"original Activate_Chase"), "the notification is the original Activate_Chase postfix");
    }
}
