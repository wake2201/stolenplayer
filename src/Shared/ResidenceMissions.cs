// W9.3.3 shared residence ("HellNeighbour") missions - pure, Unity-free. Unity side: src/Plugin/MissionSync.cs.
//
// Original (1.27c IL, read with the scratch reflection dumper; facts in internal W9.3.3 plan section 0):
//   Identity   Mission_Inventory.mission_prefs = "<house>_mission_<i>" (SelectResidence.Start IL_016e), SPrefs 0 / 1 accepted / 2 done.
//   Catalog    SelectResidence.residence_missions (MainScene, 33 residences, 51 missions; static scene data, never generated).
//   Accept     Mission_UI_Object.Accept_Job: key 1, accept button off / prompt on, sound, plant missions plantPackageItem.item_amount
//              += 1 (the accepter's backpack), side info "new_task". Story: StoryManager.InitiateStory accept_job_on_start (key 1 if
//              <= 0, side info). No cancel / expiry / refresh exists in the original.
//   Step       Mission_Item.Mission_Complete: only while the key is 1; required_number_complete <= 0 -> MissionComplete1, else
//              current_number++ and MissionComplete1 once current_number >= required (current_number is never saved); then
//              always Destroy(diamondMarker) and, unless an AI, enabled = false.
//   Reward     Mission_Item.MissionComplete1: UI, moneyAm += mission_pay, AddMoneyMade, key 2, XP, display_as_complete, story
//              advance when on_complete_advance_story && the current stage is story_desc, object off unless AI / Door;
//              GameManager.PlayMissionComplete: Inventory.missionsCompleted++ (story counters "complete N missions").
//   Star       Mission_Item.<LoadAll> (OnEnable + 0.25 s): key 1 && spawn_marker && no marker -> DiamondMarker clone, colour
//              (214,155,255), disableDistance 1.5, UpdateSay(description); enable_object -> obj_to_enable on (key 1) / off.
//
// Multiplayer model: ONE campaign (the host's keys). Record "w93mis" (Session, arg 0, host-committed): every mission key, the
// shared step count, the counted step ids and the host's missionsCompleted. Proposals (Player 2): "w93acc" (accept) and
// "w93step" (one original step; id = scene-path hash of the Mission_Item that completed it). The host decides once: a step is
// counted at most once (two players photographing the same room count one), the reward is paid once into the shared cash.
using System;
using System.Collections.Generic;
using System.Text;

namespace TS2MP.Shared
{
    public enum MissionOp : byte { Accept = 1, Step = 2 }

    // Proposal "w93acc" / "w93step" (Session scope, arg = sender slot 2). 17 bytes.
    public struct MissionOpRequest
    {
        public const byte Version = 1; public const int WireSize = 17;
        public MissionOp Op; public int House, Mission, Region; public uint Step, Nonce;

        public byte[] ToBytes()
        {
            var b = new byte[WireSize];
            b[0] = Version; b[1] = (byte)Op; b[2] = (byte)(House & 0xFF); b[3] = (byte)((House >> 8) & 0xFF); b[4] = (byte)Mission;
            PutI(b, 5, Region); PutU(b, 9, Step); PutU(b, 13, Nonce);
            return b;
        }
        public static bool TryParse(byte[] b, out MissionOpRequest r)
        {
            r = default(MissionOpRequest);
            if (b == null || b.Length != WireSize || b[0] != Version || (b[1] != (byte)MissionOp.Accept && b[1] != (byte)MissionOp.Step)) return false;
            r = new MissionOpRequest { Op = (MissionOp)b[1], House = b[2] | (b[3] << 8), Mission = b[4], Region = GetI(b, 5), Step = GetU(b, 9), Nonce = GetU(b, 13) };
            if (r.Op == MissionOp.Step && r.Step == 0) return false;
            return true;
        }
        public string Key { get { return House + "_mission_" + Mission; } }
        public override string ToString() { return (Op == MissionOp.Accept ? "accept " : "step " + Hex(Step) + " of ") + Key; }

