// W6A: shared story progression foundation (pure, Unity-free). Unity side: src/Plugin/StorySync.cs.
// Investigation: internal story notes (mission-system map).
//
// Original (Cecil IL 1.27c, verified 2026-11-17):
//   StoryManager.AdvanceStory IL_0000..IL_001d: if (isFreeMode) return; story++; InitiateStory().
//   StoryManager.InitiateStory: GM.CheckStory (HUD animation); currentStoryScript = story_scripts[story] (free mode: 80);
//     advance_if_home (CurrentLocation == 0) / advance_if_jail (== 93) -> story++ in place (IL_0066 / IL_00a6, no AdvanceStory);
//     RefreshText, buttons, tutorials, police_chase_on_start (PlayerScript.StartPoliceChase), setPrefsTo1, first_mission
//     (player + main car teleport), music, blockDrop, deduct_debt once (<key>_deduct, PlayerScript.debtAm), phone call
//     (<key>_Call once), accept_job_on_start (<house>_mission_<job> = 1 + side info), unlock_quickBuy, rain / thunder,
//     StartCoroutine(InitiateOff) (calledInitiate -> StoryObject.Update re-evaluates every StoryObject gate).
//   StoryManager.BeginStory (scene load): story = SPrefs "Story" (clamped), InitiateStory(). SaveStory: SPrefs "Story" = story.
//   ReadNote.BeginRead IL_015a..IL_0195: advanceStory && currentStoryScript.story_description == storyDesc -> AdvanceStory()
//     (advanceStory is never cleared: the note can advance again only while its own step is current, i.e. once).
//   ReadNote.Start IL_0062..IL_007f: addParcelCode && SPrefs(parcel_pref) >= 2 -> gameObject.SetActive(false).
//   StoryObject.UpdateObject: story_desc_to_activate == current story_description -> obj_to_activate active, else inactive.
//
// Multiplayer model:
//   - ONE story index: the host's StoryManager.story. The host publishes "story" (index + stage key) whenever it changes.
//   - Player 2 never runs AdvanceStory on its own copy (StorySync prefix). An original trigger on Player 2's PC that the
//     original code itself let through (its own condition evaluated on Player 2's copy, which equals the host's step) and
//     that is listed in StoryTriggers is proposed ("storyAdvance": from index + stage key + trigger). The host applies it
//     with ITS original AdvanceStory exactly once: only when its live index == from index, its live stage key == the
//     request's key and the trigger is listed for that key. A second / replayed / concurrent request finds a newer index
//     -> Stale; a retransmission is answered from the proposal cache.
//   - Player 2 follows the host index like the original scene load (BeginStory): story = host index, InitiateStory() for
//     the presentation (HUD text, StoryObject gates, tutorials, phone call, job acceptance markers), SaveStory() into its
//     sandbox. Actor / money effects of a stage start stay with the host: Player 2's InitiateStory runs with
//     ClientStrippedFlags cleared for that one call (no teleport, no chase, no debt deduction, no location skip).
//   - Unlisted triggers on Player 2's PC do nothing (logged once per stage), like a refused interaction.
using System;
using System.Linq;
using System.Text;

namespace TS2MP.Shared
{
    // BlackbaySale: W6B.3; AssociateJail: 0.1.2; Zone .. Heist: 0.1.3 campaign parity (src/Shared/StoryCampaign.cs)
    public enum StoryTriggerKind : byte
    {
        ReadNote = 1, BlackbaySale = 2, AssociateJail = 3, Zone = 4, MarkResident = 5, PlanningMode = 6, TutorialPc = 7, PoliceEscape = 8,
        PracticeLock = 9, Pickpocket = 10, Repaint = 11, SellItem = 12, Atm = 13, SecurityPanel = 14, Slept = 15, Heist = 16
    }

