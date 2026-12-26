// 0.1.11 F: defects found by the log audit of 26.12.2026.
using System;
using TS2MP.Shared;

static partial class V0111Tests
{
    static partial void RegisterAudit()
    {
        Run("F1 heist objectives (story / special / drone items) are shared loot for both players", HeistObjectives);
        Run("F2 the same item types stay excluded outside the heists", ObjectivesElsewhere);
        Run("F3 the special-skill point of a special item: once per accepted take, first pickup only, host balance", SpecialPoint);
        Run("F4 no false alarms: cargo weight and the helicopter without collider", FalseAlarms);
    }

    static ItemFacts Objective(string kind)
    {
        var f = new ItemFacts { Known = true, Value = 50000, AddXp = 5 };
        if (kind == "story") f.Story = true; else if (kind == "special") { f.Special = true; f.Story = true; } else if (kind == "drone") f.Drone = true; else if (kind == "mission") f.Mission = true;
        else if (kind == "heavy") f.Heavy = true; else if (kind == "car") f.Car = true;
        return f;
    }
    static LootCatalog One(int ns, LootFlags flags) { var c = new LootCatalog(ns); c.Add(5, "SM_Gold_Bar_01", 239, flags, null, 0); c.Seal(null); return c; }

    static void HeistObjectives()
    {
        foreach (int r in HeistRegions.All)
        {
            LootEntry e; Expect(One(r, LootFlags.None).TryGet(5, out e) && e.Ns == r, "the entry knows its region " + r);
            foreach (var k in new[] { "story", "special", "drone", "mission" })
            { string why; Expect(LootRules.Classify(e, Objective(k), out why) != LootClass.Excluded, r + " " + k + ": " + why); }
            foreach (var k in new[] { "heavy", "car" })
            { string why; Expect(LootRules.Classify(e, Objective(k), out why) == LootClass.Excluded, r + " " + k + " keeps its own path"); }
        }
        LootClass cls; string w; var cat = One(HeistRegions.Bank, LootFlags.None); var gold = Objective("story");
        Expect(LootDecision.DecideP2(1, 0, true, cat, cat.Digest, 5, 239, gold, LootState.Available, true, 0, false, out cls, out w) == ProposalCode.Accepted, "Player 2 takes a gold bar: " + w);
        Expect(LootDecision.DecideP2(1, 1, true, cat, cat.Digest, 5, 239, gold, LootState.Taken, true, 1, false, out cls, out w) == ProposalCode.Unchanged, "a repeated request is not a second bar");
        Expect(LootDecision.DecideP2(2, 1, true, cat, cat.Digest, 5, 239, gold, LootState.Taken, true, 1, false, out cls, out w) == ProposalCode.Stale, "a bar already taken stays taken");
        Expect(LootDecision.DecideP2(2, 1, true, cat, cat.Digest, 5, 239, gold, LootState.Pending, true, 1, false, out cls, out w) == ProposalCode.Busy, "Player 1 is picking it");
    }

    static void ObjectivesElsewhere()
    {
        foreach (int ns in new[] { 1000, 10, 0 })
        {
            LootEntry e; One(ns, LootFlags.None).TryGet(5, out e);
            foreach (var k in new[] { "story", "special", "drone", "mission" })
            { string why; Expect(LootRules.Classify(e, Objective(k), out why) == LootClass.Excluded, ns + " " + k); }
        }
        string y; Expect(LootRules.Exclusion(Objective("story"), true) == null && (y = LootRules.Exclusion(Objective("special"), true)) != null, "mission pickups keep the 0.1.2 rule");
    }

    static void SpecialPoint()
    {
        var w = Src("Plugin/WorldLootSync.cs"); var p = Src("Plugin/PersonalSaveSync.cs");
        int first = w.IndexOf("bool special = facts.Special && _get(LootKeys.Picked(e.Name)) == 0", StringComparison.Ordinal);
        int take = w.IndexOf("p2.HostLootTake(t.Txn, take, out why)", StringComparison.Ordinal);
        int add = w.IndexOf("special && PersonalSaveSync.HostSpecialPoint()", StringComparison.Ordinal);
        int ok = w.LastIndexOf("if (code == ProposalCode.Accepted)", add, StringComparison.Ordinal);
        Expect(first > 0 && first < take && take < ok && ok < add, "read before the take writes Item_<name>, added only after the accepted take");
        Expect(p.Contains("i._setSpecial(ps, i._special(ps) + 1);"), "one point on the live shared balance");
    }

    static void FalseAlarms()
    {
        var v = Src("Plugin/VehicleSync.Authority.cs"); var n = Src("Plugin/NerWorld.cs");
        Expect(v.Contains("rb.mass < d.BaseMass - 0.5f") && !v.Contains("Math.Abs(rb.mass - d.BaseMass)"), "more mass = original cargo weight, less mass stays an anomaly");
        Expect(n.Contains("e.Kind != NerKind.Helicopter && e.Go.GetComponentInChildren<Collider>() == null"), "helicopter exempt, everything else still checked");
    }
}
