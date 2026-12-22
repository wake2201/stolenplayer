// 0.1.8: shared garage lift, dismantling by two players, processing of jewelry and electronics.
using System;
using System.Collections.Generic;
using System.Linq;
using TS2MP.Shared;

static partial class W118Tests
{
    static partial void RegisterWorkshop()
    {
        Run("D.01 lift book and request: wire round trip, malformed input refused", LiftWire);
        Run("D.02 both players place, raise and lower; no exchange and no movement while the other one works", LiftRules);
        Run("D.03 only delivered garage cars; finished car shared once; leaving ends the work, an empty hideout lowers the lift", LiftGuards);
        Run("D.04 campaign keys of 0.1.7 are read unchanged (car on the lift, finished cars, sold car)", LiftKeys);
        Run("D.05 two players dismantle one car: different parts both count, the same part once, reload keeps it", TwoDismantle);
        Run("D.06 IL: lift, placing, value and load path as the plugin relies on", LiftOriginal);
        Run("E.01 IL: processing is one method with source -1 and result +1; nothing is kept before", ProcessOriginal);
        Run("E.02 Player 2: one report carries both changes; repeated, old and lost reports never duplicate", ProcessReport);
        Run("E.03 Player 1: a result handed over before a save costs the source after a reload", ProcessLedger);
        Run("E.04 10,000 random pick / process / hand over / save / reload sequences conserve every unit", ProcessFuzz);
        Run("E.05 undo of a failed durable write restores the ledger exactly", ProcessUndo);
    }

    static ProposalCode Lift(LiftBook b, byte slot, LiftOp op, int car, int value, StolenCarBook cars, bool home = true) { string why; return b.Apply(new LiftRequest { Op = op, Car = (byte)car, Value = (byte)value }, slot, cars, home, out why); }
    static StolenCarBook Garage(params int[] cars) { var b = new StolenCarBook(); foreach (var c in cars) b.State[c] = StolenCarState.Delivered; return b; }

    static void LiftWire()
    {
        var b = new LiftBook { Car = 6, Up = true, Working = 2, Completed = 0x41 }; LiftBook x; Expect(LiftBook.TryParse(b.ToBytes(), out x) && x.Car == 6 && x.Up && x.Working == 2 && x.Completed == 0x41, "book");
        Expect(LiftBook.TryParse(new LiftBook().ToBytes(), out x) && x.Car == -1, "empty");
        foreach (var bad in new[] { null, new byte[4], new byte[] { 2, 0, 0, 0, 0 }, new byte[] { 1, 9, 0, 0, 0 }, new byte[] { 1, 0, 2, 0, 0 }, new byte[] { 1, 0, 0, 4, 0 } }) Expect(!LiftBook.TryParse(bad, out x), "bad book");
        LiftRequest q; Expect(LiftRequest.TryParse(new LiftRequest { Op = LiftOp.Move, Car = 2, Value = 1 }.ToBytes(), out q) && q.Op == LiftOp.Move && q.Car == 2 && q.Value == 1, "request");
        foreach (var bad in new[] { null, new byte[] { 1, 0, 0, 0 }, new byte[] { 1, 5, 0, 0 }, new byte[] { 1, 1, 8, 0 }, new byte[] { 1, 1, 0, 2 }, new byte[] { 1, 1, 0 } }) Expect(!LiftRequest.TryParse(bad, out q), "bad request");
        Expect(WorldKeys.IsW933(WorldKeys.LiftReport) && WorldKeys.IsW933(WorldKeys.LiftKey), "routing");
    }

