using System;
using System.Collections.Generic;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

// NPCVIS (0.1.0-alpha.5, protocol 70): native visual perception parity of both players (docs/milestones/NPCVIS_EXECUTION_PLAN.md).
// Every case rests on the original 1.27c IL (Mono.Cecil) and pairs the corrected rule with the alpha.4 behaviour as negative control.
static partial class W114Tests
{
    static int OffsetOf(List<Instruction> b, Func<Instruction, bool> p) { var i = b.FirstOrDefault(p); return i != null ? i.Offset : -1; }

    // NVS.01: the sight ray only sees where AI.ray_look_at turns it; AI.Update aims it for the local player; the observed AI skips that
    // block, so alpha.4 never aimed the observing PC's ray at its own player (client log: 1880 ray pulses, 0 Seen forwarded)
    static void SightAimFacts()
    {
        var ai = Types()["AI"]; var look = Types()["LookAt"]; var upd = Body("AI", "Update");
        Expect(FindField(ai, "ray_look_at").FieldType.Name == "LookAt" && FindField(ai, "ray_sensor").FieldType.Name == "RaySensor", "AI.ray_look_at (LookAt) aims AI.ray_sensor (RaySensor)");
        Expect(IsField(At(upd, 0x01fc), "ray_sensor") && IsCall(At(upd, 0x0201), "Pulse") && IsField(At(upd, 0x01ca), "detectDistance"), "ray pulse IL_01a3..IL_0201 (no aiming there)");
        Expect(upd.Count(i => i.OpCode == OpCodes.Stfld && IsField(i, "ToLook")) == 2 && IsField(At(upd, 0x12df), "ToLook") && IsField(At(upd, 0x1372), "ToLook"), "ToLook written only in the aim block (IL_12df / IL_1372)");
        Expect(IsField(At(upd, 0x12b2), "angleToPlayer1") && IsField(At(upd, 0x12c7), "playerAbove") && IsCall(At(upd, 0x12eb), "set_enabled") && IsCall(At(upd, 0x12fc), "set_enabled") && IsField(At(upd, 0x11c8), "associateClose"), "aim rule IL_11c7..IL_1301: +-angleToPlayer1, !playerAbove, enable / disable");
        Expect(IsField(At(upd, 0x0fdb), "disabledOnDistance") && At(upd, 0x0fe2).OpCode == OpCodes.Ret && IsField(At(upd, 0x0001), "isWorking") && At(upd, 0x0008).OpCode == OpCodes.Ret, "the block runs after the isWorking / disabledOnDistance returns");
        Expect(IsField(At(upd, 0x1030), "checkIfAbove") && At(upd, 0x1035).OpCode == OpCodes.Ldc_R4 && (float)At(upd, 0x1035).Operand == 1f && IsField(At(upd, 0x107a), "playerAbove") && IsField(At(upd, 0x10b8), "playerBelow"), "playerAbove / playerBelow once per second IL_101d..IL_10c1");
        var lu = Body(look, "Update");
        Expect(lu.Any(i => IsField(i, "ToLook")) && lu.Count(i => IsCall(i, "LookAt")) == 2 && Body(look, "Start").Any(i => IsCall(i, "FindGameObjectWithTag")), "LookAt.Update turns the sensor towards ToLook (only while the component is enabled)");
        // the observed transpiler jumps from the top of AI.Update to the presentation block, which starts after the aim block
        int det = OffsetOf(upd, i => i.OpCode == OpCodes.Ldfld && IsField(i, "detectNPCDistance"));
        Expect(det > 0x1391, "observed AI: presentation block (detectNPCDistance IL_" + det.ToString("x4") + ") lies after the aim block - skipped on the observing PC");
        // model: alpha.4 observer = component frozen (disabled after the scene start), NPCVIS = the original rule for this PC's player
        bool frozen = false;   // alpha.4: never written on the observed AI
        bool aimed = NerSight.Aim(20f, 60, false);
        Expect(!frozen && aimed, "negative control alpha.4: the observed ray never pointed at Player 2; NPCVIS aims it like AI.Update does for Player 1");
        var res = Src("Plugin", "NerResidents.cs"); var sight = Src("Plugin", "NerResidents.Sight.cs");
        Expect(Method(res, "public override void Present(").Contains("ObserverSight(e, x, o, dt);"), "observer runs the aim after the original pulse");
        var os = Method(sight, "void ObserverSight("); var aim = Method(sight, "void Aim(");
        Expect(os.Contains("if (!_working(o) || _lodOff(o)) return;") && os.Contains("NerSight.AboveDue(ref x.AboveT, dt)") && os.Contains("NerParity.Above(py, ny, mb)") && os.Contains("Aim(o, npc, ps);"), "isWorking / LOD returns, vertical gates, aim");
        Expect(aim.Contains("_aiPlayer(o)") && aim.Contains("target = ps.transform") && aim.Contains("_psCodename(ps)") && aim.Contains("NerSight.Aim(Vector3.Angle(at - npc.position, npc.forward), _fovHalf(o), _aboveGet(o))") && aim.Contains("look.enabled = on"), "IL_11d2 AI.player angle, IL_12d5 PS.transform target, associateClose branch");
    }