        internal static void PutI(byte[] b, int o, int v) { PutU(b, o, unchecked((uint)v)); }
        internal static void PutU(byte[] b, int o, uint v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24); }
        internal static int GetI(byte[] b, int o) { return unchecked((int)GetU(b, o)); }
        internal static uint GetU(byte[] b, int o) { return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24)); }
        public static string Hex(uint v) { return v.ToString("X8"); }
    }

    public sealed class MissionEntry
    {
        public int House, Mission, Key, Count;
        public readonly List<uint> Steps = new List<uint>();
        public string PrefKey { get { return House + "_mission_" + Mission; } }
        public MissionEntry Clone() { var e = new MissionEntry { House = House, Mission = Mission, Key = Key, Count = Count }; e.Steps.AddRange(Steps); return e; }
        public override string ToString() { return PrefKey + "=" + Key + (Count > 0 || Steps.Count > 0 ? " (" + Count + " step(s), " + Steps.Count + " id(s))" : ""); }
    }

    // Record "w93mis" (Session scope, arg 0): version, missionsCompleted (i32), count (u8), per entry house (u16), mission (u8),
    // key (sbyte), count (u8), step ids (u8 n + n x u32).
    public sealed class MissionBook
    {
        public const byte Version = 1; public const int MaxEntries = 96, MaxSteps = 8, MaxBytes = 1000;   // registry value limit 1024 B
        public int MissionsCompleted;
        public readonly List<MissionEntry> Entries = new List<MissionEntry>();

        public MissionEntry Find(int house, int mission)
        {
            for (int i = 0; i < Entries.Count; i++) if (Entries[i].House == house && Entries[i].Mission == mission) return Entries[i];
            return null;
        }
        public MissionEntry Get(int house, int mission)
        {
            var e = Find(house, mission);
            if (e == null) { e = new MissionEntry { House = house, Mission = mission }; Entries.Add(e); }
            return e;
        }

        public byte[] ToBytes()
        {
            // step ids for accepted missions; a done mission keeps only its completing step (the last id, W9.3.4: Player 2 recognises
            // its own final step and runs the original completion once); ids that would exceed the registry limit stay host-only
            // (the host dedupes from its own book - only Player 2's presentation of those targets waits for the scene reload).
            int n = Math.Min(Entries.Count, MaxEntries), len = 6 + 6 * n;
            var keep = new int[n];
            for (int i = 0; i < n; i++) { int s = Entries[i].Key == 1 ? Math.Min(Entries[i].Steps.Count, MaxSteps) : Entries[i].Key >= 2 ? Math.Min(Entries[i].Steps.Count, 1) : 0; if (len + 4 * s > MaxBytes) s = Math.Max(0, (MaxBytes - len) / 4); keep[i] = s; len += 4 * s; }
            var b = new byte[len];
            b[0] = Version; MissionOpRequest.PutI(b, 1, MissionsCompleted); b[5] = (byte)n;
            int o = 6;
            for (int i = 0; i < n; i++)
            {
                var e = Entries[i]; int s = keep[i];
                b[o] = (byte)(e.House & 0xFF); b[o + 1] = (byte)((e.House >> 8) & 0xFF); b[o + 2] = (byte)e.Mission;
                b[o + 3] = (byte)(sbyte)Math.Max(-128, Math.Min(127, e.Key)); b[o + 4] = (byte)Math.Max(0, Math.Min(255, e.Count)); b[o + 5] = (byte)s;
                o += 6;
                if (e.Key >= 2 && s == 1) { MissionOpRequest.PutU(b, o, e.Steps[e.Steps.Count - 1]); o += 4; }
                else for (int k = 0; k < s; k++) { MissionOpRequest.PutU(b, o, e.Steps[k]); o += 4; }
            }
            return b;
        }

        public static bool TryParse(byte[] b, out MissionBook book)
        {
            book = null;
            if (b == null || b.Length < 6 || b[0] != Version || b[5] > MaxEntries) return false;
            var r = new MissionBook { MissionsCompleted = MissionOpRequest.GetI(b, 1) };
            int o = 6;
            for (int i = 0; i < b[5]; i++)
            {
                if (o + 6 > b.Length) return false;
                int s = b[o + 5]; if (s > MaxSteps || o + 6 + 4 * s > b.Length) return false;
                var e = new MissionEntry { House = b[o] | (b[o + 1] << 8), Mission = b[o + 2], Key = (sbyte)b[o + 3], Count = b[o + 4] };
                o += 6;
                for (int k = 0; k < s; k++) { e.Steps.Add(MissionOpRequest.GetU(b, o)); o += 4; }
                if (r.Find(e.House, e.Mission) != null) return false;
                r.Entries.Add(e);
            }
            if (o != b.Length) return false;
            book = r; return true;
        }

        public bool SameAs(MissionBook o)
        {
            if (o == null || o.MissionsCompleted != MissionsCompleted || o.Entries.Count != Entries.Count) return false;
            foreach (var e in Entries)
            {
                var x = o.Find(e.House, e.Mission);
                if (x == null || x.Key != e.Key || x.Count != e.Count || x.Steps.Count != e.Steps.Count) return false;
                for (int k = 0; k < e.Steps.Count; k++) if (!x.Steps.Contains(e.Steps[k])) return false;
            }
            return true;
        }

        public string Summary()
        {
            int acc = 0, done = 0, steps = 0;
            foreach (var e in Entries) { if (e.Key == 1) acc++; else if (e.Key >= 2) done++; steps += e.Steps.Count; }
            return Entries.Count + " mission(s): " + acc + " accepted, " + done + " done, " + steps + " counted step(s), missionsCompleted " + MissionsCompleted;
        }
    }

    public enum MissionStepResult { Refused, Duplicate, Counted, Completed }

    // 0.1.3: one row of the original job page (Mission_UI_Object.OnEnable IL_0119..IL_01ee), decided from the shared level and key.
    public enum MissionRow : byte { Hidden = 0, Offer = 1, Accepted = 2 }
    public static class MissionBoardRules
    {
        // 0.1.10: scenes the original loads additively over the running world without replacing anything (GameManager.LoadHackingPuzzle).
        public const string OverlayScene = "HackingPuzzle";
        // Keep the catalogue only for that scene and only while every residence it was read from still exists.
        public static bool KeepCatalog(bool additive, string scene, int entries, int alive) { return additive && scene == OverlayScene && entries > 0 && alive == entries; }
        public static MissionRow Want(int level, int required, int key) { return level < required || key >= 2 ? MissionRow.Hidden : key == 1 ? MissionRow.Accepted : MissionRow.Offer; }
        public static bool Differs(MissionRow want, bool rowOn, bool rowAccepted) { return want == MissionRow.Hidden ? rowOn : !rowOn || rowAccepted != (want == MissionRow.Accepted); }
    }

    public static class MissionBookRules
    {
        // Scene-path identity of one Mission_Item (both PCs load the same scene file): FNV-1a over house, mission and the path.
        public static uint StepId(int house, int mission, string path)
        {
            unchecked
            {
                uint h = 2166136261u;
                string s = house + "/" + mission + "/" + (path ?? "");
                for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 16777619u; }
                return h == 0 ? 1u : h;
            }
        }

        // Host: accept proposal. Only a mission nobody accepted yet (key 0); the requester's level must reach the original
        // required_level (the original UI hides the button below it). Accepted -> the caller writes key 1.
        public static ProposalCode Accept(int key, int level, int requiredLevel, out string why)
        {
            why = null;
            if (key == 1) { why = "already accepted (by the other player / the story)"; return ProposalCode.Stale; }
            if (key >= 2) { why = "already completed"; return ProposalCode.Stale; }
            if (key != 0) { why = "mission key " + key; return ProposalCode.Invalid; }
            if (level < requiredLevel) { why = "shared level " + level + " < required " + requiredLevel; return ProposalCode.NotAuthorized; }
            return ProposalCode.Accepted;
        }

        // Host: one original step (either player). Exactly once per step id; the reward exactly once when the count reaches the
        // original required_number_complete (<= 0 = a single-step mission).
        public static MissionStepResult Step(MissionEntry e, int required, uint step, out string why)
        {
            why = null;
            if (e == null || e.Key != 1) { why = e == null ? "unknown mission" : e.Key >= 2 ? "already completed" : "not accepted (key " + e.Key + ")"; return MissionStepResult.Refused; }
            if (step == 0) { why = "no step id"; return MissionStepResult.Refused; }
            if (e.Steps.Contains(step)) { why = "this target was already counted"; return MissionStepResult.Duplicate; }
            if (e.Steps.Count >= MissionBook.MaxSteps) { why = "step book full"; return MissionStepResult.Refused; }
            e.Steps.Add(step);
            if (required <= 0) { e.Key = 2; return MissionStepResult.Completed; }
            e.Count = Math.Min(255, e.Count + 1);
            if (e.Count >= required) { e.Key = 2; return MissionStepResult.Completed; }
            return MissionStepResult.Counted;
        }

        public static ProposalCode Code(MissionStepResult r)
        {
            return r == MissionStepResult.Counted || r == MissionStepResult.Completed ? ProposalCode.Accepted : r == MissionStepResult.Duplicate ? ProposalCode.Unchanged : ProposalCode.Stale;
        }

        // A host key change outside a step (own accept, story accept, checkpoint reload): steps of a mission that is no longer
        // accepted are forgotten (a fresh accept starts at 0 like the original's unsaved current_number).
        public static void Follow(MissionEntry e, int hostKey)
        {
            if (e.Key == hostKey) return;
            if (hostKey == 0) { e.Steps.Clear(); e.Count = 0; }
            e.Key = hostKey;
        }

        // W9.3.4 Player 2, a step the host accepted, against the committed entry: Wait (book not there yet), Run (this step is
        // counted / completed it: the original step runs here once), Present (the mission was completed by another step or
        // reset: only the object is presented, never a second completion).
        public enum AwaitAction { Wait, Run, Present }
        public static AwaitAction Await(MissionEntry e, uint step)
        {
            if (e == null) return AwaitAction.Wait;
            if (e.Steps.Contains(step)) return AwaitAction.Run;
            if (e.Key >= 2 || e.Key == 0) return AwaitAction.Present;
            return AwaitAction.Wait;
        }

        // W9.3.4 notification: a live accepted -> completed change of a mission this PC did not complete itself shows the original
        // completion popup (no reward). Nothing for entries first seen (join / snapshot / scene load: no replay).
        public static bool Announce(MissionEntry before, MissionEntry after, bool ownCompletion)
        {
            return before != null && after != null && before.Key == 1 && after.Key >= 2 && !ownCompletion;
        }

        // What a PC does with a committed entry compared with its local state.
        public static bool ShowStars(int localKey, int sharedKey) { return sharedKey == 1 && localKey != 1; }
        public static bool PresentDone(int localKey, int sharedKey) { return sharedKey >= 2 && localKey < 2; }
        public static bool RemoveStars(int localKey, int sharedKey) { return sharedKey == 0 && localKey == 1; }
    }
}