    // One verified external story trigger: the stage key it advances, the original class, and the object path suffix
    // (scene hierarchy below the scene root, matched as a suffix of the client's transform path).
    public sealed class StoryTrigger
    {
        public readonly string StageKey; public readonly StoryTriggerKind Kind; public readonly string Path; public readonly string Evidence;
        // 0.1.3 host-side facts of the original objective (StoryRules.Verify). Regions = where the acting player must be (null = the
        // original has no place condition); Hours = game hours of that region; Keys = campaign keys the host itself must hold (>= 1);
        // Items / Amount = the sold goods the host must have seen in the shared inventory during this stage.
        public int[] Regions, Hours, Items; public string[] Keys; public int Amount = 1;
        // Contextless: the stage has exactly this one Player-2 trigger, and the original method already compared the stage itself, so
        // the AdvanceStory call needs no per-object context (Path = the original class.method, the wire identity).
        public bool Contextless;
        public StoryTrigger(string stageKey, StoryTriggerKind kind, string path, string evidence) { StageKey = stageKey; Kind = kind; Path = path; Evidence = evidence; }
    }

    public static class StoryTriggers
    {
        // Supported Player-2 story actions (W6A slice). Each entry is VERIFIED_ASSET + VERIFIED_IL (internal story notes §4).
        public static readonly StoryTrigger[] All =
        new StoryTrigger[]
        {
            new StoryTrigger("story14", StoryTriggerKind.ReadNote, "Interior_103/story object 103 notka/pPlane3",
                "stage 18 story14; MadisonSt DOMY/Dom 103/Interior_103/story object 103 notka/pPlane3 ReadNote advanceStory, storyDesc story14 (note_103, parcel1_madison); ReadNote.BeginRead IL_015a..IL_0195"),
            // W6B.3: Player 2 may hold the shared mission-box contents (91 black_package) -> its original Blackbay sale advances story16.
            new StoryTrigger("story16", StoryTriggerKind.BlackbaySale, "OTHERS/Viewport/Content/PACKAGE",
                "stage 20 story16; MainScene .../blackbay.xyz/blackbay/BG/WINDOW RIGHT/OTHERS/Viewport/Content/PACKAGE BlackBay_Object on_sell_advance_story, story_name story16, value 250, xp 50; BlackBay_Object.SellIt: sold latch, money (wallet Count), items removed, on_sell_advance_story && current story == story_name -> AdvanceStory"),
            // 0.1.2: the associate's jail cell. Jail scene file: exactly ONE ActivateAssociateJail (storyName story23), so the class
            // name is its identity. ActivateAssociateJail.Update IL_0000..IL_006b: cellDoor tag "Door" (unlocked: Lockpick.DoorUnlock /
            // the shared lock state) && !activatedHer && current story_description == storyName -> AdvanceStory, bailCellObject
            // untagged, PS.codenameAI active at spawnPosition. Its cell objects are shared world objects (no Jail Lockpick is a story
            // lock: on_unlock_advance_story false / story_name empty), so the trigger fires on each PC in the Jail; the host's own
            // copy advances natively, Player 2's proposes from story23 (Stale once the host moved on, Accepted when the host is not in
            // the Jail).
            new StoryTrigger("story23", StoryTriggerKind.AssociateJail, AssociateJailPath,
                "stage 27 story23; Jail ActivateAssociateJail storyName story23 (only instance); ActivateAssociateJail.Update IL_0000..IL_006b cellDoor tag Door + current story -> AdvanceStory"),
        }.Concat(StoryCampaign.Triggers()).ToArray();

        public const string AssociateJailPath = "ActivateAssociateJail";   // class identity (single instance in the Jail scene)

        // The listed trigger for (stage key, kind, client path), or null. Path: the client's transform path (any depth),
        // must end with "/" + entry path or equal it.
        public static StoryTrigger Find(string stageKey, StoryTriggerKind kind, string path)
        {
            if (stageKey == null || path == null) return null;
            for (int i = 0; i < All.Length; i++)
            {
                var t = All[i];
                if (t.Kind != kind || !string.Equals(t.StageKey, stageKey, StringComparison.Ordinal)) continue;
                if (string.Equals(path, t.Path, StringComparison.Ordinal)) return t;
                if (path.Length > t.Path.Length && path.EndsWith(t.Path, StringComparison.Ordinal) && path[path.Length - t.Path.Length - 1] == '/') return t;
            }
            return null;
        }

