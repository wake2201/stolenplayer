// W11.6 stage 8: stolen campaign cars (delivery, sale, dismantling) for both players.
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W116Tests
{
    static partial void RegisterCars()
    {
        Run("C8.01 original: delivery writes Item_<car> and queues the raw key, sale marks sold, both only on the acting PC", CarIl);
        Run("C8.02 story34 / story41 / story53 advance from the committed keys through the original poll", CarStoryKeys);
        Run("C8.03 delivery: once per car, only from the car's region, garage required except the forklift", CarDeliver);
        Run("C8.04 sale: only a delivered car, one payment for both players, only the player's own last sale can be returned", CarSale);
        Run("C8.05 parts: once, only at the hideout, only original items in their original number", CarParts);
        Run("C8.06 book and request survive the wire; damaged bytes are refused; keys rebuild the same book", CarWire);
        Run("C8.07 key, part item and host mark are one durable step: a crash before the save replays both, a save drops both", CarDurable);
        Run("C8.09 contract: level, item and single completion checked; reward and level-up like the original", ContractOnce);
        Run("C8.10 counters and claims survive the wire; heavy items count once per granted sale; hooks wired", CountWire);
        Run("C8.08 glue: Player 2 waits for the host, the original runs once, nothing is patched in for ordinary cars", CarGlue);
    }

    static void CarIl()
    {
        var o = Il("PlayerScript", "OpenTownSelectionNoDelay"); Expect(LoadsString(o, "Item_") && Calls(o, "SPrefs::SetInt") && Calls(o, "GameManager::SelectHideout") && !LoadsString(o, "Delivered"), "delivery");
        var d = Il("ItemID", "Drop_Item"); Expect(Calls(d, "StolenCarsManager::SetCarAsSold"), "sale"); Expect(d.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "mission_strings_to_set"), "sold key with the next save");
        var p = Il("CMS_Part", "PartDisabled"); Expect(Calls(p, "CMS_Part::AddPartToLocker") && p.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "prefsToSave"), "part");
        Expect(LoadsString(Il("CMS_Car", "Start"), "_part"), "part key"); Expect(!Calls(Il("CMS_Part", "AssignPrefs"), "CMS_Part::AddPartToLocker"), "applying a key gives no item");
    }

    static void CarStoryKeys()
    {
        var u = Il("StoryManager", "Update"); Expect(LoadsString(u, "Item_") && u.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "dont_add_prefix"), "both key forms are polled");
        foreach (var n in new[] { "forklift", "mecenas_benc", "prospect_car" }) Expect(StolenCarCatalog.Find(n) != null, n); Expect(StolenCarCatalog.Find("forklift").ItemKey == "Item_forklift", "key"); Expect(StolenCarCatalog.Find("mustang") == null, "no other car");
        Expect(Src("src", "Plugin", "StolenCarSync.cs").Contains("Raw(c.ItemKey, 1), Raw(c.Name, 1)"), "both forms committed");
    }

    static StolenCarRequest Car(StolenCarOp op, string car, int part = 0, int item = 0) { return new StolenCarRequest { Op = op, Car = (byte)StolenCarCatalog.Find(car).Index, Part = (byte)part, Item = item, Nonce = 5 }; }
    static ProposalCode Ask(StolenCarBook b, StolenCarRequest q, int region, bool garage = true, int taken = 0, bool unsell = false) { string why; return StolenCarRules.Decide(b, q, region, garage, taken, unsell, out why); }

    static void CarDeliver()
    {
        var b = new StolenCarBook(); Expect(Ask(b, Car(StolenCarOp.Deliver, "mecenas_benc"), 99) == ProposalCode.Accepted, "Player 2 alone"); Expect(Ask(b, Car(StolenCarOp.Deliver, "mecenas_benc"), 97) == ProposalCode.NotAuthorized, "elsewhere");
        Expect(Ask(b, Car(StolenCarOp.Deliver, "mecenas_benc"), 99, false) == ProposalCode.NotAuthorized && Ask(b, Car(StolenCarOp.Deliver, "forklift"), 91, false) == ProposalCode.Accepted, "garage");
        b.State[2] = StolenCarState.Delivered; Expect(Ask(b, Car(StolenCarOp.Deliver, "mecenas_benc"), 99) == ProposalCode.Stale, "second"); Expect(Ask(b, Car(StolenCarOp.Deliver, "prospect_car"), 97) == ProposalCode.Accepted, "others independent");
    }

    static void CarSale()
    {
        var b = new StolenCarBook(); Expect(Ask(b, Car(StolenCarOp.Sell, "prospect_car"), 3) == ProposalCode.Stale, "not delivered"); b.State[0] = StolenCarState.Delivered; Expect(Ask(b, Car(StolenCarOp.Sell, "prospect_car"), 3) == ProposalCode.Accepted, "sale");
        b.State[0] = StolenCarState.Sold; Expect(Ask(b, Car(StolenCarOp.Sell, "prospect_car"), 3) == ProposalCode.Stale, "one payment"); Expect(Ask(b, Car(StolenCarOp.Unsell, "prospect_car"), 3) == ProposalCode.Stale && Ask(b, Car(StolenCarOp.Unsell, "prospect_car"), 3, true, 0, true) == ProposalCode.Accepted, "return");
    }

    static void CarParts()
    {
        var b = new StolenCarBook(); Expect(Ask(b, Car(StolenCarOp.Part, "mecenas_benc", 3, 97), 0) == ProposalCode.Stale, "car not at home"); b.State[2] = StolenCarState.Delivered;
        Expect(Ask(b, Car(StolenCarOp.Part, "mecenas_benc", 3, 97), 0) == ProposalCode.Accepted && Ask(b, Car(StolenCarOp.Part, "mecenas_benc", 4, 221), 0) == ProposalCode.Accepted, "transmission and catalytic converter (stage 47)");
        Expect(Ask(b, Car(StolenCarOp.Part, "mecenas_benc", 3, 97), 99) == ProposalCode.NotAuthorized, "region"); Expect(Ask(b, Car(StolenCarOp.Part, "mecenas_benc", 3, 326), 0) == ProposalCode.Invalid && Ask(b, Car(StolenCarOp.Part, "mecenas_benc", 90, 97), 0) == ProposalCode.Invalid, "foreign");
        Expect(Ask(b, Car(StolenCarOp.Part, "mecenas_benc", 5, 97), 0, true, 1) == ProposalCode.Invalid, "a second transmission"); b.Remove(2, 3); Expect(Ask(b, Car(StolenCarOp.Part, "mecenas_benc", 3, 97), 0) == ProposalCode.Stale, "once");
        foreach (var c in StolenCarCatalog.All) Expect(c.Parts <= StolenCarCatalog.PartBytes * 8, c.Name);
    }

    static void CarWire()
    {
        var b = new StolenCarBook(); b.State[2] = StolenCarState.Delivered; b.State[0] = StolenCarState.Sold; b.Remove(2, 0); b.Remove(6, StolenCarCatalog.All[6].Parts - 1); StolenCarBook r; var w = b.ToBytes();
        Expect(StolenCarBook.TryParse(w, out r) && r.ToBytes().SequenceEqual(w) && r.Removed(2, 0) && !r.Removed(2, 1), "book"); Expect(!StolenCarBook.TryParse(w.Take(w.Length - 1).ToArray(), out r), "short"); w[1] = 3; Expect(!StolenCarBook.TryParse(w, out r), "state");
        StolenCarRequest q; var v = Car(StolenCarOp.Part, "vintage_vixen", 7, 336).ToBytes(); Expect(v.Length == StolenCarRequest.WireSize && StolenCarRequest.TryParse(v, out q) && q.Part == 7 && q.Item == 336 && q.Nonce == 5, "request"); v[2] = 8; Expect(!StolenCarRequest.TryParse(v, out q), "car"); v[2] = 1; v[1] = 5; Expect(!StolenCarRequest.TryParse(v, out q), "op");
        var keys = new Dictionary<string, int> { { "Item_mecenas_benc", 1 }, { "mecenas_part0", 1 }, { "prospect_car", 2 }, { "Item_prospect_car", 1 }, { "vixen_part" + (StolenCarCatalog.All[6].Parts - 1), 1 } };
        Expect(StolenCarBook.FromKeys(k => { int n; return keys.TryGetValue(k, out n) ? n : 0; }).ToBytes().SequenceEqual(b.ToBytes()), "keys");
        int part; Expect(StolenCarCatalog.FindPart("mecenas_rs_part4", out part).Name == "mecenas_benc_rs" && part == 4 && StolenCarCatalog.FindPart("mecenas_part999", out part) == null && StolenCarCatalog.FindPart("mecenas", out part) == null, "part key");
    }

    sealed class CarKeys : IKeyStore { public Dictionary<string, int> D = new Dictionary<string, int>(); public int Get(string k) { int v; return D.TryGetValue(k, out v) ? v : 0; } public void Set(string k, int v) { D[k] = v; } }

    static void CarDurable()
    {
        var take = new LootTake { Ns = IdentityNamespace.MainScene, ItemId = -1, Name = LootKeys.RawPrefix + "mecenas_part3", Day = 1 }; var book = new P2Book(new P2Inventory(), 0); uint seq = book.NextHostSeq();
        Expect(book.AddWorldTake(seq, take) && book.AddHostEntry(seq, JournalKind.HostLocker, 97, 1), "one sequence"); uint max;
        var k = new CarKeys(); foreach (var e in book.ReplayWorld(0, out max)) LootKeys.Apply(k, e.Take); Expect(k.Get("mecenas_part3") == 1 && k.D.Count == 1 && book.ReplayHost(0).Count == 1, "crash before the save: key and item");
        Expect(book.ReplayWorld(seq, out max).Count == 0 && book.ReplayHost(seq).Count == 0, "contained in the save: neither");
        take.Name = "=prospect_car"; take.Day = 2; LootKeys.Apply(k, take); take.Day = 1; LootKeys.Apply(k, take); Expect(k.Get("prospect_car") == 1, "a returned sale is delivered again");
    }

    static void ContractOnce()
    {
        var c = new CampaignCounts { Level = 1, NextRep = 500, Rep = 250 }; string why; Expect(ContractRules.Decide(c, 1, 1, 1, out why) == ProposalCode.Accepted, "Player 2 alone"); Expect(ContractRules.Decide(c, 4, 2, 1, out why) == ProposalCode.NotAuthorized && ContractRules.Decide(c, 1, 1, 0, out why) == ProposalCode.NotAuthorized, "level / item");
        c = ContractRules.Complete(c, 1, 250, 250); Expect(c.Contracts == 1 && c.Rep == 500 && c.Level == 2 && c.NextRep == 1500 && c.Money == 500 && c.IsDone(1) && !c.IsDone(2), "reward"); Expect(ContractRules.Decide(c, 1, 1, 1, out why) == ProposalCode.Stale, "once");
        Expect(ContractRules.Number("contract24") == 24 && ContractRules.Number("contract_infinite") == 0 && ContractRules.Number("contract25") == 0, "listed contracts only");
        var i = Il("ContractUIObj", "ClaimReward"); Expect(Calls(i, "ContractManager::ContractComplete") && LoadsString(i, "_complete") && i.Count(x => x.OpCode == OpCodes.Stfld && ((FieldReference)x.Operand).Name == "moneyMade") == 3, "original");
        var u = Il("StoryManager", "Update"); foreach (var f in new[] { "contractsComplete", "stolenBigItemsNr", "moneyMade" }) Expect(u.Any(x => x.Operand is FieldReference && ((FieldReference)x.Operand).Name == f), "story reads " + f);
    }

    static void CountWire()
    {
        var c = new CampaignCounts { Money = -5, Heavy = 3, Contracts = 4, Rep = 750, Level = 2, NextRep = 2000, Done = 0x800001 }; CampaignCounts r; var b = c.ToBytes(); Expect(b.Length == CampaignCounts.WireSize && CampaignCounts.TryParse(b, out r) && r.Same(c), "counts"); b[28] = 1; Expect(!CampaignCounts.TryParse(b, out r), "contract bit 25");
        CountRequest q; Expect(CountRequest.TryParse(new CountRequest { Op = CountOp.Contract, Contract = 24, Nonce = 7 }.ToBytes(), out q) && q.Contract == 24 && q.Nonce == 7, "claim"); Expect(!CountRequest.TryParse(new CountRequest { Op = CountOp.Contract, Contract = 25 }.ToBytes(), out q) && !CountRequest.TryParse(new CountRequest { Op = CountOp.HeavySold, Contract = 1 }.ToBytes(), out q), "range");
        var w = Src("src", "Shared", "WorldTime.cs"); Expect(w.Contains("slot == 2) HeavySaleCredits++;") && w.Contains("HeavySaleCredits > 0) HeavySaleCredits--;"), "credit per granted sale"); Expect(Src("src", "Plugin", "Player2Sync.cs").Contains("CountSync.HostIncome("), "income");
    }

    static void CarGlue()
    {
        var s = Src("src", "Plugin", "StolenCarSync.cs"); Expect(s.Contains("_playerCar(car) || _followed(ps)) return true;") && s.Contains("if (c == null) return true;"), "ordinary travel untouched"); Expect(s.Contains("_resume = true; try { _deliver.Invoke(ps, null); } finally { _resume = false; }"), "original once");
        Expect(s.Contains("Ask(StolenCarOp.Unsell, q.Car, 0, 0)"), "sale without payment is returned"); var p = Src("src", "Plugin", "Player2Sync.cs"); int a = p.IndexOf("ProposalCode HostKeyTake("); Expect(a > 0 && p.IndexOf("WriteNow()", a) < p.IndexOf("LootKeys.Apply(_keys, t)", a), "durable first");
        var plug = Src("src", "Plugin", "Plugin.cs"); Expect(plug.Contains("_cars.Update();") && plug.Contains("Release(ref _cars, \"CARS\")"), "wired");
    }
}