    static void LiftRules()
    {
        for (byte a = 1; a <= 2; a++)
        {
            byte o = (byte)(3 - a); var cars = Garage(2, 3); var b = new LiftBook();
            Expect(Lift(b, a, LiftOp.Place, 2, 0, cars) == ProposalCode.Accepted && Lift(b, o, LiftOp.Place, 2, 0, cars) == ProposalCode.Unchanged, "place");
            Expect(Lift(b, o, LiftOp.Move, 2, 1, cars) == ProposalCode.Accepted && Lift(b, a, LiftOp.Move, 2, 1, cars) == ProposalCode.Unchanged && b.Up, "both press up: one movement");
            Expect(Lift(b, a, LiftOp.Work, 2, 1, cars) == ProposalCode.Accepted && Lift(b, o, LiftOp.Work, 2, 1, cars) == ProposalCode.Accepted && b.Working == 3, "both work on the same car");
            Expect(Lift(b, o, LiftOp.Work, 2, 0, cars) == ProposalCode.Accepted && Lift(b, o, LiftOp.Move, 2, 0, cars) == ProposalCode.Busy && Lift(b, o, LiftOp.Place, 3, 0, cars) == ProposalCode.Busy, "the other one is still working");
            Expect(Lift(b, a, LiftOp.Work, 2, 0, cars) == ProposalCode.Accepted && Lift(b, o, LiftOp.Move, 2, 0, cars) == ProposalCode.Accepted && Lift(b, o, LiftOp.Place, 3, 0, cars) == ProposalCode.Accepted && b.Car == 3, "free again");
            Expect(Lift(b, a, LiftOp.Move, 2, 1, cars) == ProposalCode.Stale && Lift(b, a, LiftOp.Work, 2, 1, cars) == ProposalCode.Stale, "message for the previous car");
        }
    }

    static void LiftGuards()
    {
        var cars = Garage(2); var b = new LiftBook();
        Expect(Lift(b, 2, LiftOp.Place, 3, 0, cars) == ProposalCode.Stale && Lift(b, 2, LiftOp.Place, 1, 0, cars) == ProposalCode.Invalid && Lift(b, 2, LiftOp.Place, 2, 0, cars, false) == ProposalCode.NotAuthorized && b.Car == -1, "refused");
        Lift(b, 2, LiftOp.Place, 2, 0, cars); Expect(Lift(b, 2, LiftOp.Completed, 2, 0, cars) == ProposalCode.Invalid, "nothing removed"); cars.Remove(2, 0);
        Expect(Lift(b, 2, LiftOp.Completed, 2, 0, cars) == ProposalCode.Accepted && Lift(b, 1, LiftOp.Completed, 2, 0, cars) == ProposalCode.Unchanged && b.Completed == 4, "finished once");
        Lift(b, 1, LiftOp.Move, 2, 1, cars); Lift(b, 1, LiftOp.Work, 2, 1, cars); Lift(b, 2, LiftOp.Work, 2, 1, cars);
        Expect(b.Leave(true, false) && b.Working == 1 && b.Up && !b.Leave(true, false), "Player 2 left or lost the connection"); Expect(b.Leave(false, false) && b.Working == 0 && !b.Up && b.Car == 2, "empty hideout");
        cars.State[2] = StolenCarState.Sold; Expect(Lift(b, 1, LiftOp.Place, 2, 0, cars) == ProposalCode.Stale && Lift(b, 1, LiftOp.Work, 2, 1, cars) == ProposalCode.Stale, "sold");
        Expect(Lift(b, 1, LiftOp.Work, 2, 0, cars, false) == ProposalCode.Unchanged, "end is always possible");
    }

    static void LiftKeys()
    {
        var keys = new Dictionary<string, int> { { "CarCompleted_mecenas_benc", 1 }, { "CarCompleted_forklift", 1 } }; Func<string, int> get = k => { int v; return keys.TryGetValue(k, out v) ? v : 0; };
        var b = LiftBook.FromKeys("mecenas", get, Garage(2, 5)); Expect(b.Car == 2 && !b.Up && b.Working == 0 && b.Completed == 4, "lift + finished");
        Expect(LiftBook.FromKeys("mecenas_rs", get, Garage(2, 5)).Car == 5 && LiftBook.FromKeys("", get, Garage(2)).Car == -1 && LiftBook.FromKeys(null, get, Garage(2)).Car == -1, "names");
        Expect(LiftBook.FromKeys("mecenas", get, new StolenCarBook()).Car == -1, "sold or never delivered car");
    }