namespace TS2MP.Shared
{
    // W9.3.3 shared resident routines (AI.DiscoverHabit / DiscoverAllHabits / DiscoverWhenNotHome write SPrefs "<prefsHabitName>_<h>"
    // = 1 for h 0..23 and "<prefsHabitName>_spot" = 1). One merged mask per resident: bits 0..23 hours, bit 31 spotted.
    public struct HabitEntry
    {
        public const uint SpotBit = 0x80000000u, HourMask = 0x00FFFFFFu;
        public string Name; public uint Mask;
        public bool Spot { get { return (Mask & SpotBit) != 0; } }
        public static bool ValidName(string n)
        {
            if (string.IsNullOrEmpty(n) || n.Length > 48) return false;
            foreach (var c in n) if (c < 0x20 || c > 0x7E) return false;
            return true;
        }
        public static uint Merge(uint a, uint b) { return (a | b) & (HourMask | SpotBit); }
        public static bool Adds(uint known, uint report) { return (Merge(known, report) & ~known) != 0; }
        // W10.6: a decoded bucket adds routine hours neither known here nor discovered by this PC's own player (reported) - only
        // then the receiving PC plays the original discovery notice (the discovering PC already played it in AI.DiscoverHabit)
        public static bool PresentShared(uint known, uint reported, uint mask) { return (mask & HourMask & ~known & ~reported) != 0; }
        // W11.2 (D1): a decoded bucket is the join replay only during the FIRST registry pass of the session (0.38.1 decided it per
        // bucket: `bucketRev != 0`, so the first shared routine in each of the 8 buckets after join was applied silently).
        public static bool LivePass(bool firstPassDone, uint bucketRevBefore) { return firstPassDone || bucketRevBefore != 0; }
        public static bool LivePass0381(uint bucketRevBefore) { return bucketRevBefore != 0; }   // negative control (0.38.1)
        public override string ToString() { int h = 0; for (int i = 0; i < 24; i++) if ((Mask & (1u << i)) != 0) h++; return Name + " (" + h + "/24 h" + (Spot ? ", spotted" : "") + ")"; }
    }

