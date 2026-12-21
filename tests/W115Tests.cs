// W11.5 tests (0.1.2): campaign progression and multiplayer integrity fixes from the 0.1.1 two-PC run
// (host LogOutput(20261221-005331) + client LogOutput(20261221-005314)). Each case reproduces the logged defect with the
// 0.1.1 rule as a negative control where it still exists as code, and checks the original IL the fix is anchored to
// (Mono.Cecil, Assembly-CSharp 1.27c) where a fact of the original game decides the rule.
// Boundary (stated, not hidden): the original Unity objects only exist inside the game; gameplay is verified on two PCs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W115Tests
{
    static int _passed, _failed;
    static string _managed;
    static Dictionary<string, TypeDefinition> _types;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        RegisterCampaign();
        RegisterTravel();
        RegisterMissionItems();
        RegisterCargo();
        RegisterRecognition();
        RegisterJail();
        RegisterHearts();
        Console.WriteLine();
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        return _failed == 0 ? 0 : 1;
    }

    static partial void RegisterTravel();
    static partial void RegisterMissionItems();
    static partial void RegisterCargo();
    static partial void RegisterRecognition();
    static partial void RegisterJail();
    static partial void RegisterHearts();

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ---- original IL (Mono.Cecil) ----
    static TypeDefinition T(string name)
    {
        if (_types == null)
        {
            string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
            if (path == null || !File.Exists(path)) throw new Exception("Managed folder required (Assembly-CSharp.dll)");
            _types = new Dictionary<string, TypeDefinition>();
            foreach (var t in AssemblyDefinition.ReadAssembly(path).MainModule.GetTypes()) _types[t.FullName] = t;
        }
        TypeDefinition d;
        if (!_types.TryGetValue(name, out d)) throw new Exception("original type " + name + " missing");
        return d;
    }
    static MethodDefinition M(string type, string method)
    {
        var m = T(type).Methods.FirstOrDefault(x => x.Name == method && x.HasBody);
        if (m == null) throw new Exception("original method " + type + "." + method + " missing");
        return m;
    }
    static List<Instruction> Il(string type, string method) { return M(type, method).Body.Instructions.ToList(); }
    static bool Calls(List<Instruction> il, string memberContains) { return il.Any(i => i.Operand is MemberReference && ((MemberReference)i.Operand).FullName.Contains(memberContains)); }
    static bool LoadsString(List<Instruction> il, string s) { return il.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == s); }

    // ---- shared fixtures ----
    internal const int Hideout = 0, Hillville = 97, Madison = 99, Intro = -1, JailRegion = 93;
    internal static readonly ushort Ranger = VehicleIds.FromCarNr(0), GT = VehicleIds.FromCarNr(1);

    static WorldHost Fleet(int rangerRegion, int gtRegion, int hostRegion, int clientRegion, bool gtUnlocked = false)
    {
        var wh = new WorldHost(9) { FallbackHours = 12f };
        Expect(wh.Fleet.Register(Ranger, 0, true, wh.Outbox) == ProposalCode.Accepted, "register ranger");
        Expect(wh.Fleet.Register(GT, 1, gtUnlocked, wh.Outbox) == ProposalCode.Accepted, "register gt");
        Expect(wh.Fleet.Place(Ranger, rangerRegion, wh.Outbox) && wh.Fleet.Place(GT, gtRegion, wh.Outbox), "place");
        wh.SetPlayerRegion(1, hostRegion, 0);
        if (clientRegion != Regions.None) wh.SetPlayerRegion(2, clientRegion, 0);
        wh.Fleet.ReassignHolders(s => RegionDirectory.RegionOf(wh.Reg, s), wh.Outbox);
        wh.Outbox.Clear();
        return wh;
    }
    static VehicleRecord R(WorldHost wh, ushort id) { VehicleRecord r; Expect(wh.Fleet.TryGet(id, out r), "record " + id); return r; }
    static uint _hid;
    static TravelGrant HostTravel(WorldHost wh, int dest, ushort car) { return wh.HostTravel(++_hid, new TravelRequest { Dest = dest, Car = car, Pose = new ParkRecord { Region = Regions.None, Fuel = -1 } }, 0); }
    static void Arrive(WorldHost wh, byte slot, int dest) { wh.SetPlayerRegion(slot, Regions.None, 1); wh.SetPlayerRegion(slot, dest, 2); }

    // =============================================================================================================
    // Stage 1: post-prologue campaign initialization
    // =============================================================================================================
    static void RegisterCampaign()
    {
        Run("C1.01 original: the intro New Game writes CurrentLocation -1, the skip-intro New Game 99 + Story 3 and no Item_ key; InitiateMainCar activates CurrentCar wherever the player is", OriginalStarterIl);
        Run("C1.02 prologue exit on foot hands the never-parked starter Ranger to MadisonSt (0.1.1: 'car #1 stays (not available to carry)' -> ARRIVAL activating no car)", PrologueStarterCar);
        Run("C1.03 starter handover only from IntroHouse, only a never-parked unlocked free car; other special origins and parked cars keep the 0.1.1 rule", StarterNegatives);
        Run("C1.04 fleet record of an older campaign is ignored while the save is in the prologue or belongs to another save history (0.1.1 applied fleet-0.dat of 2026-12-20 to the new game)", FleetStaleness);
        Run("C1.05 fleet file v2 round trip keeps the history id; v1 files stay readable", FleetFileV2);
        Run("C1.06 Player 2 prologue starter items: owed only for a record bound in the intro, granted exactly once after the intro (crowbar 0 + flashlight 3), never stacked, never on skip-intro / free mode / old campaigns", StarterItems);
        Run("C1.07 starter state survives the p2inv file (v7), v6 files read as undecided, failed write restores everything", StarterPersistence);
    }

    static void OriginalStarterIl()
    {
        var ng = Il("MainMenu", "StartNewGame");
        int locIntro = ng.FindIndex(i => i.OpCode == OpCodes.Ldc_I4_M1);
        Expect(locIntro > 0 && ng[locIntro - 1].OpCode == OpCodes.Ldstr && (string)ng[locIntro - 1].Operand == "CurrentLocation", "intro branch: CurrentLocation -1 (StarterGrant.IntroLocation)");
        Expect(StarterGrant.IntroLocation == -1 && TravelRules.IntroRegion == -1 && HostReadiness.IntroRegion == -1, "constants agree with the original");
        Expect(!ng.Any(i => i.OpCode == OpCodes.Ldstr && ((string)i.Operand).StartsWith("Item_")), "New Game sets no Item_ key: skip-intro owes nothing");
        var im = Il("VehiclesManager", "InitiateMainCar");
        Expect(LoadsString(im, "CurrentCar") && LoadsString(im, "CurrentLocation") && Calls(im, "CarController::StartVoid"), "InitiateMainCar activates SPrefs CurrentCar in the loaded location");
        var uk = Il("Door", "Unlock_Key");
        Expect(!uk.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name.Contains("item_amount")), "Door.Unlock_Key never consumes the key item (Key_IntroGate stays an IntroHouse-only key)");
        Expect(StarterGrant.FirstStoryAfterIntro == HostReadiness.FirstCoopStoryIndex, "grant boundary = first co-op story stage");
    }

    static void PrologueStarterCar()
    {
        // Log 0.1.1: FLEET_INIT during the prologue placed both cars in the hideout without a pose; P1 left IntroHouse on foot.
        var wh = Fleet(Hideout, Hideout, Intro, Regions.None);
        var g = HostTravel(wh, Madison, Ranger);
        Expect(g.Outcome == TravelOutcome.Carry && g.Car == Ranger, "starter car carried to MadisonSt: " + g);
        Arrive(wh, 1, Madison);
        var r = R(wh, Ranger);
        Expect(r.Region == Madison && r.Holder == 1 && !r.Reserved, "Ranger committed in MadisonSt for P1 (registry = what both PCs present)");
        Expect(R(wh, GT).Region == Hideout, "the locked Shadowhawk stays in the garage");
        // once used, the regular rules apply again: leaving MadisonSt on foot keeps the car where it is parked
        var wh2 = Fleet(Hideout, Hideout, Intro, Regions.None);
        HostTravel(wh2, Madison, Ranger); Arrive(wh2, 1, Madison);
        wh2.Fleet.SetPark(Ranger, new ParkRecord { Region = Madison, HasPose = true, Pos = new Vec3(1, 0, 1), Rot = Quat.Identity, Fuel = 60 }, wh2.Outbox);
        var g2 = HostTravel(wh2, Hillville, Ranger);
        Expect(g2.Outcome == TravelOutcome.None || g2.Outcome == TravelOutcome.Carry, "regular rule after the handover: " + g2);
        Expect(!wh2.Travel.StarterCarriable(Ranger, 1, Madison), "no starter rule outside IntroHouse");
    }

    static void StarterNegatives()
    {
        var parked = Fleet(Hideout, Hideout, Intro, Regions.None);
        parked.Fleet.SetPark(Ranger, new ParkRecord { Region = Hideout, HasPose = true, Pos = new Vec3(0, 0, 0), Rot = Quat.Identity, Fuel = 60 }, parked.Outbox);
        Expect(HostTravel(parked, Madison, Ranger).Outcome == TravelOutcome.None, "a car parked in the garage with a pose is no starter car");
        var jail = Fleet(Hideout, Hideout, JailRegion, Regions.None);
        Expect(HostTravel(jail, Madison, Ranger).Outcome == TravelOutcome.None, "Jail exit keeps the 0.1.1 rule (car stays)");
        var locked = Fleet(Hideout, Hideout, Intro, Regions.None);
        Expect(HostTravel(locked, Madison, GT).Outcome == TravelOutcome.None, "the locked Shadowhawk is never a starter car");
        var occupied = Fleet(Hideout, Madison, Intro, Madison, true);
        var go = HostTravel(occupied, Madison, Ranger);
        Expect(go.Outcome != TravelOutcome.Carry || go.Car != Ranger, "an occupied one-car destination never receives a second car: " + go);
        Expect(HostTravel(Fleet(Hideout, Hideout, Intro, Regions.None), Madison, VehicleIds.None).Outcome == TravelOutcome.None, "no car requested: nothing moves");
    }

    static FleetSave Rec(int story, int day, int hist)
    {
        var fs = new FleetSave { Profile = 0, Story = story, DayIndex = day, SavedUtcTicks = DateTime.UtcNow.Ticks, HistoryId = hist };
        fs.Cars.Add(new FleetSaveCar { Id = Ranger, Kind = 0, Unlocked = true, Region = Hideout, Park = new ParkRecord { Region = Hideout, HasPose = true, Pos = new Vec3(-97.7f, 76.4f, -169.6f), Rot = Quat.Identity, Fuel = 60 } });
        return fs;
    }

    static void FleetStaleness()
    {
        var old = Rec(3, 7, 0);   // the 2026-12-20 v1 record: no history id
        Expect(old.StaleReason(0, 3, 7) == null, "negative control: the 0.1.1 heuristic (story / day) alone accepted the old record");
        Expect(old.StaleReason(0, 0, 0, Intro, 205854842) != null, "save in the prologue: record ignored (starter car from the original rule)");
        var withId = Rec(5, 20, 111);
        Expect(withId.StaleReason(0, 5, 20, Madison, 111) == null, "same history: kept");
        Expect(withId.StaleReason(0, 9, 30, Madison, 222) != null, "other history (new game in this slot): ignored");
        Expect(withId.StaleReason(0, 3, 0, Madison, 0) != null, "new game without an id yet: ignored");
        Expect(old.StaleReason(0, 5, 20, Madison, 333) == null, "v1 record without an id: story / day heuristic only (no guess)");
    }

    static void FleetFileV2()
    {
        var fs = Rec(4, 9, 205854842);
        FleetSave o; string err;
        Expect(FleetSave.TryParse(fs.Serialize(), out o, out err) && o.HistoryId == 205854842 && o.Cars.Count == 1 && o.Story == 4, "v2 round trip: " + err);
        // a v1 body (0.1.1 writer): same layout without the history id
        var w = new NetDataWriter();
        w.Put(System.Text.Encoding.ASCII.GetBytes("TS2MPFLT")); w.Put((ushort)1); w.Put(0); w.Put(3); w.Put(7); w.Put(DateTime.UtcNow.Ticks);
        w.Put((byte)1); w.Put(Ranger); w.Put((byte)0); w.Put(true); w.Put(Hideout); fs.Cars[0].Park.Write(w);
        var body = w.CopyData(); var all = new byte[body.Length + 4]; Buffer.BlockCopy(body, 0, all, 0, body.Length);
        uint h = 2166136261; for (int i = 0; i < body.Length; i++) { h ^= body[i]; h *= 16777619; }
        Buffer.BlockCopy(BitConverter.GetBytes(h), 0, all, body.Length, 4);
        Expect(FleetSave.TryParse(all, out o, out err) && o.HistoryId == 0 && o.Story == 3 && o.Cars.Count == 1, "v1 file readable: " + err);
        var bad = fs.Serialize(); bad[8] = 9;
        Expect(!FleetSave.TryParse(bad, out o, out err), "unknown version refused");
    }

    static P2Book Book(int crowbars)
    {
        var b = new P2Book(P2Inventory.Initial(false), 0) { HistoryId = 205854842 };
        b.Rec.Id = b.HistoryId; b.Rec.Rev = 1;
        if (crowbars > 0) b.Rec.Set(StarterGrant.Crowbar, crowbars);
        return b;
    }

    static void StarterItems()
    {
        var b = Book(0);
        Expect(b.DecideStarter(Intro, false) && b.Starter == StarterState.Pending, "record bound in IntroHouse: owed");
        Expect(!b.DecideStarter(Madison, false) && b.Starter == StarterState.Pending, "decided once (a later bind elsewhere changes nothing)");
        Expect(b.GrantStarter(2).Count == 0 && b.Starter == StarterState.Pending && b.Rec.Rev == 1, "still in the intro (story 2): nothing yet");
        uint applied = b.Rec.AppliedTxn;
        var g = b.GrantStarter(3);
        Expect(g.Count == 2 && g.Contains(StarterGrant.Crowbar) && g.Contains(StarterGrant.Flashlight), "crowbar + flashlight granted");
        Expect(b.Rec.CountOf(0) == 1 && b.Rec.CountOf(3) == 1 && b.Rec.CountOf(126) == 0 && b.Rec.Items.Count == 2, "exactly the two tools (no gate key, nothing of P1's inventory)");
        Expect(b.Rec.Rev == 2 && b.Rec.AppliedTxn == applied && b.Rec.Money == 500, "Rev+1, client transfer ids untouched, money untouched");
        Expect(b.GrantStarter(3).Count == 0 && b.GrantStarter(9).Count == 0 && b.Rec.Rev == 2 && b.Starter == StarterState.Granted, "reconnect / respawn / later snapshots: never again");
        var has = Book(1);
        has.DecideStarter(Intro, false);
        var g2 = has.GrantStarter(3);
        Expect(g2.Count == 1 && g2[0] == StarterGrant.Flashlight && has.Rec.CountOf(0) == 1, "an owned crowbar is not stacked");
        var skip = Book(0); skip.DecideStarter(Madison, false);
        Expect(skip.Starter == StarterState.NotOwed && skip.GrantStarter(5).Count == 0, "skip-intro / existing campaign: not owed");
        var free = Book(0); free.DecideStarter(Intro, true);
        Expect(free.Starter == StarterState.NotOwed, "free mode: not owed");
    }

    static void StarterPersistence()
    {
        var b = Book(0); b.DecideStarter(Intro, false);
        P2Book o; string err;
        Expect(P2Book.TryDeserialize(b.Serialize(0), 0, out o, out err) && o.Starter == StarterState.Pending, "pending survives a host restart: " + err);
        b.GrantStarter(3);
        Expect(P2Book.TryDeserialize(b.Serialize(0), 0, out o, out err) && o.Starter == StarterState.Granted && o.Rec.CountOf(3) == 1, "granted survives (reload never re-grants)");
        Expect(o.GrantStarter(3).Count == 0, "reloaded record: no second grant");
        var v6 = b.Serialize(0);
        // rebuild as a v6 file: drop the 6-byte v7 tail (starter state, grant sequence, grant count), version 6, fix length + checksum
        var rd = new NetDataReader(v6); int len = rd.GetInt(); var body = new byte[len]; rd.GetBytes(body, len);
        var body6 = new byte[len - 6]; Buffer.BlockCopy(body, 0, body6, 0, len - 6); body6[4] = 6;
        uint h = 2166136261; foreach (var x in body6) { h ^= x; h *= 16777619; }
        var w = new NetDataWriter(); w.Put(body6.Length); w.Put(body6); w.Put(h);
        Expect(P2Book.TryDeserialize(w.CopyData(), 0, out o, out err) && o.Starter == StarterState.Undecided, "v6 file: undecided (decided at its next bind) " + err);
        var c = Book(0); c.DecideStarter(Intro, false);
        var mark = c.Mark(); byte prev = c.Starter;
        c.GrantStarter(3); c.Restore(mark); c.Starter = prev;   // Player2Sync.HostStarterGrant on a failed durable write
        Expect(c.Rec.CountOf(0) == 0 && c.Rec.Rev == 1 && c.Starter == StarterState.Pending, "failed write: nothing granted, retried later");
    }
}
