using System;
using System.Linq;
using TS2MP.Shared;

static partial class W114Tests
{
    static void PoliceDeparture()
    {
        var book = new NerBook();
        var keys = new System.Collections.Generic.List<ulong>();
        var units = new System.Collections.Generic.List<NerRecord>();
        foreach (var kind in new[] { NerKind.Officer, NerKind.PoliceCar, NerKind.Helicopter, NerKind.Resident })
        {
            var r = new NerRecord { State = new NerState { Kind = kind, Id = NerKinds.DynamicId(1, 7), Life = 1 } };
            units.Add(r);
            book.ApplySpawn(1, r, 1);
        }
        book.RemoveOwner(1, NerKinds.Police, keys);
        NerEntry e;
        Expect(keys.Count == 3 && book.Count == 1 && book.TryGet(units[3].Key, out e), "only pursuit records cleared");
        Expect(book.ApplyState(1, units[0].State, 2, 2, out e) == NerApply.Unknown, "late movement cannot revive unit");
        book.ApplyBaseline(1, units, 3, keys, new System.Collections.Generic.List<ulong>());
        Expect(book.Count == 4 && book.TryGet(units[0].Key, out e), "native owner baseline restores the unit");
        Expect(Src("Plugin","NerPolice.Replication.cs").Contains("W.PoliceLeft();") &&
            Src("Plugin","NerWorld.cs").Contains("_rx.RemoveOwner(Other, NerKinds.Police, _removed)"), "production cleanup");
    }

    static void IndependentPolice()
    {
        var a = new PursuitEntities();
        var b = new PursuitEntities();
        b.Open(null);
        b.CarCreated(5);
        for (int i = 1; i <= 8; i++)
        {
            a.Open(new[] { 70 });
            a.CarCreated(i);
            Expect(a.Owned(3, i) && !a.Owned(70, 0) && b.Owned(3, 5), "separate ownership");
            Expect(NerKinds.DynamicId(1, (uint)i) != NerKinds.DynamicId(2, (uint)i), "same serial, different owners");
            a.ArrestBegin();
            Expect(!PoliceRules.EndChaseAllowed(a.ArrestPending), "arrest cannot pay escape");
            Expect(a.Terminate(true).Single() == i && a.Officer(10, i) == EntityDecision.RemoveLate, "late spawn rejected");
            a.Respawned();
            Expect(!a.Active && !a.ArrestPending && b.Active && b.IsCar(5), "no adoption, other pursuit continues");
        }
        b.Terminate(false);
        Expect(!b.Active && !a.Active && NerEvent.NerEventMax == 11 && NerEventKind.Voice == (NerEventKind)11, "independent escape, no handover event (NPCQA2: only the Voice presentation event added)");
        var rep = Src("Plugin", "NerPolice.Replication.cs");
        Expect(rep.Contains("NerKinds.DynamicId(W.Me") && !rep.Contains("NerAction.Perception") && !rep.Contains("ApplyConsequence"), "no remote police targeting");
        Expect(rep.Contains("p.Lights[0].activeSelf") && rep.Contains("p.Lights[1].activeSelf") && rep.Contains("p.Lights[i].SetActive(on)"), "native lamp states");
        Expect(Body("Police_Manager", "Activate_Chase").Any(i => i.Offset == 0xad && IsField(i, "isPoliceChase"))
            && Body("Police_Manager", "End_Chase").Any(i => i.Offset == 0x55 && IsField(i, "isPoliceChase")), "native local edges");
    }

    static WorldHost Driving(byte driver)
    {
        var w = new WorldHost(7);
        w.SetPlayerRegion(1, 97, 0); w.SetPlayerRegion(2, 97, 0);
        w.Fleet.Register(1, 0, true, w.Outbox);
        w.Fleet.Place(1, 97, w.Outbox);
        w.Fleet.ReassignHolders(s => RegionDirectory.RegionOf(w.Reg, s), w.Outbox);
        string why;
        if (driver == 2) Expect(w.TakeOver(2, 1, 1, out why) == ProposalCode.Accepted, "client holder");
        Expect(w.Fleet.Claim(1, driver, 97, w.Outbox) == ProposalCode.Accepted, "solo driver");
        w.Motion.Report(1, false, true, 2);
        return w;
    }

    static ProposalCode RideOp(WorldHost w, byte rider, byte op, uint id)
    {
        string why;
        if (rider == 1) return w.Ride(rider, 1, op, 3 + id, out why);
        uint rev; int region; float hours;
        var e = new StateEntry { Scope = StateScope.Session, ScopeArg = 1, Key = WorldKeys.VehicleRide, Value = new[] { op } };
        return w.HandleProposal("cli", 2, id, e, 3 + id, out rev, out region, out hours);
    }