    // W11.2 (D1) latency of one shared discovery, measured separately per stage on the PC that measures it (ms; -1 = not measured
    // on this PC). Discovering client: hook -> proposal sent, sent -> merged entry back in its registry (round trip through the
    // host). Receiving PC: registry change seen -> original SPrefs / arrays applied -> original UI refreshed (Habit_Displayer_Box).
    public struct DiscoveryLatency
    {
        public double HookToSend, RoundTrip, ReceiveToApply, ApplyToUi;
        public static readonly DiscoveryLatency None = new DiscoveryLatency { HookToSend = -1, RoundTrip = -1, ReceiveToApply = -1, ApplyToUi = -1 };
        // one-way end-to-end estimate for the other PC: own stages + half the round trip (or half the transport RTT when the round trip
        // was not measured here) + the receiver's apply / UI stages
        public static double EndToEnd(double hookToSend, double roundTripOrRtt, double receiveToApply, double applyToUi)
        {
            double t = 0; if (hookToSend > 0) t += hookToSend; if (roundTripOrRtt > 0) t += roundTripOrRtt / 2.0; if (receiveToApply > 0) t += receiveToApply; if (applyToUi > 0) t += applyToUi;
            return t;
        }
        public const double TargetMs = 100.0;
        public override string ToString()
        {
            return "hook->send " + F(HookToSend) + ", round trip " + F(RoundTrip) + ", receive->apply " + F(ReceiveToApply) + ", apply->UI " + F(ApplyToUi);
        }
        static string F(double ms) { return ms < 0 ? "-" : ms.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms"; }
    }