    static void TwoDismantle()
    {
        var cars = Garage(0); var c = StolenCarCatalog.All[0]; string why; var keys = new Dictionary<string, int> { { "prospect_car", 1 } };
        Func<byte, int, int, ProposalCode> take = (slot, part, item) =>
        {
            var code = StolenCarRules.Decide(cars, new StolenCarRequest { Op = StolenCarOp.Part, Car = 0, Part = (byte)part, Item = item }, 0, true, 0, false, out why);
            if (code == ProposalCode.Accepted) { cars.Remove(0, part); keys[c.PartPref(part)] = 1; } return code;
        };
        Expect(take(1, 4, 97) == ProposalCode.Accepted && take(2, 5, 99) == ProposalCode.Accepted, "different parts"); Expect(take(2, 4, 97) == ProposalCode.Stale && take(1, 5, 99) == ProposalCode.Stale && cars.RemovedCount(0) == 2, "same part once");
        var back = StolenCarBook.FromKeys(k => { int v; return keys.TryGetValue(k, out v) ? v : 0; }); Expect(back.RemovedCount(0) == 2 && back.Removed(0, 4) && back.Removed(0, 5) && back.State[0] == StolenCarState.Delivered, "reload");
    }

    static void LiftOriginal()
    {
        Expect(Count(M("CMS_Car.Use"), "CMS_Manager::PutCarOnLift") == 1 && Count(M("CMS_Car.Use"), "SPrefs::SetString") == 1 && Count(M("CMS_Car.Use"), "CMS_Car::savePos") == 1, "Use");
        Expect(Count(M("CMS_Car.Start"), "SPrefs::GetString") == 1 && Count(M("CMS_Manager.PutCarOnLift"), "CMS_Manager::PlacedSeq") == 1, "load path / camera sequence");
        Expect(Count(M("Moveliftcar.Interact"), "Animation::Play") == 2 && Count(M("Moveliftcar.Update"), "CMS_Car::CheckLayers") == 2, "lift"); Expect(Count(M("CMS_Manager.StartMinigame"), "Moveliftcar::going") == 2, "no work while the lift moves");
        Expect(M("CMS_Manager.CalculateTotalValue").Body.Instructions.Any(i => (i.Operand as string) == "CarCompleted_") && M("ItemID.Start").Body.Instructions.Any(i => (i.Operand as string) == "CarCompleted_"), "CarCompleted_");
    }

    static void ProcessOriginal()
    {
        Expect(Count(M("Jewelery_Minigame_Manager.Win_Minigame"), "ItemID::item_amount") == 4, "jewelry: two counts changed together"); Expect(Count(M("ItemID.HackedElectronic"), "ItemID::item_amount") == 4, "electronics: two counts changed together");
        Expect(Count(M("Jewelery_Minigame_Manager.End_Minigame"), "ItemID::item_amount") == 0 && Count(M("Jewelery_Minigame_Manager.Begin_Minigame"), "ItemID::item_amount") == 0 && Count(M("Jewelery_Minigame_Manager.Begin_Minigame"), "SPrefs::") == 0, "no saved progress");
    }

    const int Ring = 501, Gem = 502;
    static void ProcessReport()
    {
        var rec = P2Inventory.Initial(false); rec.Id = 7; rec.Rev = 1; rec.Items[Ring] = 2; var book = new P2Book(rec, 0);
        var rep = book.Rec.Clone(); rep.Set(Ring, 1); rep.Set(Gem, 1);
        Expect(book.AcceptReport(rep) == ProposalCode.Accepted && book.Rec.CountOf(Ring) == 1 && book.Rec.CountOf(Gem) == 1, "one commit"); Expect(book.AcceptReport(rep) == ProposalCode.Unchanged, "repeated");
        Expect(book.ItemTxn(1, Gem, -1) == ProposalCode.Accepted && book.AcceptReport(rep) == ProposalCode.Stale && book.Rec.CountOf(Gem) == 0, "old report after the hand-over");
        Expect(book.ItemTxn(2, Gem, -1) == ProposalCode.Invalid, "a result that was never reported cannot be handed over");
    }

