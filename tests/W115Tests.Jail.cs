// W11.5 stages 6 + 7: cooperative jail story step (associate cell) and the jail recapture loop.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W115Tests
{
    static partial void RegisterJail()
    {
        Run("J6.01 original: ActivateAssociateJail.Update = cellDoor tag Door + !activatedHer + current story == storyName -> AdvanceStory + associate active; Lockpick unlock / shared lock state retag the door", AssociateIl);
        Run("J6.02 story23 associate trigger listed: Player 2's step proposes from story23, the host advances once (concurrent host advance -> Stale, other stage / kind refused)", AssociateTrigger);
        Run("J6.03 associate cell objects are shared world objects (no longer local), the story trigger context is installed", AssociateGlue);
        Run("J7.01 original: a jail guard (AI.isJailMan) ignores a player while GameManager.isInJailCell (JailCellTrigger: own sensor + closed door) - per PC", JailGuardIl);
        Run("J7.02 the target's own isInJailCell travels in the snapshot and is the guard's input in the remote context (0.1.1: the simulating PC's own flag -> immediate re-arrest loop)", JailCellFlag);
    }

    static void AssociateIl()
    {
        var u = Il("ActivateAssociateJail", "Update");
        Expect(LoadsString(u, "Door") && Calls(u, "StoryManager::AdvanceStory") && u.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "story_description"), "door tag + story gate -> AdvanceStory");
        Expect(Calls(u, "GameObject::SetActive") && u.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "codenameAI") && u.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "activatedHer"), "associate activated once per scene instance");
        var callers = new List<string>();
        foreach (var t in T("StoryManager").Module.Types) foreach (var m in t.Methods) if (m.HasBody && m.Body.Instructions.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).FullName.Contains("StoryManager::AdvanceStory"))) callers.Add(t.Name);
        Expect(callers.Contains("ActivateAssociateJail"), "ActivateAssociateJail is an original AdvanceStory caller");
        var bridge = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Plugin", "WorldObjectBridge.cs"));
        Expect(bridge.Contains("if (doors != null) foreach (var o in doors) { var d = o as Component; if (d != null) d.transform.tag = \"Door\"; }"), "the applied shared lock state retags the unlocked door 'Door' like Lockpick.DoorUnlock (the trigger fires on each PC)");
    }

    static void AssociateTrigger()
    {
        var t = StoryTriggers.Find("story23", StoryTriggerKind.AssociateJail, StoryTriggers.AssociateJailPath);
        Expect(t != null, "listed");
        Expect(StoryTriggers.Find("story24", StoryTriggerKind.AssociateJail, StoryTriggers.AssociateJailPath) == null && StoryTriggers.Find("story23", StoryTriggerKind.ReadNote, StoryTriggers.AssociateJailPath) == null, "only its stage and kind");
        var req = new StoryAdvanceRequest { FromIndex = 27, StageKey = "story23", Kind = StoryTriggerKind.AssociateJail, Path = StoryTriggers.Canonical(t) };
        StoryAdvanceRequest back;
        Expect(StoryAdvanceRequest.TryParse(req.ToBytes(), out back) && back.Kind == StoryTriggerKind.AssociateJail && back.FromIndex == 27, "codec accepts kind 3 (0.1.1 refused it)");
        var bad = req.ToBytes(); bad[3] = 17; Expect(!StoryAdvanceRequest.TryParse(bad, out back), "unknown kinds still refused");
        string why;
        Expect(StoryRules.Decide(true, false, 27, "story23", req, out why) == ProposalCode.Accepted, "host not in the Jail (still story23): Player 2 frees her -> the host advances once");
        Expect(StoryRules.Decide(true, false, 28, "story24", req, out why) == ProposalCode.Stale, "host's own copy already advanced (both in the Jail): exactly once");
        Expect(StoryRules.Decide(false, false, 27, "story23", req, out why) == ProposalCode.Busy, "host loading");
        var catalog = StoryCatalog.Steps.FirstOrDefault(s => s.Key == "story23");
        Expect(catalog != null && catalog.Index == 27, "story23 = index 27 (logs: 'story23' (27))");
    }

    static void AssociateGlue()
    {
        string root = RepoRoot();
        var census = File.ReadAllText(Path.Combine(root, "src", "Plugin", "WorldCensus.cs"));
        var story = File.ReadAllText(Path.Combine(root, "src", "Plugin", "StorySync.cs"));
        Expect(census.Contains("AddDoors(aDoor(c) as Component, doorT, _assoc, null)") && !census.Contains("AddDoors(aDoor(c) as Component, doorT, _personal, null)"), "associate cell door / bail no longer local (0.1.1: _personal -> no census id)");
        Expect(census.Contains("if (_assoc.Contains(d.GetInstanceID())) { _assocLocks++; _assocLock = lp; break; }") && !census.Contains("_personal.Add(lp.GetInstanceID())"), "its lock is shared too");
        Expect(census.Contains("cell.ExceptWith(_assoc);"), "still not part of the player cell (never re-imprisoned by an arrest)");
        Expect(story.Contains("\"AssocPre\"") && story.Contains("_ctxKind = StoryTriggerKind.AssociateJail; _ctxPath = StoryTriggers.AssociateJailPath;"), "trigger context of the original Update");
        Expect(ObjectStateRules.SharedRegionNames.Contains("story associate cell shared"), "documented");
    }

    static void JailGuardIl()
    {
        var seen = Il("AI", "Player_Is_Seen");
        Expect(seen.Take(12).Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "isJailMan") && seen.Take(12).Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "isInJailCell")
            && seen.Take(12).Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "sees_player"), "isJailMan && GM.isInJailCell -> sees_player = false, return");
        var upd = Il("AI", "Update");
        Expect(upd.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "isJailMan") && upd.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "isInJailCell"), "AI.Update reads the same pair");
        var cell = Il("JailCellTrigger", "Update");
        Expect(Calls(cell, "Sensor::get_DetectedObjects") && cell.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "isOpen") && cell.Count(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "isInJailCell") == 2, "own sensor + closed door (per PC: the remote avatar has no collider)");
        var writers = new List<string>();
        foreach (var t in T("GameManager").Module.Types) foreach (var m in t.Methods) if (m.HasBody && m.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "isInJailCell")) writers.Add(t.Name + "::" + m.Name);
        Expect(writers.Count == 1 && writers[0] == "JailCellTrigger::Update", "only writer: " + string.Join(",", writers.ToArray()));
    }

    static void JailCellFlag()
    {
        Expect(PlayerSnapshot.NoiseInJailCell == 4 && (PlayerSnapshot.NoiseInJailCell & (PlayerSnapshot.NoiseFootsteps | PlayerSnapshot.NoiseShoes)) == 0 && PlayerStateCodec.WireSize == 39, "spare bit, wire size unchanged");
        var s = new PlayerSnapshot { Slot = 1, Seq = 7, Flags = MoveFlags.Present, NoiseBits = PlayerSnapshot.NoiseInJailCell };
        var w = new NetDataWriter(); PlayerStateCodec.Write(w, s);
        var r = new NetDataReader(w.Data, 0, w.Length); r.GetByte(); PlayerSnapshot d;   // message type byte
        Expect(PlayerStateCodec.TryRead(r, out d) && (d.NoiseBits & PlayerSnapshot.NoiseInJailCell) != 0, "round trip");
        string root = RepoRoot();
        var sync = File.ReadAllText(Path.Combine(root, "src", "Plugin", "PlayerSync.cs"));
        var ctx = File.ReadAllText(Path.Combine(root, "src", "Plugin", "NerContext.cs"));
        Expect(sync.Contains("_inJailCell(gm)) s.NoiseBits |= PlayerSnapshot.NoiseInJailCell"), "sender: its own GameManager.isInJailCell");
        Expect(sync.Contains("v.InJailCell = (n.NoiseBits & PlayerSnapshot.NoiseInJailCell) != 0"), "receiver: teammate view");
        int enter = ctx.IndexOf("internal static bool Enter(", StringComparison.Ordinal), exit = ctx.IndexOf("internal static void Exit(", StringComparison.Ordinal);
        int a = enter > 0 ? ctx.IndexOf("_gmSetInCell(gm, tv.InJailCell)", enter, StringComparison.Ordinal) : -1;
        Expect(a > enter && a < exit, "remote context: the guard judges the TARGET's cell flag");
        Expect(ctx.IndexOf("_gmSetInCell(gm, _savInCell)", exit, StringComparison.Ordinal) > exit, "restored on exit (this PC's own player unchanged)");
        // the loop of the logs as a rule: P1 sits in the locked cell (its own flag true), P2 (simulating, outside) false
        bool hostFlag = true, simFlag = false;
        Func<bool, bool, bool> guardIgnores = (isJailMan, inCell) => isJailMan && inCell;   // Player_Is_Seen IL_0000..IL_0021
        Expect(!guardIgnores(true, simFlag), "0.1.1: the simulating PC's own flag -> P1 seen and tazed in its cell (LogOutput: Tazed 2 s after each SelectJail)");
        Expect(guardIgnores(true, hostFlag), "0.1.2: the target's own flag -> ignored in the closed cell, like single player");
        Expect(!guardIgnores(true, false), "a player outside the cell / with the door open is still a valid encounter (no invulnerability)");
    }
}