        // The one trigger of a stage whose original call carries its own identity (0.1.3), or null.
        public static StoryTrigger FindContextless(string stageKey)
        {
            if (stageKey == null) return null;
            for (int i = 0; i < All.Length; i++) if (All[i].Contextless && string.Equals(All[i].StageKey, stageKey, StringComparison.Ordinal)) return All[i];
            return null;
        }

        // Path sent on the wire: the listed suffix (fixed, short) instead of the full client path.
        public static string Canonical(StoryTrigger t) { return t != null ? t.Path : null; }
    }

    // Client proposal "storyAdvance" (Session scope, arg 0): version, from index, trigger kind, stage key, trigger path.
    public struct StoryAdvanceRequest
    {
        public const byte Version = 1;
        public const int MaxKeyChars = 32, MaxPathChars = 96;
        public int FromIndex; public string StageKey; public StoryTriggerKind Kind; public string Path;

        public byte[] ToBytes()
        {
            var k = Encoding.ASCII.GetBytes(StageKey ?? ""); var p = Encoding.ASCII.GetBytes(Path ?? "");
            var b = new byte[6 + k.Length + p.Length];
            b[0] = Version; b[1] = (byte)(FromIndex & 0xFF); b[2] = (byte)((FromIndex >> 8) & 0xFF); b[3] = (byte)Kind;
            b[4] = (byte)k.Length; Buffer.BlockCopy(k, 0, b, 5, k.Length);
            b[5 + k.Length] = (byte)p.Length; Buffer.BlockCopy(p, 0, b, 6 + k.Length, p.Length);
            return b;
        }

        public static bool TryParse(byte[] b, out StoryAdvanceRequest r)
        {
            r = default(StoryAdvanceRequest);
            if (b == null || b.Length < 8 || b[0] != Version || b[3] < (byte)StoryTriggerKind.ReadNote || b[3] > (byte)StoryTriggerKind.Heist) return false;
            int kl = b[4]; if (kl < 1 || kl > MaxKeyChars || 5 + kl >= b.Length) return false;
            int pl = b[5 + kl]; if (pl < 1 || pl > MaxPathChars || 6 + kl + pl != b.Length) return false;
            string k, p;
            if (!StoryState.TryText(b, 5, kl, false, out k) || !StoryState.TryText(b, 6 + kl, pl, true, out p)) return false;
            r = new StoryAdvanceRequest { FromIndex = b[1] | (b[2] << 8), Kind = (StoryTriggerKind)b[3], StageKey = k, Path = p };
            return true;
        }
        public override string ToString() { return "story " + FromIndex + " '" + StageKey + "' via " + Kind + " '" + Path + "'"; }
    }

    // Shared record "story" (Session scope, arg 0): version, index, last advance by (0 = host campaign / load, 1, 2), key.
    public sealed class StoryState
    {
        public const byte Version = 1;
        public int Index; public byte By; public string Key;

        public byte[] ToBytes()
        {
            var k = Encoding.ASCII.GetBytes(Key ?? "");
            var b = new byte[5 + k.Length];
            b[0] = Version; b[1] = (byte)(Index & 0xFF); b[2] = (byte)((Index >> 8) & 0xFF); b[3] = By; b[4] = (byte)k.Length;
            Buffer.BlockCopy(k, 0, b, 5, k.Length);
            return b;
        }

        public static bool TryParse(byte[] b, out StoryState s)
        {
            s = null;
            if (b == null || b.Length < 6 || b[0] != Version || b[3] > 2) return false;
            int kl = b[4]; string k;
            if (kl < 1 || kl > StoryAdvanceRequest.MaxKeyChars || 5 + kl != b.Length || !TryText(b, 5, kl, false, out k)) return false;
            s = new StoryState { Index = b[1] | (b[2] << 8), By = b[3], Key = k };
            return true;
        }

