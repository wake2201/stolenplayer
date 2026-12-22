// W11.6 stage 5: practice locks (LOCK TUTORIAL LVL1, tarcza_low) refused for Player 2 and used up after one success.
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W116Tests
{
    static partial void RegisterPractice()
    {
        Run("L5.01 original: a tutorial lock returns right after its story step, a tutorial window before any change: no world state to share", PracticeIl);
        Run("L5.02 practice objects: not blocked, not reserved, not committed on either PC; real story locks stay protected and the host still refuses their transactions", PracticeGlue);
        Run("L5.03 the two practice locks with a story step are listed triggers (story13, story20) and advance once", PracticeSteps);
    }

    static void PracticeIl()
    {
        foreach (var m in new[] { "UnlockWindow", "UnlockWindowNoAlarm", "BrokeWindow" }) { var w = Il("LockedWindow", m); Expect(((FieldReference)w.First(i => i.OpCode == OpCodes.Ldfld).Operand).Name == "isTutorial" && w.Take(6).Any(i => i.OpCode == OpCodes.Ret), "LockedWindow." + m); }
        var u = Il("Lockpick", "DoorUnlock"); int t = u.FindIndex(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "is_tutorial"), tag = u.FindIndex(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "set_tag");
        int adv = u.FindIndex(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "AdvanceStory"), ret = u.FindIndex(t, i => i.OpCode == OpCodes.Ret);
        Expect(adv >= 0 && adv < t && t < ret && ret < tag, "story step, tutorial return, then the first world change");
    }

    static void PracticeGlue()
    {
        var w = Src("src", "Plugin", "WorldObjectSync.cs");
        Expect(w.Contains("!_b.StoryCritical(kind, c) || _b.Practice(kind, c)) return false;"), "not blocked"); Expect(w.Contains("if (!Sharing || _b.Practice(kind, c)) return true;"), "not reserved");
        Expect(w.Contains("census == null || _b.Practice(ObjectKind.Lockpick, lp)) return;") && w.Contains("if (i._b.Practice(ObjectKind.LockedWindow, lw)) return true;"), "not committed");
        Expect(ObjectProtectionRules.Classify(ObjectKind.Lockpick, true, false, true, false, false) == ObjectProtection.Story && ObjectProtectionRules.RefusedForPlayer2(ObjectKind.Lockpick, ObjectProtection.Story, true), "story lock protected");
        Expect(ObjectProtectionRules.Classify(ObjectKind.Lockpick, true, true, false, false, false) == ObjectProtection.Story, "a transaction on a practice lock is still refused by the host");
    }

    static void PracticeSteps()
    {
        foreach (var x in new[] { new[] { "story13", "DOMY/Dom 102/Ogrodzenie/LOCK TUTORIAL LVL1" }, new[] { "story20", "LOCK LVL 2 TUTORIAL/Lock_export/tarcza_low" } })
        {
            var t = StoryTriggers.Find(x[0], StoryTriggerKind.PracticeLock, x[1]); Expect(t != null, x[0]);
            Campaign c; var wh = NewHost(out c, x[0], t.Regions != null ? t.Regions[0] : Madison);
            Expect(Send(wh, ++_pid, Req(t), 1) == ProposalCode.Accepted && Send(wh, ++_pid, Req(t), 2) == ProposalCode.Stale && c.Advances == 1, x[0] + " once");
        }
    }
}
