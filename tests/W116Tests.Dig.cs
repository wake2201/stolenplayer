// W11.6 stage 7: excavations (dig_hideout, dig_madison5 ...): one result, one loot item, both PCs.
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using TS2MP.Shared;

static partial class W116Tests
{
    static partial void RegisterDig()
    {
        Run("E7.01 original: WasDug writes the key, spawns one random item and removes the mound; the key alone leaves the other PC's hole", DigIl);
        Run("E7.02 hole table: 27 unique keys, every key persistable; other keys are not", DigTable);
        Run("E7.03 one finished dig per hole: second dig, wrong region, foreign item and unknown hole are refused", DigOnce);
        Run("E7.04 request and loot item survive the wire; damaged requests are refused", DigWire);
        Run("E7.05 loot is one ownerless shared item: either player takes it once, no inventory entry of the digger", DigLoot);
        Run("E7.06 Player 2's dig waits for the host, runs the original once with the committed item; the mound goes on both PCs", DigGlue);
    }

    static void DigIl()
    {
        var w = Il("DigHole", "WasDug"); Expect(Calls(w, "StashTrigger::DestroyIcon") && Calls(w, "Random::Range") && w.Count(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "Instantiate") == 1, "key, one random item");
        Expect(LoadsString(w, "_dig") && w.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "mainObject"), "name and mound"); Expect(!Calls(Il("StashTrigger", "DestroyIcon"), "DigHole"), "icon does not touch the hole");
    }

    static void DigTable()
    {
        Expect(DigCatalog.All.Count == 27 && DigCatalog.All.Select(s => s.Key).Distinct().Count() == 27, "27 holes"); foreach (var s in DigCatalog.All) Expect(DiscoveryBook.Persistable(DiscoveryKind.Stash, s.Key), s.Key);
        Expect(DigCatalog.Find("dig_madison5").Items.SequenceEqual(new[] { 39, 37 }) && DigCatalog.Find("dig_hideout").SceneObject, "logged holes"); Expect(!DiscoveryBook.Persistable(DiscoveryKind.Stash, "dig_money") && !DiscoveryBook.Persistable(DiscoveryKind.Stash, "Story"), "nothing else");
    }

    static DigRequest Dig(string key, int region, int item) { return new DigRequest { Key = key, Region = region, ItemId = item, Pos = new Vec3(1, 2, 3), Nonce = 9 }; }

    static void DigOnce()
    {
        string why; Expect(DigRules.Decide(Dig("dig_madison5", 99, 37), 99, false, out why) == ProposalCode.Accepted && DigRules.Decide(Dig("dig_hideout", 0, -1), 0, false, out why) == ProposalCode.Accepted, "first");
        Expect(DigRules.Decide(Dig("dig_madison5", 99, 37), 99, true, out why) == ProposalCode.Stale, "second"); Expect(DigRules.Decide(Dig("dig_madison5", 99, 37), 97, false, out why) == ProposalCode.NotAuthorized, "elsewhere");
        Expect(DigRules.Decide(Dig("dig_madison5", 99, 379), 99, false, out why) == ProposalCode.Invalid && DigRules.Decide(Dig("dig_hideout", 0, 178), 0, false, out why) == ProposalCode.Invalid, "item"); Expect(DigRules.Decide(Dig("dig_x", 99, 37), 99, false, out why) == ProposalCode.Invalid, "hole");
    }

    static void DigWire()
    {
        DigRequest q; var b = Dig("dig_madison5", 99, 39).ToBytes(); Expect(DigRequest.TryParse(b, out q) && q.Key == "dig_madison5" && q.Region == 99 && q.ItemId == 39 && q.Nonce == 9 && q.Pos.Z == 3f, "round trip");
        for (int n = 0; n < b.Length; n++) Expect(!DigRequest.TryParse(b.Take(n).ToArray(), out q), "cut at " + n); b[0] = 2; Expect(!DigRequest.TryParse(b, out q), "version");
        List<WorldItem> l; Expect(WorldItemList.TryParse(WorldItemList.Encode(new List<WorldItem> { new WorldItem { Id = 5, ItemId = 39, Origin = 1, Sim = 1, Loot = true }, new WorldItem { Id = 6, ItemId = 39, Origin = 2, Sim = 2, Settled = true } }), out l) && l[0].Loot && l[0].Sim == 1 && !l[0].Settled && !l[1].Loot && l[1].Sim == 2 && l[1].Settled, "loot flag");
    }

    static void DigLoot()
    {
        var book = new WorldItemBook(); var reg = new StateRegistry(); var o = new List<StateEntry>(); string why;
        uint id = book.Apply(1, 99, new ItemTxnRequest { Op = ItemOp.Drop, ItemId = 39, Region = 99, Loot = true }, reg, o); WorldItem it; int r; Expect(book.TryGet(id, out it, out r) && it.Loot && it.Origin == 1 && it.OriginTxn == 0 && r == 99, "ownerless item");
        var take = new ItemTxnRequest { Op = ItemOp.Pickup, WorldId = id, Region = 99 }; Expect(book.Check(2, 99, take, out why) == ProposalCode.Accepted, "either player"); book.Apply(2, 99, take, reg, o); Expect(book.Check(1, 99, take, out why) == ProposalCode.Stale, "once");
    }

    static void DigGlue()
    {
        var d = Src("src", "Plugin", "KnowledgeSync.Dig.cs"); var k = Src("src", "Plugin", "KnowledgeSync.Discovery.cs"); var w = Src("src", "Plugin", "WorldItemSync.cs");
        Expect(d.Contains("if (_host) return true;") && d.Contains("_setDigItems(p.Hole, new[] { p.Req.ItemId }); _wasDug.Invoke(p.Hole, null);") && d.Contains("_setDigItems(p.Hole, before)"), "original once with the committed item");
        Expect(d.IndexOf("items.HostPlaceBuried(") < d.IndexOf("committed once: key written"), "loot before the key: a refused item keeps the hole"); Expect(k.Contains("DigWaiting(e.Key)) continue;") && k.Contains("objs += ClearHoles(stashes);"), "mound");
        Expect(w.Contains("if (!it.Loot) _setPickXp(p, false);") && w.Contains("Txn = 0, ItemId = itemId, Region = region, Pos = pos, Rot = rot, Loot = true"), "original XP, no journal entry");
    }
}