        // Printable ASCII; spaces only inside paths (scene object names contain spaces), never leading / trailing.
        internal static bool TryText(byte[] b, int o, int len, bool spaces, out string s)
        {
            s = null; var c = new char[len];
            for (int i = 0; i < len; i++)
            {
                byte x = b[o + i];
                if (x == 0x20 ? !spaces || i == 0 || i == len - 1 : x < 0x21 || x > 0x7E) return false;
                c[i] = (char)x;
            }
            s = new string(c); return true;
        }

        public bool SameAs(StoryState o) { return o != null && o.Index == Index && string.Equals(o.Key, Key, StringComparison.Ordinal); }
        public override string ToString() { return "story " + Index + " '" + Key + "'" + (By != 0 ? " (last advance by P" + By + ")" : ""); }
    }

    // Host plugin side: the host's own StoryManager.
    public interface IStoryHost
    {
        bool TryCurrent(out int index, out string key, out bool freeMode);   // false while the host scene loads / no story begun
        bool Advance(int expectedIndex);                                     // original StoryManager.AdvanceStory() on the host, once
    }

    public static class StoryRules
    {
        // StoryScript flags cleared on Player 2's PC for its presentation-only InitiateStory (restored right after).
        // advance_if_home / advance_if_jail: InitiateStory IL_0053 / IL_0091 story++ from Player 2's location would run ahead of
        // the host (whose location decides, original); police_chase_on_start IL_01d9 and first_mission IL_023f are actor effects
        // of the host's campaign step (chase / teleport of player + main car); deduct_debt IL_0330 is money (host campaign).
        public static readonly string[] ClientStrippedFlags = { "advance_if_home", "advance_if_jail", "police_chase_on_start", "first_mission", "deduct_debt" };

        // Host decision for one Player-2 story trigger. Exactly once: only from the host's live index and stage key.
        public static ProposalCode Decide(bool hostReady, bool freeMode, int hostIndex, string hostKey, StoryAdvanceRequest r, out string why)
        {
            why = null;
            if (!hostReady) { why = "host story not ready (scene loading)"; return ProposalCode.Busy; }
            var t = StoryTriggers.Find(r.StageKey, r.Kind, r.Path);
            if (t == null) { why = "trigger not listed for stage '" + r.StageKey + "'"; return ProposalCode.Invalid; }
            if (freeMode) { why = "free mode: AdvanceStory does nothing (original)"; return ProposalCode.Unchanged; }
            if (r.FromIndex != hostIndex) { why = "stale: host story is " + hostIndex + " '" + hostKey + "', request from " + r.FromIndex; return ProposalCode.Stale; }
            if (!string.Equals(hostKey, r.StageKey, StringComparison.Ordinal)) { why = "host stage '" + hostKey + "' is not '" + r.StageKey + "' (original condition false)"; return ProposalCode.Stale; }
            return ProposalCode.Accepted;
        }

        // 0.1.3: the original objective checked against the HOST's own knowledge. Busy = the evidence travels in another message and may
        // still arrive (the client repeats the same request); NotAuthorized = the player is not where the objective is.
        public static ProposalCode Verify(StoryTrigger t, StoryFacts f, out string why)
        {
            why = null;
            if (t == null) { why = "not listed"; return ProposalCode.Invalid; }
            if (t.Regions != null && Array.IndexOf(t.Regions, f.Region) < 0) { why = "Player 2 is in " + Regions.Name(f.Region) + ", not at the objective"; return ProposalCode.NotAuthorized; }
            if (t.Hours != null)
            {
                if (float.IsNaN(f.Hour)) { why = "region clock unknown"; return ProposalCode.Busy; }
                // the request travelled for a moment: the hour that has just ended (6 game minutes) still counts
                if (Array.IndexOf(t.Hours, HourOf(f.Hour)) < 0 && Array.IndexOf(t.Hours, HourOf(f.Hour - 0.1f)) < 0) { why = "region hour " + HourOf(f.Hour) + " is outside the objective's hours"; return ProposalCode.Invalid; }
            }
            if (t.Keys != null)
                foreach (var k in t.Keys)
                    if (f.Key == null || f.Key(k) < 1) { why = "campaign key '" + k + "' not set on the host yet"; return ProposalCode.Busy; }
            if (t.Items != null)
                foreach (var id in t.Items)
                    if (f.SeenItem == null || f.SeenItem(id) < t.Amount) { why = "item " + id + " x" + t.Amount + " was not seen in the shared inventory during this stage"; return ProposalCode.Busy; }
            if (t.Kind == StoryTriggerKind.PoliceEscape)
            {
                if (f.PursuitActive) { why = "Player 2's pursuit is still running"; return ProposalCode.Busy; }
                if (!f.PursuitSeen) { why = "no pursuit of Player 2 seen in this stage"; return ProposalCode.Busy; }
            }
            return ProposalCode.Accepted;
        }
        static int HourOf(float h) { int i = (int)Math.Floor(h); return ((i % 24) + 24) % 24; }

