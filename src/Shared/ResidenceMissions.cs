// W9.3.3 shared residence ("HellNeighbour") missions - pure, Unity-free. Unity side: src/Plugin/MissionSync.cs.
//
// Original (1.27c IL, read with the scratch reflection dumper; facts in docs/milestones/W9.3.3_EXECUTION_PLAN.md section 0):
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
            // step ids only for accepted missions (done ones need none); ids that would exceed the registry limit stay host-only
            // (the host dedupes from its own book - only Player 2's presentation of those targets waits for the scene reload).
            int n = Math.Min(Entries.Count, MaxEntries), len = 6 + 6 * n;
            var keep = new int[n];
            for (int i = 0; i < n; i++) { int s = Entries[i].Key == 1 ? Math.Min(Entries[i].Steps.Count, MaxSteps) : 0; if (len + 4 * s > MaxBytes) s = Math.Max(0, (MaxBytes - len) / 4); keep[i] = s; len += 4 * s; }
            var b = new byte[len];
            b[0] = Version; MissionOpRequest.PutI(b, 1, MissionsCompleted); b[5] = (byte)n;
            int o = 6;
            for (int i = 0; i < n; i++)
            {
                var e = Entries[i]; int s = keep[i];
                b[o] = (byte)(e.House & 0xFF); b[o + 1] = (byte)((e.House >> 8) & 0xFF); b[o + 2] = (byte)e.Mission;
                b[o + 3] = (byte)(sbyte)Math.Max(-128, Math.Min(127, e.Key)); b[o + 4] = (byte)Math.Max(0, Math.Min(255, e.Count)); b[o + 5] = (byte)s;
                o += 6;
                for (int k = 0; k < s; k++) { MissionOpRequest.PutU(b, o, e.Steps[k]); o += 4; }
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

        // What a PC does with a committed entry compared with its local state.
        public static bool ShowStars(int localKey, int sharedKey) { return sharedKey == 1 && localKey != 1; }
        public static bool PresentDone(int localKey, int sharedKey) { return sharedKey >= 2 && localKey < 2; }
        public static bool RemoveStars(int localKey, int sharedKey) { return sharedKey == 0 && localKey == 1; }
    }
}
