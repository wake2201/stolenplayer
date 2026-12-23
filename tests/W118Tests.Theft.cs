// 0.1.8: stable identities of the stealable cars, shared theft steps, shared driving and delivery (host rules, both player slots).
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W118Tests
{
    static partial void RegisterTheft()
    {
        Run("A.01 theft book and request: wire round trip, malformed input refused", TheftWire);
        Run("A.02 one player per part, different parts of one car at the same time (both role directions)", TheftReserve);
        Run("A.03 finished steps: only parts the car has, once, ignition only from the driver seat", TheftDone);
        Run("A.04 reservations end with the region change and after the time limit", TheftHoldEnds);
        Run("A.05 the last player leaving restores the car; one player leaving does not", TheftReset);
        Run("A.06 5,000 random crossed / repeated messages: no step undone, no part held twice", TheftFuzz);
        Run("A.07 IL: original steps, order and fields the plugin relies on", TheftOriginal);
        Run("B.01 ids: eight distinct cars, never a carNr id, never the Ranger", StolenIds);
        Run("B.02 a stealable car never becomes the region's permanent car and never blocks or joins travel", StolenTravel);
        Run("B.03 the fleet file keeps only permanent cars", StolenFleetFile);
        Run("B.04 committed book -> records: idempotent, delivered and sold cars leave, reload after delivery", StolenRecords);
        Run("C.01 driver, driver change and passenger in every home region, both role directions", StolenDrive);
        Run("C.02 wanted rules in a stolen car equal the permanent car; unknown never evicts", StolenWanted);
        Run("C.03 delivery ends both seats once; nobody can enter or claim the car afterwards", StolenDelivery);
        Run("C.04 the driver leaving or disconnecting hands the car to the player who stays", StolenHandOver);
        Run("C.05 passenger seat: original seat first, mirrored front seat, none in the forklift", StolenSeat);
    }

    const double Now0 = 1000;
    static WorldHost NewHost(int r1, int r2)
    {
        var w = new WorldHost(9) { FallbackHours = 12f };
        w.Fleet.Register(1, 0, true, w.Outbox); w.Fleet.Register(2, 1, true, w.Outbox);
        w.Fleet.Place(1, 0, w.Outbox); w.Fleet.Place(2, 0, w.Outbox);
        w.SetStolenCars(new StolenCarBook(), Now0);
        if (r1 != Regions.None) w.SetPlayerRegion(1, r1, Now0); if (r2 != Regions.None) w.SetPlayerRegion(2, r2, Now0);
        return w;
    }
    static VehicleRecord Rec(WorldHost w, int car) { VehicleRecord r; Expect(w.Fleet.TryGet(VehicleIds.FromStolen(car), out r), "record of " + car); return r; }
    static ProposalCode Step(WorldHost w, byte slot, TheftOp op, int car, int value, double now = Now0) { string why; return w.TheftStep(slot, new TheftRequest { Op = op, Car = (byte)car, Value = (byte)value }, now, out why); }
    static TheftBook Committed(WorldHost w) { TheftBook b; var e = w.Reg.Get(StateScope.Session, 0, WorldKeys.TheftKey); Expect(e != null && TheftBook.TryParse(e.Value, out b), "committed theft record"); TheftBook.TryParse(e.Value, out b); return b; }

    static void TheftWire()
    {
        var w = NewHost(97, 97); Step(w, 1, TheftOp.Reserve, 0, 0); Step(w, 2, TheftOp.Reserve, 0, 1); Step(w, 1, TheftOp.Done, 5, 1); Step(w, 2, TheftOp.AlarmSound, 5, 0);
        var b = Committed(w);
        Expect(b.Holder(0, TheftPart.Door) == 1 && b.Holder(0, TheftPart.Alarm) == 2 && b.Bits(5) == TheftBits.DoorOpen && b.Sounds(5) == 1 && b.Bits(0) == 0, "round trip");
        var v = b.ToBytes(); TheftBook x; Expect(v.Length == 17 && !TheftBook.TryParse(new byte[16], out x) && !TheftBook.TryParse(null, out x), "length");
        v[2] = 3; Expect(!TheftBook.TryParse(v, out x), "slot 3");
        TheftRequest q; Expect(TheftRequest.TryParse(new TheftRequest { Op = TheftOp.Done, Car = 3, Value = 4 }.ToBytes(), out q) && q.Car == 3, "request");
        foreach (var bad in new[] { new byte[] { 1, 0, 0, 0 }, new byte[] { 1, 5, 0, 0 }, new byte[] { 1, 1, 8, 0 }, new byte[] { 1, 1, 0, 2 }, new byte[] { 1, 3, 0, 3 }, new byte[] { 1, 3, 0, 0 }, new byte[] { 2, 1, 0, 0 }, new byte[] { 1, 1, 0 } }) Expect(!TheftRequest.TryParse(bad, out q), "bad request");
        Expect(WorldKeys.IsW933(WorldKeys.TheftReport) && WorldKeys.IsW933(WorldKeys.TheftKey), "routing");
    }

    static void TheftReserve()
    {
        for (byte a = 1; a <= 2; a++)
        {
            byte b = (byte)(3 - a); var w = NewHost(97, 97);
            Expect(Step(w, a, TheftOp.Reserve, 0, 0) == ProposalCode.Accepted, "first"); Expect(Step(w, a, TheftOp.Reserve, 0, 0) == ProposalCode.Unchanged, "repeat");
            Expect(Step(w, b, TheftOp.Reserve, 0, 0) == ProposalCode.Busy, "same part"); Expect(Step(w, b, TheftOp.Reserve, 0, 1) == ProposalCode.Accepted, "other part of the same car");
            Expect(Step(w, b, TheftOp.Reserve, 5, 0) == ProposalCode.Accepted, "other car");
            Expect(Step(w, b, TheftOp.Release, 0, 0) == ProposalCode.Unchanged && Committed(w).Holder(0, TheftPart.Door) == a, "nobody frees the other player's part");
            Expect(Step(w, a, TheftOp.Release, 0, 0) == ProposalCode.Accepted && Step(w, b, TheftOp.Reserve, 0, 0) == ProposalCode.Accepted, "continued by the other player");
        }
    }

    static void TheftDone()
    {
        for (byte a = 1; a <= 2; a++)
        {
            byte b = (byte)(3 - a); var w = NewHost(97, 97); ushort id = VehicleIds.FromStolen(5);
            Expect(Step(w, a, TheftOp.Done, 5, 2) == ProposalCode.Accepted && Step(w, b, TheftOp.Done, 5, 2) == ProposalCode.Unchanged, "alarm once");
            Expect(Step(w, b, TheftOp.Reserve, 5, 1) == ProposalCode.Stale, "a finished part is not reserved again");
            Expect(Step(w, a, TheftOp.Done, 5, 4) == ProposalCode.NotAuthorized, "ignition from outside");
            string why; w.TakeOver(a, id, Now0 + 10, out why); Expect(w.Fleet.Claim(id, a, 97, w.Outbox) == ProposalCode.Accepted, "driver seat");
            Expect(Step(w, a, TheftOp.Done, 5, 4) == ProposalCode.Accepted && Step(w, b, TheftOp.Done, 5, 4) == ProposalCode.NotAuthorized, "ignition by the driver");
            Expect(Step(w, a, TheftOp.Done, 6, 2) == ProposalCode.Invalid && Step(w, a, TheftOp.AlarmSound, 6, 0) == ProposalCode.Invalid, "the Vixen has no alarm");
            Expect(Step(w, a, TheftOp.Done, 3, 1) == ProposalCode.NotAuthorized, "car of another region");
        }
    }

    static void TheftHoldEnds()
    {
        var w = NewHost(99, 99);
        Step(w, 1, TheftOp.Reserve, 2, 0); Expect(Step(w, 2, TheftOp.Reserve, 2, 0, Now0 + 119) == ProposalCode.Busy && Step(w, 2, TheftOp.Reserve, 2, 0, Now0 + 121) == ProposalCode.Accepted, "time limit");
        w.SetPlayerRegion(2, Regions.None, Now0 + 122); Expect(Committed(w).Holder(2, TheftPart.Door) == 0, "left"); Expect(Step(w, 1, TheftOp.Reserve, 2, 0, Now0 + 123) == ProposalCode.Accepted, "free");
    }

    static void TheftReset()
    {
        var w = NewHost(97, 97); ushort id = VehicleIds.FromStolen(0); int resets = 0; w.StolenReset = x => { if (x == id) resets++; };
        Step(w, 2, TheftOp.Done, 0, 1); w.Fleet.SetPark(id, new ParkRecord { Region = 97, HasPose = true, Pos = new Vec3(5, 0, 5), Rot = Quat.Identity, Fuel = -1f }, w.Outbox);
        w.SetPlayerRegion(1, 0, Now0 + 1); ParkRecord p;
        Expect(Committed(w).Bits(0) == TheftBits.DoorOpen && w.Fleet.TryGetPark(id, out p) && p.HasPose && resets == 0, "one player stays: state kept");
        w.SetPlayerRegion(1, 97, Now0 + 2); w.SetPlayerRegion(2, Regions.None, Now0 + 3); Expect(Committed(w).Bits(0) == TheftBits.DoorOpen, "the first player is back");
        w.SetPlayerRegion(1, 0, Now0 + 4);
        Expect(Committed(w).Bits(0) == 0 && w.Fleet.TryGetPark(id, out p) && !p.HasPose && resets == 1 && Rec(w, 0).Region == 97 && Rec(w, 0).Holder == 0, "region empty: original car again");
    }

    static void TheftFuzz()
    {
        var rnd = new Random(118); var w = NewHost(97, 97); var done = new TheftBits[8];
        for (int i = 0; i < 5000; i++)
        {
            byte slot = (byte)rnd.Next(1, 3); int car = rnd.Next(8); var op = (TheftOp)rnd.Next(1, 5); int v = op <= TheftOp.Release ? rnd.Next(2) : op == TheftOp.Done ? 1 << rnd.Next(3) : 0;
            Step(w, slot, op, car, v, Now0 + i); var b = Committed(w);
            for (int c = 0; c < 8; c++) { Expect((b.Bits(c) & done[c]) == done[c], "a finished step vanished"); done[c] = b.Bits(c); Expect((b.Bits(c) & ~TheftBook.Has(c)) == 0, "a part the car does not have"); Expect((b.Bits(c) & TheftBits.DoorOpen) == 0 || b.Holder(c, TheftPart.Door) == 0, "finished part still held"); }
        }
    }

    static void TheftOriginal()
    {
        var unlock = M("LockedCarDoor.UnlockDoor"); Expect(Count(unlock, "CarController::TriggerAlarm") == 1 && Count(unlock, "CarController::has_alarm") == 1 && Count(unlock, "Object::Destroy(") == 1, "UnlockDoor");
        Expect(Count(M("LockedCarDoor.BeginDrill"), "DrillingCarDoor::BeginDrill") == 1, "BeginDrill"); var upd = M("DrillingCarDoor.Update");
        int quit = Index(upd, "DrillingCarDoor::QuitDrill"), un = Index(upd, "LockedCarDoor::UnlockDoor"); Expect(quit >= 0 && un > quit, "QuitDrill comes before UnlockDoor (status 100 keeps the reservation)");
        Expect(Count(M("DrillingCarDoor.BeginDrill"), "DrillingCarDoor::status") == 1, "drill progress restarts"); Expect(Count(M("CarAlarm.AlarmDisarmed"), "CarController::has_alarm") == 1, "AlarmDisarmed");
        var trig = M("CarController.TriggerAlarm"); Expect(Count(trig, "AlertNPCsOnPossesion") == 1 && Count(trig, "alarm_flashing") == 1 && Count(trig, "alarm_source") == 1 && Count(trig, "main_light_object") == 1, "TriggerAlarm");
        foreach (var m in new[] { "SteeringWheel.Unlock_And_Run_Car", "SteeringWheel.Unlock_And_Run_Car_PDA" }) Expect(Count(M(m), "SteeringWheel::RunCar") == 1, m);
        Expect(Count(M("CarController.EnterVehicle"), "Transform::SetParent") == 1, "EnterVehicle detaches the car");
        foreach (var f in new[] { "CarController.locked_door_script", "CarController.alarm_script", "CarController.steering_wheel_script", "CarController.is_stealable", "LockedCarDoor.otherCarSc", "CarAlarm.lie_down_transform", "DrillingCarDoor.saveDoorScript", "DrillingCarDoor.isDrilling", "PlayerScript.CarAlarmMinigame" })
        { int d = f.IndexOf('.'); Expect(T(f.Substring(0, d)).Fields.Any(x => x.Name == f.Substring(d + 1)), "field " + f); }
    }
    static int Index(MethodDefinition m, string member) { for (int i = 0; i < m.Body.Instructions.Count; i++) { var o = m.Body.Instructions[i].Operand as MemberReference; if (o != null && o.FullName.Contains(member)) return i; } return -1; }

    static void StolenIds()
    {
        var ids = StolenCarCatalog.All.Select(c => VehicleIds.FromStolen(c.Index)).ToList();
        Expect(ids.Distinct().Count() == 8 && ids.All(VehicleIds.IsStolen) && !ids.Contains(VehicleIds.FromCarNr(0)), "distinct");
        for (int nr = 0; nr <= VehicleIds.MaxCarNr; nr++) Expect(!VehicleIds.IsStolen(VehicleIds.FromCarNr(nr)), "carNr " + nr);
        Expect(VehicleIds.FromStolen(-1) == 0 && VehicleIds.FromStolen(8) == 0 && !VehicleIds.IsStolen(520) && VehicleIds.StolenIndex(1) == -1, "bounds");
        foreach (var c in StolenCarCatalog.All) Expect(VehicleIds.StolenIndex(VehicleIds.FromStolen(c.Index)) == c.Index && TravelRules.StealRegion(c.Region), c.Name);
        var w = NewHost(99, Regions.None); VehicleRecord r; Expect(w.Fleet.TryGet(1, out r) && r.Kind == 0 && r.Region == 0, "Ranger untouched");
    }

    static void StolenTravel()
    {
        var w = NewHost(99, 0); Expect(w.Fleet.AssignedTo(99) == VehicleIds.None && w.Fleet.VehiclesIn(99).Count == 3, "Madison has no permanent car yet");
        w.Fleet.Claim(1, 1, 99, w.Outbox); VehicleRecord r; w.SetPlayerRegion(1, 0, Now0 + 1); w.Fleet.TryGet(1, out r); byte h = r.Holder;
        Expect(w.Fleet.Claim(1, h, 0, w.Outbox) == ProposalCode.Accepted, "Ranger driven");
        string refused; var g = w.HostTravel(1, new TravelRequest { Dest = 99, Car = 1, Pose = new ParkRecord { Region = 0, Fuel = -1f } }, Now0 + 2, out refused);
        if (h == 1) Expect(refused == null && g.Outcome == TravelOutcome.Carry && g.Car == 1, "the Ranger still travels to Madison: " + g + " " + refused);
        var x = NewHost(99, 99); ushort id = VehicleIds.FromStolen(4); x.Fleet.Claim(id, 1, 99, x.Outbox);
        g = x.HostTravel(1, new TravelRequest { Dest = 0, Car = id, Pose = new ParkRecord { Region = 99, Fuel = -1f } }, Now0 + 2, out refused); Expect(g.Outcome != TravelOutcome.Carry && Rec(x, 4).Region == 99, "never carried by travel");
        var all = new List<KeyValuePair<ushort, VehicleRecord>> { new KeyValuePair<ushort, VehicleRecord>(id, Rec(x, 4)) }; Expect(PresentationRules.AutoShopProxyCar(all, TravelRules.AutoShop, 0) == 0, "no travel proxy");
    }

    static void StolenFleetFile()
    {
        var f = new FleetSave { Profile = 1, Story = 1, DayIndex = 1, SavedUtcTicks = 1 };
        f.Cars.Add(new FleetSaveCar { Id = VehicleIds.FromStolen(0), Kind = VehicleIds.StolenKind(0), Unlocked = true, Region = 97, Park = new ParkRecord { Region = 97, Fuel = -1f } });
        FleetSave g; string err; Expect(!FleetSave.TryParse(f.Serialize(), out g, out err), "a stealable car in the fleet file is refused by every version");
    }

    static void StolenRecords()
    {
        var w = NewHost(99, 97); w.Outbox.Clear(); w.SetStolenCars(new StolenCarBook(), Now0 + 1); Expect(w.Outbox.Count == 0, "same book again: no traffic");
        var b = new StolenCarBook(); b.State[2] = StolenCarState.Delivered; b.State[0] = StolenCarState.Sold; w.SetStolenCars(b, Now0 + 2);
        Expect(Rec(w, 2).Region == Regions.None && !Rec(w, 2).Unlocked && Rec(w, 0).Region == Regions.None && Rec(w, 3).Region == 99, "left their regions");
        w.SetPlayerRegion(1, 0, Now0 + 3); w.SetPlayerRegion(1, 99, Now0 + 4); Expect(Rec(w, 2).Region == Regions.None && Rec(w, 2).Holder == 0 && Rec(w, 3).Holder == 1, "never back after a reload");
        w.SetStolenCars(new StolenCarBook(), Now0 + 5); Expect(Rec(w, 2).Region == 99 && Rec(w, 2).Holder == 1, "another campaign where it was never stolen");
        var fresh = new WorldHost(9) { FallbackHours = 12f }; fresh.SetStolenCars(b, Now0); VehicleRecord r; Expect(!fresh.Fleet.TryGet(VehicleIds.FromStolen(2), out r) && fresh.Fleet.TryGet(VehicleIds.FromStolen(3), out r), "delivered cars are not registered");
    }

    static void StolenDrive()
    {
        foreach (var c in StolenCarCatalog.All)
            for (byte a = 1; a <= 2; a++)
            {
                byte b = (byte)(3 - a); var w = NewHost(c.Region, c.Region); ushort id = VehicleIds.FromStolen(c.Index); string why; double t = Now0 + 10;
                Expect(Rec(w, c.Index).Holder == 1, c.Name + ": one simulation"); var take = w.TakeOver(a, id, t, out why); Expect(take == ProposalCode.Accepted || take == ProposalCode.Unchanged, c.Name + " take " + take + " " + why);
                Expect(w.Fleet.Claim(id, a, c.Region, w.Outbox) == ProposalCode.Accepted, c.Name + " drive"); Expect(w.TakeOver(b, id, t + 6, out why) == ProposalCode.Busy, "driver seat occupied");
                Expect(w.Ride(b, id, 1, t + 7, out why) == ProposalCode.Accepted && w.Ride(b, id, 2, t + 8, out why) == ProposalCode.Accepted, c.Name + " ride " + why);
                Expect(w.TravelCheckFor(b) != null, "a passenger never travels alone");
                w.Ride(b, id, 0, t + 9, out why); w.Fleet.Release(id, a, w.Outbox); Expect(w.TakeOver(b, id, t + 16, out why) == ProposalCode.Accepted && Rec(w, c.Index).Holder == b, c.Name + " driver change " + why);
                Expect(w.Fleet.Claim(id, b, c.Region, w.Outbox) == ProposalCode.Accepted && w.Ride(a, id, 1, t + 23, out why) == ProposalCode.Accepted, c.Name + " roles swapped " + why);
            }
    }
    static string TravelCheckFor(this WorldHost w, byte slot) { bool joint; return w.TravelCheck(slot, new TravelRequest { Dest = 0, Car = 0, Pose = new ParkRecord { Region = Regions.None, Fuel = -1f } }, out joint); }

    static void StolenWanted()
    {
        for (byte a = 1; a <= 2; a++)
        {
            byte b = (byte)(3 - a); var w = NewHost(99, 99); ushort id = VehicleIds.FromStolen(3); var state = SeatWanted.Clear; w.Fleet.Occupants = () => state; string why;
            w.TakeOver(a, id, Now0 + 10, out why); w.Fleet.Claim(id, a, 99, w.Outbox);
            state = SeatWanted.Wanted; Expect(w.Ride(b, id, 1, Now0 + 11, out why) == ProposalCode.Busy, "no shared seat while wanted");
            state = SeatWanted.Unknown; Expect(w.Ride(b, id, 1, Now0 + 11, out why) == ProposalCode.Busy, "no new seat while unknown");
            state = SeatWanted.Clear; w.Ride(b, id, 1, Now0 + 12, out why); w.Ride(b, id, 2, Now0 + 13, out why);
            state = SeatWanted.Unknown; Expect(!w.Fleet.CheckOccupancy(id, w.Outbox) && Rec(w, 3).Passenger == b, "unknown never evicts");
            state = SeatWanted.Wanted; Expect(w.Fleet.CheckOccupancy(id, w.Outbox) && Rec(w, 3).ReleaseRider && Rec(w, 3).Passenger == b, "controlled release, seat kept until the safe exit");
            w.Ride(b, id, 0, Now0 + 14, out why); Expect(Rec(w, 3).Passenger == 0 && !Rec(w, 3).ReleaseRider && Rec(w, 3).Driver == a, "released, the driver keeps the car");
        }
    }

    static void StolenDelivery()
    {
        for (byte a = 1; a <= 2; a++)
        {
            byte b = (byte)(3 - a); var w = NewHost(97, 97); ushort id = VehicleIds.FromStolen(6); string why; w.TakeOver(a, id, Now0 + 10, out why); w.Fleet.Claim(id, a, 97, w.Outbox); w.Ride(b, id, 1, Now0 + 11, out why); w.Ride(b, id, 2, Now0 + 12, out why);
            w.StolenDelivered(6, Now0 + 20); var r = Rec(w, 6); Expect(r.Region == Regions.None && r.Driver == 0 && r.Passenger == 0 && r.Holder == 0, "seats ended");
            Expect(w.TravelCheckFor(a) == null && w.TravelCheckFor(b) == null, "both may travel home");
            w.Outbox.Clear(); w.StolenDelivered(6, Now0 + 21); Expect(w.Outbox.Count == 0, "second delivery changes nothing");
            Expect(w.Fleet.Claim(id, a, 97, w.Outbox) != ProposalCode.Accepted && w.TakeOver(b, id, Now0 + 30, out why) == ProposalCode.NotAuthorized && Step(w, b, TheftOp.Done, 6, 1) == ProposalCode.Stale, "gone for both");
            Expect(StolenCarRules.Decide(BookWith(6, StolenCarState.Delivered), new StolenCarRequest { Op = StolenCarOp.Deliver, Car = 6 }, 97, true, 0, false, out why) == ProposalCode.Stale, "one reward");
            var other = Rec(w, 5); Expect(other.Region == 97 && other.Holder != 0, "the other cars stay");
        }
    }
    static StolenCarBook BookWith(int car, StolenCarState s) { var b = new StolenCarBook(); b.State[car] = s; return b; }

    static void StolenHandOver()
    {
        for (byte a = 1; a <= 2; a++)
        {
            byte b = (byte)(3 - a); var w = NewHost(91, 91); ushort id = VehicleIds.FromStolen(1); string why; w.TakeOver(a, id, Now0 + 10, out why); w.Fleet.Claim(id, a, 91, w.Outbox);
            uint gen = w.Fleet.AuthGen(id); w.SetPlayerRegion(a, Regions.None, Now0 + 11); var r = Rec(w, 1);
            Expect(r.Holder == b && r.Driver == 0 && r.Region == 91 && w.Fleet.AuthGen(id) > gen, "simulated by the player who stays (new authority generation)");
        }
        var x = NewHost(91, 91); x.PlayerDisconnected(2, Now0 + 5); Expect(Rec(x, 1).Holder == 1, "disconnect of the observer");
    }

    static void StolenSeat()
    {
        Expect(!SeatRules.HasMirroredSeat(1, true, new Vec3(-0.4f, 1f, 0f)) && !SeatRules.HasMirroredSeat(0, true, new Vec3(0.05f, 1f, 0f)) && !SeatRules.HasMirroredSeat(0, false, default(Vec3)) && !SeatRules.HasMirroredSeat(-1, true, new Vec3(-0.4f, 1f, 0f)), "no second seat");
        var d = new SeatSpec { Source = SeatSource.TppCalibrated, Pos = new Vec3(-0.4f, 0.3f, 0.1f), Rot = new Quat(0f, 0.2f, 0f, 0.98f).Normalized(), CodenameRoot = true }; var m = SeatRules.Mirrored(d);
        var adj = SeatRules.ParseAdjust("0:0.1,0,0;227:0,0.2,-0.9"); Expect(adj.Count == 2 && adj[VehicleIds.StolenKind(3)].Y == 0.2f && adj[VehicleIds.StolenKind(3)].Z == -0.5f, "seat calibration keys");
        Expect(SeatRules.HasMirroredSeat(3, true, d.Pos) && m.Valid && m.Pos.X == 0.4f && m.Pos.Y == d.Pos.Y && m.Pos.Z == d.Pos.Z && Math.Abs(m.Rot.Y + d.Rot.Y) < 1e-5f && m.CodenameRoot, "mirror image of the driver");
    }
}
