// 0.1.11 G: getaway cars of the heists: one shared car, both players, joint departure, end of the heist.
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class V0111Tests
{
    const ushort Ranger = 1, Hawk = 2;
    static readonly int[] CarHeists = HeistRegions.All.Where(TravelRules.HeistCarRegion).ToArray();

    static partial void RegisterCars()
    {
        Run("G1 original: exactly five heists place the current car (Heist.carSpawn), Warehouse and Bank switch it off", CarHeistsIl);
        Run("G2 start: the first player brings one garage car, the other joins the same car (both roles, every heist)", CarStart);
        Run("G3 start with a car the other player simulates, sits in, or no free car; two heists never share a car", CarChoice);
        Run("G4 driver, passenger, handoff and joint departure out of every car heist", CarTogether);
        Run("G5 pursuit rules in a heist: no shared entry while wanted, a seated passenger is released", CarWanted);
        Run("G6 on foot: the car stays with the partner; the last one takes it", CarOnFoot);
        Run("G7 heist empty: car back in the garage once, also after arrest and disconnect; a checkpoint reload keeps it", CarReturn);
        Run("G8 save: car of a running heist survives save + continue; an ended heist does not strand it", CarSave);
        Run("G9 rejoin and duplicate / late requests: one car, one reservation", CarRejoin);
        Run("G10 plugin wiring: heist start through the host decision, on-foot fallback, original exits only", CarWiring);
    }

    static void CarHeistsIl()
    {
        var start = Types()["GameManager"].Methods.Single(m => m.Name == "Start"); string scene = null; var spawn = new HashSet<string>(); var off = new HashSet<string>(); var ins = start.Body.Instructions;
        for (int i = 0; i < ins.Count; i++)
        {
            var mr = ins[i].Operand as MethodReference; var f = ins[i].Operand as FieldReference;
            if (mr != null && mr.Name == "LoadNewSceneAsync" && ins[i - 1].OpCode == OpCodes.Ldstr) scene = (string)ins[i - 1].Operand;
            if (f != null && f.Name == "carSpawn") spawn.Add(scene);
            if (mr != null && mr.Name == "SetActive" && ins[i - 1].OpCode == OpCodes.Ldc_I4_0 && scene != null) for (int k = i; k > i - 5; k--) { var c = ins[k].Operand as FieldReference; if (c != null && c.Name == "Car") off.Add(scene); }
        }
        foreach (int r in HeistRegions.All) Expect(TravelRules.HeistCarRegion(r) == spawn.Contains(Regions.ExpectedScene(r)), Regions.Name(r) + " original car spawn");
        Expect(CarHeists.Length == 5 && off.Contains(Regions.ExpectedScene(HeistRegions.Warehouse)) && off.Contains(Regions.ExpectedScene(HeistRegions.Bank)), "Warehouse and Bank: car switched off (" + string.Join(",", off.ToArray()) + ")");
        Expect(TravelRules.StealRegion(HeistRegions.Warehouse) && FleetBook.Shareable(VehicleIds.FromStolen(0), HeistRegions.Warehouse), "forklift stays a shared stealable car");
    }

    // ---- fixture: both in the hideout, both garage cars bought, P1 simulates them ----
    static uint _cp = 5000;
    static WorldHost Garage(bool hawk = true)
    {
        var wh = new WorldHost(7) { FallbackHours = 12f };
        wh.SetPlayerRegion(1, TravelRules.Hideout, 0); wh.SetPlayerRegion(2, TravelRules.Hideout, 0);
        wh.Fleet.Register(Ranger, 0, true, wh.Outbox); wh.Fleet.Register(Hawk, 1, hawk, wh.Outbox);
        wh.Fleet.Place(Ranger, TravelRules.Hideout, wh.Outbox); wh.Fleet.Place(Hawk, TravelRules.Hideout, wh.Outbox); wh.FleetInitialized(0);
        return wh;
    }
    static VehicleRecord Car(WorldHost wh, ushort id) { VehicleRecord r; Expect(wh.Fleet.TryGet(id, out r), "record"); return r; }
    static ProposalCode Send2(WorldHost wh, string key, StateScope sc, int arg, byte[] v, double now, uint id = 0)
    { uint rev; int sr; float sh; return wh.HandleProposal("c2", 2, id != 0 ? id : ++_cp, new StateEntry { Scope = sc, ScopeArg = arg, Key = key, Value = v }, now, out rev, out sr, out sh); }
    static TravelGrant Go(WorldHost wh, byte slot, int dest, ushort car, double now, uint id = 0)
    {
        var q = new TravelRequest { Dest = dest, Car = car, Pose = new ParkRecord { Region = wh.RegionOf(slot), Fuel = -1f } };
        if (slot == 1) { string no; var g = wh.HostTravel(id != 0 ? id : ++_cp, q, now, out no); Expect(no == null, "host refused: " + no); return g; }
        var code = Send2(wh, WorldKeys.Travel, StateScope.Player, 2, q.ToBytes(), now, id); Expect(code == ProposalCode.Accepted, "client travel " + code + " " + wh.LastNote);
        TravelGrant t; Expect(TravelGrant.TryParse(wh.Reg.Get(StateScope.Player, 2, WorldKeys.TravelGrant).Value, out t), "grant"); return t;
    }
    static void Move(WorldHost wh, byte slot, int region, double now) { wh.SetPlayerRegion(slot, Regions.None, now); wh.SetPlayerRegion(slot, region, now + 0.1); }
    static void Drive(WorldHost wh, byte slot, ushort car, double now)
    {
        if (Car(wh, car).Holder != slot)
        {
            string why; var t = slot == 1 ? wh.TakeOver(1, car, now, out why) : Send2(wh, WorldKeys.VehicleTake, StateScope.Session, car, new byte[] { 1 }, now); Expect(t == ProposalCode.Accepted, "handoff to P" + slot + " " + t + " " + wh.LastNote);
        }
        var c = slot == 1 ? wh.Fleet.Claim(car, 1, wh.RegionOf(1), wh.Outbox) : Send2(wh, WorldKeys.VehicleClaim, StateScope.Session, car, new byte[] { 1 }, now);
        Expect(c == ProposalCode.Accepted && Car(wh, car).Driver == slot, "driver P" + slot + " " + c);
    }
    static ProposalCode Seat(WorldHost wh, byte slot, ushort car, byte op, double now)
    { string why; return slot == 1 ? wh.Ride(1, car, op, now, out why) : Send2(wh, WorldKeys.VehicleRide, StateScope.Session, car, new[] { op }, now); }
    // both in the heist, 'first' brought the Ranger
    static WorldHost InHeist(int r, byte first)
    {
        var wh = Garage(); byte second = (byte)(3 - first);
        Expect(Go(wh, first, r, Ranger, 1).Outcome == TravelOutcome.Carry, "carry"); Expect(Go(wh, second, r, Ranger, 1.5).Outcome == TravelOutcome.Join, "join");
        Move(wh, first, r, 2); Move(wh, second, r, 3); return wh;
    }

    static void CarStart()
    {
        foreach (int r in CarHeists) foreach (byte first in new byte[] { 1, 2 })
        {
            string n = Regions.Name(r) + " P" + first + " first: "; byte second = (byte)(3 - first); var wh = Garage();
            var g = Go(wh, first, r, Ranger, 1); Expect(g.Outcome == TravelOutcome.Carry && g.Car == Ranger, n + g);
            var j = Go(wh, second, r, Ranger, 1.1); Expect(j.Outcome == TravelOutcome.Join && j.Car == Ranger, n + "simultaneous start: " + j);
            Expect(Car(wh, Hawk).Region == TravelRules.Hideout, n + "second garage car stays");
            Move(wh, second, r, 2); Expect(Car(wh, Ranger).Holder == first && Car(wh, Ranger).Reserved, n + "the faster partner does not take the car over");
            Move(wh, first, r, 3); var c = Car(wh, Ranger);
            Expect(c.Region == r && c.Holder == first && !c.Reserved, n + "one car, simulated by the player who brought it");
            Expect(PresentationRules.Decide(c, r, first) == CarPresentation.Real && PresentationRules.Decide(c, r, second) == CarPresentation.RemoteVisual, n + "the same original car on both PCs");
            Expect(PresentationRules.Decide(Car(wh, Hawk), r, second) == CarPresentation.Hidden, n + "no second car");
        }
        foreach (int r in new[] { HeistRegions.Warehouse, HeistRegions.Bank }) { var wh = Garage(); var g = Go(wh, 2, r, Ranger, 1); Expect(g.Outcome == TravelOutcome.Special && Car(wh, Ranger).Region == TravelRules.Hideout, Regions.Name(r) + ": no car in the original, garage untouched"); }
    }

    static void CarChoice()
    {
        int f = HeistRegions.Forestside, m = HeistRegions.Museum;
        var wh = Garage(); Expect(Car(wh, Hawk).Holder == 1, "P1 simulates the garage"); Expect(Go(wh, 2, f, Hawk, 1).Car == Hawk && Car(wh, Hawk).Holder == 2, "P2 takes the requested car");
        wh = Garage(); Drive(wh, 1, Ranger, 1); Expect(Go(wh, 2, f, Ranger, 2).Car == Hawk && Car(wh, Ranger).Driver == 1, "never the car P1 sits in");
        wh = Garage(false); Drive(wh, 1, Ranger, 1); var g = Go(wh, 2, f, Ranger, 2); Expect(g.Outcome == TravelOutcome.None && Car(wh, Ranger).Region == TravelRules.Hideout, "no free car (van not bought): on foot, nothing moved: " + g);
        wh = Garage(); var a = Go(wh, 1, f, Ranger, 1); var b = Go(wh, 2, m, Ranger, 1.1); Expect(a.Car == Ranger && b.Car == Hawk, "two heists at once: two cars");
        wh = Garage(false); a = Go(wh, 1, f, Ranger, 1); b = Go(wh, 2, m, Ranger, 1.1); Expect(a.Car == Ranger && b.Outcome == TravelOutcome.None, "one car exists once");
        wh = Garage(); Move(wh, 2, 99, 1); Expect(wh.Travel.HeistCar(Ranger, 99, f) == VehicleIds.None && wh.Travel.HeistCar(Ranger, TravelRules.Hideout, 99) == VehicleIds.None, "garage rule only for a heist start in the hideout");
    }

    static void CarTogether()
    {
        foreach (int r in CarHeists) foreach (byte driver in new byte[] { 1, 2 }) foreach (byte first in new byte[] { 1, 2 }) foreach (int dest in new[] { TravelRules.Hideout, 99 })
        {
            string n = Regions.Name(r) + " driver P" + driver + ": "; byte rider = (byte)(3 - driver); var wh = InHeist(r, first);
            Drive(wh, driver, Ranger, 10);
            Expect(Seat(wh, rider, Ranger, 1, 11) == ProposalCode.Accepted && Seat(wh, rider, Ranger, 2, 11.5) == ProposalCode.Accepted && Car(wh, Ranger).Passenger == rider, n + "passenger seated");
            string why; if (rider == 1) { wh.HostTravel(++_cp, new TravelRequest { Dest = dest, Car = Ranger, Pose = new ParkRecord { Region = r, Fuel = -1f } }, 12, out why); Expect(why != null, n + "the passenger does not choose the way out"); }
            var g = Go(wh, driver, dest, Ranger, 12); Expect(g.Outcome == TravelOutcome.Carry && wh.Joint.Active && wh.Joint.Current.Origin == r, n + "joint escape " + g);
            JointTrip t; Expect(JointTrip.TryParse(wh.Joint.Current.ToBytes(), out t), n + "trip on the wire");
            Move(wh, driver, dest, 13); Move(wh, rider, dest, 14);
            var c = Car(wh, Ranger); Expect(c.Region == dest && wh.RegionOf(1) == dest && wh.RegionOf(2) == dest && !c.Reserved, n + "both and the car are out");
            if (dest == 99) Expect(c.Passenger == rider, n + "seat kept for the arrival"); else Expect(!wh.Joint.Active && c.Passenger == 0, n + "hideout: on foot");
        }
    }

    static void CarWanted()
    {
        var wh = InHeist(HeistRegions.Forestside, 1); var state = SeatWanted.Wanted; wh.Fleet.Occupants = () => state; Drive(wh, 1, Ranger, 10);
        Expect(Seat(wh, 2, Ranger, 1, 11) == ProposalCode.Busy && Car(wh, Ranger).Passenger == 0, "no shared entry during a pursuit");
        state = SeatWanted.Clear; Expect(Seat(wh, 2, Ranger, 1, 12) == ProposalCode.Accepted && Seat(wh, 2, Ranger, 2, 12.5) == ProposalCode.Accepted, "both clear");
        state = SeatWanted.Wanted; Expect(wh.Fleet.CheckOccupancy(Ranger, wh.Outbox) && Car(wh, Ranger).ReleaseRider, "a new pursuit releases the passenger");
        string why; wh.HostTravel(++_cp, new TravelRequest { Dest = 0, Car = Ranger, Pose = new ParkRecord { Region = HeistRegions.Forestside, Fuel = -1f } }, 13, out why); Expect(why != null, "no joint escape before the passenger is out");
    }

    static void CarOnFoot()
    {
        foreach (int r in CarHeists) foreach (byte first in new byte[] { 1, 2 })
        {
            byte second = (byte)(3 - first); var wh = InHeist(r, first);
            Expect(Go(wh, first, 99, Ranger, 10).Outcome == TravelOutcome.None && Car(wh, Ranger).Region == r && Car(wh, Ranger).Holder == second, "car stays with the partner");
            Move(wh, first, 99, 11); Expect(Car(wh, Ranger).Region == r, "still in use");
            Expect(Go(wh, second, 0, Ranger, 12).Outcome == TravelOutcome.Carry, "the last one takes it"); Move(wh, second, 0, 13); Expect(Car(wh, Ranger).Region == 0, "home");
        }
    }

    static void CarReturn()
    {
        foreach (int r in CarHeists)
        {
            var wh = InHeist(r, 1); wh.Fleet.SetPark(Ranger, new ParkRecord { Region = r, HasPose = true, Pos = new Vec3(5, 1, 5), Rot = Quat.Identity, Fuel = 33f }, wh.Outbox);
            Move(wh, 1, TravelRules.Jail, 10); Expect(Car(wh, Ranger).Region == r && Car(wh, Ranger).Holder == 2, "one arrested: the partner keeps the car");
            wh.SetPlayerRegion(2, Regions.None, 11); Expect(Car(wh, Ranger).Region == r, "checkpoint reload of the last player: still their heist"); wh.SetPlayerRegion(2, r, 12); Expect(Car(wh, Ranger).Region == r && Car(wh, Ranger).Holder == 2, "reloaded into it");
            wh.SetPlayerRegion(2, Regions.None, 13); wh.SetPlayerRegion(2, TravelRules.Jail, 14); ParkRecord p;
            Expect(Car(wh, Ranger).Region == 0 && Car(wh, Ranger).Holder == 0 && wh.Fleet.TryGetPark(Ranger, out p) && !p.HasPose && p.Region == 0 && p.Fuel == 33f, "both arrested: garage, fuel kept, old pose gone");
            uint rev = wh.Reg.HeadRev; wh.FleetInitialized(15); Expect(wh.Reg.HeadRev == rev, "once, no further traffic");
            Move(wh, 1, 0, 16); Expect(Go(wh, 1, r, Ranger, 17).Outcome == TravelOutcome.Carry, "retry brings the car again");
        }
        var w2 = InHeist(HeistRegions.Museum, 2); Move(w2, 1, 0, 10); Expect(Car(w2, Ranger).Region == HeistRegions.Museum, "P2 alone"); w2.PlayerDisconnected(2, 11);
        Expect(Car(w2, Ranger).Region == 0 && Car(w2, Ranger).Holder == 1, "P2 lost: the host has the car again");
        var w3 = InHeist(HeistRegions.Museum, 2); w3.PlayerDisconnected(2, 10); Expect(Car(w3, Ranger).Region == HeistRegions.Museum && Car(w3, Ranger).Holder == 1, "P2 lost, P1 still inside: car stays, P1 simulates it");
    }

    static void CarSave()
    {
        int r = HeistRegions.DrugFarm; var s = new FleetSave { Profile = 1, Story = 40, DayIndex = 3 };
        s.Cars.Add(new FleetSaveCar { Id = Ranger, Kind = 0, Unlocked = true, Region = r, Park = new ParkRecord { Region = r, Fuel = 20f } }); FleetSave back; string err;
        Expect(FleetSave.TryParse(s.Serialize(), out back, out err) && back.Cars[0].Region == r, "fleet file: " + err);
        foreach (int hostAt in new[] { r, 0 })
        {
            var wh = new WorldHost(7) { FallbackHours = 12f }; wh.Fleet.Register(Ranger, 0, true, wh.Outbox); wh.Fleet.Place(Ranger, r, wh.Outbox); wh.FleetInitialized(0);
            Expect(Car(wh, Ranger).Region == r, "host still loading: undecided"); wh.SetPlayerRegion(1, hostAt, 1);
            Expect(Car(wh, Ranger).Region == hostAt && Car(wh, Ranger).Holder == 1, "continue in " + Regions.Name(hostAt));
        }
    }

    static void CarRejoin()
    {
        int r = HeistRegions.Mansion; var wh = InHeist(r, 1); wh.PlayerDisconnected(2, 10); wh.SetPlayerRegion(2, 0, 20);
        Expect(Car(wh, Ranger).Region == r && Go(wh, 2, r, Hawk, 21).Outcome == TravelOutcome.Join && Car(wh, Hawk).Region == 0, "rejoined in the hideout, starts the heist again: same car, no second one"); Move(wh, 2, r, 22);
        Expect(wh.Fleet.VehiclesIn(r).Count(x => !VehicleIds.IsStolen(x)) == 1, "one car");
        wh = Garage(); uint id = ++_cp; var g = Go(wh, 2, r, Ranger, 1, id); uint rev = wh.Reg.HeadRev; var h = Go(wh, 2, r, Ranger, 1.1, id); Expect(g.Id == h.Id && wh.Travel.Pending == 1 && wh.Reg.HeadRev == rev, "a repeated request changes nothing");
        wh.PlayerDisconnected(2, 2); Expect(Car(wh, Ranger).Region == 0 && !Car(wh, Ranger).Reserved && wh.Travel.Pending == 0, "lost while loading: car free in the garage");
    }

    static void CarWiring()
    {
        var v = Src("Plugin/VehicleSync.cs"); var on = Member(v, "public bool OnSelect(");
        Expect(on.Contains("TravelRules.HeistCarRegion(dest) && _region == TravelRules.Hideout") && on.IndexOf("if (!heist && !MenuOpen(gm))", StringComparison.Ordinal) > 0, "start decided by the host");
        Expect(on.Contains("if (heist) { _ctx = null;"), "host refusal: on foot"); var res = Member(v, "bool OnProposalResult(");
        Expect(res.Contains("HeistOnFoot(hg, hm,") && res.Contains("HeistOnFoot(gm, method, \"no grant\")") && Member(v, "public void Update()").Contains("HeistOnFoot(hg, hm, \"the host did not answer\")"), "a closed board never strands the player");
        Expect(Member(v, "void TravelMenuKey(").Contains("HeistRegions.Is(region)") && v.Contains("if (fleetRegion && !HeistRegions.Is(region) && _placed"), "original exits only; no fall recovery change in heists");
        Expect(Member(v, "public bool AllowTownSelection(").Contains("return false;"), "map border under a passenger opens nothing");
    }
}
