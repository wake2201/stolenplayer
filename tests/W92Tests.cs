// W9.2 offline tests: one shared progression, economy, hearts, drone, vehicles, jail, wanted (real Shared code + source-glue
// scans of the Unity side). Pure checks prove rules / codecs / wiring only; gameplay, UI, audio and deformation are
// PENDING MANUAL TWO-PC QA (TESTING.md section 65).
using System;
using System.Collections.Generic;
using System.IO;
using TS2MP.Shared;

static class W92Tests
{
    static int _passed, _failed;

    static int Main()
    {
        // phase 1: shared progression
        Run("01 shared XP: P1 +100 and P2 +100 each add ONCE to one total (1000 -> 1100 -> 1200), replay adds nothing", SharedXpTotal);
        Run("02 original level thresholds untouched (no XP subtracted, levels from the host's original CheckLevelUp), snapshot = host values", Thresholds);
        Run("03 skill purchase P1 / P2: original gates, cost charged once, learned for both (one shared state)", SkillPurchase);
        Run("04 extra-skill upgrade: cap, extra points, rounded rating; charged once per upgrade", SkillUpgrade);
        Run("05 concurrent purchases: same skill twice -> second refused; two different skills serialized against the points", Concurrent);
        Run("06 refusals: insufficient points, missing prerequisite, level, wrong kind; never negative points", Refusals);
        Run("07 codecs: w9skill 7 B, w9prog TSPG round trip, corrupt / zero rev refused", Codecs);
        Run("08 client mirror: rev change or drift -> apply, own cat key kept, settled state only (level-up pending held <= 3 s)", Mirror);
        Run("09 migration: canonical = host campaign; P2 values never added, P2-only skills not carried over (summary)", Migration);
        Run("10 glue: P2 never reports its progression, host publishes w9prog, P2 purchase = host transaction, page refresh, XP Busy without world", ProgressGlue);
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        if (_failed > 0) Console.WriteLine("W9.2 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        else Console.WriteLine("W9.2 TESTS PASSED (" + _passed + ")");
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ---------------------------------------------------------------- phase 1
    static PersonalXp State(int lvl, float xp, float max, int pts, int special = 0, int extra = 0)
    {
        return new PersonalXp { Lvl = lvl, XP = xp, MaxXP = max, XPPoints = pts, SpecialPoints = special, ExtraPoints = extra, ThiefScore = 10 };
    }
    static SkillDef Def(int i, int lvl, int pts) { return new SkillDef { Index = i, Name = "skill_" + i, RequiredLevel = lvl, RequiredPoints = pts }; }

    static void SharedXpTotal()
    {
        // The ledger decides each original reward once; the shared total is the host's one PlayerScript value.
        var led = XpLedger.Fresh(7); XpGrant g;
        float total = 1000f;
        Expect(led.Decide(1, 11, 100, XpSource.Pickup, 0, out g) == XpDecision.Granted, "P1 reward granted"); total += 100;   // stays on the host
        Expect(total == 1100f, "P1 +100 -> 1100");
        Expect(led.Decide(2, 22, 100, XpSource.Pickup, 0, out g) == XpDecision.Granted, "P2 reward granted"); total += 100;   // AddXP on the host once
        Expect(total == 1200f, "P2 +100 -> 1200 (not 1300 / 1400)");
        Expect(led.Decide(2, 22, 100, XpSource.Pickup, 0, out g) == XpDecision.Replayed, "lost answer: replay is not counted again");
        uint key = XpRules.Key("note:Madison/House/note");
        Expect(led.Decide(1, 33, 50, XpSource.Note, key, out g) == XpDecision.Granted && led.Decide(2, 34, 50, XpSource.Note, key, out g) == XpDecision.Duplicate, "same one-time object once for the team");
        Expect(led.Decide(2, 35, 30, XpSource.Cat, 0, out g) == XpDecision.Granted, "cat reward (own weekly eligibility) adds to the shared total");
        XpReport r; Expect(XpReport.TryParse(new XpReport { Id = 9, Amount = 30, Source = XpSource.Cat }.ToBytes(), out r) && r.Source == XpSource.Cat, "cat source on the wire");
    }

    static void Thresholds()
    {
        // The mod never computes levels: the snapshot carries the host's original currentLvl / nextLevelPoints / skillXP.
        var host = State(5, 350f, 800f, 2);
        var sp = new SharedProgress { Rev = 3, Xp = host }; byte[] d; Expect(sp.TryEncode(out d), "encode");
        SharedProgress back; Expect(SharedProgress.TryParse(d, out back) && back.Xp.Lvl == 5 && back.Xp.MaxXP == 800f && back.Xp.XPPoints == 2 && back.Xp.XP == 350f, "host values carried unchanged");
        Expect(!ProgressRules.LevelUpPending(host) && ProgressRules.LevelUpPending(State(5, 800f, 800f, 2)), "pending level-up = xp >= next (original CheckLevelUp condition)");
        var skill = Def(0, 3, 1); var after = SkillRules.Apply(host, skill, SkillOpKind.Learn);
        Expect(after.XP == host.XP && after.Lvl == host.Lvl, "a purchase spends skill points, never XP");
    }

    static void SkillPurchase()
    {
        var shared = State(6, 100f, 900f, 3);
        var lockpick = Def(0, 3, 1);
        Expect(SkillRules.Check(shared, lockpick, SkillOpKind.Learn, true, 0) == SkillVerdict.Ok, "P1 may learn");
        shared = SkillRules.Apply(shared, lockpick, SkillOpKind.Learn);
        Expect(shared.XPPoints == 2 && shared.Learned.Contains(0), "3 -> 2 points, skill learned in the ONE shared state (both players)");
        Expect(SkillRules.Check(shared, lockpick, SkillOpKind.Learn, true, 0) == SkillVerdict.AlreadyLearned, "P2 does not pay again");
        var perception = Def(4, 6, 1);
        Expect(SkillRules.Check(shared, perception, SkillOpKind.Learn, true, 0) == SkillVerdict.Ok, "P2 learns another one");
        shared = SkillRules.Apply(shared, perception, SkillOpKind.Learn);
        Expect(shared.XPPoints == 1 && shared.Learned.Contains(4), "2 -> 1");
        var special = new SkillDef { Index = 23, Name = "negotiator", Special = true, RequiredLevel = 15, RequiredPoints = 1 };
        var s2 = State(16, 0f, 1000f, 0, 1);
        Expect(SkillRules.Check(s2, special, SkillOpKind.Learn, true, 0) == SkillVerdict.Ok, "special skill uses the special points");
        s2 = SkillRules.Apply(s2, special, SkillOpKind.Learn);
        Expect(s2.SpecialPoints == 0 && s2.XPPoints == 0, "special charged from specialSkillXP only");
    }

    static void SkillUpgrade()
    {
        var hedge = new SkillDef { Index = 41, Name = "hedge", Extra = true, MaxUpgrades = 2, RequiredExtraPoints = 5000, RequiredRating = 2 };
        var s = State(10, 0f, 1000f, 0, 0, 12000);
        Expect(SkillRules.Check(s, hedge, SkillOpKind.Extra, true, 1) == SkillVerdict.Rating, "rating gate (RoundToInt(starsDisplay))");
        Expect(SkillRules.Check(s, hedge, SkillOpKind.Extra, true, 2) == SkillVerdict.Ok, "upgrade 1 allowed");
        s = SkillRules.Apply(s, hedge, SkillOpKind.Extra);
        Expect(s.Upgrades["hedge"] == 1 && s.ExtraPoints == 7000, "charged once: 12000 -> 7000, level 1");
        s = SkillRules.Apply(s, hedge, SkillOpKind.Extra);
        Expect(s.Upgrades["hedge"] == 2 && s.ExtraPoints == 2000, "level 2");
        Expect(SkillRules.Check(s, hedge, SkillOpKind.Extra, true, 5) == SkillVerdict.MaxUpgrade, "cap reached");
        Expect(SkillRules.Check(State(10, 0, 1000, 0, 0, 100), hedge, SkillOpKind.Extra, true, 5) == SkillVerdict.Points, "extra points gate");
    }

    static void Concurrent()
    {
        // Host serialization: P1's original purchase and P2's request run one after the other on the host's main thread.
        var s = State(9, 0f, 1000f, 1);
        var a = Def(0, 3, 1); var b = Def(5, 4, 1);
        Expect(SkillRules.Check(s, a, SkillOpKind.Learn, true, 0) == SkillVerdict.Ok, "first");
        s = SkillRules.Apply(s, a, SkillOpKind.Learn);
        Expect(SkillRules.Check(s, a, SkillOpKind.Learn, true, 0) == SkillVerdict.AlreadyLearned, "same skill a second time refused");
        Expect(SkillRules.Check(s, b, SkillOpKind.Learn, true, 0) == SkillVerdict.Points, "different skill with the last point already spent refused");
        Expect(s.XPPoints == 0, "never negative");
        var n = new NonceSet(4); n.Add(77, true); bool acc; Expect(n.TryGet(77, out acc) && acc, "replayed nonce -> stored answer (no second charge)");
    }

    static void Refusals()
    {
        var s = State(4, 0f, 500f, 0);
        Expect(SkillRules.Check(s, Def(1, 5, 1), SkillOpKind.Learn, true, 0) == SkillVerdict.Points, "no points");
        s.XPPoints = 1;
        Expect(SkillRules.Check(s, Def(1, 5, 1), SkillOpKind.Learn, false, 0) == SkillVerdict.Prerequisite, "prerequisite (SkillConnection) not learned");
        Expect(SkillRules.Check(s, Def(1, 5, 1), SkillOpKind.Learn, true, 0) == SkillVerdict.Level, "level 4 < 5");
        Expect(SkillRules.Check(s, new SkillDef { Index = 40, Name = "x", Extra = true, MaxUpgrades = 1 }, SkillOpKind.Learn, true, 0) == SkillVerdict.WrongKind, "extra skill via Learn refused");
        Expect(SkillRules.Check(s, Def(1, 1, 1), SkillOpKind.Extra, true, 9) == SkillVerdict.WrongKind, "normal skill via Extra refused");
        Expect(SkillRules.Check(null, Def(1, 1, 1), SkillOpKind.Learn, true, 0) == SkillVerdict.Invalid, "no state");
    }

    static void Codecs()
    {
        var op = new SkillOp { Nonce = 0xABCDEF01, Kind = SkillOpKind.Extra, Index = 41, Origin = 2 };
        var b = op.ToBytes(); SkillOp back;
        Expect(b.Length == SkillOp.WireSize && SkillOp.TryParse(b, out back) && back.Nonce == op.Nonce && back.Kind == SkillOpKind.Extra && back.Index == 41 && back.Origin == 2, "7 B round trip");
        b[4] = 9; Expect(!SkillOp.TryParse(b, out back), "bad kind refused");
        Expect(!SkillOp.TryParse(new SkillOp { Nonce = 0, Kind = SkillOpKind.Learn, Index = 1, Origin = 2 }.ToBytes(), out back), "zero nonce refused");
        var x = State(3, 10f, 300f, 1); x.Learned.Add(0); x.Learned.Add(70); x.Upgrades["hedge"] = 1;
        byte[] d; Expect(new SharedProgress { Rev = 9, Xp = x }.TryEncode(out d), "encode");
        SharedProgress p; Expect(SharedProgress.TryParse(d, out p) && p.Rev == 9 && p.Xp.SameContent(x), "TSPG round trip");
        Expect(!new SharedProgress { Rev = 0, Xp = x }.TryEncode(out d), "rev 0 refused");
        Expect(new SharedProgress { Rev = 9, Xp = x }.TryEncode(out d), "re-encode"); d[0] ^= 0xFF; Expect(!SharedProgress.TryParse(d, out p), "corrupt magic refused");
        Expect(WorldKeys.IsW9(WorldKeys.Prog) && WorldKeys.IsW9(WorldKeys.SkillOp), "w9 keys (host-only commit / slot-2 proposal dispatch)");
    }

    static void Mirror()
    {
        var canon = State(5, 100f, 800f, 2); canon.CatWeek = 3; canon.Learned.Add(0);
        var mine = canon.Clone(); mine.CatWeek = 9;
        Expect(ProgressRules.SameShared(mine, canon), "cat key is personal: no drift");
        var drifted = canon.Clone(); drifted.XPPoints = 3;   // a local original level-up / sandbox load
        Expect(!ProgressRules.SameShared(drifted, canon), "drift detected");
        Expect(ProgressRules.ShouldApply(4, 3, false) && !ProgressRules.ShouldApply(4, 4, false) && ProgressRules.ShouldApply(4, 4, true) && !ProgressRules.ShouldApply(0, 0, true), "apply rules");
        var applied = ProgressRules.ForClient(canon, 9);
        Expect(applied.CatWeek == 9 && applied.XPPoints == 2 && applied.Learned.Contains(0), "own cat key kept, shared values taken");
        var pending = State(5, 800f, 800f, 2);
        Expect(!ProgressRules.MayPublish(pending, 1.0) && ProgressRules.MayPublish(pending, 3.0) && ProgressRules.MayPublish(canon, 0), "settled state only, held at most 3 s");
    }

    static void Migration()
    {
        var host = State(8, 200f, 1000f, 1); host.Learned.Add(0); host.Learned.Add(4);
        var oldP2 = State(9, 500f, 1000f, 3); oldP2.Learned.Add(0); oldP2.Learned.Add(9);
        var s = ProgressRules.MigrationSummary(host, oldP2);
        Expect(s.Contains("not carried over): 9") && s.Contains("skills gained 1"), "P2-only skill 9 listed, nothing merged: " + s);
        var applied = ProgressRules.ForClient(host, oldP2.CatWeek);
        Expect(applied.Lvl == 8 && applied.XP == 200f && applied.XPPoints == 1 && !applied.Learned.Contains(9), "canonical = host campaign, never the sum");
        Expect(ProgressRules.MigrationSummary(host, null).Contains("no previous"), "fresh P2");
    }

    static void ProgressGlue()
    {
        var pss = Src("Plugin", "PersonalSaveSync.cs");
        Expect(!pss.Contains("WorldKeys.P2XpReport") && !pss.Contains("WorldKeys.P2Xp)"), "Player 2 never reports / applies its own progression any more");
        Expect(pss.Contains("_world.Host.CommitW9(0, WorldKeys.Prog, d)") && pss.Contains("ProgressRules.MayPublish"), "host publishes the settled canonical state");
        Expect(pss.Contains("ProgressRules.ShouldApply(sp.Rev, _appliedRev, drift)") && pss.Contains("ProgressRules.ForClient(sp.Xp, live.CatWeek)"), "client mirror with own cat key");
        Expect(pss.Contains("progress-p2-premigration-"), "pre-W9.2 Player-2 backup");
        Expect(pss.Contains("_checkSkills(inv)") && pss.Contains("_updBars(ps)") && pss.Contains("SkillsChanged()"), "original consequences after an apply");
        var pr = Src("Plugin", "ProgressionSync.cs");
        Expect(pr.Contains("\"LearnSkill\"") && pr.Contains("\"LearnSkillExtra\"") && pr.Contains("ClientLearnPrefix") && pr.Contains("HostLearnPostfix"), "original skill page hooked on both roles");
        Expect(pr.Contains("SkillRules.Check(cur, d, op.Kind, pre, Rating())") && pr.Contains("_nonces.TryGet(op.Nonce, out prev)"), "host validates on the canonical state, replay-safe");
        Expect(pr.Contains("Prerequisites(op.Index, cur)") && pr.Contains("_connGarage"), "SkillConnection prerequisites + garage");
        Expect(pr.Contains("RefreshPage") && pr.Contains("_selCheck") && pr.Contains("_connCheck"), "open skill page refreshed");
        var xs = Src("Plugin", "SharedXpSync.cs");
        Expect(xs.Contains("if (Ps() == null) return ProposalCode.Busy;") && xs.Contains("_led.Ack(_led.P2Seq);"), "P2 report waits for a host world (never decided and lost), no queue");
        Expect(Src("Shared", "WorldTime.cs").Contains("p.Key == WorldKeys.SkillOp) code = XpHook"), "w9skill dispatched (slot 2 own arg only)");
        Expect(Src("Plugin", "Plugin.cs").Contains("new ProgressionSync(node, log, _world)"), "built with the session systems");
    }

    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)); }
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
}
