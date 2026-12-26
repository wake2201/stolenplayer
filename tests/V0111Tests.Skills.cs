// 0.1.11 A: one purchase transaction for both players. Cases of the two-PC session of 26 December (host log lines 318-334, 5959-5961).
using System;
using System.Collections.Generic;
using System.Linq;
using TS2MP.Shared;

static partial class V0111Tests
{
    static PersonalXp Xp(int points, params int[] learned)
    {
        var x = new PersonalXp { Lvl = 6, XP = 2171, MaxXP = 2630, XPPoints = points, SpecialPoints = 0, ExtraPoints = 10449, ThiefScore = 350 };
        foreach (var i in learned) x.Learned.Add(i); return x;
    }
    static SkillDef Skill(int i, int cost = 1, int level = 0) { return new SkillDef { Index = i, Name = "skill" + i, RequiredPoints = cost, RequiredLevel = level }; }

    // The host main thread: state + desk. Player 1's click has nonce 0 and runs the original effect, a Player-2 request carries a nonce.
    sealed class SkillHost
    {
        public PersonalXp S; public readonly SkillDesk Desk = new SkillDesk(); public int Purchases;
        public SkillTicket Buy(uint nonce, SkillDef d, SkillOpKind k = SkillOpKind.Learn, bool pre = true, int rating = 0)
        {
            var t = Desk.Decide(nonce, k, S, true, d, pre, rating);
            if (t.Ok && !t.Replayed) { S = t.Next; Purchases++; Desk.Close(nonce, true); }
            return t;
        }
    }