    // Records "w93h0".."w93h7" (Session, arg 0, host-committed; bucket = name hash & 7): version, count u8, per entry mask u32 +
    // name (u8 length + ASCII). Proposal "w93hab": version + one entry (+ nonce u32).
    public static class HabitBook
    {
        public const byte Version = 1; public const int Buckets = 8, MaxBytes = 1000;
        public static int Bucket(string name) { return (int)(Hash(name) & 7); }
        public static string Key(int bucket) { return WorldKeys.HabitPrefix + bucket; }
        public static uint Hash(string s) { unchecked { uint h = 2166136261u; foreach (var c in s ?? "") { h ^= c; h *= 16777619u; } return h; } }

        public static byte[] Encode(IList<HabitEntry> list)
        {
            var b = new List<byte>(256) { Version, 0 }; int n = 0;
            foreach (var e in list)
            {
                if (!HabitEntry.ValidName(e.Name)) continue;
                if (b.Count + 5 + e.Name.Length > MaxBytes || n == 255) break;
                Put(b, e); n++;
            }
            b[1] = (byte)n; return b.ToArray();
        }
        public static bool TryDecode(byte[] v, out List<HabitEntry> list)
        {
            list = null; if (v == null || v.Length < 2 || v[0] != Version) return false;
            var r = new List<HabitEntry>(v[1]); int o = 2;
            for (int i = 0; i < v[1]; i++) { HabitEntry e; if (!Get(v, ref o, out e)) return false; r.Add(e); }
            if (o != v.Length) return false;
            list = r; return true;
        }
        public static byte[] EncodeReport(HabitEntry e, uint nonce)
        {
            var b = new List<byte>(64) { Version }; Put(b, e);
            b.Add((byte)nonce); b.Add((byte)(nonce >> 8)); b.Add((byte)(nonce >> 16)); b.Add((byte)(nonce >> 24));
            return b.ToArray();
        }
        public static bool TryDecodeReport(byte[] v, out HabitEntry e, out uint nonce)
        {
            e = default(HabitEntry); nonce = 0; int o = 1;
            if (v == null || v.Length < 10 || v[0] != Version || !Get(v, ref o, out e) || o + 4 != v.Length) return false;
            nonce = MissionOpRequest.GetU(v, o); return true;
        }
        static void Put(List<byte> b, HabitEntry e)
        {
            uint m = e.Mask & (HabitEntry.HourMask | HabitEntry.SpotBit);
            b.Add((byte)m); b.Add((byte)(m >> 8)); b.Add((byte)(m >> 16)); b.Add((byte)(m >> 24));
            b.Add((byte)e.Name.Length); foreach (var c in e.Name) b.Add((byte)c);
        }
        static bool Get(byte[] v, ref int o, out HabitEntry e)
        {
            e = default(HabitEntry);
            if (o + 5 > v.Length) return false;
            uint m = MissionOpRequest.GetU(v, o); int len = v[o + 4]; o += 5;
            if ((m & ~(HabitEntry.HourMask | HabitEntry.SpotBit)) != 0 || len == 0 || o + len > v.Length) return false;
            var cs = new char[len]; for (int i = 0; i < len; i++) cs[i] = (char)v[o + i]; o += len;
            e = new HabitEntry { Name = new string(cs), Mask = m };
            return HabitEntry.ValidName(e.Name);
        }
    }