        // Client: which host index to follow. Returns false when nothing is to do.
        public static bool ClientShouldFollow(int localIndex, bool localBegun, StoryState shared) { return localBegun && shared != null && shared.Index != localIndex; }
    }

    // W6B cooperative story phone call. Original (IL 1.27c, internal story notes section 6):
    //   StoryManager.InitiateStory: call_sequence.PhoneCall() (tryToCall = true) unless call_only_once and <key>_Call >= 1.
    //   StorySequence.Update: tryToCall -> (player free) SPrefs <key>_Call = 1; bypassCall ? (pickUp.Play, Beginn) : PhoneCall1
    //     (caller id, ringtone, vibrate, isCalling, PlayerScript.StartPhoneCall). isCalling + accept_call -> isCalling = false,
    //     pickUp.Play, Beginn (dialogue: speakSource clip, subtitles, nextSequence chain, end: GM.CheckStory), vibrate stop,
    //     PlayerScript.StopPhoneCall. cancel_phone -> ForceStop (personal: not shared).
    //   No campaign effect lives in the answer: <key>_Call is written when the ring starts (World key, host campaign); the
    //   dialogue and CheckStory are presentation on each PC. So the shared part is only "this stage's call was answered"
    //   (+ W6B.4 "its conversation is over", so a reconnect / reload never replays it).
    // Identity (W6B.4, verified 1.27c IL): GameManager.StorySequences is read only by StorySequence.SequenceBegin (ForceStop
    //   list) and does NOT contain the story call sequences (0.29.0 logs: index -1 for story15..18). StoryScript.call_sequence
    //   is nulled by InitiateStory IL_03c9..IL_03d0 once <key>_Call >= 1 (call_only_once), so a runtime reference is not
    //   stable either. A call is therefore: stage key (+ index) at ring time + FNV-1a hash of the StorySequence's scene
    //   hierarchy path (the same MainScene data on both PCs). Two stages that reuse one sequence object stay distinct (key).
    public sealed class StoryCallState
    {
        public const byte Version = 2;
        public const byte Answered = 1, Finished = 2;
        public string Key; public byte Stage; public uint Seq; public byte By; public byte Phase = Answered;   // By: 1 host, 2 Player 2 (who answered)

        public byte[] ToBytes()
        {
            var k = Encoding.ASCII.GetBytes(Key ?? "");
            var b = new byte[9 + k.Length];
            b[0] = Version; b[1] = Stage; b[2] = By; b[3] = Phase;
            b[4] = (byte)Seq; b[5] = (byte)(Seq >> 8); b[6] = (byte)(Seq >> 16); b[7] = (byte)(Seq >> 24);
            b[8] = (byte)k.Length; Buffer.BlockCopy(k, 0, b, 9, k.Length);
            return b;
        }

        public static bool TryParse(byte[] b, out StoryCallState s)
        {
            s = null;
            if (b == null || b.Length < 10 || b[0] != Version || b[2] < 1 || b[2] > 2 || b[3] < Answered || b[3] > Finished) return false;
            int kl = b[8]; string k;
            if (kl < 1 || kl > StoryAdvanceRequest.MaxKeyChars || 9 + kl != b.Length || !StoryState.TryText(b, 9, kl, false, out k)) return false;
            s = new StoryCallState { Stage = b[1], By = b[2], Phase = b[3], Seq = (uint)(b[4] | b[5] << 8 | b[6] << 16 | b[7] << 24), Key = k };
            return true;
        }

