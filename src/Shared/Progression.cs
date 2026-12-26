// W9.2 (WP1) ONE shared cooperative progression (pure rules + codecs; Unity side src/Plugin/ProgressionSync.cs).
// Product decision (W9.2, supersedes W9.1 "two XP accounts, personal skills"): both players share ONE authoritative XP total,
// level, skill-point balances (normal skillXP / special specialSkillXP / extra extraSkillPoints), learned skills, extra-skill
// upgrade levels and thief score. The canonical copy is the HOST's live PlayerScript + its durable progression record
// (progress-p1-<profile>.dat, PersonalSaveSync). Player 2 mirrors the host-committed snapshot "w9prog"; it never reports its
// own progression. Only the weekly cat eligibility key "catty1" stays per player (CatAI.TouchCat IL_0000..IL_00b8).
// Verified original model (Assembly-CSharp 1.27c):
//   PlayerScript.currentXPPoints (float), nextLevelPoints (float), currentLvl, skillXP (normal points), specialSkillXP,
//   extraSkillPoints, currentThiefScore; CheckLevelUp: xp >= next -> lvl++, next = tier step, skillXP++ (no XP subtracted).
//   Skill_Manager.Learn_Skill(i): SPrefs "Skill_<i>" = 1 + isLearned. SkillPage.LearnSkill: Learn_Skill, then
//   skillXP -= required_points (special: specialSkillXP -= required_points, Inventory.specialSkillsLearned++), SPrefs XPPoints /
//   SpecialPoints, Inventory.CheckSkills. SkillPage.LearnSkillExtra: extraSkillPoints -= requiredExtraPoints, currentUpgrade++,
//   SPrefs <skill_name> = currentUpgrade.
//   Learn gates (SkillPage.SelectSkill IL_0bb9..IL_0c6b, IL_0f48..IL_0faf): not learned, points >= required_points,
//   SelectSkill.can_learn (SkillConnection.CheckIf: every prerequisite SelectSkill learned, garageRequired -> boughtGarage),
//   currentLvl >= required_level. Extra gates (IL_0ad3..IL_0b68): extraSkillPoints >= requiredExtraPoints,
//   currentUpgrade < maxUpgrades, RoundToInt(ThiefRating.starsDisplay) >= requiredRating.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum SkillOpKind : byte { Learn = 1, Extra = 2 }

    // Client proposal "w9skill" (Session, arg = sender slot 2): Player 2 asks to learn / upgrade one skill. 7 B, never stored.
    public struct SkillOp
    {
        public const int WireSize = 7;
        public uint Nonce; public SkillOpKind Kind; public byte Index; public byte Origin;
        public byte[] ToBytes() { var b = new byte[WireSize]; BitConverter.GetBytes(Nonce).CopyTo(b, 0); b[4] = (byte)Kind; b[5] = Index; b[6] = Origin; return b; }
        public static bool TryParse(byte[] b, out SkillOp o)
        {
            o = default(SkillOp);
            if (b == null || b.Length != WireSize) return false;
            o.Nonce = BitConverter.ToUInt32(b, 0); o.Kind = (SkillOpKind)b[4]; o.Index = b[5]; o.Origin = b[6];
            return o.Nonce != 0 && (o.Kind == SkillOpKind.Learn || o.Kind == SkillOpKind.Extra) && o.Index < PersonalXp.MaxSkills && (o.Origin == 1 || o.Origin == 2);
        }
    }

    // The original Skill_Instance fields a purchase needs (read on the host from Skill_Manager.skills[index]).
    public struct SkillDef
    {
        public int Index; public string Name;
        public bool Special, Extra, Ability;
        public int RequiredLevel, RequiredPoints, MaxUpgrades, RequiredExtraPoints, RequiredRating;
    }

    public enum SkillVerdict : byte { Ok = 0, AlreadyLearned, MaxUpgrade, Level, Points, Prerequisite, Rating, WrongKind, Invalid }

    public static class SkillRules
    {
        // The original gates, checked by the host against the CANONICAL state (never the requester's view).
        public static SkillVerdict Check(PersonalXp s, SkillDef d, SkillOpKind kind, bool prerequisitesLearned, int roundedRating)
        {
            if (s == null || d.Index < 0 || d.Index >= PersonalXp.MaxSkills) return SkillVerdict.Invalid;
            if (kind == SkillOpKind.Extra)
            {
                if (!d.Extra || string.IsNullOrEmpty(d.Name)) return SkillVerdict.WrongKind;
                int cur; s.Upgrades.TryGetValue(d.Name, out cur);
                if (cur >= d.MaxUpgrades) return SkillVerdict.MaxUpgrade;
                if (s.ExtraPoints < d.RequiredExtraPoints) return SkillVerdict.Points;
                if (roundedRating < d.RequiredRating) return SkillVerdict.Rating;
                return SkillVerdict.Ok;
            }
            if (kind != SkillOpKind.Learn || d.Extra) return SkillVerdict.WrongKind;
            if (s.Learned.Contains(d.Index)) return SkillVerdict.AlreadyLearned;
            if ((d.Special ? s.SpecialPoints : s.XPPoints) < d.RequiredPoints) return SkillVerdict.Points;
            if (!prerequisitesLearned) return SkillVerdict.Prerequisite;
            if (s.Lvl < d.RequiredLevel) return SkillVerdict.Level;
            return SkillVerdict.Ok;
        }

        // The original effect on the progression state (charged exactly once). Returns a new state; the input is untouched.
        public static PersonalXp Apply(PersonalXp s, SkillDef d, SkillOpKind kind)
        {
            var n = s.Clone();
            if (kind == SkillOpKind.Extra)
            {
                int cur; n.Upgrades.TryGetValue(d.Name, out cur);
                n.Upgrades[d.Name] = cur + 1; n.ExtraPoints -= d.RequiredExtraPoints;
            }
            else
            {
                n.Learned.Add(d.Index);
                if (d.Special) n.SpecialPoints -= d.RequiredPoints; else n.XPPoints -= d.RequiredPoints;
            }
            return n;
        }
    }

    // 0.1.11: the ONE purchase transaction of the session (host main thread). SkillPage.LearnSkill / LearnSkillExtra check nothing: the
    // original relies on its Learn button, and a button drawn before the other player's purchase is stale. Both players' clicks are
    // therefore decided here against the canonical state of this moment. A nonce (Player-2 request) is answered once and then replayed.
    public struct SkillTicket { public SkillVerdict Verdict; public bool Replayed, Retry; public PersonalXp Next; public bool Ok { get { return Verdict == SkillVerdict.Ok && !Retry; } } }

    public sealed class SkillDesk
    {
        readonly NonceSet _nonces = new NonceSet(256);

        // known = the original skill exists; cur null = no loaded host world (nothing is stored: the request may come again).
        // nonce 0 = the host's own click: it is never repeated by a transport.
        public SkillTicket Decide(uint nonce, SkillOpKind kind, PersonalXp cur, bool known, SkillDef d, bool prerequisitesLearned, int roundedRating)
        {
            var t = new SkillTicket(); bool was;
            if (nonce != 0 && _nonces.TryGet(nonce, out was)) { t.Replayed = true; t.Verdict = was ? SkillVerdict.Ok : SkillVerdict.Invalid; return t; }
            if (cur == null) { t.Retry = true; t.Verdict = SkillVerdict.Invalid; return t; }
            t.Verdict = known ? SkillRules.Check(cur, d, kind, prerequisitesLearned, roundedRating) : SkillVerdict.Invalid;
            if (t.Verdict == SkillVerdict.Ok) t.Next = SkillRules.Apply(cur, d, kind); else Close(nonce, false);
            return t;
        }

        // The accepted effect is in place (or failed: not stored, the request may come again).
        public void Close(uint nonce, bool accepted) { if (nonce != 0) _nonces.Add(nonce, accepted); }
    }

    // 0.1.10 and older let the host pay a second time for a skill Player 2 had just bought: a negative balance the original can never
    // produce. Such a state was invalid for every record and for "w9prog", so the shared progression stood still until the next level.
    // The overcharge is given back from the last durable record with the same level and skills (its balance is the one before the second
    // charge); without such a record the balance is 0, the least the original allows. Other values are never touched.
    public static class SkillRepair
    {
        public static bool Overcharged(PersonalXp x) { return x != null && (x.XPPoints < 0 || x.SpecialPoints < 0 || x.ExtraPoints < 0); }

        public static PersonalXp Refund(PersonalXp live, PersonalXp record)
        {
            if (!Overcharged(live)) return null;
            bool same = record != null && !Overcharged(record) && record.Lvl == live.Lvl && record.Learned.SetEquals(live.Learned);
            var n = live.Clone();
            if (n.XPPoints < 0) n.XPPoints = same ? record.XPPoints : 0;
            if (n.SpecialPoints < 0) n.SpecialPoints = same ? record.SpecialPoints : 0;
            if (n.ExtraPoints < 0) n.ExtraPoints = same ? record.ExtraPoints : 0;
            return n;
        }
    }

    // Registry "w9prog" (Session scope, arg 0), host-committed: the canonical progression. "TSPG" v1 + PersonalXp.
    public sealed class SharedProgress
    {
        public const uint Magic = 0x47505354;   // "TSPG"
        public const byte Version = 1;
        public uint Rev; public PersonalXp Xp;

        public bool TryEncode(out byte[] data)
        {
            data = null; string why;
            if (Xp == null || !Xp.Valid(out why) || Rev == 0) return false;
            var w = new NetDataWriter(); w.Put(Magic); w.Put(Version); w.Put(Rev); Xp.Write(w);
            data = w.CopyData(); return data.Length <= PersonalXp.MaxWire + 9;
        }

        public static bool TryParse(byte[] b, out SharedProgress p)
        {
            p = null;
            try
            {
                if (b == null || b.Length < 10 || b.Length > PersonalXp.MaxWire + 9) return false;
                var r = new NetDataReader(b);
                if (r.GetUInt() != Magic || r.GetByte() != Version) return false;
                uint rev = r.GetUInt(); if (rev == 0) return false;
                PersonalXp x; if (!PersonalXp.TryRead(r, out x) || r.AvailableBytes != 0) return false;
                p = new SharedProgress { Rev = rev, Xp = x }; return true;
            }
            catch { return false; }
        }
    }

    public static class ProgressRules
    {
        // Same shared progression (the personal weekly cat key is not compared).
        public static bool SameShared(PersonalXp a, PersonalXp b)
        {
            if (a == null || b == null) return false;
            var c = b.Clone(); c.CatWeek = a.CatWeek;
            return a.SameContent(c);
        }

        // What Player 2 applies: the canonical progression with its OWN weekly cat key.
        public static PersonalXp ForClient(PersonalXp canonical, int localCatWeek)
        {
            var c = canonical.Clone(); c.CatWeek = Math.Max(0, localCatWeek); return c;
        }

        // The host publishes only a settled state: while xp >= next level the original CheckLevelUp is about to run
        // (PlayerScript.Update), a snapshot would make Player 2 level up locally. Held back at most HoldSeconds.
        public const double HoldSeconds = 3.0;
        public static bool LevelUpPending(PersonalXp x) { return x != null && x.MaxXP > 0f && x.XP >= x.MaxXP; }
        public static bool MayPublish(PersonalXp x, double pendingFor) { return !LevelUpPending(x) || pendingFor >= HoldSeconds; }

        // Client: a snapshot is applied when it is a different host revision than the last one applied, or when the live
        // state drifted from it (original Start / sandbox load / a local level-up). Only the host can commit "w9prog" (the
        // registry refuses a client write), so there is no stale Player-2 copy that could win; a host restart starts a new
        // revision sequence, which is simply a different revision.
        public static bool ShouldApply(uint rev, uint appliedRev, bool drifted)
        {
            if (rev == 0) return false;
            return rev != appliedRev || drifted;
        }

        // W9.2 migration policy: the canonical progression is the host campaign's; Player 2's previous own values are never
        // added (since W9.1 every reward was granted to both accounts, an addition would double it) and its own-only skills are
        // not carried over (no unearned skills). Returns a human-readable summary of what Player 2 loses for the log / backup.
        public static string MigrationSummary(PersonalXp canonical, PersonalXp previous)
        {
            if (previous == null) return "no previous Player-2 progression";
            if (canonical == null) return "no canonical progression yet";
            var onlyP2 = new List<int>(); foreach (var i in previous.Learned) if (!canonical.Learned.Contains(i)) onlyP2.Add(i);
            var gained = 0; foreach (var i in canonical.Learned) if (!previous.Learned.Contains(i)) gained++;
            return "previous P2 " + previous + " -> shared " + canonical + "; skills only P2 had (not carried over): "
                + (onlyP2.Count == 0 ? "none" : string.Join(",", onlyP2.ConvertAll(i => i.ToString()).ToArray())) + "; skills gained " + gained;
        }
    }
}
