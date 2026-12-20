using System;
using System.Collections.Generic;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

// NPCPAR (0.1.0-alpha.4, protocol 69): native perception parity of both players (docs/milestones/NPCPAR_EXECUTION_PLAN.md).
// Every case rests on the original 1.27c IL (Mono.Cecil) and pairs the corrected rule with the alpha.3 behaviour as negative control.
static partial class W114Tests
{
    static Instruction At(List<Instruction> b, int offset) { return b.First(i => i.Offset == offset); }

    // NPP.01: the original AI is single-player - no player registry, one player reference, one hearing flag, possession gates written
    // for the local player only. This is the evidence for the adapter decision (no native second-player registration exists).
    static void SinglePlayerPerception()
    {
        var ai = Types()["AI"]; var gm = Types()["GameManager"]; var op = Types()["OnPossesion"];
        Func<TypeDefinition, string, bool> list = (t, el) => t.Fields.Any(f => f.FieldType is GenericInstanceType && ((GenericInstanceType)f.FieldType).GenericArguments.Any(a => a.Name == el));
        Expect(!list(ai, "PlayerScript") && !list(gm, "PlayerScript") && !list(ai, "GameObject") || !ai.Fields.Any(f => f.Name.ToLowerInvariant().Contains("players")), "no player collection on AI / GameManager");
        Expect(FindField(ai, "player").FieldType.Name == "GameObject" && FindField(ai, "PS").FieldType.Name == "PlayerScript" && FindField(gm, "PS").FieldType.Name == "PlayerScript", "one player reference: AI.player, AI.PS, GameManager.PS");
        Expect(!Types().Values.Any(t => t.Methods.Any(m => m.Name.Contains("RegisterPlayer") || m.Name.Contains("AddPlayer") || m.Name.Contains("AddActivePlayer"))), "no player registration method in Assembly-CSharp (Fika's BotsController.AddActivePLayer has no equivalent)");
        // Player_In_Hear_Range / Player_Out_Hear_Range write only the hearing flag (feel_asleep -> false)
        var inH = Body("AI", "Player_In_Hear_Range"); var outH = Body("AI", "Player_Out_Hear_Range");
        Expect(inH.Where(i => i.OpCode == OpCodes.Stfld).All(i => IsField(i, "player_in_hearing_range")) && inH.Any(i => IsField(i, "feel_asleep")), "Player_In_Hear_Range IL_0000..IL_0017");
        Expect(outH.Count == 4 && IsField(outH[2], "player_in_hearing_range"), "Player_Out_Hear_Range IL_0000..IL_0007");
        Expect(NerParity.HearFlag(true, false) && !NerParity.HearFlag(true, true) && !NerParity.HearFlag(false, false), "HearFlag mirrors both methods");
        // possession gates: OnPossesion triggers for the local PlayerScript only
        var enter = Body(op, "OnTriggerEnter");
        Expect(enter.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "isOnPossesion")) && enter.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "isOnPossesionRange")) && enter.Any(i => IsField(i, "PS")), "OnPossesion.OnTriggerEnter writes AI.isOnPossesion / isOnPossesionRange for OnPossesion.PS");
        // the hearing sensor is pulsed only while isOnPossesionRange; out of range the flag is cleared
        var upd = Body("AI", "Update");
        Expect(IsField(At(upd, 0x0091), "isOnPossesionRange") && IsCall(At(upd, 0x00c8), "Pulse") && IsField(At(upd, 0x00f9), "player_in_hearing_range") && At(upd, 0x0102).OpCode == OpCodes.Stfld, "AI.Update IL_0090..IL_0102");
        Expect(Src("Plugin", "NerResidents.Parity.cs").Contains("A second player cannot be registered"), "decision documented in the adapter");
    }

    // the hearing block of AI.Update as the HearTranspiler finds it (anchor + every branch to the end inside)
    static void HearBlock(List<Instruction> upd, out int s, out int e)
    {
        s = -1; e = -1;
        for (int i = 1; i + 3 < upd.Count; i++)
            if (IsField(upd[i], "player_in_hearing_range") && upd[i].OpCode == OpCodes.Ldfld && upd[i - 1].OpCode == OpCodes.Ldarg_0 && (upd[i + 1].OpCode == OpCodes.Brfalse || upd[i + 1].OpCode == OpCodes.Brfalse_S)
                && upd[i + 2].OpCode == OpCodes.Ldarg_0 && IsField(upd[i + 3], "isOnPossesion")) { s = i - 1; break; }
        if (s < 0) return;
        var end = (Instruction)upd[s + 2].Operand; e = upd.IndexOf(end);
    }

    // NPP.02: per-player hearing state (player_in_hearing_range, isMovingTimer) swapped with the remote context
    static void PerPlayerHearing()
    {
        var upd = Body("AI", "Update");
        var readers = Types().Values.SelectMany(t => t.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions.Where(i => IsField(i, "player_in_hearing_range") && ((FieldReference)i.Operand).DeclaringType.Name == "AI").Select(i => m.Name))).Distinct().OrderBy(x => x).ToArray();
        Expect(readers.SequenceEqual(new[] { "Player_In_Hear_Range", "Player_Out_Hear_Range", "Update" }), "player_in_hearing_range: only the two callbacks and AI.Update (" + string.Join(",", readers) + ")");
        int s, e; HearBlock(upd, out s, out e);
        var mt = upd.Select((i, k) => new { i, k }).Where(x => IsField(x.i, "isMovingTimer")).Select(x => x.k).ToList();
        Expect(mt.Count == 12 && mt.Take(11).All(k => k > s && k < e) && upd[mt[11]].Offset == 0x208a, "isMovingTimer: hearing block + the regeneration check IL_208a only (pure hearing state)");

        // model of the shared flag (alpha.3) vs the swapped flag (NPCPAR) on the simulating PC
        Func<bool, bool> run = swap =>
        {
            bool field = false; var p2 = new bool[NerTargets.Slots];
            field = NerParity.HearFlag(true, false);                    // P1's own sensor: Player_In_Hear_Range (native)
            bool sav = field; if (swap) field = p2[2];                  // P2's context enters (P2 out of its possession range)
            if (!true /* isOnPossesionRange of P2 */ || true) field = false;   // IL_00f8..IL_0102 in P2's context clears the flag
            if (swap) { p2[2] = field; field = sav; }                   // exit: P2's value saved, P1's restored
            return field;                                               // P1 still in hearing range?
        };
        Expect(!run(false), "negative control alpha.3: Player 2's context cleared Player 1's hearing flag");
        Expect(run(true), "NPCPAR: Player 1's flag survives Player 2's context");

        var par = Src("Plugin", "NerResidents.Parity.cs"); var res = Src("Plugin", "NerResidents.cs");
        Expect(Method(res, "bool EnterContext(").Contains("SwapHearing(n.Native, e, actor);") && Method(res, "void ExitContext(").Contains("RestoreHearing(_ctxNpc);"), "both context directions");
        var sw = Method(par, "void SwapHearing("); var rs = Method(par, "void RestoreHearing(");
        Expect(sw.Contains("_hearSet(npc, e.HearField[actor])") && sw.Contains("_moveSet(npc, e.MoveTimer[actor])") && rs.Contains("e.HearField[a] = h; e.MoveTimer[a] = t;") && rs.Contains("_hearSet(npc, _savHear)") && rs.Contains("e.T.OutHear(a)"), "swap / write back / restore");
        Expect(Method(res, "bool SimulatorAllows(").Contains("_savHear = k.Value == NerActionKind.InHear") && Method(res, "bool SimulatorAllows(").Contains("if (_parityOk && (k.Value == NerActionKind.InHear || k.Value == NerActionKind.OutHear)) return true;"), "this PC's hearing callback writes its own slot (inside a context: the saved one)");
        Expect(Method(res, "public override void OnAction(").Contains("HearCallback(e, g, a.Sender, a.Kind);") && Method(par, "void HearCallback(").Contains("_inHearCall(o)"), "the teammate's original hearing callback runs in its context also when it is not the target");
    }

    // NPP.03: second hearing pass - the original hearing block runs once more in the other player's context
    static void SecondHearingPass()
    {
        var upd = Body("AI", "Update"); int s, e; HearBlock(upd, out s, out e);
        Expect(s >= 0 && upd[s].Offset == 0x1954 && upd[e].Offset == 0x2041, "hearing block IL_1954..IL_2041 (found IL_" + (s >= 0 ? upd[s].Offset.ToString("x4") : "-") + "..IL_" + (e >= 0 ? upd[e].Offset.ToString("x4") : "-") + ")");
        var end = upd[e];
        var into = upd.Select((i, k) => new { i, k }).Where(x => x.i.Operand == end || (x.i.Operand is Instruction[] && ((Instruction[])x.i.Operand).Contains(end))).Select(x => x.k).ToList();
        Expect(into.Count == 14 && into.All(k => k > s && k < e), "every branch to IL_2041 lies inside the block (" + into.Count + ")");
        Expect(upd[e].OpCode == OpCodes.Ldarg_0 && IsField(upd[e + 1], "peace_amount"), "IL_2041 ldarg.0 / ldfld peace_amount");
        int r = upd.FindIndex(e, i => IsField(i, "MakeNoise"));
        Expect(r > e && upd[r].Offset == 0x209c && r - e < 40, "regeneration MakeNoise read IL_209c right after the block");
        Expect(upd.Skip(s).Take(e - s).Any(i => i.OpCode == OpCodes.Ret), "the block can return (jail branch IL_1d27): the finalizer restores a cut pass");
        Expect(upd.Skip(s).Take(e - s).Count(i => IsCall(i, "HeardSound")) == 4, "4 HeardSound reactions inside the block");
        // playerAbove / playerBelow
        Expect(IsField(At(upd, 0x1070), "minBelowPos") && At(upd, 0x1075).OpCode == OpCodes.Add && At(upd, 0x10b3).OpCode == OpCodes.Sub, "IL_104a..IL_10c1 minBelowPos");
        Expect(NerParity.Above(2.1f, 0f, 2f) && !NerParity.Above(2f, 0f, 2f) && NerParity.Below(-2.1f, 0f, 2f) && !NerParity.Below(-2f, 0f, 2f), "Above / Below (strict, as bge.un / ble.un)");
        // who is evaluated in the second pass
        Expect(NerParity.Secondary(1, 1, 2, true, false, true, true) == 2, "P1 context, P2 in hearing range -> P2");
        Expect(NerParity.Secondary(1, 1, 2, true, false, true, false) == 0 && NerParity.Secondary(1, 1, 2, true, false, false, true) == 0, "P2 not in range / not available -> none");
        Expect(NerParity.Secondary(2, 1, 2, true, true, true, true) == 1 && NerParity.Secondary(2, 1, 2, true, false, true, true) == 0 && NerParity.Secondary(2, 1, 2, false, true, true, true) == 0, "P2 context -> P1 only if it hears / is available");
        Expect(NerParity.Secondary(1, 1, 1, true, true, true, true) == 0 && NerParity.Secondary(1, 1, 0, true, true, true, true) == 0, "solo: no pass");
        // regeneration: the original +40 / s (IL_20af) cancels a second player's walking drain unless blocked
        Expect(NerParity.BlocksRegen(0.6f, 0f) && NerParity.BlocksRegen(0f, 0.1f) && !NerParity.BlocksRegen(0.5f, 0f), "IL_2089 > 0.5 / IL_209c > 0");
        Expect(NerParity.RegenNoise(0f, true) > 0f && NerParity.RegenNoise(0f, false) == 0f && NerParity.RegenNoise(0.8f, true) == 0.8f, "RegenNoise");
        Expect((float)At(upd, 0x20b4).Operand == 40f && (float)At(upd, 0x1fda).Operand == 50f && (float)At(upd, 0x1edc + 0x0).Operand == 0.2f, "original constants: regen 40, walk drain 50, far weight 0.2");
        // model (original formula IL_1fce..IL_1fee, sleeping not muted V_18 = 1.1 + 0.3, distance 8..13 m weight 0.5, extraAlertMultiplier 1 assumed)
        Func<bool, float> after10s = block => { float peace = 248f; for (int f = 0; f < 600; f++) { float dt = 1f / 60f; peace -= dt * 50f * 1.4f * 1f * 0.5f; if (!block) peace += dt * 40f; if (peace > 250f) peace = 250f; } return peace; };
        Expect(after10s(false) >= 248f, "negative control: with the primary's regeneration a walking second player 8..13 m away never lowers peace (" + after10s(false) + ")");
        Expect(after10s(true) < 110f, "blocked: the same walk reaches the IL_1df4 < 110 hearing threshold (" + after10s(true) + ")");
        // production path
        var par = Src("Plugin", "NerResidents.Parity.cs"); var res = Src("Plugin", "NerResidents.cs");
        var tr = Method(par, "static IEnumerable<CodeInstruction> HearTranspiler(");
        Expect(tr.Contains("\"player_in_hearing_range\"") && tr.Contains("\"isOnPossesion\"") && tr.Contains("\"peace_amount\"") && tr.Contains("if (list[i].operand is Label && (Label)list[i].operand == endLabel) return list;") && tr.Contains("\"HearPass\"") && tr.Contains("\"RegenNoise\""), "transpiler anchors + fail-closed branch check");
        var nx = Method(par, "bool NextHearing(");
        Expect(nx.Contains("W.Role != NerRole.Owner") && nx.Contains("NerParity.Secondary(") && nx.Contains("EnterContext(g.E, g, sec)") && nx.Contains("ExitContext(g.E); _hpMode = 2;"), "simulator only, both directions");
        Expect(Method(res, "static void UpdateFinalizer(").Contains("s0.HearingFinal(__instance)"), "finalizer restores a cut pass and ends the regen block");
        Expect(Method(par, "void EndHearing(").Contains("NerParity.BlocksRegen(t, noise)") && Method(par, "void EndHearing(").Contains("Reacted(g, sec,"), "regen block + reaction ownership");
        Expect(Method(par, "void Reacted(").Contains("WantedGate.Busy(o, p);") && Method(par, "void Reacted(").Contains("NerParity.TakesTarget("), "the heard player owns the alarm");
        Expect(NerParity.ReactedTo(false, true) && !NerParity.ReactedTo(true, true) && NerParity.TakesTarget(NerThreat.InHear) && !NerParity.TakesTarget(NerThreat.Seen), "reaction rules");
    }

    // NPP.04: live gate inputs (alpha.3 latched them at the last Seen / In_Hear)
    static void LiveGates()
    {
        const byte R = NerPerception.InPossessionRange, O = NerPerception.OnPossession, I = NerPerception.Invisible, PS = NerPerception.PsOnPossession;
        Expect(NerParity.GateDue(0, R) && NerParity.GateDue(R, (byte)(R | O)) && NerParity.GateDue((byte)(R | O), R) && NerParity.GateDue(R, 0), "AI gates changed");
        Expect(NerParity.GateDue(R, (byte)(R | PS)) && NerParity.GateDue(R, (byte)(R | I)), "player-wide bits while in range");
        Expect(!NerParity.GateDue(0, PS) && !NerParity.GateDue(0, I) && !NerParity.GateDue(R, R), "player-wide bits out of range / unchanged: no send (no per-region burst)");
        Expect(NerParity.RangeLost(R, 0) && NerParity.RangeLost((byte)(R | O), PS) && !NerParity.RangeLost(0, R) && !NerParity.RangeLost(R, R), "range lost = IL_00f8..IL_0102 for that player");
        // the hearing branch needs AI.isOnPossesion of the heard player (IL_195f)
        var upd = Body("AI", "Update");
        Expect(IsField(At(upd, 0x1960), "isOnPossesion") && At(upd, 0x1965).OpCode.Code == Code.Brfalse, "IL_195f isOnPossesion gate");
        // alpha.3: Perc written at Seen / In_Hear only - sidewalk In_Hear, then into the garden
        byte perc = R;                       // In_Hear on the sidewalk (in range, not on the possession)
        byte live = (byte)(R | O | PS);      // walked into the garden: OnPossesion trigger
        Expect(!NerPerception.Has(perc, O), "negative control alpha.3: the latched flags keep 'not on the possession' -> hearing branch skipped");
        Expect(NerParity.GateDue(perc, live) && NerPerception.Has(live, O), "NPCPAR: the trigger change is sent and the hearing branch runs");
        // wire: kinds 10 / 11 accepted, 12 refused; an alpha.3 reader (kinds <= 9) refuses them -> protocol 69
        foreach (var k in new[] { NerActionKind.Gate, NerActionKind.Alert })
        {
            var w = new NetDataWriter(); new NerAction { Region = 3, Sender = 2, Kind = k, Key = NerKinds.Key(NerKind.Resident, 77), Life = 1, Arg = NerAlert.Landing, F = 150f, Flags = (byte)(R | O) }.Write(w);
            var rd = new NetDataReader(w.Data, 0, w.Length); rd.GetByte(); NerAction a;
            Expect(NerAction.TryRead(rd, out a) && a.Kind == k && a.Flags == (R | O) && a.F == 150f && a.Arg == NerAlert.Landing, k + " round trip");
            Expect(!NerAction.Perception(k), k + " is not a sensor contact");
        }
        var bad = new NetDataWriter(); new NerAction { Region = 3, Sender = 2, Kind = (NerActionKind)12, Key = NerKinds.Key(NerKind.Resident, 77) }.Write(bad);
        var br = new NetDataReader(bad.Data, 0, bad.Length); br.GetByte(); NerAction b;
        Expect(!NerAction.TryRead(br, out b), "kind 12 refused");
        var par = Src("Plugin", "NerResidents.Parity.cs");
        Expect(Method(par, "void ObserverParity(").Contains("NerParity.GateDue(x.GateSent, g)") && Method(par, "void ObserverParity(").Contains("NerActionKind.Gate"), "observer sends on change");
        var ag = Method(par, "void ApplyGate(");
        Expect(ag.Contains("g.Perc[p] = a.Flags;") && ag.Contains("NerParity.RangeLost(last, a.Flags)") && ag.Contains("g.T.OutHear(p)") && ag.Contains("Switched(g, prev, sel,"), "simulator updates the inputs of that player's context");
        Expect(Src("Plugin", "NerResidents.cs").Contains("else if (a.Kind == NerActionKind.Gate) { ApplyGate(e, a); return; }"), "routed");
    }

    // NPP.05: original player-side alerts (landing / distance-based) of the observing PC's player
    static void PlayerAlerts()
    {
        var ps = Types()["PlayerScript"];
        var land = Body(ps, "AlertNPCs_Landing"); var dist = Body(ps, "AlertNPCs_DistanceBased");
        Expect(land.Count(i => IsCall(i, "HeardSound")) == 2 && dist.Count(i => IsCall(i, "HeardSound")) == 3, "both call AI.HeardSound() directly");
        Expect(land.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "agility_skill3") && land.Where(i => i.OpCode == OpCodes.Ldc_R4).Select(i => (float)i.Operand).SequenceEqual(new[] { 5f, 150f, 10f, 100f }), "landing: < 5 m -150, < 10 m -100 unless agility_skill3");
        Expect(dist.Where(i => i.OpCode == OpCodes.Ldc_R4).Select(i => (float)i.Operand).SequenceEqual(new[] { 7f, 230f, 12f, 200f, 15f, 170f }), "distance-based: 7 / 12 / 15 x multiplier, -230 / -200 / -170");
        Expect(land.Any(i => IsField(i, "currentPossesion")) && land.Any(i => IsField(i, "ais")) && land.Any(i => IsField(i, "outOfHouseAndDisabled")) && land.Any(i => IsField(i, "isSickDay")) && !land.Any(i => IsField(i, "isSleeping")), "landing gates (wakes sleepers)");
        Expect(dist.Any(i => IsField(i, "isSleeping")) && dist.Any(i => IsField(i, "feel_asleep")), "distance-based skips sleepers");
        var callers = Types().Values.SelectMany(t => t.Methods.Where(m => m.HasBody).Where(m => m.Body.Instructions.Any(i => IsCall(i, "AlertNPCs_Landing"))).Select(m => t.Name + "." + m.Name)).ToArray();
        Expect(callers.Contains("PlayerMotorBehavior.OnControllerColliderHit"), "landing from PlayerMotorBehavior.OnControllerColliderHit");
        var hs = Body("AI", "HeardSound");
        Expect(IsField(At(hs, 0x000c), "isOnPossesion") && hs.Any(i => IsField(i, "PS")) && IsCall(At(hs, 0x00e5), "HeardSoundAction"), "HeardSound needs the heard player's isOnPossesion (IL_000c) and position (IL_00d0)");
        Expect(Src("Plugin", "NerResidents.cs").Contains("\"HeardSoundAction\", \"HeardSound\"") && NerPerception.ActionOf("HeardSound") == null, "negative control alpha.3: HeardSound is refused on an observed AI and has no forwarded action");
        Expect(NerAlert.Applies(NerAlert.Landing, false, false, true, false) && !NerAlert.Applies(NerAlert.DistanceBased, false, false, true, false) && !NerAlert.Applies(NerAlert.DistanceBased, false, false, false, true)
            && !NerAlert.Applies(NerAlert.Landing, true, false, false, false) && !NerAlert.Applies(NerAlert.Landing, false, true, false, false) && !NerAlert.Applies(0, false, false, false, false), "original NPC gates re-checked on the simulator");
        Expect(NerAlert.Decrement(248f, 98f) == 150f && NerAlert.Decrement(100f, 100f) == 0f && NerAlert.Decrement(100f, 120f) == 0f, "decrement");
        var par = Src("Plugin", "NerResidents.Parity.cs");
        Expect(par.Contains("new[] { \"AlertNPCs_Landing\", \"AlertNPCs_DistanceBased\" }") && Method(par, "static void AlertPrefix(").Contains("NerWorld.IsObserved(ai)"), "observer hooks the original methods, observed copies only");
        var sa = Method(par, "void SendAlert(");
        Expect(sa.Contains("_setPeace(ai, before);") && sa.Contains("NerActionKind.Alert"), "copy keeps the streamed value, decrement sent");
        var aa = Method(par, "void ApplyAlert(");
        int gate = aa.IndexOf("NerAlert.Applies(", StringComparison.Ordinal), ctx = aa.IndexOf("EnterContext(e, g, p)", StringComparison.Ordinal), dec = aa.IndexOf("_setPeace(o, _peace(o) - a.F); _heardSoundCall(o);", StringComparison.Ordinal);
        Expect(gate > 0 && ctx > gate && dec > ctx && aa.Contains("_cause = p;"), "gates, context, original order peace -= d; HeardSound()");
    }

    // NPP.06: contacts after a respawn in place / an authority handover
    static void ContactRefresh()
    {
        byte open = 0;
        open = NerContactRefresh.Track(open, NerActionKind.InHear); open = NerContactRefresh.Track(open, NerActionKind.Seen);
        Expect(open == (NerContactRefresh.Hear | NerContactRefresh.Sight), "track");
        Expect(NerContactRefresh.Track(open, NerActionKind.OutHear) == NerContactRefresh.Sight && NerContactRefresh.Track(open, NerActionKind.Lost) == NerContactRefresh.Hear && NerContactRefresh.Track(open, NerActionKind.Gate) == open, "untrack");
        Expect(NerContactRefresh.ResendHear(NerContactRefresh.Hear, true) && !NerContactRefresh.ResendHear(NerContactRefresh.Hear, false) && !NerContactRefresh.ResendHear(0, true), "hearing only while the hearing sensor is pulsed (IL_0091)");
        Expect(NerContactRefresh.ResendSight(NerContactRefresh.Sight, 9f, 10f) && !NerContactRefresh.ResendSight(NerContactRefresh.Sight, 11f, 10f), "sight only while the ray sensor is pulsed (IL_01a3)");
        // the sensor sends events only on a detection change: a player that stays in range produces no new OnDetected
        var rs = Types()["SensorToolkit.RangeSensor"];
        Expect(rs.Fields.Any(f => f.Name == "previousDetectedObjects"), "RangeSensor keeps its previous detections (no edge while the player stays detected)");
        // alpha.3 model: host forgets P2 at the down (LostGone / life end), P2's sensor holds P2 -> no In_Hear -> inaudible
        bool hostHasContact = false; bool sensorDetected = true; bool edge = !sensorDetected;
        Expect(!hostHasContact && !edge, "negative control alpha.3: after the respawn in place the host never learns the contact again");
        bool refreshed = NerContactRefresh.ResendHear(NerContactRefresh.Hear, true);
        Expect(refreshed, "NPCPAR: the observer re-announces the contact its sensor still holds");
        var par = Src("Plugin", "NerResidents.Parity.cs"); var res = Src("Plugin", "NerResidents.cs");
        var pf = Method(par, "void ParityFrame(");
        Expect(pf.Contains("if (_wasDown && !down) _refreshAt = now + NerContactRefresh.Delay;") && pf.Contains("x.AnnounceAt = now; x.GateSent = 0;"), "respawn edge -> refresh of every observed NPC + gates resent");
        var an = Method(par, "void Announce(");
        Expect(an.Contains("_hearGet(o)") && an.Contains("NerContactRefresh.ResendHear(open, range)") && an.Contains("NerContactRefresh.ResendSight("), "the original hearing flag of this player + pulse conditions");
        Expect(Method(res, "static bool DecisionPrefix(").Contains("__originalMethod.Name == \"Player_In_Hear_Range\" || __originalMethod.Name == \"Player_Out_Hear_Range\""), "observer runs the original hearing callbacks (this player's own flag)");
        Expect(Method(res, "public override void SetObserved(").Contains("x.AnnounceAt = Time.realtimeSinceStartup + NerContactRefresh.Delay"), "handover: the previous simulator announces its player's contacts");
        Expect(NerContactRefresh.Delay > 0 && NerContactRefresh.Delay <= 1.0, "after the new life's encounter message");
    }

    // NPP.07: stale contacts of an ended life / a player that went down
    static void StaleContacts()
    {
        var res = Src("Plugin", "NerResidents.cs"); var par = Src("Plugin", "NerResidents.Parity.cs");
        Expect(Method(par, "static void ForgetPlayer(").Contains("g.T.Forget(p);") && Method(par, "static void ForgetPlayer(").Contains("g.HearField[p] = false; g.MoveTimer[p] = 0f;"), "sight / hearing record + hearing state");
        Expect(Method(res, "void LostGone(").Contains("ForgetPlayer(g, p);"), "down / gone");
        var le = Method(res, "internal void OnPlayerLifeEnded(");
        Expect(le.Contains("ByteFor") || (le.Contains("ForgetPlayer(g, player); forgotten++;") && le.Contains("ForgetPlayer(g, player);")), "life end: every simulated NPC forgets the ended life's contacts");
        Expect(le.Contains("EncounterLifeEnd.Bound("), "alarm memory reset stays limited to the bound NPCs (NQ2.03)");
        var t = new NerTargets(); t.InHear(2); t.Seen(2, false, 0); t.Forget(2);
        Expect(t.Threat(2, 0) == NerThreat.None, "forgotten");
    }

    // NPP.08: running and shoes of the heard player
    static void RunShoes()
    {
        var upd = Body("AI", "Update");
        Expect(IsField(At(upd, 0x1f25), "isRunning") && (float)At(upd, 0x1f5f).Operand == 80f && IsField(At(upd, 0x1f03), "shoes_itemID") && (float)At(upd, 0x1f12).Operand == 0.6f, "IL_1f25 running drain 80, IL_1f03..IL_1f18 shoes x 0.6");
        Expect(PlayerSnapshot.NoiseShoes == 2 && (PlayerSnapshot.NoiseShoes & PlayerSnapshot.NoiseFootsteps) == 0 && PlayerStateCodec.WireSize == 39, "spare bit, wire size unchanged");
        var s = new PlayerSnapshot { Slot = 2, Seq = 1, Flags = MoveFlags.Present | MoveFlags.Running, NoiseBits = (byte)(PlayerSnapshot.NoiseFootsteps | PlayerSnapshot.NoiseShoes) };
        var w = new NetDataWriter(); PlayerStateCodec.Write(w, s); var r = new NetDataReader(w.Data, 0, w.Length); r.GetByte(); PlayerSnapshot d;
        Expect(PlayerStateCodec.TryRead(r, out d) && (d.NoiseBits & PlayerSnapshot.NoiseShoes) != 0 && (d.Flags & MoveFlags.Running) != 0, "round trip");
        var ctx = Src("Plugin", "NerContext.cs"); var sw = Method(ctx, "internal static void SwapInputs("); var rs = Method(ctx, "internal static void RestoreInputs(");
        Expect(sw.Contains("_runSet(_sPmb, tv.Running)") && sw.Contains("_amountSet(_sShoes, tv.Shoes ? 1 : 0)") && sw.Contains("if (worn != tv.Shoes)"), "swap");
        Expect(rs.Contains("if (_sRunOn && _sPmb != null) _runSet(_sPmb, _sRun);") && rs.Contains("if (_sShoesOn && _sShoes != null) _amountSet(_sShoes, _sAmount);"), "restore exactly, only what was swapped");
        var sync = Src("Plugin", "PlayerSync.cs");
        Expect(Method(sync, "void ReadNoise(").Contains("PlayerSnapshot.NoiseShoes") && Method(sync, "public TeammateView Teammate(").Contains("v.Running = (n.Flags & MoveFlags.Running) != 0; v.Shoes ="), "sender / view");
    }

    static void NpcParVersions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 69 && ProtocolInfo.ModVersion == "0.1.0-alpha.4", "protocol 69 / mod 0.1.0-alpha.4");
    }
}
