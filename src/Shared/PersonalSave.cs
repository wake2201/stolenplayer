// W7.2 / W8 personal save rollback (replaces the shared-life idea). Unity-free rules + codecs, unit-tested in tests/W72Tests.cs;
// the Unity side is src/Plugin/PersonalSaveSync.cs (+ the host book in Player2Sync for Player 2, + DeathSync for the death menu).
//
// Each player owns ONE personal checkpoint. It contains only that player's personal progress (allowlist):
//   - backpack item counts (original ItemID.item_amount / "Item_<id>"), baton / crowbar life,
//   - an own-money mark (Player 1: shared balance minus the Player-2 wallet counter it contains; Player 2: the record's
//     cumulative Wallet counter) - a rollback undoes ONLY that player's own net money change since the checkpoint,
//   - XP / level / skills (original SaveGame.Save_XP_And_Level keys Lvl, XPPoints, XP, MaxXP, SpecialPoints, ThiefScore,
//     ExtraPoints; Skill_Manager.Learn_Skill "Skill_<index>" = 1 + Skill_Instance.isLearned; extra skills: key = skill_name,
//     value = currentUpgrade (Skill_Manager.Start IL_0051)),
//   - the net units moved between this backpack and SHARED places since the checkpoint (storage / locker deposits and
//     withdrawals, world drops / pickups, world loot): those moves are kept by a rollback, so nothing shared is duplicated or
//     destroyed (target count = checkpoint count + shared net).
// Never in a checkpoint: the shared world, story, heavy objects, cargo, parcels, boxes, storage, locker, vehicles, position.
// Checkpoint events = a SUCCESSFUL original save on that player's PC (SaveGame.SaveGameNewSystem: hideout sleep, travel /
// hideout departure, the original jail / hideout transitions) + a session-start checkpoint when none exists.
// Player 1's checkpoint is a host-local file; Player 2's lives in the host's Player-2 book (p2inv v6), so it survives
// disconnect, reconnect, restarts and host scene transitions. A corrupt / foreign / unknown-version checkpoint is refused
// (never applied, never overwritten silently: kept as *.corrupt) and logged.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum CheckpointReason : byte { None = 0, OriginalSave = 1, SessionStart = 2, Rollback = 3 }

    public static class PersonalKeys
    {
        // Save_XP_And_Level (verified IL order) - the complete XP allowlist; nothing else is ever written by a rollback.
        public const string Lvl = "Lvl", XPPoints = "XPPoints", XP = "XP", MaxXP = "MaxXP", SpecialPoints = "SpecialPoints", ThiefScore = "ThiefScore", ExtraPoints = "ExtraPoints";
        public const string SkillPrefix = "Skill_";
        // CatAI.TouchCat IL_0000..IL_00b8: reward once per in-game week while SPrefs "catty1" != currentWeek + 1. A World key in the
        // host snapshot; carried per player with the XP so a Player-2 rejoin never re-arms the (now persistent) XP reward.
        public const string CatWeek = "catty1";
        public static readonly string[] XpKeys = { Lvl, XPPoints, XP, MaxXP, SpecialPoints, ThiefScore, ExtraPoints };

        public static string SkillKey(int index) { return SkillPrefix + index; }

        // Keys a personal rollback may write (Player-1 SPrefs / Player-2 sandbox). Everything else is refused.
        public static bool IsPersonalKey(string key, ICollection<string> extraSkillNames)
        {
            if (string.IsNullOrEmpty(key)) return false;
            foreach (var k in XpKeys) if (k == key) return true;
            if (key == CatWeek) return true;
            if (key.StartsWith(SkillPrefix, StringComparison.Ordinal))
            {
                int i; return int.TryParse(key.Substring(SkillPrefix.Length), out i) && i >= 0 && i < PersonalXp.MaxSkills;
            }
            if (key.StartsWith("Item_", StringComparison.Ordinal))
            {
                int i; return int.TryParse(key.Substring(5), out i) && i >= 0;   // numeric backpack keys only (Item_<name> = world loot flags)
            }
            return key == "BatonLife" || key == "CrowbarLife" || (extraSkillNames != null && extraSkillNames.Contains(key));
        }
    }

    // XP / level / skills of one player (also the host-held Player-2 XP record, registry "p2xp").
    public sealed class PersonalXp
    {
        public const byte Version = 1;
        public const int MaxSkills = 128, MaxUpgrades = 16, MaxNameLen = 32, MaxWire = 1000;
        public int Lvl, XPPoints, SpecialPoints, ThiefScore, ExtraPoints;
        public int CatWeek;             // "catty1" (week + 1 of the last petting reward), 0 = never
        public float XP, MaxXP;
        public readonly SortedSet<int> Learned = new SortedSet<int>();
        public readonly SortedDictionary<string, int> Upgrades = new SortedDictionary<string, int>(StringComparer.Ordinal);

        public PersonalXp Clone()
        {
            var c = new PersonalXp { Lvl = Lvl, XPPoints = XPPoints, SpecialPoints = SpecialPoints, ThiefScore = ThiefScore, ExtraPoints = ExtraPoints, XP = XP, MaxXP = MaxXP, CatWeek = CatWeek };
            foreach (var i in Learned) c.Learned.Add(i);
            foreach (var kv in Upgrades) c.Upgrades[kv.Key] = kv.Value;
            return c;
        }

        public bool SameContent(PersonalXp o)
        {
            if (o == null || Lvl != o.Lvl || XPPoints != o.XPPoints || SpecialPoints != o.SpecialPoints || ThiefScore != o.ThiefScore || ExtraPoints != o.ExtraPoints || CatWeek != o.CatWeek) return false;
            if (!Same(XP, o.XP) || !Same(MaxXP, o.MaxXP) || Learned.Count != o.Learned.Count || Upgrades.Count != o.Upgrades.Count) return false;
            foreach (var i in Learned) if (!o.Learned.Contains(i)) return false;
            foreach (var kv in Upgrades) { int v; if (!o.Upgrades.TryGetValue(kv.Key, out v) || v != kv.Value) return false; }
            return true;
        }
        static bool Same(float a, float b) { return Math.Abs(a - b) < 0.001f; }

        public bool Valid(out string why)
        {
            why = null;
            if (Lvl < 0 || Lvl > 10000 || XPPoints < 0 || SpecialPoints < 0 || ThiefScore < 0 || ExtraPoints < 0 || CatWeek < 0) { why = "negative / absurd XP value"; return false; }
            if (float.IsNaN(XP) || float.IsInfinity(XP) || float.IsNaN(MaxXP) || float.IsInfinity(MaxXP) || XP < 0f || MaxXP < 0f) { why = "invalid XP float"; return false; }
            foreach (var i in Learned) if (i < 0 || i >= MaxSkills) { why = "skill index " + i; return false; }
            if (Upgrades.Count > MaxUpgrades) { why = "too many skill upgrades"; return false; }
            foreach (var kv in Upgrades) if (string.IsNullOrEmpty(kv.Key) || kv.Key.Length > MaxNameLen || kv.Value < 0 || kv.Value > 100) { why = "skill upgrade '" + kv.Key + "'"; return false; }
            return true;
        }

        public void Write(NetDataWriter w)
        {
            w.Put(Version); w.Put(Lvl); w.Put(XPPoints); w.Put(XP); w.Put(MaxXP); w.Put(SpecialPoints); w.Put(ThiefScore); w.Put(ExtraPoints); w.Put(CatWeek);
            ulong a = 0, b = 0;
            foreach (var i in Learned) { if (i < 64) a |= 1UL << i; else b |= 1UL << (i - 64); }
            w.Put(a); w.Put(b);
            w.Put((byte)Upgrades.Count);
            foreach (var kv in Upgrades) { w.Put(kv.Key); w.Put((byte)kv.Value); }
        }

        public static bool TryRead(NetDataReader r, out PersonalXp x)
        {
            x = null;
            try
            {
                if (r.AvailableBytes < 1 + 4 * 8 + 16 + 1) return false;
                byte ver = r.GetByte();
                if (ver != Version) return false;
                var n = new PersonalXp { Lvl = r.GetInt(), XPPoints = r.GetInt(), XP = r.GetFloat(), MaxXP = r.GetFloat(), SpecialPoints = r.GetInt(), ThiefScore = r.GetInt(), ExtraPoints = r.GetInt(), CatWeek = r.GetInt() };
                ulong a = r.GetULong(), b = r.GetULong();
                for (int i = 0; i < 64; i++) { if ((a & (1UL << i)) != 0) n.Learned.Add(i); if ((b & (1UL << i)) != 0) n.Learned.Add(i + 64); }
                int c = r.GetByte();
                if (c > MaxUpgrades) return false;
                for (int i = 0; i < c; i++) { string k = r.GetString(MaxNameLen); int v = r.GetByte(); if (string.IsNullOrEmpty(k) || n.Upgrades.ContainsKey(k)) return false; n.Upgrades[k] = v; }
                string why;
                if (!n.Valid(out why)) return false;
                x = n; return true;
            }
            catch { return false; }
        }

        public bool TryEncode(out byte[] data)
        {
            data = null; string why;
            if (!Valid(out why)) return false;
            var w = new NetDataWriter(); Write(w);
            if (w.Length > MaxWire) return false;
            data = w.CopyData(); return true;
        }

        public static bool TryParse(byte[] v, out PersonalXp x)
        {
            x = null;
            if (v == null || v.Length > MaxWire) return false;
            var r = new NetDataReader(v);
            return TryRead(r, out x) && r.AvailableBytes == 0;
        }

        public override string ToString() { return "lvl " + Lvl + " xp " + XP.ToString("0.#") + "/" + MaxXP.ToString("0.#") + " skillPts " + XPPoints + " special " + SpecialPoints + " extra " + ExtraPoints + " score " + ThiefScore + " cat " + CatWeek + " skills " + Learned.Count + " upgrades " + Upgrades.Count; }
    }

    public sealed class PersonalCheckpoint
    {
        public const uint Magic = 0x50435054;   // "TPCP"
        public const byte Version = 1;
        public const int MaxItems = 150, MaxShared = 300, MaxShareAbs = 100000;
        public byte Slot;               // 1 = Player 1 (host), 2 = Player 2
        public int Profile;             // host profile (P1 file) / Player-2 record id (P2 book)
        public uint Seq;                // increasing per owner
        public long CreatedUtcTicks;
        public CheckpointReason Reason;
        public int Region;
        public readonly SortedDictionary<int, int> Items = new SortedDictionary<int, int>();
        public int BatonLife, CrowbarLife;
        public int MoneyMark, SpendMark;
        public PersonalXp Xp;           // null = unknown at creation (a rollback then leaves XP unchanged)
        public readonly SortedDictionary<int, int> Shared = new SortedDictionary<int, int>();
        public long SharedDropped;      // shared moves not recorded because the list was full (bounded, logged)
        public int SharedMoney;         // money taken from the shared world since the checkpoint (kept by a rollback)

        public int CountOf(int id) { int c; return Items.TryGetValue(id, out c) ? c : 0; }
        public int SharedOf(int id) { int c; return Shared.TryGetValue(id, out c) ? c : 0; }

        // One unit (or more) moved between this backpack and a shared place: +n = into the backpack, -n = out of it.
        public bool NoteShared(int itemId, int delta)
        {
            if (delta == 0 || itemId < 0) return true;
            int c; Shared.TryGetValue(itemId, out c);
            if (!Shared.ContainsKey(itemId) && Shared.Count >= MaxShared) { SharedDropped++; return false; }
            long n = (long)c + delta;
            if (n > MaxShareAbs) n = MaxShareAbs; if (n < -MaxShareAbs) n = -MaxShareAbs;
            if (n == 0) Shared.Remove(itemId); else Shared[itemId] = (int)n;
            return true;
        }

        public PersonalCheckpoint Clone()
        {
            var c = new PersonalCheckpoint { Slot = Slot, Profile = Profile, Seq = Seq, CreatedUtcTicks = CreatedUtcTicks, Reason = Reason, Region = Region, BatonLife = BatonLife, CrowbarLife = CrowbarLife, MoneyMark = MoneyMark, SpendMark = SpendMark, Xp = Xp != null ? Xp.Clone() : null, SharedDropped = SharedDropped, SharedMoney = SharedMoney };
            foreach (var kv in Items) c.Items[kv.Key] = kv.Value;
            foreach (var kv in Shared) c.Shared[kv.Key] = kv.Value;
            return c;
        }

        public void Write(NetDataWriter w)
        {
            w.Put(Version); w.Put(Slot); w.Put(Profile); w.Put(Seq); w.Put(CreatedUtcTicks); w.Put((byte)Reason); w.Put(Region);
            w.Put(BatonLife); w.Put(CrowbarLife); w.Put(MoneyMark); w.Put(SpendMark);
            w.Put((ushort)Items.Count); foreach (var kv in Items) { w.Put(kv.Key); w.Put(kv.Value); }
            w.Put((ushort)Shared.Count); foreach (var kv in Shared) { w.Put(kv.Key); w.Put(kv.Value); }
            w.Put(SharedDropped); w.Put(SharedMoney);
            w.Put(Xp != null);
            if (Xp != null) Xp.Write(w);
        }

        public static bool TryRead(NetDataReader r, out PersonalCheckpoint cp, out string why)
        {
            cp = null; why = null;
            try
            {
                byte ver = r.GetByte();
                if (ver != Version) { why = "unknown checkpoint version " + ver; return false; }
                var c = new PersonalCheckpoint { Slot = r.GetByte(), Profile = r.GetInt(), Seq = r.GetUInt(), CreatedUtcTicks = r.GetLong() };
                byte reason = r.GetByte();
                if (reason > (byte)CheckpointReason.Rollback) { why = "reason " + reason; return false; }
                c.Reason = (CheckpointReason)reason; c.Region = r.GetInt();
                c.BatonLife = r.GetInt(); c.CrowbarLife = r.GetInt(); c.MoneyMark = r.GetInt(); c.SpendMark = r.GetInt();
                if (c.Slot != 1 && c.Slot != 2) { why = "slot " + c.Slot; return false; }
                int n = r.GetUShort();
                if (n > MaxItems) { why = "item count " + n; return false; }
                for (int i = 0; i < n; i++) { int id = r.GetInt(), v = r.GetInt(); if (id < 0 || v <= 0 || v > ushort.MaxValue || c.Items.ContainsKey(id)) { why = "item " + id + " x" + v; return false; } c.Items[id] = v; }
                int m = r.GetUShort();
                if (m > MaxShared) { why = "shared count " + m; return false; }
                for (int i = 0; i < m; i++) { int id = r.GetInt(), v = r.GetInt(); if (id < 0 || v == 0 || Math.Abs(v) > MaxShareAbs || c.Shared.ContainsKey(id)) { why = "shared " + id + " " + v; return false; } c.Shared[id] = v; }
                c.SharedDropped = r.GetLong(); c.SharedMoney = r.GetInt();
                if (c.BatonLife < 0 || c.CrowbarLife < 0 || c.SharedDropped < 0) { why = "tool life / counter"; return false; }
                if (r.GetBool())
                {
                    PersonalXp x;
                    if (!PersonalXp.TryRead(r, out x)) { why = "xp block"; return false; }
                    c.Xp = x;
                }
                cp = c; return true;
            }
            catch (Exception ex) { why = "truncated (" + ex.GetType().Name + ")"; return false; }
        }

        // Stand-alone file (Player 1): magic + body length + body + FNV-1a. The P2 book embeds Write/TryRead (its own checksum).
        public byte[] EncodeFile()
        {
            var b = new NetDataWriter(); Write(b);
            var body = b.CopyData();
            var o = new NetDataWriter(); o.Put(Magic); o.Put(body.Length); o.Put(body); o.Put(Fnv(body));
            return o.CopyData();
        }

        public static bool TryDecodeFile(byte[] data, byte slot, int profile, out PersonalCheckpoint cp, out string why)
        {
            cp = null; why = null;
            try
            {
                if (data == null || data.Length < 12) { why = "empty / truncated file"; return false; }
                var r = new NetDataReader(data);
                if (r.GetUInt() != Magic) { why = "not a personal checkpoint file"; return false; }
                int len = r.GetInt();
                if (len <= 0 || len > data.Length - 12) { why = "bad length"; return false; }
                var body = new byte[len]; r.GetBytes(body, len);
                if (r.GetUInt() != Fnv(body) || r.AvailableBytes != 0) { why = "checksum"; return false; }
                var br = new NetDataReader(body);
                if (!TryRead(br, out cp, out why)) { cp = null; return false; }
                if (br.AvailableBytes != 0) { cp = null; why = "trailing data"; return false; }
                if (cp.Slot != slot) { why = "belongs to P" + cp.Slot; cp = null; return false; }
                if (cp.Profile != profile) { why = "other profile (" + cp.Profile + ")"; cp = null; return false; }
                return true;
            }
            catch (Exception ex) { cp = null; why = "unreadable (" + ex.GetType().Name + ")"; return false; }
        }

        static uint Fnv(byte[] d) { uint h = 2166136261; foreach (var x in d) { h ^= x; h *= 16777619; } return h; }

        public override string ToString()
        {
            return "P" + Slot + " checkpoint #" + Seq + " (" + Reason + ", " + Regions.Name(Region) + ") items " + Items.Count + " tools " + BatonLife + "/" + CrowbarLife
                + " moneyMark " + MoneyMark + " shared " + Shared.Count + (Xp != null ? " | " + Xp : " | xp unknown");
        }
    }

    public sealed class RollbackPlan
    {
        public readonly SortedDictionary<int, int> Items = new SortedDictionary<int, int>();   // target backpack counts (> 0)
        public int BatonLife, CrowbarLife;
        public int MoneyDelta;          // applied to the shared balance (undo of the own net change)
        public int NewMoneyMark;        // the mark after the rollback (= checkpoint mark)
        public PersonalXp Xp;           // null = XP unchanged
        public int ItemTypesChanged, UnitsRemoved, UnitsRestored;
        public string Summary()
        {
            return ItemTypesChanged + " item type(s) changed (-" + UnitsRemoved + " / +" + UnitsRestored + " units), tools " + BatonLife + "/" + CrowbarLife
                + ", own money change undone " + (MoneyDelta >= 0 ? "+" : "") + MoneyDelta + (Xp != null ? ", XP -> " + Xp : ", XP unchanged (no XP in the checkpoint)");
        }
    }

    public static class PersonalRollback
    {
        // Why a checkpoint must not be used for this player now (null = usable).
        public static string Refusal(PersonalCheckpoint cp, byte slot, int profile)
        {
            if (cp == null) return "no personal checkpoint yet";
            if (cp.Slot != slot) return "checkpoint of P" + cp.Slot;
            if (cp.Profile != profile) return "checkpoint of another campaign / record (" + cp.Profile + " != " + profile + ")";
            if (cp.Items.Count > PersonalCheckpoint.MaxItems) return "item list too long";
            string why; if (cp.Xp != null && !cp.Xp.Valid(out why)) return "invalid XP block (" + why + ")";
            return null;
        }

        // Target = checkpoint count + the net units moved between the backpack and shared places since (never below 0); money
        // = undo of this player's own net change; XP = the checkpoint's. Pure; the caller applies it as one transaction.
        public static RollbackPlan Plan(PersonalCheckpoint cp, IDictionary<int, int> current, int moneyMarkNow)
        {
            var p = new RollbackPlan { BatonLife = cp.BatonLife, CrowbarLife = cp.CrowbarLife, Xp = cp.Xp != null ? cp.Xp.Clone() : null };
            var ids = new SortedSet<int>();
            foreach (var k in cp.Items.Keys) ids.Add(k);
            foreach (var k in cp.Shared.Keys) ids.Add(k);
            if (current != null) foreach (var k in current.Keys) ids.Add(k);
            foreach (var id in ids)
            {
                long t = (long)cp.CountOf(id) + cp.SharedOf(id);
                int target = t < 0 ? 0 : t > ushort.MaxValue ? ushort.MaxValue : (int)t;
                int now = 0; if (current != null) current.TryGetValue(id, out now);
                if (target > 0) p.Items[id] = target;
                if (target != now) { p.ItemTypesChanged++; if (target < now) p.UnitsRemoved += now - target; else p.UnitsRestored += target - now; }
            }
            long own = (long)moneyMarkNow - cp.MoneyMark - cp.SharedMoney;   // world money taken since stays (shared world is not rolled back)
            long d = -own;
            if (d > WalletRules.MaxDelta) d = WalletRules.MaxDelta; if (d < -WalletRules.MaxDelta) d = -WalletRules.MaxDelta;
            p.MoneyDelta = (int)d;
            p.NewMoneyMark = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, (long)moneyMarkNow + d));
            return p;
        }

        // Player 1's own-money mark: the shared balance minus the Player-2 wallet counter contained in it (every Player-2
        // delta moves both by the same amount, so a Player-2 change or rollback never changes Player 1's mark).
        public static int HostMoneyMark(int balance, int p2Wallet) { return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, (long)balance - p2Wallet)); }
    }

    // Exactly-once personal requests (client -> host, key "pcp", Session arg 2) and their replay protection.
    public enum PersonalOp : byte { Create = 1, Rollback = 2 }
    public enum DeathAction : byte { LoadSave = 1, Home = 2, Jail = 3 }

    public struct PersonalRequest
    {
        public const int WireSize = 12;
        public PersonalOp Op; public uint Nonce; public uint BaseRev; public CheckpointReason Reason; public DeathAction Action;
        public byte[] Encode() { var w = new NetDataWriter(); w.Put((byte)Op); w.Put(Nonce); w.Put(BaseRev); w.Put((byte)Reason); w.Put((byte)Action); w.Put((byte)0); return w.CopyData(); }
        public static bool TryParse(byte[] v, out PersonalRequest q)
        {
            q = default(PersonalRequest);
            if (v == null || v.Length != WireSize) return false;
            var r = new NetDataReader(v);
            byte op = r.GetByte(); q.Nonce = r.GetUInt(); q.BaseRev = r.GetUInt(); byte reason = r.GetByte(); byte act = r.GetByte(); r.GetByte();
            if (op != (byte)PersonalOp.Create && op != (byte)PersonalOp.Rollback) return false;
            if (q.Nonce == 0 || reason > (byte)CheckpointReason.Rollback) return false;
            if (op == (byte)PersonalOp.Rollback && act != (byte)DeathAction.LoadSave && act != (byte)DeathAction.Home) return false;
            q.Op = (PersonalOp)op; q.Reason = (CheckpointReason)reason; q.Action = (DeathAction)act;
            return true;
        }
    }

    // Host-side replay window of applied rollback nonces (persisted with the P2 book).
    public sealed class NonceWindow
    {
        public const int Capacity = 32;
        readonly List<uint> _seen = new List<uint>(Capacity);
        public IList<uint> Items { get { return _seen; } }
        public bool Seen(uint n) { return _seen.Contains(n); }
        public void Add(uint n) { if (n == 0 || _seen.Contains(n)) return; if (_seen.Count >= Capacity) _seen.RemoveAt(0); _seen.Add(n); }
        public void Clear() { _seen.Clear(); }
    }

    // Death screen during a session (three actions; original buttons, original font, original localization keys).
    public static class DeathMenuRules
    {
        // W9: the respawn button shows the original "Continue" key (verified W7, Death.cs RespawnLabelKey) instead of "load_save":
        // nothing is loaded any more (no rollback, no checkpoint reload).
        public const string LoadSaveKey = DeathRules.RespawnLabelKey, HomeKey = "hideout", JailKey = "go_to_jail";
        // The original police button set (LOAD CHECKPOINT / Go To Jail / Quit To Menu) is used for every reason, except the
        // bank heist (the original never offers the jail there). Hardcore keeps its original hidden Load button.
        public static bool UsePoliceSet(string mapName) { return !string.Equals(mapName, "BankScene", StringComparison.Ordinal); }
        public static bool LoadSaveOffered(bool hardcore) { return !hardcore; }
        // W9 (WP1): no death action restores personal progress any more (XP / skills / inventory / money stay as they are).
        public static bool RollbackFor(DeathAction a) { return false; }
    }

    // Pause menu during a session: no original save action; quitting is one action back to the main menu without a save.
    public static class PauseRules
    {
        public const string QuitLabel = "Zurück zum Hauptmenü";
        public const string QuitConfirm = "Du verlässt die Multiplayer-Sitzung. Nicht gespeicherte persönliche Fortschritte gehen verloren.";
        // Inventory.QuitGame(save) / QuitGameDesktop(save): the save flag is forced off during a session.
        public static bool ForceNoSave(bool sessionActive, bool save) { return sessionActive ? false : save; }
        // PlayerScript.Quicksave(showmessage) callers (verified IL): Update IL_0865 autosave (tryToSave + autosave toggle,
        // showmessage false) = an original automatic save, kept (it is a checkpoint event); Update IL_0d9a quicksave key and
        // Inventory.SaveOnTheRun (quit with save) pass true = manual saves, refused during a session. GameManager.SaveToProfile
        // (pause-menu save slots) is refused as a whole (before its PlayerPrefs / SaveExtra writes).
        public static bool QuicksaveAllowed(bool sessionActive, bool showMessage) { return !sessionActive || !showMessage; }
        public static bool SlotSaveAllowed(bool sessionActive) { return !sessionActive; }
    }
}
