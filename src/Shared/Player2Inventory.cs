// M4.3.3 durable Player-2 inventory + shared CarBox transactions (pure logic, offline-tested).
// Verified original model (Cecil IL, CODEBASE_MAP Â§3.7 "M4.3.3"): the player-owned save data is SPrefs "Item_<id>"
// (ItemID.item_amount, read in ItemID.Start, written by ItemID.Save_Item_Amount for PlayerScript.item_IDs), "Money"
// (PlayerScript.moneyAm, SaveGame.LoadGame / SaveGameNewSystem), "BankBalance" (Darkbank, SPrefs only) and the tool wear
// "BatonLife" / "CrowbarLife" (PlayerScript.batonLife / crowbarLife). World-owned: "Storage_Item_<id>" (car storage, the
// shared CarBox), "Locker_Item_<id>" (hideout locker), "Debt" (story debt, new game 500000), everything else.
// Ownership: Player 1 = the host's own save (unchanged). Player 2 = one record per HOST save profile, owned and persisted by
// the host (file p2inv-<profile>.dat), restored into the client's sandbox after load, kept current by client reports.
// Shared CarBox = the host's real storage counters. A client transfer changes the P2 record and the host storage in ONE
// process: the record, the transfer journal and the new storage count are written to the p2inv file before the client is
// acknowledged; the storage count itself reaches the original save at the host's next save. The host save carries a
// watermark (SPrefs "TS2MP_StorageTxn" = id of the last Player-2 transfer contained in its Storage_Item_ counts, written in
// memory together with the counts on every transfer, so the original FBPP write stores both atomically). After any load the
// journal entries ABOVE the loaded watermark are replayed - a crash between the p2inv write and the game save, or reloading
// an older on-disk save in the same process, never duplicates or loses an item. A loaded watermark BELOW the one this file
// last saw means another save history (new game / older backup): the record is not applied.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public sealed class P2Inventory
    {
        public const int MaxItems = 150;                 // registry value limit 1024 B: v3 header 39 + 6 x 150 = 939 B
        public const int HeaderV1 = 27, HeaderV2 = 31, HeaderV3 = 39;   // version byte + fields + item count (an EMPTY backpack is exactly the header)
        public int Id;                                   // record identity = the host book's save history id (0.7.1, v2); a new host book = new id
        public uint Rev;                                 // host revision of the record (a client report names the revision it is based on)
        public uint AppliedTxn;                          // last CarBox transfer contained in this inventory
        public int Money, Bank, BatonLife = 100, CrowbarLife = 100;
        // W4.1B shared money (v3): Wallet = cumulative net of Player 2's own original money changes (+ host-credited world money)
        // that the host applied to the SHARED balance; Spend = cumulative Shop_Manager.Buy_Item prices (host affordability check).
        // Money / Bank (v1/v2) are Player 2's legacy personal balances: kept untouched, never restored, never added (src/Shared/Wallet.cs).
        public int Wallet, Spend;
        public readonly SortedDictionary<int, int> Items = new SortedDictionary<int, int>();   // item_ID -> backpack count (> 0)
        // W9.2 (WP7): hardcore jail confiscation of Player 2 (original GameManager.SelectJail ItemJail0..29 = item_IDs, slot order;
        // JailItems.LoadItems re-creates them in the Jail scene). Host-owned like the backpack so a rejoin keeps them. v4 only
        // when non-empty (an empty list keeps the v3 encoding).
        public readonly List<int> Jail = new List<int>();
        public const int MaxJail = 30;
        public int JailTrimmed;   // diagnostics: confiscation slots dropped by TryEncode (value limit)

        public int CountOf(int id) { int c; return Items.TryGetValue(id, out c) ? c : 0; }
        public void Set(int id, int c) { if (c > 0) Items[id] = c; else Items.Remove(id); }

        // Initial Player 2 (first join for a host profile): an original new game's player state - empty backpack (the game's
        // own debug_setToOne items still appear through ItemID.Start), tool wear 100, start money of MainMenu.StartNewGame
        // (500) / StartFreeMode (200). Never a copy of Player 1 (that duplicated items and money before M4.3.3).
        public static P2Inventory Initial(bool freeMode) { return new P2Inventory { Money = freeMode ? 200 : 500, Bank = 0, BatonLife = 100, CrowbarLife = 100 }; }

        public P2Inventory Clone()
        {
            var c = new P2Inventory { Id = Id, Rev = Rev, AppliedTxn = AppliedTxn, Money = Money, Bank = Bank, BatonLife = BatonLife, CrowbarLife = CrowbarLife, Wallet = Wallet, Spend = Spend };
            foreach (var kv in Items) c.Items[kv.Key] = kv.Value;
            c.Jail.AddRange(Jail);
            return c;
        }

        public bool SameContent(P2Inventory o)
        {
            if (o == null || Money != o.Money || Bank != o.Bank || BatonLife != o.BatonLife || CrowbarLife != o.CrowbarLife || Wallet != o.Wallet || Spend != o.Spend || Items.Count != o.Items.Count) return false;
            foreach (var kv in Items) if (o.CountOf(kv.Key) != kv.Value) return false;
            if (Jail.Count != o.Jail.Count) return false;
            for (int k = 0; k < Jail.Count; k++) if (Jail[k] != o.Jail[k]) return false;
            return true;
        }

        public void Write(NetDataWriter w)
        {
            w.Put(Jail.Count > 0 ? (byte)4 : (byte)3); w.Put(Id); w.Put(Rev); w.Put(AppliedTxn); w.Put(Money); w.Put(Bank); w.Put(BatonLife); w.Put(CrowbarLife); w.Put(Wallet); w.Put(Spend);
            w.Put((ushort)Items.Count);
            foreach (var kv in Items) { w.Put(kv.Key); w.Put((ushort)Math.Min(kv.Value, ushort.MaxValue)); }
            if (Jail.Count > 0) { w.Put((byte)Jail.Count); foreach (var id in Jail) w.Put(id); }
        }

        public bool TryEncode(out byte[] data)
        {
            data = null;
            if (Items.Count > MaxItems) return false;
            foreach (var kv in Items) if (kv.Value <= 0 || kv.Value > ushort.MaxValue) return false;
            if (Jail.Count > MaxJail) return false;
            foreach (var id in Jail) if (id <= 0) return false;
            // the registry value limit wins over the confiscation list (backpack first): trailing slots that do not fit are dropped
            while (Jail.Count > 0 && HeaderV3 + 6 * Items.Count + 1 + 4 * Jail.Count > StateEntry.MaxValueBytes) { Jail.RemoveAt(Jail.Count - 1); JailTrimmed++; }
            var w = new NetDataWriter(); Write(w); data = w.CopyData(); return true;
        }

        // v3 (W4.1B): v2 + Wallet, Spend before the count; v2 records read with Wallet = Spend = 0 (the shared balance starts at
        // the host's money; the legacy personal Money is never added).
        // v2 (0.7.1): version, Id, Rev, AppliedTxn, Money, Bank, BatonLife, CrowbarLife, count, items. v1 (0.7.0 p2inv files):
        // the same without Id. 0.7.0 required 31 bytes for v1, whose empty-backpack form is 27 bytes -> every record of a new
        // Player 2 was rejected (client never restored, host file "unusable" after a restart). The minimum is now the header.
        public static bool TryRead(NetDataReader r, out P2Inventory inv)
        {
            inv = null;
            try
            {
                if (r.AvailableBytes < HeaderV1) return false;
                byte ver = r.GetByte();
                if (ver < 1 || ver > 4) return false;
                if (ver == 2 && r.AvailableBytes < HeaderV2 - 1) return false;
                if (ver >= 3 && r.AvailableBytes < HeaderV3 - 1) return false;
                var i = new P2Inventory();
                if (ver >= 2) i.Id = r.GetInt();
                i.Rev = r.GetUInt(); i.AppliedTxn = r.GetUInt(); i.Money = r.GetInt(); i.Bank = r.GetInt(); i.BatonLife = r.GetInt(); i.CrowbarLife = r.GetInt();
                if (ver >= 3) { i.Wallet = r.GetInt(); i.Spend = r.GetInt(); }
                int n = r.GetUShort();
                if (n > MaxItems || r.AvailableBytes < 6 * n) return false;
                for (int k = 0; k < n; k++)
                {
                    int id = r.GetInt(), c = r.GetUShort();
                    if (c == 0 || i.Items.ContainsKey(id)) return false;
                    i.Items[id] = c;
                }
                if (ver == 4)
                {
                    if (r.AvailableBytes < 1) return false;
                    int j = r.GetByte();
                    if (j < 1 || j > MaxJail || r.AvailableBytes < 4 * j) return false;
                    for (int k = 0; k < j; k++) { int id = r.GetInt(); if (id <= 0) return false; i.Jail.Add(id); }
                }
                inv = i; return true;
            }
            catch { return false; }
        }

        public static bool TryParse(byte[] v, out P2Inventory inv)
        {
            inv = null;
            if (v == null) return false;
            var r = new NetDataReader(v);
            return TryRead(r, out inv) && r.AvailableBytes == 0;
        }

        public override string ToString() { return "id " + Id + " rev " + Rev + " txn " + AppliedTxn + " wallet " + Wallet + " spend " + Spend + " (legacy money " + Money + " bank " + Bank + ") tools " + BatonLife + "/" + CrowbarLife + " items " + Items.Count + (Jail.Count > 0 ? " jail-confiscated " + Jail.Count : ""); }
    }

    // Original storage types (Inventory.storage_Type, verified IL Inventory.MoveItemToStorage): 0 = car storage (CarBox,
    // ItemID.item_amount_storage, "Storage_Item_"), 1 = hideout locker (ItemID.item_amount_locker, "Locker_Item_").
    public static class StorageKind
    {
        public const byte Car = 0, Locker = 1;
        public static bool Valid(int k) { return k == Car || k == Locker; }
        public static string Name(int k) { return k == Locker ? "locker" : "CarBox"; }
        public static string KeyPrefix(int k) { return k == Locker ? "Locker_Item_" : "Storage_Item_"; }
    }

    // Client proposal "storageTxn": one unit of one item type between Player 2's backpack and a shared storage. 13 bytes =
    // car storage (M4.3.3 format), 14 bytes = + storage kind (W3: hideout locker).
    public struct StorageTxnRequest
    {
        public uint Session, Txn; public int ItemId; public bool Withdraw; public byte Kind;
        public byte[] Encode()
        {
            var w = new NetDataWriter(); w.Put(Session); w.Put(Txn); w.Put(ItemId); w.Put(Withdraw ? (byte)1 : (byte)0);
            if (Kind != StorageKind.Car) w.Put(Kind);
            return w.CopyData();
        }
        public static bool TryParse(byte[] v, out StorageTxnRequest t)
        {
            t = default(StorageTxnRequest);
            if (v == null || (v.Length != 13 && v.Length != 14) || v[12] > 1) return false;
            if (v.Length == 14 && !StorageKind.Valid(v[13])) return false;
            t.Session = BitConverter.ToUInt32(v, 0); t.Txn = BitConverter.ToUInt32(v, 4); t.ItemId = BitConverter.ToInt32(v, 8); t.Withdraw = v[12] == 1;
            t.Kind = v.Length == 14 ? v[13] : StorageKind.Car;
            return true;
        }
    }

    // Journal kinds. Car/Locker: Player-2 transfers (txn = Player-2 transaction id, watermark "TS2MP_StorageTxn" stored with the
    // storage counts). HostItem/HostLocker (W3): host-side effects of cross-player item transfers (txn = host sequence,
    // watermark "TS2MP_HostTxn"): HostItem = Player 1's backpack count (Item_<id>), HostLocker = a Player-2 item converted
    // into the host locker by the original dropped-item conversion. Replayed after a load when the save predates them.
    // W3.4: HostCar = host-side car-storage effect (a Player-1 deposit that a confirmed Player-2 withdrawal depends on; the
    // locker counterpart reuses HostLocker, whose replay is the same "+delta on Locker_Item_"). p2inv file v3.
    public static class JournalKind
    {
        public const byte Car = 0, Locker = 1, HostItem = 2, HostLocker = 3, HostCar = 4;
        public const byte MaxV2 = HostLocker, Max = HostCar;
        public static bool IsHost(byte k) { return k == HostItem || k == HostLocker || k == HostCar; }
        public static string KeyPrefix(byte k) { return k == Locker || k == HostLocker ? "Locker_Item_" : k == HostItem ? "Item_" : "Storage_Item_"; }
        public static byte HostStorage(byte storageKind) { return storageKind == StorageKind.Locker ? HostLocker : HostCar; }
        public static bool IsLockerKey(byte k) { return k == Locker || k == HostLocker; }
        public static bool IsCarKey(byte k) { return k == Car || k == HostCar; }
    }

    public struct JournalEntry { public uint Txn; public int ItemId; public int StorageDelta; public byte Kind; }

    // W3.4 durability model (verified IL, Assembly-CSharp 1.27c):
    //  - Player 1's deposit/withdrawal = Inventory.MoveItemToStorage -> ItemID.Move_To_Storage(type) / Move_Out_Of_Storage(type):
    //    live fields only (item_amount, item_amount_storage / item_amount_locker, weights, capacity); no SPrefs key.
    //  - The keys Item_/Storage_Item_/Locker_Item_ are written ONLY by ItemID.Save_Item_Amount, called only by
    //    SaveGame.SaveGameNewSystem IL_04a7 (every item), which then always ends in FBPP.Save / FBPP.SaveToMainProfile
    //    (IL_058a / IL_0590) -> FBPP.SaveSaveFile(true): the disk write. ItemID.Start reads the keys at scene load.
    //  - Hence, between two original saves, a storage key = its value on disk + the journaled multiplayer deltas written by
    //    the mod (Player-2 transfers, replays, host-journal effects) = exactly what a reload of that save recovers
    //    ("recoverable count"), as long as the mod writes keys only together with a journal entry.
    // Invariant: a confirmed Player-2 withdrawal never makes the recoverable count of that storage negative. If it would, the
    // missing unit is an unsaved Player-1 deposit (ledger below); its effect (Player 1 backpack -1, storage +1) is journaled
    // as a prerequisite pair BEFORE the withdrawal entry, in the same durable p2inv write that commits the withdrawal.
    // Withdrawals are served from the recoverable (saved) stock first; unconsumed Player-1 deposits keep the original
    // unsaved-change rollback. A unit that is neither recoverable nor a tracked Player-1 deposit (e.g. an unsaved
    // CMS_Part.AddPartToLocker) is refused until the host saves (it could not be recovered without inventing an item).
    public enum PrereqDecision { None, Prerequisite, Refuse }

    public static class StorageDurability
    {
        // recoverable = the storage key before this transfer; unsavedDeposits = tracked Player-1 deposits of that item/storage
        public static PrereqDecision Decide(bool withdraw, int recoverable, int unsavedDeposits)
        {
            if (!withdraw || recoverable >= 1) return PrereqDecision.None;
            return unsavedDeposits > 0 ? PrereqDecision.Prerequisite : PrereqDecision.Refuse;
        }
    }

    // Host memory only: net Player-1 deposits per (storage, item type) made since the last ORIGINAL save (SaveGameNewSystem
    // -> FBPP write) or load. Event-driven (Move_To_Storage / Move_Out_Of_Storage postfixes), never scanned. A withdrawal by
    // Player 1 lowers it (never below 0: withdrawing a saved unit is rolled back by a reload anyway). Bounded by the number of
    // item types (cap 1024 entries; beyond that new types are not tracked -> such a withdrawal is refused, never duplicated).
    public sealed class HostDepositLedger
    {
        public const int MaxEntries = 1024;
        readonly Dictionary<long, int> _n = new Dictionary<long, int>();
        static long K(byte kind, int item) { return ((long)kind << 32) | (uint)item; }
        public int Count(byte kind, int item) { int v; return _n.TryGetValue(K(kind, item), out v) ? v : 0; }
        public void Deposit(byte kind, int item) { long k = K(kind, item); int v; _n.TryGetValue(k, out v); if (v == 0 && _n.Count >= MaxEntries) return; _n[k] = v + 1; }
        public void Withdraw(byte kind, int item) { long k = K(kind, item); int v; if (_n.TryGetValue(k, out v)) { if (v <= 1) _n.Remove(k); else _n[k] = v - 1; } }
        public void Consume(byte kind, int item) { Withdraw(kind, item); }
        public void Restore(byte kind, int item) { long k = K(kind, item); int v; _n.TryGetValue(k, out v); _n[k] = v + 1; }
        public void Clear() { _n.Clear(); }
        public int Entries { get { return _n.Count; } }
    }

    // Result of P2Book.HostTransfer: what the host plugin writes (keys = recoverable values, live fields = live + delta).
    public struct StoragePlan
    {
        public ProposalCode Code; public int StorageDelta;
        public bool Prerequisite; public uint PrereqSeq;   // host-journal pair HostItem -1 + HostCar/HostLocker +1 with this sequence
        public int NewStorageKey;                          // recoverable storage count after the transfer (key value to write)
        public int NewItemKey;                             // Player 1 "Item_" key after the prerequisite (only when Prerequisite)
        public string Why;
    }

    // Host-only book of Player 2: record + CarBox journal + save watermark + save history id. Pure; the plugin feeds the
    // host storage counts and SPrefs values.
    public sealed class P2Book
    {
        public const int MaxJournal = 4096;
        public P2Inventory Rec;
        public readonly List<JournalEntry> Journal = new List<JournalEntry>();
        // W4.1 (p2inv v4): durable world acquisitions the host save must contain (original keys ItemDay_<name> / Item_<name>),
        // host sequence numbers (watermark "TS2MP_HostTxn"), replayed after a load whose watermark predates them.
        public readonly List<WorldTakeEntry> World = new List<WorldTakeEntry>();
        public const int MaxWorld = 4096;
        // W4.1B (p2inv v5): Player-2 money deltas applied to the host's shared balance, wallet sequence numbers (watermark
        // "TS2MP_WalletTxn" written when the original writes "Money"), replayed after a load whose watermark predates them.
        public readonly List<WalletEntry> WalletLog = new List<WalletEntry>();
        public const int MaxWallet = 4096;
        public uint WalletSeq;      // last wallet sequence handed out
        public uint WalletApplied;  // host memory only: last wallet sequence contained in the live PlayerScript.moneyAm
        public uint LastSavedWallet;
        public long WalletRefused;
        public uint LastSavedTxn;  // watermark of the last host save known to have reached the disk
        public int HistoryId;      // random id written into the host save (SPrefs "TS2MP_P2History") when this record was created
        public bool HistoryConfirmed;   // that id is known to be in a save on disk (set after the first completed FBPP write)
        public uint HostSeq;       // W3: last host sequence number handed out (HostItem/HostLocker journal, "TS2MP_HostTxn")
        public uint LastSavedHost; // W3: host watermark of the last save known on disk
        public long Reports, ReportsStale, Transfers, TransfersRefused, Replayed, ItemTxns, ItemTxnsRefused;
        // W7.2 (p2inv v6): Player 2's personal checkpoint + persistent XP (host-owned) + applied rollback nonces. v1 - v5 files
        // migrate to "no checkpoint / XP unknown" (the session-start checkpoint and the first XP report fill them).
        public PersonalCheckpoint Checkpoint;
        public PersonalXp Xp;
        public uint CheckpointSeq;
        public readonly NonceWindow RollbackNonces = new NonceWindow();
        public long Checkpoints, Rollbacks, RollbacksRefused, StaleXp;
        // 0.1.2 (p2inv v7): original prologue starter items for Player 2 (see StarterGrant). Decided once per record.
        public byte Starter;   // StarterState
        // 0.1.2 (p2inv v7): mission-item units owed to Player 2 (MissionItems: personal equipment Player 1 picked up), claimed by
        // Player 2 through an exactly-once LootTxn (GrantNamespace). Durable until claimed.
        public readonly List<MissionGrant> Grants = new List<MissionGrant>();
        public uint GrantSeq;

        // Host: Player 1 committed a personal-equipment mission pickup. A unit is owed when Player 2 owns none and none is
        // already owed for that item type. Returns the new grant (Id 0 = nothing owed).
        public MissionGrant OfferGrant(int itemId)
        {
            if (Rec == null || Rec.CountOf(itemId) > 0 || Grants.Count >= MissionItems.MaxGrants) return default(MissionGrant);
            foreach (var g in Grants) if (g.ItemId == itemId) return default(MissionGrant);
            var n = new MissionGrant { Id = ++GrantSeq, ItemId = itemId };
            Grants.Add(n);
            return n;
        }

        public bool Owed(int itemId) { for (int i = 0; i < Grants.Count; i++) if (Grants[i].ItemId == itemId) return true; return false; }

        // 0.1.15 (host): Player 1 bought a heist plan. Player 2's unit and the price are one durable entry: a host that quits without
        // saving keeps the plan through Player 2's side, and the replayed price keeps it paid exactly once. The original already took the
        // price from the live balance, so the caller marks the entry as applied.
        public bool PlanPurchase(int itemId, int price, out uint walletSeq)
        {
            walletSeq = 0;
            if (!HeistPlans.Is(itemId) || price < 0 || price > WalletRules.MaxDelta || (price > 0 && WalletLog.Count >= MaxWallet)) return false;
            if (OfferGrant(itemId).Id == 0) return false;
            if (price > 0) { walletSeq = ++WalletSeq; WalletLog.Add(new WalletEntry { Seq = walletSeq, Delta = -price }); }
            return true;
        }
        // Player 2 got the plan another way before it claimed the unit.
        public bool DropOwed(int itemId) { return Grants.RemoveAll(g => g.ItemId == itemId) > 0; }

        // Host: Player 2 claims grant 'id' with its next transfer id. Exactly once: a retransmission (txn already applied) is
        // Unchanged, an unknown / already claimed grant is Stale; otherwise the unit is added (ItemTxn) and the grant removed.
        public ProposalCode ClaimGrant(uint txn, uint id, int itemId)
        {
            if (txn != 0 && txn <= Rec.AppliedTxn) return ProposalCode.Unchanged;
            int k = Grants.FindIndex(g => g.Id == id);
            if (k < 0) return ProposalCode.Stale;
            if (Grants[k].ItemId != itemId) return ProposalCode.Invalid;
            var code = ItemTxn(txn, itemId, +1);
            if (code == ProposalCode.Accepted) Grants.RemoveAt(k);
            return code;
        }

        public P2Book(P2Inventory rec, uint savedTxn) { Rec = rec; LastSavedTxn = savedTxn; }

        // 0.1.2: bind-time decision (host). A record first bound while the host save is in the original prologue (IntroHouse,
        // CurrentLocation -1) belongs to a history that plays the intro: Player 2 is owed the intro's tools once the intro is
        // over. Bound anywhere else (skip-intro new game, free mode, an existing campaign from before 0.1.2) = never owed:
        // nothing is guessed for histories the mod did not see start. Returns true when the state changed (persist).
        public bool DecideStarter(int hostLocation, bool freeMode)
        {
            if (Starter != StarterState.Undecided) return false;
            Starter = hostLocation == StarterGrant.IntroLocation && !freeMode ? StarterState.Pending : StarterState.NotOwed;
            return true;
        }

        // 0.1.2: the exactly-once grant itself. Due only while Pending and once the host story has left the prologue; each
        // item is raised to at least one unit (never stacked: Player 2 may already own a crowbar from a world pickup). Rev+1,
        // AppliedTxn untouched (client transfer ids stay in sequence). The caller persists the book before publishing; on a
        // failed write it restores Mark(). Returns the granted item ids (empty = nothing due / nothing missing).
        public List<int> GrantStarter(int hostStory)
        {
            var granted = new List<int>();
            if (Starter != StarterState.Pending || hostStory < StarterGrant.FirstStoryAfterIntro || Rec == null) return granted;
            var n = Rec.Clone();
            foreach (var id in StarterGrant.Items) if (n.CountOf(id) < 1) { n.Set(id, 1); granted.Add(id); }
            if (granted.Count > 0) { n.Rev = Rec.Rev + 1; Rec = n; foreach (var id in granted) NoteShared(id, +1); }
            Starter = StarterState.Granted;
            return granted;
        }

        // A personal checkpoint of the COMMITTED record: the client names the revision its local state equals (its report
        // is committed); any other revision is Stale (the client reports first and asks again).
        public ProposalCode CreateCheckpoint(uint baseRev, CheckpointReason reason, int region, long ticks, out string why)
        {
            why = null;
            if (Rec == null) { why = "no record"; return ProposalCode.Busy; }
            if (baseRev != Rec.Rev) { why = "record rev " + Rec.Rev + " != client rev " + baseRev + " (report first)"; return ProposalCode.Stale; }
            var cp = new PersonalCheckpoint { Slot = 2, Profile = Rec.Id, Seq = ++CheckpointSeq, CreatedUtcTicks = ticks, Reason = reason, Region = region,
                BatonLife = Rec.BatonLife, CrowbarLife = Rec.CrowbarLife, MoneyMark = Rec.Wallet, SpendMark = Rec.Spend, Xp = Xp != null ? Xp.Clone() : null };
            foreach (var kv in Rec.Items) cp.Items[kv.Key] = kv.Value;
            Checkpoint = cp; Checkpoints++;
            return ProposalCode.Accepted;
        }

        // Player 2 chose Load Save / Home: the record returns to the checkpoint (+ shared moves since), the own net money
        // change is undone on the shared balance (wallet journal entry, applied by the caller after the durable write), XP
        // returns to the checkpoint's. Exactly once per nonce. Pure: the caller persists the book and, on failure, Restore(mark).
        public ProposalCode Rollback(uint nonce, out RollbackPlan plan, out int walletDelta, out uint walletSeq, out string why)
        {
            plan = null; walletDelta = 0; walletSeq = 0; why = null;
            if (nonce == 0) { why = "no nonce"; return ProposalCode.Invalid; }
            if (RollbackNonces.Seen(nonce)) { why = "already applied"; return ProposalCode.Unchanged; }
            string refuse = PersonalRollback.Refusal(Checkpoint, 2, Rec.Id);
            if (refuse != null) { RollbacksRefused++; why = refuse; return ProposalCode.Invalid; }
            plan = PersonalRollback.Plan(Checkpoint, Rec.Items, Rec.Wallet);
            if (plan.MoneyDelta != 0 && WalletLog.Count >= MaxWallet) { why = "wallet journal full (host never saved)"; plan = null; return ProposalCode.Busy; }
            var n = Rec.Clone();
            n.Items.Clear(); foreach (var kv in plan.Items) n.Items[kv.Key] = kv.Value;
            n.BatonLife = plan.BatonLife; n.CrowbarLife = plan.CrowbarLife;
            n.Wallet = plan.NewMoneyMark; n.Spend = Checkpoint.SpendMark;
            n.Rev = Rec.Rev + 1;
            Rec = n;
            if (plan.MoneyDelta != 0) { walletSeq = ++WalletSeq; WalletLog.Add(new WalletEntry { Seq = walletSeq, Delta = plan.MoneyDelta }); walletDelta = plan.MoneyDelta; }
            if (plan.Xp != null) Xp = plan.Xp.Clone();
            RollbackNonces.Add(nonce); Rollbacks++;
            return ProposalCode.Accepted;
        }

        // W9: progression never moves backwards in the original game (XP accumulates, skills are never unlearned) and death
        // no longer rolls it back, so an older report (stale sandbox value, a report delayed behind a newer one, a reconnect
        // before the host XP was applied) never overwrites a newer record.
        public static bool Older(PersonalXp x, PersonalXp stored)
        {
            if (x == null || stored == null) return false;
            if (x.Lvl != stored.Lvl) return x.Lvl < stored.Lvl;
            if (x.XP < stored.XP - 0.001f) return true;
            foreach (var s in stored.Learned) if (!x.Learned.Contains(s)) return true;
            return false;
        }

        // Player 2's XP changed (client report): stored as the persistent Player-2 XP; a checkpoint created before the first XP
        // was known gets it now (it is the closest value to its creation).
        public ProposalCode SetXp(PersonalXp x, out bool changed)
        {
            changed = false;
            string why;
            if (x == null || !x.Valid(out why)) return ProposalCode.Invalid;
            if (Xp != null && Xp.SameContent(x)) return ProposalCode.Unchanged;
            if (Older(x, Xp)) { StaleXp++; return ProposalCode.Stale; }
            Xp = x.Clone(); changed = true;
            if (Checkpoint != null && Checkpoint.Xp == null) Checkpoint.Xp = x.Clone();
            return ProposalCode.Accepted;
        }

        void NoteShared(int itemId, int delta) { if (Checkpoint != null) Checkpoint.NoteShared(itemId, delta); }

        // Client report of everything that changed outside CarBox transfers (pickups, sales, purchases, drops, use, bank).
        // 0.7.1: a report names the record it is based on (Id, Rev, AppliedTxn). Accepted only on exactly the current record:
        // another record (new game / other save history), a missing transfer or an older revision (duplicate, delayed or
        // recovered old report) is Stale and never overwrites newer data. A report equal to the record is Unchanged whatever
        // its revision (retransmission after a lost acknowledgment: already committed, nothing to do).
        // W4.1B: the same identity/revision rules, then the money side (WalletRules.DecideReport) - a refusal changes nothing;
        // an accepted report with a money delta journals it (the caller applies it to moneyAm after the durable write).
        public ProposalCode AcceptReport(P2Inventory rep, long balance, bool balanceKnown, out int delta, out uint walletSeq, out string why)
        {
            delta = 0; walletSeq = 0; why = null;
            if (rep == null) return ProposalCode.Invalid;
            if (rep.Id != Rec.Id || rep.AppliedTxn != Rec.AppliedTxn) { ReportsStale++; return ProposalCode.Stale; }
            if (rep.SameContent(Rec)) { Reports++; return ProposalCode.Unchanged; }
            if (rep.Rev != Rec.Rev) { ReportsStale++; return ProposalCode.Stale; }
            int d;
            var w = WalletRules.DecideReport(Rec, rep, balance, balanceKnown, out d, out why);
            if (w != ProposalCode.Accepted) { if (w == ProposalCode.Stale) { ReportsStale++; WalletRefused++; } return w; }
            if (d != 0 && WalletLog.Count >= MaxWallet) { why = "wallet journal full (host never saved)"; return ProposalCode.Busy; }
            var code = AcceptReport(rep);
            if (code != ProposalCode.Accepted) return code;
            if (d != 0) { walletSeq = ++WalletSeq; WalletLog.Add(new WalletEntry { Seq = walletSeq, Delta = d }); delta = d; }
            return code;
        }

        // W4.1B: Player 2 picked up host-validated world money: record Wallet += amount (exactly-once txn like ItemTxn) and a
        // wallet journal entry (the host applies the amount to the shared balance after the durable write).
        public ProposalCode MoneyTxn(uint txn, int amount, out uint walletSeq)
        {
            walletSeq = 0;
            if (amount <= 0 || amount > WalletRules.MaxLootMoney) return ProposalCode.Invalid;
            if (txn != 0 && txn <= Rec.AppliedTxn) return ProposalCode.Unchanged;
            if (txn != Rec.AppliedTxn + 1) { ItemTxnsRefused++; return ProposalCode.Stale; }
            if (WalletLog.Count >= MaxWallet) return ProposalCode.Busy;
            var n = Rec.Clone();
            n.Wallet = WalletRules.Apply(n.Wallet, amount);
            n.AppliedTxn = txn; n.Rev = Rec.Rev + 1;
            Rec = n;
            walletSeq = ++WalletSeq; WalletLog.Add(new WalletEntry { Seq = walletSeq, Delta = amount });
            if (Checkpoint != null) Checkpoint.SharedMoney = WalletRules.Apply(Checkpoint.SharedMoney, amount);   // W7.2: world money stays with a rollback
            ItemTxns++;
            return ProposalCode.Accepted;
        }

        // W4.1B: wallet entries a loaded save does not contain (seq above its watermark), in sequence order.
        public List<WalletEntry> ReplayWallet(uint mark, out uint max)
        {
            var l = new List<WalletEntry>(); max = mark;
            foreach (var e in WalletLog) if (e.Seq > mark) { l.Add(e); if (e.Seq > max) max = e.Seq; }
            l.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            return l;
        }
        // After an FBPP disk write whose "Money" key contained every delta up to savedWallet.
        public void WalletSaved(uint savedWallet)
        {
            if (savedWallet > LastSavedWallet) LastSavedWallet = savedWallet;
            WalletLog.RemoveAll(e => e.Seq <= savedWallet);
        }

        public ProposalCode AcceptReport(P2Inventory rep)
        {
            if (rep == null) return ProposalCode.Invalid;
            if (rep.Id != Rec.Id || rep.AppliedTxn != Rec.AppliedTxn) { ReportsStale++; return ProposalCode.Stale; }
            if (rep.Money < -10000000 || rep.Bank < 0 || rep.BatonLife < 0 || rep.CrowbarLife < 0) return ProposalCode.Invalid;
            Reports++;
            if (rep.SameContent(Rec)) return ProposalCode.Unchanged;
            if (rep.Rev != Rec.Rev) { ReportsStale++; return ProposalCode.Stale; }
            var n = rep.Clone(); n.Id = Rec.Id; n.Rev = Rec.Rev + 1; n.AppliedTxn = Rec.AppliedTxn;
            Rec = n;
            return ProposalCode.Accepted;
        }

        // One CarBox transfer (exactly one unit). txn must be the next id; an already applied id is answered Unchanged
        // (retransmission after a lost acknowledgment never applies twice). storageCount = the host's current count of that
        // item type; depositFits = the original car-capacity rule holds on the host.
        public ProposalCode Transfer(uint txn, int itemId, bool withdraw, int storageCount, bool depositFits, out int storageDelta)
        { return Transfer(txn, StorageKind.Car, itemId, withdraw, storageCount, depositFits, true, out storageDelta); }

        // W3: the same exactly-once unit transfer for the car storage (kind 0) or the hideout locker (kind 1). withdrawFits =
        // the original max_amount rule for the backpack (checked again on the host). The journal entry names the storage.
        public ProposalCode Transfer(uint txn, byte kind, int itemId, bool withdraw, int storageCount, bool depositFits, bool withdrawFits, out int storageDelta)
        {
            storageDelta = 0;
            if (!StorageKind.Valid(kind)) return ProposalCode.Invalid;
            if (txn != 0 && txn <= Rec.AppliedTxn) return ProposalCode.Unchanged;
            if (txn != Rec.AppliedTxn + 1) { TransfersRefused++; return ProposalCode.Stale; }
            if (Journal.Count >= MaxJournal) { TransfersRefused++; return ProposalCode.Busy; }   // host never saved for very long: refuse instead of growing
            if (withdraw)
            {
                if (storageCount < 1 || !withdrawFits) { TransfersRefused++; return ProposalCode.Invalid; }
                if (Rec.CountOf(itemId) >= ushort.MaxValue) { TransfersRefused++; return ProposalCode.Invalid; }
                storageDelta = -1;
            }
            else
            {
                if (Rec.CountOf(itemId) < 1 || !depositFits) { TransfersRefused++; return ProposalCode.Invalid; }
                storageDelta = +1;
            }
            var n = Rec.Clone();
            n.Set(itemId, n.CountOf(itemId) - storageDelta);
            n.AppliedTxn = txn; n.Rev = Rec.Rev + 1;
            Rec = n;
            Journal.Add(new JournalEntry { Txn = txn, ItemId = itemId, StorageDelta = storageDelta, Kind = kind });
            NoteShared(itemId, -storageDelta);   // W7.2: a storage move is shared - a rollback keeps it
            Transfers++;
            return ProposalCode.Accepted;
        }

        // W3.4 host entry point for a Player-2 storage transfer. storageKey = recoverable count (the SPrefs key), p1ItemKey =
        // Player 1's "Item_" key, unsavedDeposits = HostDepositLedger.Count. Order: duplicates / ordering / capacity first (a
        // retransmission never adds a prerequisite), then the durability decision, then the transfer. A prerequisite pair is
        // inserted IMMEDIATELY BEFORE the withdrawal entry (journal order = replay order). Pure: the caller persists the book
        // (one atomic write) and, on failure, restores the BookMark taken before.
        public ProposalCode HostTransfer(uint txn, byte kind, int itemId, bool withdraw, int liveCount, int storageKey, int p1ItemKey, int unsavedDeposits,
                                         bool depositFits, bool withdrawFits, out StoragePlan plan)
        {
            plan = new StoragePlan();
            if (!StorageKind.Valid(kind)) return plan.Code = ProposalCode.Invalid;
            if (txn != 0 && txn <= Rec.AppliedTxn) return plan.Code = ProposalCode.Unchanged;
            if (txn != Rec.AppliedTxn + 1) { TransfersRefused++; return plan.Code = ProposalCode.Stale; }
            if (Journal.Count + 3 > MaxJournal) { TransfersRefused++; return plan.Code = ProposalCode.Busy; }
            int rec = Math.Max(0, storageKey);
            var d = withdraw && liveCount >= 1 && withdrawFits ? StorageDurability.Decide(true, rec, unsavedDeposits) : PrereqDecision.None;
            if (d == PrereqDecision.Refuse)
            {
                TransfersRefused++; plan.Why = "unit not in the host save and not a tracked Player-1 deposit (refused until the host saves)";
                return plan.Code = ProposalCode.Invalid;
            }
            int delta;
            var code = Transfer(txn, kind, itemId, withdraw, liveCount, depositFits, withdrawFits, out delta);
            plan.Code = code; plan.StorageDelta = delta;
            if (code != ProposalCode.Accepted) return code;
            if (d == PrereqDecision.Prerequisite)
            {
                uint seq = NextHostSeq();
                int at = Journal.Count - 1;                                // the withdrawal entry just added
                Journal.Insert(at, new JournalEntry { Txn = seq, ItemId = itemId, StorageDelta = +1, Kind = JournalKind.HostStorage(kind) });
                Journal.Insert(at, new JournalEntry { Txn = seq, ItemId = itemId, StorageDelta = -1, Kind = JournalKind.HostItem });
                plan.Prerequisite = true; plan.PrereqSeq = seq; plan.NewItemKey = Math.Max(0, p1ItemKey - 1); rec += 1;
                Prerequisites++;
            }
            plan.NewStorageKey = Math.Max(0, rec + delta);
            return code;
        }
        public long Prerequisites;

        // Undo point for a failed durable write (journal tail, record, host sequence, counters).
        public struct BookMark { public P2Inventory Rec; public int Journal, World, Wallet; public uint HostSeq, WalletSeq; public long Transfers, Prerequisites, ItemTxns; public PersonalCheckpoint Cp; public PersonalXp Xp; public uint CpSeq; public uint[] Nonces; public byte Starter; public uint GrantSeq; public MissionGrant[] Grants; }
        public BookMark Mark()
        {
            var n = new uint[RollbackNonces.Items.Count]; RollbackNonces.Items.CopyTo(n, 0);
            return new BookMark { Rec = Rec, Journal = Journal.Count, World = World.Count, Wallet = WalletLog.Count, HostSeq = HostSeq, WalletSeq = WalletSeq, Transfers = Transfers, Prerequisites = Prerequisites, ItemTxns = ItemTxns,
                Cp = Checkpoint != null ? Checkpoint.Clone() : null, Xp = Xp != null ? Xp.Clone() : null, CpSeq = CheckpointSeq, Nonces = n,
                Starter = Starter, GrantSeq = GrantSeq, Grants = Grants.ToArray() };
        }
        public void Restore(BookMark m)
        {
            Checkpoint = m.Cp; Xp = m.Xp; CheckpointSeq = m.CpSeq;
            Starter = m.Starter; GrantSeq = m.GrantSeq; if (m.Grants != null) { Grants.Clear(); Grants.AddRange(m.Grants); }
            if (m.Nonces != null) { RollbackNonces.Clear(); foreach (var x in m.Nonces) RollbackNonces.Add(x); }
            Rec = m.Rec; if (Journal.Count > m.Journal) Journal.RemoveRange(m.Journal, Journal.Count - m.Journal);
            if (World.Count > m.World) World.RemoveRange(m.World, World.Count - m.World);
            if (WalletLog.Count > m.Wallet) WalletLog.RemoveRange(m.Wallet, WalletLog.Count - m.Wallet);
            HostSeq = m.HostSeq; WalletSeq = m.WalletSeq; Transfers = m.Transfers; Prerequisites = m.Prerequisites; ItemTxns = m.ItemTxns;
        }

        // W3.4: one replay pass in JOURNAL ORDER (= commit order) over every entry not yet contained in the loaded save:
        // Player-2 transfers above the storage watermark, host entries above the host watermark. W3 replayed all Player-2
        // entries before all host entries, so a prerequisite deposit would have come after the withdrawal it supports
        // (clamped at 0 -> wrong count). maxTxn / maxHost = the watermarks the replayed state now contains.
        public List<JournalEntry> ReplayAll(uint watermark, uint hostWatermark, out uint maxTxn, out uint maxHost)
        {
            var l = new List<JournalEntry>(); maxTxn = watermark; maxHost = hostWatermark;
            foreach (var e in Journal)
            {
                if (JournalKind.IsHost(e.Kind)) { if (e.Txn > hostWatermark) { l.Add(e); if (e.Txn > maxHost) maxHost = e.Txn; } }
                else if (e.Txn > watermark) { l.Add(e); if (e.Txn > maxTxn) maxTxn = e.Txn; }
            }
            return l;
        }

        // W3: Player 2's backpack <-> the shared world (dropped items). delta -1 = drop (the item leaves the record into the
        // host's world-item registry), +1 = pickup (claimed from the registry). Same exactly-once rules as a transfer: next
        // transaction id only, a retransmitted id is Unchanged, never applied twice. No storage journal entry (the dropped
        // item itself is world state with the original game's transience).
        public ProposalCode ItemTxn(uint txn, int itemId, int delta)
        {
            if (delta != 1 && delta != -1) return ProposalCode.Invalid;
            if (txn != 0 && txn <= Rec.AppliedTxn) return ProposalCode.Unchanged;
            if (txn != Rec.AppliedTxn + 1) { ItemTxnsRefused++; return ProposalCode.Stale; }
            int c = Rec.CountOf(itemId);
            if (delta < 0 && c < 1) { ItemTxnsRefused++; return ProposalCode.Invalid; }
            if (delta > 0 && c >= ushort.MaxValue) { ItemTxnsRefused++; return ProposalCode.Invalid; }
            var n = Rec.Clone();
            n.Set(itemId, c + delta);
            n.AppliedTxn = txn; n.Rev = Rec.Rev + 1;
            Rec = n;
            NoteShared(itemId, delta);           // W7.2: world drop / pickup / loot take is shared - a rollback keeps it
            ItemTxns++;
            return ProposalCode.Accepted;
        }

        // W3 host-side journal (Player 1's backpack / Player-2 items converted into the host locker). seq = a number from
        // NextHostSeq; the plugin writes the host watermark "TS2MP_HostTxn" = seq into the save memory together with the
        // changed key, so a later FBPP write contains both.
        public uint NextHostSeq() { return ++HostSeq; }
        public bool AddHostEntry(uint seq, byte kind, int itemId, int delta)
        {
            if ((kind != JournalKind.HostItem && kind != JournalKind.HostLocker) || (delta != 1 && delta != -1) || seq == 0 || Journal.Count >= MaxJournal) return false;
            if (seq > HostSeq) HostSeq = seq;
            Journal.Add(new JournalEntry { Txn = seq, ItemId = itemId, StorageDelta = delta, Kind = kind });
            return true;
        }

        // Entries above the watermark of the storage counts in memory are not contained in them yet (Player-2 transfers).
        public List<JournalEntry> ReplayFor(uint watermark)
        {
            var l = new List<JournalEntry>();
            foreach (var e in Journal) if (!JournalKind.IsHost(e.Kind) && e.Txn > watermark) l.Add(e);
            return l;
        }

        // W3: host-side entries above the loaded host watermark, in sequence order.
        public List<JournalEntry> ReplayHost(uint hostWatermark)
        {
            var l = new List<JournalEntry>();
            foreach (var e in Journal) if (JournalKind.IsHost(e.Kind) && e.Txn > hostWatermark) l.Add(e);
            l.Sort((a, b) => a.Txn.CompareTo(b.Txn));
            return l;
        }

        // W4.1: one durable world take with its own host sequence (the caller writes the original keys + "TS2MP_HostTxn" = seq
        // into the save memory after the atomic p2inv write succeeded).
        public bool AddWorldTake(uint seq, LootTake t)
        {
            if (seq == 0 || World.Count >= MaxWorld || string.IsNullOrEmpty(t.Name)) return false;
            if (seq > HostSeq) HostSeq = seq;
            World.Add(new WorldTakeEntry { Seq = seq, Take = t });
            return true;
        }
        public bool WorldFull { get { return World.Count >= MaxWorld; } }

        // W4.1: world takes not contained in the loaded save (seq above the host watermark), in sequence order.
        public List<WorldTakeEntry> ReplayWorld(uint hostWatermark, out uint maxHost)
        {
            var l = new List<WorldTakeEntry>(); maxHost = hostWatermark;
            foreach (var e in World) if (e.Seq > hostWatermark) { l.Add(e); if (e.Seq > maxHost) maxHost = e.Seq; }
            l.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            return l;
        }

        // After an FBPP disk write with this watermark: every entry up to it is contained in the save on disk.
        public void SaveCompleted(uint savedTxn) { SaveCompleted(savedTxn, 0); }
        public void SaveCompleted(uint savedTxn, uint savedHost)
        {
            if (savedTxn > LastSavedTxn) LastSavedTxn = savedTxn;
            if (savedHost > LastSavedHost) LastSavedHost = savedHost;
            Journal.RemoveAll(e => JournalKind.IsHost(e.Kind) ? e.Txn <= savedHost : e.Txn <= savedTxn);
            World.RemoveAll(e => e.Seq <= savedHost);
        }

        // A save whose watermark is LOWER than one this file already saw on disk belongs to another history (new game / free
        // mode in the same slot, restored older backup): the record must not be applied to it.
        public static bool IsStale(uint loadedTxn, uint lastSavedTxn) { return loadedTxn < lastSavedTxn; }

        // Does a loaded host save belong to this record? Same history id; or no id yet in the save while the record's id never
        // reached the disk (crash before the first save after creation). A new game (SPrefs.DeleteAll) has no id after the id
        // was confirmed -> other history; a restored older backup has a lower watermark -> other history.
        public static bool SameHistory(int saveHistoryId, uint saveTxn, P2Book file)
        {
            if (file == null) return false;
            if (IsStale(saveTxn, file.LastSavedTxn)) return false;
            if (saveHistoryId != 0) return saveHistoryId == file.HistoryId;
            return !file.HistoryConfirmed;
        }

        public byte[] Serialize(int profile)
        {
            // v2 (W3): + HostSeq, LastSavedHost, a kind byte per journal entry. v3 (W3.4): same layout, journal kind HostCar
            // allowed (a v2 reader would misread it, so the version says so). v4 (W4.1): + world-take list after the journal.
            // v5 (W4.1B): record v3 (Wallet, Spend) + WalletSeq, LastSavedWallet and the wallet journal after the world list.
            // v6 (W7.2): + personal checkpoint, Player-2 XP, rollback nonces. v1 - v5 files stay readable (migrated on write).
            var w = new NetDataWriter();
            w.Put((uint)0x32504D54); w.Put((byte)7); w.Put(profile); w.Put(LastSavedTxn); w.Put(HistoryId); w.Put(HistoryConfirmed);
            w.Put(HostSeq); w.Put(LastSavedHost);
            Rec.Write(w);
            w.Put(Journal.Count);
            foreach (var e in Journal) { w.Put(e.Txn); w.Put(e.ItemId); w.Put(e.StorageDelta); w.Put(e.Kind); }
            w.Put(World.Count);
            foreach (var e in World) { w.Put(e.Seq); e.Take.Write(w); }
            w.Put(WalletSeq); w.Put(LastSavedWallet); w.Put(WalletLog.Count);
            foreach (var e in WalletLog) { w.Put(e.Seq); w.Put(e.Delta); }
            // v6 (W7.2): personal checkpoint + persistent XP + rollback nonces of Player 2
            w.Put(CheckpointSeq);
            w.Put(Checkpoint != null); if (Checkpoint != null) Checkpoint.Write(w);
            w.Put(Xp != null); if (Xp != null) Xp.Write(w);
            w.Put((byte)RollbackNonces.Items.Count); foreach (var x in RollbackNonces.Items) w.Put(x);
            w.Put(Starter);   // v7 (0.1.2)
            w.Put(GrantSeq); w.Put((byte)Grants.Count); foreach (var g in Grants) { w.Put(g.Id); w.Put(g.ItemId); }
            var body = w.CopyData();
            var o = new NetDataWriter(); o.Put(body.Length); o.Put(body); o.Put(Fnv(body));
            return o.CopyData();
        }

        public static bool TryDeserialize(byte[] data, int profile, out P2Book book, out string err)
        {
            book = null; err = null;
            try
            {
                var r = new NetDataReader(data);
                int len = r.GetInt();
                if (len <= 0 || len > data.Length) { err = "bad length"; return false; }
                var body = new byte[len]; r.GetBytes(body, len);
                if (r.GetUInt() != Fnv(body)) { err = "checksum"; return false; }
                var b = new NetDataReader(body);
                if (b.GetUInt() != 0x32504D54) { err = "not a p2inv file"; return false; }
                byte ver = b.GetByte();
                if (ver < 1 || ver > 7) { err = "unknown p2inv version " + ver; return false; }
                if (b.GetInt() != profile) { err = "other profile"; return false; }
                uint seen = b.GetUInt(); int hist = b.GetInt(); bool conf = b.GetBool();
                uint hostSeq = 0, hostSaved = 0;
                if (ver >= 2) { hostSeq = b.GetUInt(); hostSaved = b.GetUInt(); }
                byte maxKind = ver >= 3 ? JournalKind.Max : JournalKind.MaxV2;
                P2Inventory rec;
                if (!P2Inventory.TryRead(b, out rec)) { err = "record"; return false; }
                int n = b.GetInt();
                if (n < 0 || n > MaxJournal) { err = "journal size"; return false; }
                rec.Id = hist;                               // v1 records (0.7.0 files) carry no id: the book's history id is the record id
                var bk = new P2Book(rec, seen) { HistoryId = hist, HistoryConfirmed = conf, HostSeq = hostSeq, LastSavedHost = hostSaved };
                for (int i = 0; i < n; i++)
                {
                    var e = new JournalEntry { Txn = b.GetUInt(), ItemId = b.GetInt(), StorageDelta = b.GetInt() };
                    if (ver >= 2) e.Kind = b.GetByte();
                    if ((e.StorageDelta != 1 && e.StorageDelta != -1) || e.Kind > maxKind) { err = "journal entry"; return false; }
                    bk.Journal.Add(e);
                }
                if (ver >= 4)
                {
                    int m = b.GetInt();
                    if (m < 0 || m > MaxWorld) { err = "world list size"; return false; }
                    for (int i = 0; i < m; i++)
                    {
                        uint seq = b.GetUInt(); LootTake t;
                        if (seq == 0 || !LootTake.TryRead(b, out t)) { err = "world take"; return false; }
                        bk.World.Add(new WorldTakeEntry { Seq = seq, Take = t });
                    }
                }
                if (ver >= 5)
                {
                    bk.WalletSeq = b.GetUInt(); bk.LastSavedWallet = b.GetUInt();
                    int m = b.GetInt();
                    if (m < 0 || m > MaxWallet) { err = "wallet journal size"; return false; }
                    uint prev = 0;
                    for (int i = 0; i < m; i++)
                    {
                        var e = new WalletEntry { Seq = b.GetUInt(), Delta = b.GetInt() };
                        if (e.Seq == 0 || e.Seq <= prev || e.Seq > bk.WalletSeq || e.Delta == 0 || e.Delta > WalletRules.MaxDelta || e.Delta < -WalletRules.MaxDelta) { err = "wallet entry"; return false; }
                        prev = e.Seq; bk.WalletLog.Add(e);
                    }
                }
                if (ver >= 6)
                {
                    bk.CheckpointSeq = b.GetUInt();
                    if (b.GetBool())
                    {
                        PersonalCheckpoint cp; string why;
                        if (!PersonalCheckpoint.TryRead(b, out cp, out why)) { err = "personal checkpoint: " + why; return false; }
                        if (cp.Slot != 2 || cp.Seq > bk.CheckpointSeq) { err = "personal checkpoint identity"; return false; }
                        bk.Checkpoint = cp;
                    }
                    if (b.GetBool())
                    {
                        PersonalXp x;
                        if (!PersonalXp.TryRead(b, out x)) { err = "Player-2 XP"; return false; }
                        bk.Xp = x;
                    }
                    int nn = b.GetByte();
                    if (nn > NonceWindow.Capacity) { err = "rollback nonces"; return false; }
                    for (int i = 0; i < nn; i++) bk.RollbackNonces.Add(b.GetUInt());
                }
                if (ver >= 7)
                {
                    bk.Starter = b.GetByte();
                    if (bk.Starter > StarterState.Max) { err = "starter state"; return false; }
                    bk.GrantSeq = b.GetUInt();
                    int gn = b.GetByte();
                    if (gn > MissionItems.MaxGrants) { err = "mission grants"; return false; }
                    for (int i = 0; i < gn; i++)
                    {
                        var g = new MissionGrant { Id = b.GetUInt(), ItemId = b.GetInt() };
                        if (g.Id == 0 || g.Id > bk.GrantSeq) { err = "mission grant"; return false; }
                        bk.Grants.Add(g);
                    }
                }
                if (b.AvailableBytes != 0) { err = "trailing data"; return false; }
                book = bk; return true;
            }
            catch (Exception ex) { err = ex.GetType().Name; return false; }
        }

        static uint Fnv(byte[] d) { uint h = 2166136261; foreach (var x in d) { h ^= x; h *= 16777619; } return h; }
    }

    // The original Inventory.MoveItemToStorage checks for car storage (type 0), verified IL: deposit needs
    // current_storage_capacity + weight <= max_storage_capacity; withdraw needs currentWeight + weight <= maxWeight + 5 and,
    // for items with max_amount > 0, item_amount + 1 <= max_amount; story items never move.
    public static class StorageRules
    {
        public static bool DepositFits(float storageWeight, float itemWeight, int maxStorage) { return maxStorage >= storageWeight + itemWeight; }
        public static bool WithdrawFits(float backpackWeight, float itemWeight, float maxWeight, int itemAmount, int maxAmount)
        {
            if (maxWeight + 5f < backpackWeight + itemWeight) return false;
            return maxAmount <= 0 || itemAmount + 1 <= maxAmount;
        }
    }

    // M4.3.3 co-op sleep presentation event (registry key "sleepShow", Region scope, arg = region), host-committed: which
    // player started the original sleep there, until which hour, and whether it still runs. Every OTHER player in that region
    // shows the original PassTime presentation; the region clock stays host-authoritative (unchanged clock model).
    public struct SleepShowState
    {
        public uint EventId; public byte Initiator; public byte TargetHour; public bool Active;
        public byte[] ToBytes() { var w = new NetDataWriter(); w.Put(EventId); w.Put(Initiator); w.Put(TargetHour); w.Put(Active ? (byte)1 : (byte)0); return w.CopyData(); }
        public static bool TryParse(byte[] v, out SleepShowState s)
        {
            s = default(SleepShowState);
            if (v == null || v.Length != 7 || v[4] == 0 || v[4] > 2 || v[5] > 23 || v[6] > 1) return false;
            s.EventId = BitConverter.ToUInt32(v, 0); s.Initiator = v[4]; s.TargetHour = v[5]; s.Active = v[6] == 1; return true;
        }

        // Should THIS instance (slot me, in region myRegion) present the event of 'region'?
        public static bool ShouldPresent(SleepShowState s, int region, byte me, int myRegion) { return s.Active && s.Initiator != me && region == myRegion && region != Regions.None; }
    }

    // S1 shared sleep control (pure rules; glue in SleepPresenter / WorldSync). Original controls (PassTime IL, 1.27c):
    // Update: Esc while passingTimeOn -> StopIt (fast-forward running) or QuitIt (hour picker); survival energy >= 125 ->
    // StopIt; the picker's Start / Stop / Quit buttons call PassStart / StopIt / QuitIt. Only the player who started the
    // sleep may use them; the observer's presentation follows the sleeper's committed start and end.
    public enum SleepCall { EscKey, StopIt, QuitIt, PassStart }
    public enum ObserverAtTarget { End, Hold }

    public static class SleepControl
    {
        public const double HoldMaxSeconds = 8;        // observer reached the target first: wait this long for the sleeper's end
        public const double RetrySeconds = 0.5;        // a temporarily busy observer retries the presentation of a running sleep
        public const float MinWireAdvance = 0.001f;    // "sleep" payload needs advance > 0 (SleepRequest.TryParse)

        // May THIS instance, while it presents the other player's sleep, let an original PassTime control call through?
        // presenterOwned: the mod's own Begin / PassStart / StopIt; gameRule: the survival-energy StopIt inside PassTime.Update.
        public static bool ObserverMay(SleepCall call, bool presenterOwned, bool gameRule)
        {
            switch (call)
            {
                case SleepCall.EscKey: return false;                              // no cancel / close by key
                case SleepCall.QuitIt: return false;                              // the mod restores the view itself
                case SleepCall.StopIt: return presenterOwned || gameRule;         // buttons refused; game's own survival rule kept
                case SleepCall.PassStart: return presenterOwned;
            }
            return false;
        }

        // The local player's own PassStart while the other player's committed sleep runs in the same region (first committed
        // wins; the host decides exact ties through "sleepStart" -> Busy). remoteActiveHere: host-side accepted client sleep.
        public static bool OwnSleepBlocked(bool hasShow, SleepShowState show, int showRegion, byte me, int myRegion, bool remoteActiveHere)
        {
            if (myRegion == Regions.None) return false;
            if (remoteActiveHere) return true;
            return hasShow && SleepShowState.ShouldPresent(show, showRegion, me, myRegion);
        }

        // The observer's PassTime reached the target hour (or the game's survival rule stopped it) before the sleeper's end
        // arrived: keep the presentation (no independent finish) until the end or the hold limit.
        public static ObserverAtTarget AtTarget(bool sleeperDone, double heldFor)
        {
            return sleeperDone || heldFor > HoldMaxSeconds ? ObserverAtTarget.End : ObserverAtTarget.Hold;
        }

        // Client sleeper: a started (pending / accepted) sleep always reports its end so the host releases the transaction and
        // any presentation, also after a very short cancel; the host commits nothing for such a short sleep.
        public static bool ReportEnd(bool mayComplete, float advance) { return mayComplete && !float.IsNaN(advance) && advance >= 0f; }
        public static float WireAdvance(float advance) { return Math.Max(advance, MinWireAdvance); }
    }

    // Which committed sleep event THIS instance presents, with retries while it is temporarily busy (paused / menu / own
    // picker / moving car it drives). One presentation per event; a disconnect forgets everything (reconnect re-presents a
    // still running sleep from the snapshot).
    public sealed class SleepShowFollower
    {
        public uint Shown { get; private set; }
        uint _pending; double _next; string _lastWhy;

        public bool Due(SleepShowState st, int region, byte me, int myRegion, double now)
        {
            if (!SleepShowState.ShouldPresent(st, region, me, myRegion)) { _pending = 0; _lastWhy = null; return false; }
            if (st.EventId == Shown) return false;
            if (st.EventId != _pending) { _pending = st.EventId; _next = now; _lastWhy = null; }
            return now >= _next;
        }

        // true = the reason changed (log it once, not every retry)
        public bool Refused(string why, double now)
        {
            _next = now + SleepControl.RetrySeconds;
            bool changed = why != _lastWhy; _lastWhy = why; return changed;
        }

        public void Started(uint eventId) { Shown = eventId; _pending = 0; _lastWhy = null; }
        public void Reset() { Shown = 0; _pending = 0; _lastWhy = null; _next = 0; }
    }
}