    static partial void RegisterSkills()
    {
        Run("A1 same skill at the same time (log: skill 4, one point): one purchase, the second click is refused, balance 0", () =>
        {
            foreach (bool hostFirst in new[] { false, true })
            {
                var h = new SkillHost { S = Xp(1, 1, 28, 7, 9) };
                var a = h.Buy(hostFirst ? 0u : 77u, Skill(4)); var b = h.Buy(hostFirst ? 77u : 0u, Skill(4));
                Expect(a.Ok && b.Verdict == SkillVerdict.AlreadyLearned, "one winner"); Expect(h.S.XPPoints == 0 && h.Purchases == 1, "charged once");
            }
        });
        Run("A2 different skills at the same time: both with two points, only the first with one point", () =>
        {
            var h = new SkillHost { S = Xp(2) }; Expect(h.Buy(5, Skill(4)).Ok && h.Buy(0, Skill(7)).Ok && h.S.XPPoints == 0, "two points, two skills");
            h = new SkillHost { S = Xp(1) }; Expect(h.Buy(5, Skill(4)).Ok && h.Buy(0, Skill(7)).Verdict == SkillVerdict.Points && h.S.XPPoints == 0 && !h.S.Learned.Contains(7), "one point, one skill");
        });
        Run("A3 every gate is checked at the moment of the purchase: points, prerequisite, level, cap, rating", () =>
        {
            var h = new SkillHost { S = Xp(1) };
            Expect(h.Buy(0, Skill(4, 2)).Verdict == SkillVerdict.Points, "cost 2 with 1 point"); Expect(h.Buy(0, Skill(4), pre: false).Verdict == SkillVerdict.Prerequisite, "prerequisite");
            Expect(h.Buy(0, Skill(4, 1, 7)).Verdict == SkillVerdict.Level, "level");
            var x = new SkillDef { Index = 40, Name = "x", Extra = true, MaxUpgrades = 1, RequiredExtraPoints = 10000, RequiredRating = 1 };
            Expect(h.Buy(0, x, SkillOpKind.Extra).Verdict == SkillVerdict.Rating && h.Buy(9, x, SkillOpKind.Extra, rating: 1).Ok, "upgrade once");
            Expect(h.Buy(0, x, SkillOpKind.Extra, rating: 1).Verdict == SkillVerdict.MaxUpgrade && h.S.ExtraPoints == 449, "the other player's upgrade counts");
        });
        Run("A4 duplicate request and reconnect: the stored answer, nothing is charged; a new request sees the new state", () =>
        {
            var h = new SkillHost { S = Xp(3) };
            Expect(h.Buy(11, Skill(4)).Ok, "first"); var r = h.Buy(11, Skill(4)); Expect(r.Replayed && r.Ok && h.Purchases == 1 && h.S.XPPoints == 2, "replay after a lost answer");
            Expect(h.Buy(12, Skill(4)).Verdict == SkillVerdict.AlreadyLearned, "clicked again after the reconnect"); var n = h.Buy(12, Skill(4)); Expect(n.Replayed && !n.Ok, "a refusal is replayed as a refusal");
        });
        Run("A5 no loaded host world: nothing stored, the same request may come again", () =>
        {
            var h = new SkillHost(); Expect(h.Buy(20, Skill(4)).Retry, "busy"); h.S = Xp(1); var t = h.Buy(20, Skill(4)); Expect(t.Ok && !t.Replayed, "accepted later");
            Expect(new SkillDesk().Decide(0, SkillOpKind.Learn, Xp(1), false, default(SkillDef), true, 0).Verdict == SkillVerdict.Invalid, "unknown skill");
        });
        Run("A6 random simultaneous clicks: never negative, never bought twice, points + skills constant", () =>
        {
            var rnd = new Random(1); 
            for (int round = 0; round < 500; round++)
            {
                int start = rnd.Next(0, 6); var h = new SkillHost { S = Xp(start) }; uint n = 1;
                for (int c = 0; c < 30; c++) { h.Buy(rnd.Next(2) == 0 ? 0u : (rnd.Next(4) == 0 && n > 1 ? n - 1 : n++), Skill(rnd.Next(0, 8))); Expect(h.S.XPPoints >= 0 && h.S.XPPoints + h.S.Learned.Count == start, "round " + round); }
            }
        });
        Run("A7 a save written with -1 points: refunded from the durable record, a valid balance is never changed", () =>
        {
            string why; var live = Xp(-1, 1, 2, 4); Expect(!live.Valid(out why), "the state 0.1.10 could no longer publish");
            Expect(SkillRepair.Refund(live, Xp(0, 1, 2, 4)).XPPoints == 0, "record before the second charge"); live = Xp(-1, 1, 2, 4); Expect(SkillRepair.Refund(live, Xp(1, 1, 2, 4)).XPPoints == 1, "cost 2 skill: one point is left");
            Expect(SkillRepair.Refund(live, Xp(5, 1, 2)).XPPoints == 0 && SkillRepair.Refund(live, null).XPPoints == 0, "other record: no gift");
            Expect(SkillRepair.Refund(Xp(3, 1), Xp(9, 1)) == null && SkillRepair.Refund(null, null) == null, "valid state untouched"); Expect(live.XPPoints == -1, "input untouched");
        });
        Run("A8 original facts: LearnSkill has no gate, skillMgr is set only by SelectSkill.OnEnable", () =>
        {
            var learn = Types()["SkillPage"].Methods.Single(m => m.Name == "LearnSkill");
            Expect(!learn.Body.Instructions.Any(i => i.Operand is Mono.Cecil.MemberReference && new[] { "required_level", "can_learn", "learned" }.Contains(((Mono.Cecil.MemberReference)i.Operand).Name)), "no check in LearnSkill");
            var w = Types()["SelectSkill"].Methods.Where(m => m.HasBody && m.Body.Instructions.Any(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Stfld && ((Mono.Cecil.FieldReference)i.Operand).Name == "skillMgr")).Select(m => m.Name).ToArray();
            Expect(w.Length == 1 && w[0] == "OnEnable", "writers: " + string.Join(",", w));
        });
        Run("A9 wiring: both players use the desk, the host click is decided before the original, rows without skillMgr are skipped", () =>
        {
            var s = Src("Plugin/ProgressionSync.cs");
            Expect(s.Contains("_h.Patch(learn, new HarmonyMethod(AccessTools.Method(typeof(ProgressionSync), \"HostLearnPrefix\")), post)") && s.Contains("\"HostExtraPrefix\")), post)"), "host prefixes");
            Expect(Member(s, "bool HostOwn(").Contains("Decide(0, kind, idx") && Member(s, "ProposalCode HostSkill(").Contains("Decide(op.Nonce, op.Kind, op.Index"), "one decision");
            Expect(Member(s, "static void HostLearnPostfix(").Contains("!__state"), "no publish for a refused click"); Expect(Member(s, "void RefreshPage()").Contains("if (!RowReady(c)) continue;"), "unopened tab");
        });
    }
}