    // W9.3.3 shared RobTips: record "w93t" (Session, arg 0, host-committed) = version + bought TipPref hashes (u16 count + u32 each).
    // Proposal "w93tip" = TipBuyRequest (Player 2 bought one tip with the original BuyTipp; the host charges the shared cash once).
    public struct TipBuyRequest
    {
        public const byte Version = 1; public const int WireSize = 13;
        public uint Tip; public int Price; public uint Nonce;
        public byte[] ToBytes() { var b = new byte[WireSize]; b[0] = Version; MissionOpRequest.PutU(b, 1, Tip); MissionOpRequest.PutI(b, 5, Price); MissionOpRequest.PutU(b, 9, Nonce); return b; }
        public static bool TryParse(byte[] b, out TipBuyRequest r)
        {
            r = default(TipBuyRequest);
            if (b == null || b.Length != WireSize || b[0] != Version) return false;
            r = new TipBuyRequest { Tip = MissionOpRequest.GetU(b, 1), Price = MissionOpRequest.GetI(b, 5), Nonce = MissionOpRequest.GetU(b, 9) };
            return r.Tip != 0 && r.Price >= 0;
        }
    }

    public static class TipBook
    {
        public const byte Version = 1; public const int MaxTips = 240;
        public static uint Id(string tipPref) { uint h = HabitBook.Hash(tipPref); return h == 0 ? 1u : h; }
        public static byte[] Encode(ICollection<uint> tips)
        {
            int n = Math.Min(tips.Count, MaxTips); var b = new byte[3 + 4 * n]; b[0] = Version; b[1] = (byte)n; b[2] = (byte)(n >> 8);
            int o = 3, k = 0; var sorted = new List<uint>(tips); sorted.Sort();
            foreach (var t in sorted) { if (k++ == n) break; MissionOpRequest.PutU(b, o, t); o += 4; }
            return b;
        }
        public static bool TryDecode(byte[] v, out HashSet<uint> tips)
        {
            tips = null; if (v == null || v.Length < 3 || v[0] != Version) return false;
            int n = v[1] | (v[2] << 8); if (n > MaxTips || v.Length != 3 + 4 * n) return false;
            tips = new HashSet<uint>(); for (int i = 0; i < n; i++) tips.Add(MissionOpRequest.GetU(v, 3 + 4 * i));
            return true;
        }
        // Host decision for one purchase: never twice, never below the price, the price is the original's.
        public static ProposalCode Decide(bool alreadyBought, int originalPrice, int requestPrice, int sharedCash, out string why)
        {
            why = null;
            if (alreadyBought) { why = "already bought (by the other player)"; return ProposalCode.Stale; }
            if (requestPrice != originalPrice) { why = "price " + requestPrice + " is not the original " + originalPrice; return ProposalCode.Invalid; }
            if (sharedCash < originalPrice) { why = "shared cash " + sharedCash + " < price " + originalPrice; return ProposalCode.NotAuthorized; }
            return ProposalCode.Accepted;
        }
    }
}

namespace TS2MP.Shared
{
    // W9.3.4 shared original notifications: WHEN the other PC shows the game's own UI for a shared event. Presentation only;
    // a first apply (join, snapshot, scene load) never shows anything (no replay), the originator's own original already did.
    public static class NotifyRules
    {
        // Player 2: a NEW host progression revision raised the shared level (several levels at once = one original popup queue).
        public static bool LevelUp(bool firstApply, bool newRevision, int liveLevel, int sharedLevel)
        {
            return !firstApply && newRevision && sharedLevel > liveLevel;
        }
        // A mission the other player accepted (key 0 -> 1 committed live; the accepter's original Accept_Job already set key 1 there).
        public static bool NewTask(bool live, int beforeKey, int sharedKey, int localKey)
        {
            return live && beforeKey <= 0 && sharedKey == 1 && localKey != 1;
        }
        // A tip the other player bought (the tip book changed after the first decode and this PC did not own it yet).
        public static bool NewTip(bool bookSeenBefore, bool hadLocally)
        {
            return bookSeenBefore && !hadLocally;
        }
    }
}

namespace TS2MP.Shared
{
    // W9.3.4 shared environmental discoveries (original SPrefs keys written by the original code, value 1):
    //   Camera     SecurityCamera.SpotCamera IL_0000..0007: SetInt(discovered_camera_prefs, 1) (+ light / highlight on the camera)
    //   Stash      StashTrigger.DestroyIcon IL_0000..0012: SetInt(pref, 1) + Destroy(icon) (StashTrigger.Start destroys it when 1)
    //   Residence  OnPossesion.OnTriggerEnter IL_0015..002e: SetInt(prefDiscover, 1) (the HellNeighbour residence list)
    // Records "w93d0".."w93d7" (Session, arg 0, host-committed; bucket = key hash & 7): version, count u8, per entry kind u8 +
    // key (u8 length + ASCII). Proposal "w93dsc": version + one entry + nonce u32. A key whose shape is one of the original
    // naming patterns is written to SPrefs directly (persisted in the host's save, applied before the object loads); any other
    // key is applied only through a loaded original object whose own field holds it (never an arbitrary SPrefs write).
    public enum DiscoveryKind : byte { Camera = 1, Stash = 2, Residence = 3 }

