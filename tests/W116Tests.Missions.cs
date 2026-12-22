// W11.6 stage 6: HellNeighbour jobs hidden on one PC after a shared level-up (103_mission_0, level 3).
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W116Tests
{
    static partial void RegisterMissions()
    {
        Run("H6.01 original: a job row switches itself off below the level / when done and no other code switches a row on", BoardIl);
        Run("H6.02 103 (level 3): hidden at level 2, offered after the shared level-up, accepted on both PCs, hidden when done; a refused accept returns to the offer", BoardRules);
        Run("H6.03 one accept per mission: the second player's accept is refused, no second reward for a done mission", BoardOnce);
        Run("H6.04 the page is checked at 1 Hz on both PCs on the original rows only; the computer tutorial is released when the other player finished story6", BoardGlue);
    }

    static void BoardIl()
    {
        var on = Il("Mission_UI_Object", "OnEnable"); Expect(on.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "required_level"), "level gate");
        var self = on.Where((x, k) => k + 1 < on.Count && x.OpCode == OpCodes.Call && ((MethodReference)x.Operand).Name == "get_gameObject" && on[k + 1].OpCode == OpCodes.Ldc_I4_0).Count(); Expect(self == 2, "row off twice (level, done): " + self);
        foreach (var t in T("Mission_UI_Object").Module.Types) foreach (var m in t.Methods.Where(x => x.HasBody && t.Name != "Mission_UI_Object"))
            Expect(!m.Body.Instructions.Any(i => i.Operand is TypeReference && ((TypeReference)i.Operand).Name == "Mission_UI_Object" || i.Operand is MethodReference && ((MethodReference)i.Operand).DeclaringType.Name == "Mission_UI_Object"), t.Name + "." + m.Name + " touches the rows");
    }

    static void BoardRules()
    {
        Expect(MissionBoardRules.Want(2, 3, 0) == MissionRow.Hidden && !MissionBoardRules.Differs(MissionRow.Hidden, false, false), "level 2");
        Expect(MissionBoardRules.Want(3, 3, 0) == MissionRow.Offer && MissionBoardRules.Differs(MissionRow.Offer, false, false), "level 3 arrives while the row is off");
        Expect(MissionBoardRules.Want(3, 3, 1) == MissionRow.Accepted && MissionBoardRules.Differs(MissionRow.Accepted, true, false) && !MissionBoardRules.Differs(MissionRow.Accepted, true, true), "accepted by the other player");
        Expect(MissionBoardRules.Want(9, 3, 2) == MissionRow.Hidden && MissionBoardRules.Differs(MissionRow.Hidden, true, true), "done");
        Expect(MissionBoardRules.Differs(MissionRow.Offer, true, true) && !MissionBoardRules.Differs(MissionRow.Offer, true, false), "refused accept");
    }

    static void BoardOnce()
    {
        string why; Expect(MissionBookRules.Accept(0, 3, 3, out why) == ProposalCode.Accepted && MissionBookRules.Accept(1, 3, 3, out why) == ProposalCode.Stale && MissionBookRules.Accept(2, 3, 3, out why) == ProposalCode.Stale, "accept once");
        var e = new MissionEntry { House = 103, Mission = 0, Key = 1 };
        Expect(MissionBookRules.Step(e, 0, 7, out why) == MissionStepResult.Completed && MissionBookRules.Step(e, 0, 7, out why) != MissionStepResult.Completed && MissionBookRules.Step(e, 0, 8, out why) != MissionStepResult.Completed, "completed once");
    }

    static void BoardGlue()
    {
        var b = Src("src", "Plugin", "MissionBoard.cs"); var m = Src("src", "Plugin", "MissionSync.cs");
        Expect(b.Contains("!c.gameObject.activeSelf) continue;") && !b.Contains("Instantiate"), "original rows only"); Expect(b.Contains("key == \"story6\") return;"), "tutorial kept during story6");
        int tick = m.IndexOf("_board.Tick(Ps())"), host = m.IndexOf("if (_host)", tick); Expect(tick > 0 && host > tick && m.Contains("_nextBoard = now + 1.0;"), "both PCs, 1 Hz"); Expect(m.Contains("_board.SceneChanged()"), "new scene");
    }
}
