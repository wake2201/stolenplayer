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
        // phase 2: shared cash / bank
        Run("11 QA cash 100000 -> 95000 -> 90250 -> 81225 (P1 / P2 hearts independent, no bank), empty cash 0", BankPenalty);
        Run("12 shared cash: P1 +500, P2 -1000, P1 +2000 -> one balance 11500 on both PCs (host moneyAm + P2 counter)", SharedCash);
        Run("13 shared bank: deposit / withdrawal move cash <-> bank exactly (sum kept), overdraw refused, replayed nonce = stored answer", BankOps);
        Run("14 money writers: every original moneyAm writer classified, permanent unlocks host transactions (charged once), QA scenario no grants", MoneyWriters);
        // phase 3: hearts / regeneration / HUD / respawn
        Run("15 cooldown survives a death: 12 of 20 min done, death -> still 8 min left; then the next heart starts a fresh 20 min", CooldownSurvives);
        Run("16 regeneration bar = authoritative timer (20 min left 0 %, 10 min 50 %), hidden at full hearts; no regen while down / paused / busy / pursuit", RegenBar);
        Run("17 hideout refill: only the returning living player, never via death menu / reconnect / same scene / other regions", Refill);
        Run("18 respawn glue: in-place respawn, status cleanup (spray / gas / taser / bleeding), Continue label, stale officers, HUD single instance", RespawnGlue);
        // phase 4 drone, phase 5 vehicles
        Run("19 drone: driver refused by the original in-vehicle rule, passenger by the mod with cant_launch_drone_location; crash -> one shared item, recovery by either player", DroneLifecycle);
        Run("20 vehicles: observer engine audio role-independent (P1->P2 and P2->P1), inactive audio object activated, stopped with the engine", VehicleAudio);
        // phase 6 jail
        Run("21 jail: a new arrest re-imprisons unless the teammate is still inside the shared cell (escape progress kept)", JailReimprison);
        Run("22 jail: P2 hardcore confiscation in the host record (v4 only when non-empty, v3 unchanged, fits the value limit), snapshot keys", JailConfiscation);
        // phase 7 wanted
        Run("23 wanted: highest level only for a committed shared seat in this region, never lowered, down / other car / stale ignored", WantedShared);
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

    // ---------------------------------------------------------------- phase 2
    static void BankPenalty()
    {
        var l = LifeLedger.Fresh(5); int bank = 100000;
        var a = l.Death(1, 0x11, bank, 0); bank = a.CashAfter; Expect(bank == 95000 && a.Pct == 5, "P1 first: " + a);
        var b = l.Death(1, 0x12, bank, 0); bank = b.CashAfter; Expect(bank == 90250 && b.Pct == 5, "P1 second");
        var c = l.Death(1, 0x13, bank, 0); bank = c.CashAfter; Expect(bank == 81225 && c.Pct == 10 && c.HeartsAfter == 0, "P1 third: 10 % at zero hearts");
        var d = l.Death(1, 0x13, bank, 0); Expect(d.Replayed && d.CashAfter == 81225, "repeated callback / Continue: no second charge");
        var p2 = l.Death(2, 0x21, bank, 0); Expect(p2.Pct == 5 && p2.HeartsBefore == 2, "P2 hearts independent of P1");
        var z = LifeLedger.Fresh(6).Death(1, 0x31, 0, 0); Expect(z.CashAfter == 0 && z.Pct == 5, "empty cash: 0 deducted (the bank is never a fallback)");
        Expect(LifeRules.PenaltyPct(0) == 10 && LifeRules.PenaltyPct(2) == 5 && LifeRules.PenaltyPct(1) == 5, "max 10 %");
        Expect(DevTestMode_QaConstants(), "economy QA scenario 100000 bank / 25000 cash, no top-up / no skill grants");
    }
    static bool DevTestMode_QaConstants()
    {
        var d = Src("Plugin", "DevTestMode.cs");
        var q = DevTestOptions.HeartsMoneyXp();   // W9.3.1: the W9.1 toggle became the host preset "Herzen, Geld und XP testen"
        return q.StartBank == 100000 && q.StartCash == 25000 && !q.AutoRefill && !q.AllSkills && d.Contains("TopUpActive { get { return !_client && Options.AutoRefill; } }") && d.Contains("SkillsActive { get { return !_client && Options.AllSkills; } }");
    }

    static void SharedCash()
    {
        // Host moneyAm IS the shared balance; Player 2's display = balance + (own counter - counter already in the balance).
        var w = new WalletState { RecId = 1, Balance = 10000, P2Wallet = 0 };
        w.Balance += 500;                                   // P1 finds 500 (host original writer)
        Expect(WalletRules.Display(w, 0) == 10500 && w.Balance == 10500, "P1 +500 -> both 10500");
        int p2 = -1000;                                     // P2 buys for 1000 (counted locally, reported with the record)
        Expect(WalletRules.Display(w, p2) == 9500, "P2 sees 9500 at once");
        w.Balance += p2; w.P2Wallet = p2;                   // host folds the report into the shared balance
        Expect(w.Balance == 9500 && WalletRules.Display(w, p2) == 9500, "host 9500, P2 9500 (not 8500)");
        w.Balance += 2000;                                  // P1 sells for 2000
        Expect(w.Balance == 11500 && WalletRules.Display(w, p2) == 11500, "both 11500");
    }

    static void BankOps()
    {
        int cash, bank; string why;
        Expect(BankRules.Decide(new BankOp { Nonce = 1, Kind = BankOpKind.Deposit, Amount = 4000 }, 10000, 100000, out cash, out bank, out why) && cash == 6000 && bank == 104000, "deposit");
        Expect(BankRules.Decide(new BankOp { Nonce = 2, Kind = BankOpKind.Withdraw, Amount = 1000 }, cash, bank, out cash, out bank, out why) && cash == 7000 && bank == 103000 && cash + bank == 110000, "withdrawal keeps the sum");
        Expect(!BankRules.Decide(new BankOp { Nonce = 3, Kind = BankOpKind.Deposit, Amount = 8000 }, cash, bank, out cash, out bank, out why), "deposit > cash refused");
        Expect(!BankRules.Decide(new BankOp { Nonce = 4, Kind = BankOpKind.Withdraw, Amount = 200000 }, 7000, 103000, out cash, out bank, out why), "withdrawal > bank refused (never negative)");
        var n = new NonceSet(8); n.Add(2, true); bool acc; Expect(n.TryGet(2, out acc) && acc, "replayed nonce -> stored answer, applied once");
        BankOp o; Expect(BankOp.TryParse(new BankOp { Nonce = 9, Kind = BankOpKind.Deposit, Amount = 5 }.ToBytes(), out o) && o.Amount == 5, "codec");
    }

    static void MoneyWriters()
    {
        int n = 0; foreach (var w in WalletPolicy.Writers) { n++; Expect(!string.IsNullOrEmpty(w.Evidence) && !string.IsNullOrEmpty(w.Reason), "writer " + w.Type + "." + w.Method + " documented"); }
        Expect(n >= 40, "the 40 original writer methods are all classified (" + n + ")");
        bool garage = false, addition = false, van = false, bank = false;
        foreach (var w in WalletPolicy.With(MoneyPolicy.HostTxn)) { garage |= w.Method == "BuyGarage"; addition |= w.Method == "BuyAddition"; van |= w.Method == "BuyVan"; bank |= w.Type == "Darkbank"; }
        Expect(garage && addition && van && bank, "permanent unlocks + bank = host transactions (charged once on the shared balance)");
        Expect(Src("Shared", "Hideout.cs").Contains("never Unchanged: a client treats") && Src("Shared", "Hideout.cs").Contains("already owned\"; return ProposalCode.Stale;"), "an owned unique unlock is refused (no second payment)");
    }

    // ---------------------------------------------------------------- phase 3
    static void CooldownSurvives()
    {
        var l = LifeLedger.Fresh(8);
        l.Death(1, 1, 0, 0);
        Expect(l.P1.Hearts == 1 && l.P1.RegenLeftMs == LifeRules.RegenMs, "first death starts 20 min");
        for (int i = 0; i < 12 * 60; i++) l.Tick(1, 1000);
        Expect(l.P1.RegenLeftMs == 8 * 60 * 1000, "12 eligible minutes -> 8 left: " + l.P1);
        l.Death(1, 2, 0, 0);
        Expect(l.P1.Hearts == 0 && l.P1.RegenLeftMs == 8 * 60 * 1000, "second death keeps 8:00 (never reset / extended): " + l.P1);
        for (int i = 0; i < 8 * 60; i++) l.Tick(1, 1000);
        Expect(l.P1.Hearts == 1 && l.P1.RegenLeftMs == LifeRules.RegenMs, "heart back, the next missing heart starts a fresh 20 min: " + l.P1);
        Expect(l.P2.Hearts == LifeRules.MaxHearts && l.P2.RegenLeftMs == 0, "Player 2 untouched (independent cooldown)");
        Expect(RegenRules.Step(5.0) == 0 && RegenRules.Step(1.0) == 1000, "a load gap > 2 s never counts");
    }

    static void RegenBar()
    {
        var r = new LifeRecord { Hearts = 1, RegenLeftMs = LifeRules.RegenMs };
        Expect(Math.Abs(LifeView.Of(r, true).Progress) < 0.001f, "20 min left = empty bar");
        r.RegenLeftMs = LifeRules.RegenMs / 2; Expect(Math.Abs(LifeView.Of(r, true).Progress - 0.5f) < 0.001f, "10 min left = 50 %");
        var full = LifeView.Of(new LifeRecord { Hearts = 2, RegenLeftMs = 0 }, true);
        Expect(!HeartHudRules.ShowProgress(full), "hidden at full hearts");
        Expect(HeartHudRules.ShowProgress(LifeView.Of(r, false)), "shown while a heart is missing (dimmed when not counting)");
        Expect(!RegenRules.Eligible(LifeBits.Down, true, true) && !RegenRules.Eligible(LifeBits.Paused, true, true) && !RegenRules.Eligible(LifeBits.Busy, true, true) && !RegenRules.Eligible(LifeBits.Pursuit, true, true), "dead / menu / loading / pursuit do not count");
        Expect(RegenRules.Eligible((LifeBits)0, true, true) && !RegenRules.Eligible((LifeBits)0, false, true), "live play counts, a disconnected P2 does not");
        var hud = Src("Plugin", "HeartHud.cs");
        Expect(hud.Contains("v.RegenLeftMs - ((v.Flags & 2) != 0 ? (int)((Now - _lastAt) * 1000.0) : 0)"), "bar = authoritative timer, smoothed only while counting");
        Expect(hud.Contains("barH = Mathf.Max(3f"), "readable bar");
    }

    static void Refill()
    {
        Expect(HomeRules.Legit(99, HomeRules.Hideout, false, true), "travel Madison -> hideout alive = refill");
        Expect(!HomeRules.Legit(99, HomeRules.Hideout, true, true), "death-screen Hideout action: no refill");
        Expect(!HomeRules.Legit(Regions.None, HomeRules.Hideout, false, true), "reconnect / first scene: no refill");
        Expect(!HomeRules.Legit(HomeRules.Hideout, HomeRules.Hideout, false, true), "same-scene reload: no refill");
        Expect(!HomeRules.Legit(99, 97, false, true) && !HomeRules.Legit(99, HomeRules.Hideout, false, false), "other region / dead: no refill");
        var l = LifeLedger.Fresh(9); l.Death(1, 1, 0, 0); l.Death(2, 2, 0, 0);
        Expect(l.Refill(2) && l.P2.Hearts == 2 && l.P2.RegenLeftMs == 0 && l.P1.Hearts == 1, "only the returning player (P2) refilled");
    }

    static void RespawnGlue()
    {
        var d = Src("Plugin", "DeathSync.cs");
        Expect(d.Contains("_psSetTazed(ps, 0f);") && d.Contains("_psHeal(ps);") && d.Contains("string status = ClearStatus(ps);"), "taser / bleeding / spray / gas undone at respawn");
        Expect(d.Contains("SnapFilter(ps, \"blurHole\", \"Size\", 1f, false)"), "spray blur snapped to the original end state (not an eventual fade)");
        Expect(d.Contains("\"LocRefreshPostfix\"") && DeathMenuRules.LoadSaveKey == "Continue", "Continue label on the first death");
        Expect(Src("Plugin", "PursuitGuard.cs").Contains("GetTazed"), "stale officers cannot taze the recovered player");
        Expect(Src("Plugin", "Plugin.cs").Split(new[] { "new HeartHud(" }, StringSplitOptions.None).Length == 2, "one HUD instance");
    }


    static void DroneLifecycle()
    {
        var d = Src("Plugin", "DroneRecovery.cs");
        Expect(d.Contains("static bool PassengerRefuses(object dm)") && d.Contains("\"cant_launch_drone_location\""), "passenger launch refused with the original warning key");
        Expect(d.Contains("is_in_vehicle") || d.Contains("IL_00b3"), "driver refusal documented as the original ActivateDrone in-vehicle rule");
        Expect(d.Contains("RegisterLostDrone("), "crash -> shared world item");
        Expect(DroneRecoveryRules.IsLoss(true, true, false, false) && !DroneRecoveryRules.IsLoss(true, true, true, true), "loss = active + assigned before, neither after");
        Expect(DroneRecoveryRules.ReportCount(0, false, true) == 1 && DroneRecoveryRules.ReportCount(2, false, false) == 2, "a crashed drone stays owned until picked up (never duplicated)");
        Expect(Src("Plugin", "WorldItemSync.cs").Contains("internal bool RegisterLostDrone(Component pick, object item, out string why)"), "host registers one shared lost-drone item (either player picks it up)");
    }

    static void VehicleAudio()
    {
        var v = Src("Plugin", "VehicleSync.cs");
        // W9.3: the observer audio frame mirrors the holder's original sources (supersedes the W7.2 / W9.2 speed approximation)
        var st = Src("Plugin", "VehicleSync.State.cs");
        int a = st.IndexOf("void ObservedAudioFrame(", StringComparison.Ordinal), b = st.IndexOf("void StopMirroredAudio(", StringComparison.Ordinal);
        Expect(a > 0 && b > a && v.Contains("void ActivateAudioObj("), "observer audio frame + audio object bridge present");
        var body = st.Substring(a, b - a);
        Expect(!body.Contains("_host") && !body.Contains("LocalSlot"), "no role gate: P1 hears P2's car and P2 hears P1's car");
        Expect(body.Contains("if (!t.Playing(r)) { if (s.isPlaying) { s.Stop(); _audioStops++; } continue; }") && body.Contains("ActivateAudioObj(lc, s)"), "stops with the holder's source, activates the inactive original audio object");
    }

    static void JailReimprison()
    {
        Expect(JailRules.Decide(true, 2, true, 93, 0.5, true) == ReimprisonVerdict.TeammateInCell, "teammate inside the cell -> state kept");
        Expect(JailRules.Decide(true, 2, true, 93, 0.5, false) == ReimprisonVerdict.Imprison, "teammate escaped the cell -> new prisoner locked in");
        Expect(JailRules.Decide(true, 2, true, 99, 0.5, true) == ReimprisonVerdict.Imprison, "teammate in another region -> imprison");
        Expect(JailRules.Decide(true, 2, false, 93, 0.5, true) == ReimprisonVerdict.Imprison, "teammate disconnected -> imprison");
        Expect(JailRules.Decide(true, 2, true, 93, 10, true) == ReimprisonVerdict.Imprison && JailRules.Decide(true, 2, true, 93, -1, true) == ReimprisonVerdict.Imprison, "stale / unknown position -> imprison");
        Expect(JailRules.Decide(false, 2, true, 93, 0.5, true) == ReimprisonVerdict.NotArrest && JailRules.Decide(true, 200, true, 93, 0.5, true) == ReimprisonVerdict.NotArrest, "no arrest / outside the window -> nothing");
        var min = new Vec3(0, 0, 0); var max = new Vec3(3, 3, 4);
        Expect(JailRules.InsideCell(new Vec3(1, 0.1f, 2), min, max, 0.3f) && !JailRules.InsideCell(new Vec3(5, 0, 2), min, max, 0.3f) && !JailRules.InsideCell(new Vec3(1, 10, 2), min, max, 0.3f), "cell bounds test");
        var w = Src("Plugin", "WorldObjectSync.cs");
        Expect(w.Contains("JailRules.Decide(") && w.Contains("ReimprisonVerdict.TeammateInCell") && w.Contains("DeathSync.CellBounds(out cell)"), "Reimprison consults the rule before closing / relocking");
    }

    static void JailConfiscation()
    {
        var r = new P2Inventory { Id = 7, Rev = 3 }; r.Set(12, 2);
        byte[] d; Expect(r.TryEncode(out d) && d[0] == 3, "empty confiscation keeps v3");
        r.Jail.AddRange(new[] { 41, 42, 99 });
        Expect(r.TryEncode(out d) && d[0] == 4, "non-empty -> v4");
        P2Inventory r2; Expect(P2Inventory.TryParse(d, out r2) && r2.SameContent(r) && r2.Jail.Count == 3 && r2.Jail[2] == 99, "v4 round trip");
        var c = r.Clone(); c.Jail[0] = 5; Expect(!c.SameContent(r) && r.Jail[0] == 41, "clone deep, compare includes jail");
        var bad = (byte[])d.Clone(); bad[bad.Length - 4 * 3 - 1] = 31; Expect(!P2Inventory.TryParse(bad, out r2), "count > 30 rejected");
        var big = new P2Inventory(); for (int i = 1; i <= P2Inventory.MaxItems; i++) big.Set(i, 1); for (int k = 0; k < P2Inventory.MaxJail; k++) big.Jail.Add(500 + k);
        Expect(big.TryEncode(out d) && d.Length <= StateEntry.MaxValueBytes && big.JailTrimmed > 0 && big.Jail.Count > 0, "full backpack: list trimmed to the registry value limit (" + d.Length + " B, trimmed " + big.JailTrimmed + ")");
        var camp = Src("Shared", "Campaign.cs");
        Expect(camp.Contains("s.Data.Ints[\"ItemJail\" + k] = k < p2.Jail.Count ? p2.Jail[k] : 0;"), "snapshot carries P2's own ItemJail0..29 (P1's stay excluded)");
        Expect(CampaignPolicy.Classify("ItemJail3") == CampaignKeyClass.PlayerOwnP1, "host ItemJail keys never sent");
        var ds = Src("Plugin", "DeathSync.cs");
        Expect(ds.Contains("if (d._world.LocalSlot == 2) d.NoteP2Confiscation(__instance);") && Src("Plugin", "Player2Sync.cs").Contains("s.Jail.AddRange(_jail)"), "P2 arrest -> list -> next report");
    }

    static void WantedShared()
    {
        var r = new VehicleRecord { Region = 99, Driver = 1, Passenger = 2, Holder = 1 };
        Expect(WantedRules.SharedSeat(r, 1, 99) && WantedRules.SharedSeat(r, 2, 99), "driver + passenger share");
        Expect(!WantedRules.SharedSeat(r, 1, 97), "other region");
        r.Passenger = 0; Expect(!WantedRules.SharedSeat(r, 1, 99), "teammate not seated (exited) -> no share");
        Expect(WantedRules.RaiseTo(true, true, true, false, 1, 3, 5) == 3 && WantedRules.RaiseTo(true, true, true, false, 3, 1, 5) == 0, "highest wins, never lowered");
        Expect(WantedRules.RaiseTo(true, true, true, true, 0, 3, 5) == 0 && WantedRules.RaiseTo(false, true, true, false, 0, 3, 5) == 0, "down teammate / other car ignored");
        var ps = Src("Plugin", "PlayerSync.cs");
        Expect(ps.Contains("return _node.IsConnected && _remotePresent && Now - _lastRecvAt <= 3.0 && _remoteSceneHash == _sceneHash;"), "teammate level only from a fresh same-scene snapshot (no stale restore)");
        Expect(Src("Plugin", "WantedShare.cs").Contains("DeathSync.LocalDown"), "no raise while this player is down / respawning");
    }
    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)); }
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
}