    public struct DiscoveryEntry
    {
        public DiscoveryKind Kind; public string Key;
        public override string ToString() { return Kind + " '" + Key + "'"; }
        public long Id { get { return ((long)Kind << 32) | DiscoveryBook.Hash(Key); } }
    }

    public static class DiscoveryBook
    {
        public const byte Version = 1; public const int Buckets = 8, MaxBytes = 1000, MaxKey = 48;
        public static uint Hash(string s) { unchecked { uint h = 2166136261u; foreach (var c in s ?? "") { h ^= c; h *= 16777619u; } return h; } }
        public static int Bucket(string key) { return (int)(Hash(key) & 7); }
        public static string BucketKey(int b) { return WorldKeys.DiscoveryPrefix + b; }

        public static bool Valid(DiscoveryKind k, string key)
        {
            if (k != DiscoveryKind.Camera && k != DiscoveryKind.Stash && k != DiscoveryKind.Residence) return false;
            if (string.IsNullOrEmpty(key) || key.Length > MaxKey) return false;
            foreach (var c in key) if (c < 0x20 || c > 0x7E) return false;
            return true;
        }

        // The original naming patterns (verified in the scene files: Camera_103_1, Camera_CCTV1, warehouse_camera1; Stash2, dig1;
        // 203_discover). Only these are written to SPrefs without a loaded object.
        public static bool Persistable(DiscoveryKind k, string key)
        {
            if (!Valid(k, key)) return false;
            if (k == DiscoveryKind.Residence) { const string suf = "_discover"; if (!key.EndsWith(suf, StringComparison.Ordinal)) return false; int n = key.Length - suf.Length; return n >= 1 && n <= 4 && Digits(key, 0, n); }
            if (k == DiscoveryKind.Stash) return Prefix(key, "Stash", true) || Prefix(key, "dig", true) || DigCatalog.Find(key) != null;   // 0.1.3: dig_madison5, dig_hideout, hillville_dig1 ... (every hole of the scene files)
            return Prefix(key, "Camera_", false) || Prefix(key, "warehouse_camera", false);
        }
        static bool Digits(string s, int from, int n) { for (int i = from; i < from + n; i++) if (s[i] < '0' || s[i] > '9') return false; return true; }
        static bool Prefix(string key, string p, bool digitsOnly)
        {
            if (!key.StartsWith(p, StringComparison.Ordinal)) return false;
            int n = key.Length - p.Length; if (n < 1 || n > 24) return false;
            if (digitsOnly) return n <= 3 && Digits(key, p.Length, n);
            for (int i = p.Length; i < key.Length; i++) { char c = key[i]; if (!(c == '_' || (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))) return false; }
            return true;
        }