    static void WantedSeats()
    {
        for (byte driver = 1; driver <= 2; driver++)
        for (int a = 0; a < 8; a++)
        for (int b = 0; b < 8; b++)
        {
            var w = Driving(driver); byte rider = (byte)(3 - driver);
            bool clear = SeatSafety.Clear(a & 3, a >= 4) && SeatSafety.Clear(b & 3, b >= 4);
            w.Fleet.Occupants = () => clear ? SeatWanted.Clear : SeatWanted.Wanted;
            Expect((RideOp(w, rider, 1, 1) == ProposalCode.Accepted) == (a == 0 && b == 0), "seat matrix");
            if (!clear) continue;
            clear = false;
            Expect(RideOp(w, rider, 2, 2) == ProposalCode.NotAuthorized, "changed between reserve and confirm");
            VehicleRecord r;
            Expect(w.Fleet.CheckOccupancy(1, w.Outbox) && w.Fleet.TryGet(1, out r) && r.Passenger == 0, "pending cancelled");
            Expect(RideOp(w, rider, 2, 3) == ProposalCode.NotAuthorized, "late confirm");
        }
    }

    static void WantedStop()
    {
        for (byte driver = 1; driver <= 2; driver++)
        {
            var w = Driving(driver); byte rider = (byte)(3 - driver);
            bool clear = true; w.Fleet.Occupants = () => clear ? SeatWanted.Clear : SeatWanted.Wanted;
            Expect(RideOp(w, rider, 1, 1) == ProposalCode.Accepted && RideOp(w, rider, 2, 2) == ProposalCode.Accepted, "clear shared journey");
            clear = false;
            VehicleRecord r;
            Expect(w.Fleet.CheckOccupancy(1, w.Outbox) && !w.Fleet.CheckOccupancy(1, w.Outbox), "one stop transition");
            Expect(w.Fleet.TryGet(1, out r) && r.ReleaseRider && r.Passenger == rider && r.Driver == driver, "no moving eviction");
            clear = true;
            Expect(w.Fleet.TryGet(1, out r) && !w.Fleet.MayShare(r), "release survives escape");
            w.Fleet.Release(1, driver, w.Outbox);
            clear = false;
            Expect(w.Fleet.Claim(1, driver, 97, w.Outbox) == ProposalCode.Busy, "driver waits for real exit");
            for (int k = 0; k < 16; k++)
                Expect(SeatSafety.CanRelease((k & 1) != 0, (k & 2) != 0, (k & 4) != 0, (k & 8) != 0) == (k == 3), "stopped fresh replica, no UI or trip");
            Expect(ExitRecovery.Decide(false, false, false, false, 0) == ExitPath.Stay, "blocked ground stays seated");
            Expect(RideOp(w, rider, 0, 3) == ProposalCode.Accepted && w.Fleet.Claim(1, driver, 97, w.Outbox) == ProposalCode.Accepted, "wanted driver alone");
        }
        string vs = Src("Plugin","VehicleSync.cs");
        var brake = Src("Plugin","VehicleSync.Seats.cs");
        Expect(brake.Contains("!ReferenceEquals(__instance, v._braking)") && brake.Contains("v._seatThrottle(__instance, 0f)") &&
            brake.Contains("v._seatBrake(__instance, 1f)") && brake.Contains("v._seatBrake(__instance, __state.Brake)"), "only the selected simulator brakes, inputs restored");
        var wire = new VehicleSnapshot { Id = 1, Region = 97, Flags = VehicleStateFlags.StoppedForExit };
        var writer = new LiteNetLib.Utils.NetDataWriter(); wire.Write(writer);
        var reader = new LiteNetLib.Utils.NetDataReader(writer.CopyData()); reader.GetByte();
        VehicleSnapshot ack;
        Expect(VehicleSnapshot.TryRead(reader, out ack) && ack.Flags == VehicleStateFlags.StoppedForExit, "stop acknowledgement round trip");
        Expect(Method(vs,"void EnterFrame(").Contains("current.Passenger != 0 && (current.ReleaseRider || !BothClear())") &&
            Method(vs,"void RideFrame(").Contains("SeatStatus.MustRelease(occ) || r.ReleaseRider || r.Driver == 0") && Method(vs,"void RideFrame(").Contains("if (!SeatStatus.MayEnter(occ)) return;"), "revalidate before both native entry paths");
        Expect(Method(vs,"void RideFrame(").Contains("TryExitRide(t, ps)") && Method(vs,"void TryExitRide(").Contains("FindRecoverySpot("), "production validated path");
        Expect(vs.Contains("bool holding = ReferenceEquals(lc, _stopCar) && lc.Rb != null;") && vs.Contains("(stopAck ? VehicleStateFlags.StoppedForExit") &&
            brake.Contains("return lc.Remote.ExitStopped && lc.FollowRecv >= 0 && now - lc.FollowRecv < ExitFreshSeconds"), "positive stop acknowledgement from simulator");
        Expect(Body("EVP.VehicleController","FixedUpdate").Any(i => i.Offset == 0x43 && IsField(i,"brakeInput")), "native EVP brake input");
    }
}