namespace TS2MP.Shared
{
    // BlackBay_Object.SellIt guard decisions (Player2Sync.AllowSale; original removal order backpack -> locker -> car storage,
    // ItemID.Remove_Item_Blackbay). Client: only its own backpack is real, and never while the CarBox is open. Host: a sale
    // that could only be served from the car storage is refused while Player 2 holds the CarBox lease.
    public static class BlackbayRules
    {
        public static bool ClientSaleAllowed(int backpack, int need, bool carBoxOpen) { return backpack >= need && !carBoxOpen; }
        public static bool HostSaleBlocked(byte leaseOwner, int backpack, int locker, int storage, int need) { return leaseOwner == 2 && backpack < need && locker < need && storage >= need; }
        // W3: the original takes from the locker when the backpack lacks the items; refused while Player 2 holds the locker lease.
        public static bool HostLockerSaleBlocked(byte lockerOwner, int backpack, int locker, int need) { return lockerOwner == 2 && backpack < need && locker >= need; }
    }
    // 0.1.2: Player 2's share of the original prologue. The intro (IntroHouse) is host-only (HostReadiness.IsPrologue), so
    // Player 2 never walks through it, but the original intro hands its player the two tools of the campaign start:
    // IntroHouse loot catalog (host scene file, LOOT_CATALOG IntroHouse) crowbar_drop item 0 and flashlight_drop item 3.
    // Key_IntroGate (item 126, NoXp) only opens the IntroHouse back gate (Door.key_item_ID; Door.Unlock_Key never consumes
    // it) and is not part of the grant; neither is the intro's money (shared wallet) nor any other loot (shared world). The
    // skip-intro New Game (MainMenu.StartNewGame IL_001a-002c) and free mode set no Item_ keys: no grant there either.
    public static class StarterState { public const byte Undecided = 0, Pending = 1, Granted = 2, NotOwed = 3, Max = 3; }

    public static class StarterGrant
    {
        public const int Crowbar = 0, Flashlight = 3;
        public static readonly int[] Items = { Crowbar, Flashlight };
        public const int IntroLocation = -1;            // SPrefs CurrentLocation of the intro (MainMenu.StartNewGame IL_000d-0013)
        public const int FirstStoryAfterIntro = 3;       // StoryCatalog index 3 = first regular stage (= HostReadiness.FirstCoopStoryIndex)
    }
}