        public static byte[] Encode(IList<DiscoveryEntry> list)
        {
            var b = new List<byte>(256) { Version, 0 }; int n = 0;
            foreach (var e in list)
            {
                if (!Valid(e.Kind, e.Key)) continue;
                if (b.Count + 2 + e.Key.Length > MaxBytes || n == 255) break;
                b.Add((byte)e.Kind); b.Add((byte)e.Key.Length); foreach (var c in e.Key) b.Add((byte)c); n++;
            }
            b[1] = (byte)n; return b.ToArray();
        }
        public static bool TryDecode(byte[] v, out List<DiscoveryEntry> list)
        {
            list = null; if (v == null || v.Length < 2 || v[0] != Version) return false;
            var r = new List<DiscoveryEntry>(v[1]); int o = 2;
            for (int i = 0; i < v[1]; i++) { DiscoveryEntry e; if (!Get(v, ref o, out e)) return false; r.Add(e); }
            if (o != v.Length) return false;
            list = r; return true;
        }
        static bool Get(byte[] v, ref int o, out DiscoveryEntry e)
        {
            e = default(DiscoveryEntry);
            if (o + 2 > v.Length) return false;
            var k = (DiscoveryKind)v[o]; int len = v[o + 1]; o += 2;
            if (o + len > v.Length) return false;
            var sb = new StringBuilder(len); for (int i = 0; i < len; i++) sb.Append((char)v[o + i]); o += len;
            e = new DiscoveryEntry { Kind = k, Key = sb.ToString() };
            return Valid(k, e.Key);
        }
        public static byte[] EncodeReport(DiscoveryEntry e, uint nonce)
        {
            var b = new List<byte>(64) { Version, (byte)e.Kind, (byte)(e.Key ?? "").Length };
            foreach (var c in e.Key ?? "") b.Add((byte)c);
            b.Add((byte)nonce); b.Add((byte)(nonce >> 8)); b.Add((byte)(nonce >> 16)); b.Add((byte)(nonce >> 24));
            return b.ToArray();
        }
        public static bool TryDecodeReport(byte[] v, out DiscoveryEntry e, out uint nonce)
        {
            e = default(DiscoveryEntry); nonce = 0;
            if (v == null || v.Length < 7 || v[0] != Version) return false;
            int o = 1; if (!Get(v, ref o, out e)) return false;
            if (o + 4 != v.Length) return false;
            nonce = (uint)(v[o] | (v[o + 1] << 8) | (v[o + 2] << 16) | (v[o + 3] << 24));
            return true;
        }
    }
}
