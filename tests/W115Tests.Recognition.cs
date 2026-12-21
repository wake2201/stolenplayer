// W11.5 stage 5: wanted posters / facial recognition for both players (src/Shared/Recognition.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W115Tests
{
    static partial void RegisterRecognition()
    {
        Run("R5.01 original: CheckRecognize (only from SidewalkAI.OnEnable) arms recognizePlayer from PS.recognized with Random.Range(0,10) > 6; Update clears it when PS.recognized is false; Location_Check / RemoveOnePoster / ski mask set PS.recognized", RecognitionIl);
        Run("R5.02 original alert arithmetic: CheckIfPoliceAlerted >= 3, SetAlert <= 4 -> +2, RemoveAlert -> 0 (RecognitionRules identical)", AlertArithmetic);
        Run("R5.03 per-player slots: the simulating player's recognition never arms / clears the other player's (0.1.1 host preference as negative control)", ArmSlots);
        Run("R5.04 shared alert: madison / hillville mirrored host-world keys; Player 2's original SetAlert / RemoveAlert run once on the host (replay, Player 1, wrong scope refused)", SharedAlert);
        Run("R5.05 plugin wiring: arm swap inside the remote context, re-roll per spawn, host runs the original on its Location_Manager, mirror hooks", RecognitionGlue);
    }

    static void RecognitionIl()
    {
        var chk = Il("SidewalkAI", "CheckRecognize");
        Expect(Calls(chk, "Random::Range") && chk.Any(i => i.OpCode == OpCodes.Ldc_I4_S && (sbyte)i.Operand == 10) && chk.Any(i => i.OpCode == OpCodes.Ldc_I4_6), "Random.Range(0, 10) > 6");
        Expect(chk.Count(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "recognized") == 2, "reads PS.recognized (arm / disarm)");
        var callers = new List<string>();
        foreach (var t in T("SidewalkAI").Module.Types) foreach (var m in t.Methods) if (m.HasBody && m.Body.Instructions.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).FullName.Contains("SidewalkAI::CheckRecognize"))) callers.Add(t.Name + "::" + m.Name);
        Expect(callers.Count == 1 && callers[0] == "SidewalkAI::OnEnable", "only OnEnable arms (no remote context there): " + string.Join(",", callers.ToArray()));
        var upd = Il("SidewalkAI", "Update");
        Expect(LoadsString(upd, "you_are_recognized") && Calls(upd, "PlayerScript::StartPoliceChase"), "recognition -> police chase + warning");
        bool reset = Enumerable.Range(0, upd.Count).Any(k => upd[k].OpCode == OpCodes.Ldfld && ((FieldReference)upd[k].Operand).Name == "recognizePlayer"
            && upd.Skip(k).Take(10).Any(i => i.OpCode == OpCodes.Ldfld && ((FieldReference)i.Operand).Name == "recognized")
            && upd.Skip(k).Take(10).Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "recognizePlayer"));
        Expect(reset, "Update: recognizePlayer && !PS.recognized -> false (per-player slot needed)");
        var loc = Il("Location_Check", "OnEnable");
        Expect(Calls(loc, "Location_Manager::CheckIfPoliceAlerted") && loc.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "recognized") && loc.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "skimask_itemID"), "posters set the local recognized flag (ski mask skips)");
        var rp = Il("GameManager", "RemoveOnePoster");
        Expect(Calls(rp, "Location_Manager::RemoveAlert") && rp.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "recognized"), "last poster removes the alert and the recognition");
        var setCallers = new List<string>();
        foreach (var t in T("Police_Manager").Module.Types) foreach (var m in t.Methods) if (m.HasBody && m.Body.Instructions.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).FullName.Contains("Location_Manager::SetAlert"))) setCallers.Add(t.Name + "::" + m.Name);
        Expect(setCallers.Contains("Police_Manager::Activate_Chase") && setCallers.Contains("Police_Manager::SpawnNewPoliceCar"), "SetAlert from the chase of THIS PC's player: " + string.Join(",", setCallers.ToArray()));
    }

    static void AlertArithmetic()
    {
        var chk = Il("Location_Manager", "CheckIfPoliceAlerted");
        Expect(Calls(chk, "SPrefs::GetInt") && chk.Any(i => i.OpCode == OpCodes.Ldc_I4_3), "value >= 3");
        var set = Il("Location_Manager", "SetAlert");
        Expect(set.Any(i => i.OpCode == OpCodes.Ldc_I4_4) && set.Any(i => i.OpCode == OpCodes.Ldc_I4_2) && Calls(set, "SPrefs::SetInt"), "<= 4 -> +2");
        var rem = Il("Location_Manager", "RemoveAlert");
        Expect(rem.Any(i => i.OpCode == OpCodes.Ldc_I4_0) && Calls(rem, "SPrefs::SetInt"), "-> 0");
        Expect(!RecognitionRules.Alerted(2) && RecognitionRules.Alerted(3), "threshold");
        Expect(RecognitionRules.AfterSet(0) == 2 && RecognitionRules.AfterSet(2) == 4 && RecognitionRules.AfterSet(4) == 6 && RecognitionRules.AfterSet(6) == 6, "set steps / cap");
        Expect(RecognitionRules.AfterRemove(6) == 0 && RecognitionRules.AfterRemove(0) == 0, "remove");
        Expect(RecognitionRules.ClearsRecognition(4, 0) && !RecognitionRules.ClearsRecognition(2, 0) && !RecognitionRules.ClearsRecognition(0, 2), "only an ended alert clears");
        Expect(RecognitionRules.IndexOf("madison") == 0 && RecognitionRules.IndexOf("hillville") == 1 && RecognitionRules.IndexOf("x") == -1, "GameManager.location_scripts order (scene file: madison 2 posters, hillville 3)");
    }

    static void ArmSlots()
    {
        // negative control: the 0.1.1 single field armed from the simulating player only
        bool field = false; bool hostRecognized = false, p2Recognized = true;
        field = new Random(1).Next(10) > 6 && hostRecognized;   // OnEnable on the host
        Expect(!field, "0.1.1: host not recognized -> the pedestrian can never recognize Player 2 (whatever Player 2's posters say)");

        var a = new RecognitionArm(); const int ped = 42;
        // host player recognized + armed by the original OnEnable; Player 2 is engaged next
        bool remote;
        Expect(a.Enter(ped, true, out remote) && !remote, "first remote context: roll requested, field preset to false (the host's armed state never leaks)");
        bool rolled = p2Recognized;   // the original CheckRecognize inside the context armed it (roll succeeded)
        Expect(a.Exit(ped, rolled) == true, "leaving restores the host player's own slot");
        Expect(!a.Enter(ped, true, out remote) && remote, "Player 2's armed slot persists across frames");
        // Player 2 puts on the ski mask: its context's Update clears its own slot only
        Expect(a.Exit(ped, false) == true && a.RemoteOf(ped, out remote) && !remote, "Player 2's reset stays in Player 2's slot; the host player's stays armed");
        // the host player is not recognized but Player 2 is: Player 2 can still be armed (no host preference)
        var b = new RecognitionArm();
        Expect(b.Enter(7, false, out remote), "roll for Player 2 although the host player is not recognized");
        Expect(b.Exit(7, true) == false && b.RemoteOf(7, out remote) && remote, "Player 2 armed, host slot untouched (false)");
        b.Spawned(7);
        Expect(!b.RemoteOf(7, out remote) && b.Enter(7, false, out remote), "a new pedestrian life (OnEnable) rolls again");
        Expect(b.Exit(8, true) == true, "a mismatched exit never writes another pedestrian's slot");
    }

    static void SharedAlert()
    {
        foreach (var k in new[] { "madison", "hillville" })
        {
            var f = KeyPolicy.Classify(k);
            Expect(f != null && f.Mirrored && f.Owner == KeyOwner.HostWorld && KeyPolicy.MirroredFamily(k) != 0, k + ": mirrored host-world key (0.1.1: unclassified, never mirrored)");
        }
        Expect(KeyPolicy.MirroredFamily("madisonX") == 0 && KeyPolicy.MirroredFamily("MadisonPoint") == 0, "exact keys only (MadisonPoint stays instance-local)");
        var r = new LocAlertRequest { Location = 0, Op = RecognitionRules.OpSet, Nonce = 5 };
        LocAlertRequest back;
        Expect(LocAlertRequest.TryDecode(r.Encode(), out back) && back.Location == 0 && back.Op == RecognitionRules.OpSet && back.Nonce == 5, "codec");
        Expect(!LocAlertRequest.TryDecode(new LocAlertRequest { Location = 2, Op = 1, Nonce = 1 }.Encode(), out back) && !LocAlertRequest.TryDecode(new LocAlertRequest { Location = 0, Op = 3, Nonce = 1 }.Encode(), out back)
            && !LocAlertRequest.TryDecode(new LocAlertRequest { Location = 0, Op = 1, Nonce = 0 }.Encode(), out back), "bounds");
        var wh = new WorldHost(9); int calls = 0;
        wh.LocAlertHook = (slot, q) => { calls++; return ProposalCode.Accepted; };
        Func<byte, int, LocAlertRequest, ProposalCode> send = (slot, arg, q) =>
        {
            uint rev; int sr; float sh;
            return wh.HandleProposal("c", slot, (uint)(1000 + calls * 10 + q.Nonce + slot * 100), new StateEntry { Scope = StateScope.Session, ScopeArg = arg, Key = WorldKeys.LocAlert, Value = q.Encode() }, 1, out rev, out sr, out sh);
        };
        Expect(send(2, 2, r) == ProposalCode.Accepted && calls == 1, "Player 2's SetAlert runs once on the host");
        Expect(send(2, 2, r) == ProposalCode.Unchanged && calls == 1, "retransmission: no second +2");
        Expect(send(2, 2, new LocAlertRequest { Location = 0, Op = RecognitionRules.OpRemove, Nonce = 6 }) == ProposalCode.Accepted && calls == 2, "its RemoveAlert");
        Expect(send(2, 1, new LocAlertRequest { Location = 0, Op = 1, Nonce = 7 }) == ProposalCode.NotAuthorized && calls == 2, "scope arg must be the sender");
        var p1 = send(1, 1, new LocAlertRequest { Location = 0, Op = 1, Nonce = 8 });
        Expect(p1 != ProposalCode.Accepted && calls == 2, "Player 1's own original runs on the host directly, never as a proposal (" + p1 + ")");
    }

    static void RecognitionGlue()
    {
        string root = RepoRoot();
        var ped = File.ReadAllText(Path.Combine(root, "src", "Plugin", "NerPedestrians.cs"));
        var rs = File.ReadAllText(Path.Combine(root, "src", "Plugin", "RecognitionSync.cs"));
        var mir = File.ReadAllText(Path.Combine(root, "src", "Plugin", "WorldKeyMirror.cs"));
        var pl = File.ReadAllText(Path.Combine(root, "src", "Plugin", "Plugin.cs"));
        Expect(ped.Contains("__state = s._actors.UpdateEnter(e);\r\n            if (__state) ArmEnter(__instance);") || ped.Contains("__state = s._actors.UpdateEnter(e);\n            if (__state) ArmEnter(__instance);"), "arm swap right after entering the remote context");
        int fin = ped.IndexOf("static void UpdateFinalizer(object __instance, bool __state)", StringComparison.Ordinal);
        Expect(fin > 0 && ped.IndexOf("ArmExit(__instance);", fin, StringComparison.Ordinal) < ped.IndexOf("UpdateExit();", fin, StringComparison.Ordinal), "slot written back before the context is left");
        Expect(ped.Contains("\"EnablePostfix\"") && ped.Contains("_setRecog(o, false); _checkRecog(o);"), "original CheckRecognize rolls the remote slot (clean preset), re-roll per spawn");
        Expect(rs.Contains("world.Host.LocAlertHook = HostApply") && rs.Contains("(r.Op == RecognitionRules.OpSet ? _setAlert : _removeAlert).Invoke(lm, null)"), "host runs the original on its own Location_Manager");
        Expect(rs.Contains("\"ClientSetPost\"") && rs.Contains("\"ClientRemovePost\"") && rs.Contains("world.ProposalResultHook20 = OnResult"), "client proposes its original calls and claims the results");
        Expect(mir.Contains("Hook(\"Location_Manager\", \"SetAlert\", \"AlertPostfix\")") && mir.Contains("Hook(\"Location_Manager\", \"RemoveAlert\", \"AlertPostfix\")"), "host writer hooks");
        Expect(pl.Contains("new RecognitionSync(node, log, _world)") && pl.Contains("_recog.Update()"), "registered");
    }
}