        public bool SameCall(StoryCallState o) { return o != null && o.Seq == Seq && string.Equals(o.Key, Key, StringComparison.Ordinal); }
        public string Id { get { return Key + "|" + Seq.ToString("X8"); } }
        public override string ToString() { return "call '" + Key + "' (" + Stage + ") sequence " + Seq.ToString("X8") + " " + (Phase == Finished ? "finished" : "answered") + " by P" + By; }
    }

    // None: nothing. AnswerRinging: original answer branch. AnswerWhenRung: original bypassCall branch at PhoneCall1.
    // Silence: the conversation is already over (seen only after it ended: late join / reconnect / reload) - the ring never
    // starts (PhoneCall1 skipped) or a ringing phone is put down with the original decline branch; no dialogue replay.
    public enum CallMirror : byte { None, AnswerRinging, AnswerWhenRung, Silence }

    public static class StoryCallRules
    {
        // FNV-1a 32 of the StorySequence's hierarchy path ("A/B/C").
        public static uint PathHash(string path)
        {
            uint h = 2166136261;
            if (path != null) for (int i = 0; i < path.Length; i++) { h ^= path[i]; h *= 16777619; }
            return h;
        }

        // Host decision for "this stage's call was answered / finished" (by either player). Exactly one committed answer per
        // call; Finished only advances the committed answer of the same call (or commits answered + finished at once).
        public static ProposalCode Decide(bool hostReady, bool freeMode, string hostKey, StoryCallState committed, StoryCallState req, out string why)
        {
            why = null;
            if (!hostReady) { why = "host story not ready"; return ProposalCode.Busy; }
            if (req == null || string.IsNullOrEmpty(req.Key) || req.Phase < StoryCallState.Answered || req.Phase > StoryCallState.Finished) { why = "malformed"; return ProposalCode.Invalid; }
            if (freeMode) { why = "free mode: no story calls"; return ProposalCode.Unchanged; }
            if (!string.Equals(hostKey, req.Key, StringComparison.Ordinal)) { why = "stale: host stage '" + hostKey + "', call of '" + req.Key + "'"; return ProposalCode.Stale; }
            if (committed != null && committed.SameCall(req))
            {
                if (req.Phase == StoryCallState.Finished && committed.Phase == StoryCallState.Answered) return ProposalCode.Accepted;
                why = committed.Phase == StoryCallState.Finished ? "already finished (answered by P" + committed.By + ")" : "already answered by P" + committed.By;
                return ProposalCode.Unchanged;
            }
            return ProposalCode.Accepted;
        }

        // The record the host commits for an accepted request: the first answerer stays the answerer.
        public static StoryCallState Merge(StoryCallState committed, StoryCallState req, byte slot)
        {
            var by = committed != null && committed.SameCall(req) ? committed.By : slot;
            return new StoryCallState { Key = req.Key, Stage = req.Stage, Seq = req.Seq, By = by, Phase = req.Phase };
        }

        // What this PC does with a committed call for its own ringing / pending sequence (identity seqHash, local stage key).
        // played: this PC already ran that call's dialogue (own answer or mirror). sawLive: this PC saw the call ANSWERED while
        // connected (then it still gets the dialogue when it becomes free, even if the conversation ended meanwhile).
        public static CallMirror Decide(StoryCallState committed, byte localSlot, string localKey, uint seqHash, bool isCalling, bool tryToCall, bool inConversation, bool played, bool sawLive)
        {
            if (committed == null || seqHash != committed.Seq || !string.Equals(committed.Key, localKey, StringComparison.Ordinal) || inConversation) return CallMirror.None;
            if (!isCalling && !tryToCall) return CallMirror.None;
            if (played || (committed.Phase == StoryCallState.Finished && !sawLive)) return CallMirror.Silence;   // no replay
            if (committed.By == localSlot) return CallMirror.None;   // own answer, not played here (cannot happen in practice): vanilla
            return isCalling ? CallMirror.AnswerRinging : CallMirror.AnswerWhenRung;
        }
    }
}