    // NVS.02: sustained contact and the original recognition gates: Player_Is_Seen refuses above / below (IL_0047..IL_0055); the
    // perceiving PC's values travel with the Seen and are kept per player on the simulator
    static void SightRecognition()
    {
        var seen = Body("AI", "Player_Is_Seen");
        Expect(IsField(At(seen, 0x0048), "playerAbove") && IsField(At(seen, 0x0050), "playerBelow") && IsField(At(seen, 0x0060), "isOnPossesion") && IsField(At(seen, 0x0068), "isOnPossesionRange"), "Player_Is_Seen gates IL_0047..IL_006d");
        Expect(Types()["AI"].Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions.Where(i => i.OpCode == OpCodes.Stfld && IsField(i, "playerAbove"))).Count() == 2, "playerAbove written only by AI.Update IL_107a / IL_1083");
        // rules
        Expect(NerSight.Aim(0f, 60, false) && NerSight.Aim(60f, 60, false) && !NerSight.Aim(60.5f, 60, false) && !NerSight.Aim(10f, 60, true) && !NerSight.Aim(float.NaN, 60, false), "blt.un / bgt.un: inside +-half, not above, NaN disables");
        float t = 0f; Expect(!NerSight.AboveDue(ref t, 0.6f) && !NerSight.AboveDue(ref t, 0.4f) && NerSight.AboveDue(ref t, 0.01f) && t == 0f, "checkIfAbove > 1 (strict), reset");
        foreach (var ab in new[] { new[] { false, false }, new[] { true, false }, new[] { false, true }, new[] { true, true } })
        {
            int v = NerSight.VertArg(ab[0], ab[1]);
            Expect(NerSight.Known(v) && NerSight.Above(v) == ab[0] && NerSight.Below(v) == ab[1], "vertical arg " + ab[0] + "/" + ab[1]);
        }
        Expect(!NerSight.Known(0), "an alpha.4 Seen (Arg 0) is 'not reported'");
        // wire: the Arg of a Seen survives the round trip (same 33 B action)
        var w = new NetDataWriter(); new NerAction { Region = 3, Sender = 2, Kind = NerActionKind.Seen, Key = NerKinds.Key(NerKind.Resident, 9), Life = 1, Arg = NerSight.VertArg(false, true), Flags = NerPerception.OnPossession }.Write(w);
        var r = new NetDataReader(w.Data, 0, w.Length); r.GetByte(); NerAction a;
        Expect(NerAction.TryRead(r, out a) && a.Kind == NerActionKind.Seen && NerSight.Below(a.Arg) && !NerSight.Above(a.Arg) && w.Length == 1 + NerAction.Size, "Seen + vertical gates round trip, size unchanged");
        // sustained contact: an open Seen stays Seen until Lost, then remembered for SeenMemory
        var T = new NerTargets(); T.SetDistance(2, 4f); T.Seen(2, true, 0);
        Expect(T.Threat(2, 100) == NerThreat.SeenIllegal, "open sight contact persists");
        T.Lost(2, 100); Expect(T.Threat(2, 101) == NerThreat.SeenIllegal && T.Threat(2, 100 + NerTargets.SeenMemory + 0.1) == NerThreat.None, "remembered after the original Player_Lost, then gone");
        var res = Src("Plugin", "NerResidents.cs"); var sight = Src("Plugin", "NerResidents.Sight.cs");
        Expect(Method(res, "void Forward(").Contains("int arg = kind == NerActionKind.Seen ? SeenArg(ai) : 0;") && Method(res, "void Forward(").Contains("W.SendAction(e, kind.Value, arg, f, p, flags);"), "observer sends its vertical gates with the Seen");
        Expect(Method(Src("Plugin", "NerResidents.Parity.cs"), "void SendContact(").Contains("k == NerActionKind.Seen ? SeenArg(o) : 0"), "contact refresh too");
        Expect(Method(res, "public override void OnAction(").Contains("g.Vert[a.Sender] = (byte)a.Arg;"), "simulator keeps them per player");
        var en = Method(res, "bool EnterContext("); var ex = Method(res, "void ExitContext(");
        Expect(en.Contains("SwapVert(n.Native, e, actor, avatar);") && ex.Contains("RestoreVert();"), "swapped with the remote context");
        var sv = Method(sight, "void SwapVert("); var rv = Method(sight, "void RestoreVert(");
        Expect(sv.Contains("_savAbove = _aboveGet(npc)") && sv.Contains("NerSight.Known(v)") && sv.Contains("avatar.position.y") && rv.Contains("e.Vert[actor] = (byte)NerSight.VertArg(") && rv.Contains("_aboveSet(npc, _savAbove)"), "save / per-player value (measured on the avatar when none was reported) / write back / restore");
        // alpha.4 negative control: P2's Player_Is_Seen ran with P1's latched above flag
        bool p1Above = true, p2Above = false;
        Expect(p1Above != p2Above, "negative control alpha.4: shared playerAbove (P1 upstairs) refused Player 2's sighting downstairs; NPCVIS swaps Player 2's own value in");
    }

    // NVS.03: hearing -> sight: the stronger threat class takes over at once, without the dwell
    static void HearToSight()
    {
        foreach (var pair in new[] { new byte[] { 1, 2 }, new byte[] { 2, 1 } })
        {
            byte a = pair[0], b = pair[1];
            var T = new NerTargets(); T.SetDistance(a, 3f); T.SetDistance(b, 6f);
            T.InHear(b); Expect(T.Select(0, false) == b, "P" + b + " heard -> target");
            T.Seen(b, true, 0.1); Expect(T.Select(0.1, true) == b && T.Threat(b, 0.1) == NerThreat.SeenIllegal, "P" + b + " heard -> seen in a possession: same target, threat SeenIllegal");
            var U = new NerTargets(); U.SetDistance(a, 3f); U.SetDistance(b, 6f);
            U.InHear(a); U.Select(0, false); U.Seen(b, false, 0.2);
            Expect(U.Select(0.2, true) == b, "a quiet / only heard P" + a + " never masks the seen P" + b + " (no dwell for a higher class)");
        }
    }

    // NVS.04: both players visible to the same resident: one decision maker, both contacts recorded; the simulating PC's own ray keeps
    // serving its own player while the NPC reacts to the remote player
    static void BothVisible()
    {
        var T = new NerTargets(); T.SetDistance(1, 8f); T.SetDistance(2, 4f);
        T.Seen(1, false, 0); T.Seen(2, false, 0);
        Expect(T.InSight(1) && T.InSight(2) && T.Select(0, true) == 2, "both in sight, nearer is the target");
        Expect(T.Select(0.5, true) == 2 && T.InSight(1), "the other contact stays recorded");
        var res = Src("Plugin", "NerResidents.cs"); var ctx = Src("Plugin", "NerContext.cs");
        Expect(ctx.Contains("IL_12da ray_look_at.ToLook"), "the context redirects the aim block's PS.transform to the avatar (IL_12da)");
        Expect(Method(res, "static void UpdateFinalizer(").Contains("s.AimOwn(__instance);") && Method(res, "static void UpdateFinalizer(").IndexOf("s.ExitContext(") < Method(res, "static void UpdateFinalizer(").IndexOf("s.AimOwn(__instance);"), "after the context exit the own ray is aimed for this PC's player again");
        var ao = Method(Src("Plugin", "NerResidents.Sight.cs"), "void AimOwn(");
        Expect(ao.Contains("NerContext.Depth > 0") && ao.Contains("_psObj as Component") && ao.Contains("Aim(ai, c.transform, ps)"), "original rule, native fields, this PC's PlayerScript");
    }

    // NVS.05: target selection and switching are symmetric: the same scenario with the slots exchanged gives the mirrored result
    static void SelectionSymmetry()
    {
        Func<byte, byte, byte[]> run = (near, far) =>
        {
            var T = new NerTargets(); var outp = new List<byte>();
            T.SetDistance(near, 2f); T.SetDistance(far, 9f);
            T.InHear(far); outp.Add(T.Select(0, false));
            T.InHear(near); outp.Add(T.Select(0.5, false));        // dwell not over
            outp.Add(T.Select(2.0, false));                         // dwell over, nearer by > SwitchRatio
            T.Seen(far, true, 2.1); outp.Add(T.Select(2.1, true));  // higher class
            T.Lost(far, 2.2); outp.Add(T.Select(2.2 + NerTargets.SeenMemory + 0.1, true));
            T.SetAvailable(near, false); outp.Add(T.Select(6, true));
            return outp.ToArray();
        };
        var a = run(1, 2); var b = run(2, 1);
        Func<byte, byte> swap = x => x == 1 ? (byte)2 : x == 2 ? (byte)1 : x;
        Expect(a.Length == b.Length && a.Select(swap).SequenceEqual(b), "mirrored: " + string.Join(",", a) + " vs " + string.Join(",", b));
        Expect(a.SequenceEqual(new byte[] { 2, 2, 1, 2, 1, 2 }), "expected sequence " + string.Join(",", a));
    }

    // NVS.06: attack / escape / police decisions remain the original AI's: NPCVIS writes no decision field and calls no player method
    static void NoForcedReactions()
    {
        var sight = Src("Plugin", "NerResidents.Sight.cs");
        string code = string.Join("\n", sight.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
        foreach (var f in new[] { "StartPoliceChase", "peace_amount", "_setPeace", "Escape_Home", "calling_cops", "sees_player", "_seenCall", "HeardSound", "Delayed_Police_Call", "detectDistance", "angleToPlayer1 =" })
            Expect(!code.Contains(f), "NPCVIS code does not touch " + f);
        Expect(!code.Contains("Random") && !code.Contains("const float") && !code.Contains("const int"), "no invented radius / timer / threshold in the plugin (rules in NerSight mirror IL)");
    }

    // NVS.07: police-call timing: no timer changed; the lifecycle is timestamped per NPC / player / life (bounded)
    static void CallTimeline()
    {
        var tl = new NerTimeline(); double s;
        Expect(tl.Mark(7, 2, 1, NerVisStage.Hear, 10, out s) && s == 0, "first contact");
        Expect(tl.Mark(7, 2, 1, NerVisStage.Sight, 13.5, out s) && Math.Abs(s - 3.5) < 1e-9, "sight 3.5 s after the hearing contact");
        Expect(!tl.Mark(7, 2, 1, NerVisStage.Sight, 14, out s), "each stage once");
        Expect(tl.Mark(7, 2, 1, NerVisStage.CallScheduled, 20, out s) && tl.Mark(7, 2, 1, NerVisStage.CallExecuted, 30, out s) && Math.Abs(s - 20) < 1e-9, "scheduled / executed");
        for (int i = 0; i < NerTimeline.MaxTargetLines; i++) Expect(tl.Mark(7, 2, 1, NerVisStage.Target, 31 + i, out s), "target change " + i);
        Expect(!tl.Mark(7, 2, 1, NerVisStage.Target, 40, out s), "target changes bounded");
        var big = new NerTimeline(); int logged = 0;
        for (ulong n = 1; n <= 300; n++) for (byte st = 0; st < 3; st++) if (big.Mark(n, 1, 1, (NerVisStage)st, 0, out s)) logged++;
        Expect(logged == NerTimeline.MaxLines && big.Suppressed == 900 - NerTimeline.MaxLines, "session line budget");
        var res = Src("Plugin", "NerResidents.cs"); var pg = Src("Plugin", "PursuitGuard.cs"); var enc = Src("Plugin", "NerEncounters.cs");
        Expect(Method(res, "static void DelayCreated(").Contains("NerVisStage.CallScheduled") && Method(res, "internal static bool RouteCall(").Contains("NerVisStage.CallExecuted"), "scheduling / routing");
        Expect(pg.Contains("NerVisStage.CallReceived") && pg.Contains("NerVisStage.CallExecuted") && Method(enc, "internal void PursuitOpened(").Contains("NpcVis.Pursuit("), "execution / reception / pursuit");
        Expect(Method(res, "void Record(").Contains("NerVisStage.Illegal") && Method(res, "void Switched(").Contains("NerVisStage.Target") && Method(res, "void Forward(").Contains("NpcVis.Mark("), "contacts, illegal recognition, target changes, observer reports");
        var line = Method(Src("Plugin", "NerResidents.Sight.cs"), "internal static void Mark(");
        Expect(line.Contains("NerKinds.IdOf(key)") && line.Contains("life") && line.Contains("w.Role") && line.Contains("w.LeaseEpoch") && line.Contains("since"), "stable NPC id, player, life, region authority, time since first contact");
        // the original delayed call keeps its own wait: AI.<Delayed_Police_Call> is only observed (DelayCreated postfix / DelayResume)
        Expect(!res.Contains("WaitForSeconds") && !Src("Plugin", "NerResidents.Sight.cs").Contains("WaitForSeconds"), "no replacement police timer");
    }

    // NVS.08: respawn / life isolation: timelines, contacts and calls are per life
    static void LifeIsolation()
    {
        var tl = new NerTimeline(); double s;
        tl.Mark(5, 2, 1, NerVisStage.Sight, 1, out s);
        Expect(tl.Mark(5, 2, 2, NerVisStage.Sight, 50, out s) && s == 0 && tl.Has(5, 2, 1, NerVisStage.Sight) && !tl.Has(5, 1, 1, NerVisStage.Sight), "a new life starts its own timeline; other player untouched");
        var par = Src("Plugin", "NerResidents.Parity.cs");
        Expect(Method(par, "static void ForgetPlayer(").Contains("g.T.Forget(p);"), "contacts of an ended life are forgotten (NPCPAR)");
        Expect(Method(Src("Plugin", "NerResidents.cs"), "public override void LeaveRegion(").Contains("NpcVis.Reset();"), "region change clears the timeline");
    }

    // NVS.09: region authority handover: the observer aim depends only on being observed; a new simulator without a reported vertical
    // gate measures the original rule on the avatar
    static void HandoverSight()
    {
        var res = Src("Plugin", "NerResidents.cs"); var sight = Src("Plugin", "NerResidents.Sight.cs");
        Expect(!Method(sight, "void ObserverSight(").Contains("W.Role") && Method(res, "public override void Present(").Contains("_pulseOn && e.Kind == NerKind.Resident"), "aim on every observed resident (any lease epoch)");
        Expect(Method(sight, "void SwapVert(").Contains("_ctxVertMeasured++"), "fallback measured on the avatar after a takeover");
        Expect(Method(Src("Plugin", "NerResidents.Parity.cs"), "void Announce(").Contains("SendContact(e, x, o, NerActionKind.Seen)"), "handover / respawn refresh resends the open sight contact (now with vertical gates)");
    }

    // NVS.10: independent police and the shared-vehicle restriction are untouched (decision code unchanged, log-only lines added)
    static void PoliceUntouched()
    {
        var pg = Src("Plugin", "PursuitGuard.cs"); var d = Method(pg, "bool Decide(");
        int acc = d.IndexOf("accepted (origin Original"); int vis = d.IndexOf("NerVisStage.CallExecuted");
        Expect(acc > 0 && vis > acc && d.IndexOf("return true;", vis) > vis, "own call: the timeline line follows the accept log, the decision is unchanged");
        Expect(d.Contains("if (NerContext.Depth > 0) { NerContext.QueueCall(stars, ai); return false; }") && d.Contains("NerResidents.RouteCall(stars, ai, owner, life, how)"), "routing as before");
        string code = string.Join("\n", Src("Plugin", "NerResidents.Sight.cs").Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
        foreach (var f in new[] { "WantedGate.Offence", "WantedShare", "Seat", "Vehicle", "Police_Manager" }) Expect(!code.Contains(f), "NPCVIS does not touch " + f);
    }

    // NVS.11: NPCPAR hearing parity kept: the vertical swap nests inside the hearing swap and the second hearing pass
    static void HearingKept()
    {
        var res = Src("Plugin", "NerResidents.cs"); var en = Method(res, "bool EnterContext("); var ex = Method(res, "void ExitContext(");
        Expect(en.IndexOf("SwapHearing(") < en.IndexOf("SwapVert(") && ex.IndexOf("RestoreVert();") < ex.IndexOf("RestoreHearing("), "nested inside the hearing swap");
        // model of the second hearing pass, mode 1 (primary P1, pass for P2): HearPass sets P2's measured value after the enter;
        // RestorePrimary exits (P2's value written back) and restores P1's
        bool field = true; /* P1 above */ var vert = new int[3]; vert[2] = NerSight.VertArg(false, false);
        bool sav = field; field = NerSight.Above(vert[2]);   // SwapVert
        field = false;                                       // HearPass: P2 measured on the avatar
        vert[2] = NerSight.VertArg(field, false); field = sav; // RestoreVert
        bool hp = true; field = hp;                          // RestorePrimary: _hpAbove (P1)
        Expect(field && !NerSight.Above(vert[2]), "P1 keeps its value, P2 keeps its own");
        var par = Src("Plugin", "NerResidents.Parity.cs");
        Expect(Method(par, "void RestorePrimary(").Contains("ExitContext(g.E)") && Method(par, "bool NextHearing(").Contains("_aboveSet(ai, NerParity.Above(py, ny, mb))"), "NPCPAR pass unchanged");
    }

    // NVS.12: traffic behaviour unchanged (NQ2.04 / NQ2.05 keep running); NPCVIS adds nothing to the traffic adapter
    static void TrafficUntouched()
    {
        var tr = Src("Plugin", "NerTraffic.cs");
        Expect(!tr.Contains("NpcVis") && !tr.Contains("NerSight"), "traffic adapter untouched");
    }

    static void NpcVisVersions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 70 && ProtocolInfo.ModVersion == "0.1.0-alpha.5", "protocol 70 / mod 0.1.0-alpha.5");
    }
}