    static void ProcessLedger()
    {
        LootTake take; int source; Func<int, int> none = k => 0;
        var p = new LootProvenance(); p.P1Processed(Ring, Gem);
        Expect(p.P1LostUnit(Gem, 0, k => k == Ring ? 1 : 0, out take, out source) == Attribution.SavedUnit && source == Ring, "saved ring is the lost unit");
        p = new LootProvenance(); p.P1Picked(new LootTake { ItemId = Ring, Name = "ring" }); p.P1Processed(Ring, Gem);
        Expect(p.P1LostUnit(Gem, 0, none, out take, out source) == Attribution.WorldTake && source == Ring && take.Name == "ring", "the world ring stays taken");
        p = new LootProvenance(); p.P1Processed(Ring, Gem); Expect(p.P1LostUnit(Gem, 1, none, out take, out source) == Attribution.SavedUnit && source == -1, "a saved gem is used first");
        p.Reset(); Expect(p.P1LostUnit(Gem, 0, none, out take, out source) == Attribution.Unattributed && source == -1, "after a save nothing is pending");
    }

    // World with loot rings; Player 1 picks, processes, hands results or rings to Player 2 (durable), saves or reloads. Every unit exists once.
    static void ProcessFuzz()
    {
        var rnd = new Random(8118);
        for (int run = 0; run < 10000; run++)
        {
            int world = 4, ring = rnd.Next(3), gem = rnd.Next(2), total = world + ring + gem, p2 = 0; int sWorld = world, sRing = ring, sGem = gem;   // s* = what a reload gives back (save + journal)
            var p = new LootProvenance(); int tag = 0; Func<int, int> key = k => k == Ring ? sRing : sGem;
            for (int step = 0; step < 14; step++)
            {
                switch (rnd.Next(5))
                {
                    case 0: if (world > 0) { world--; ring++; p.P1Picked(new LootTake { ItemId = Ring, Name = "r" + tag++ }); } break;
                    case 1: if (ring > 0) { ring--; gem++; p.P1Processed(Ring, Gem); } break;
                    case 2:
                    {
                        int item = rnd.Next(2) == 0 ? Ring : Gem; if ((item == Ring ? ring : gem) == 0) break; if (item == Ring) ring--; else gem--; p2++;
                        LootTake take; int source; p.EnsureBase(Ring, sRing); p.EnsureBase(Gem, sGem); var a = p.P1LostUnit(item, key(item), key, out take, out source); int unit = source >= 0 ? source : item;
                        Expect(a != Attribution.Unattributed, "every unit has an origin"); if (a == Attribution.WorldTake) sWorld--; else if (unit == Ring) sRing--; else sGem--;
                        break;
                    }
                    case 3: if (rnd.Next(4) == 0) { sWorld = world; sRing = ring; sGem = gem; p.Reset(); } break;
                    default: if (rnd.Next(4) == 0) { world = sWorld; ring = sRing; gem = sGem; p.Reset(); } break;
                }
                Expect(world + ring + gem + p2 == total && sRing >= 0 && sGem >= 0 && sWorld >= 0, "live units"); Expect(sWorld + sRing + sGem + p2 == total, "units after a reload (run " + run + ", step " + step + ")");
            }
        }
    }

    static void ProcessUndo()
    {
        LootTake take; int source; var p = new LootProvenance(); p.P1Picked(new LootTake { ItemId = Ring, Name = "a" }); p.P1Processed(Ring, Gem);
        for (int i = 0; i < 3; i++) { var a = p.P1LostUnit(Gem, 0, k => 0, out take, out source); Expect(a == Attribution.WorldTake && source == Ring && p.Tracked == 0, "round " + i); p.UndoLostUnit(Gem, a, take, source); Expect(p.Tracked == 1 && p.Recoverable(Gem, 0) == 0 && p.Recoverable(Ring, 0) == 0, "restored " + i); }
    }
}
