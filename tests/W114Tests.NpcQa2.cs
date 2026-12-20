using System;
using System.Collections.Generic;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

// NPCQA2 (0.1.0-alpha.3, protocol 68): NER regressions found in the NPCQA1 two-PC test (docs/milestones/NPCQA2_EXECUTION_PLAN.md).
// Every case pairs the corrected rule with the alpha.2 behaviour as negative control and the original IL the rule rests on.
static partial class W114Tests
{
    // R4 / R5: a resident reacting to Player 2 reads Player 2's ORIGINAL noise inputs (alpha.2: Player 1's PlayerScript values)
    static void NoiseInputs()
    {
        // original reads in AI.Update
        var upd = Body("AI", "Update");
        foreach (var f in new[] { "MakeNoise", "extraNoiseWeight", "makeFootsteps", "isCrouching", "isOnPossesion", "isInPossesionRange" })
            Expect(upd.Any(i => i.OpCode == OpCodes.Ldfld && IsField(i, f)), "AI.Update reads " + f);
        var ps = Types()["PlayerScript"];
        Expect(FindField(ps, "MakeNoise").FieldType.FullName == "System.Single" && FindField(ps, "extraNoiseWeight").FieldType.FullName == "System.Single" && FindField(ps, "makeFootsteps").FieldType.FullName == "System.Boolean", "PlayerScript noise field types (Setter needs the exact type)");
        Expect(FindField(Types()["PlayerMotorBehavior"], "isCrouching") != null, "PlayerMotorBehavior.isCrouching");

        // wire: noise block round trip, size, quantization keeps the original thresholds (0.4 / 0.7) apart
        var s = new PlayerSnapshot { Slot = 2, Seq = 9, TimeMs = 5, SceneHash = 1, Flags = MoveFlags.Present | MoveFlags.Crouching, Noise = PlayerStateCodec.QuantizeNoise(0.75f), ExtraNoise = PlayerStateCodec.QuantizeNoise(0.2f), NoiseBits = PlayerSnapshot.NoiseFootsteps };
        var w = new NetDataWriter(); PlayerStateCodec.Write(w, s);
        Expect(w.Length == PlayerStateCodec.WireSize && PlayerStateCodec.WireSize == 39, "39 B snapshot (alpha.2: 36 B without noise)");
        var r = new NetDataReader(w.Data, 0, w.Length); r.GetByte(); PlayerSnapshot d;
        Expect(PlayerStateCodec.TryRead(r, out d) && d.Noise == 75 && d.ExtraNoise == 20 && d.NoiseBits == PlayerSnapshot.NoiseFootsteps, "noise block round trip");
        Expect(PlayerStateCodec.DequantizeNoise(PlayerStateCodec.QuantizeNoise(0.71f)) > 0.7f && PlayerStateCodec.DequantizeNoise(PlayerStateCodec.QuantizeNoise(0.69f)) < 0.7f, "0.7 threshold side preserved");
        Expect(PlayerStateCodec.DequantizeNoise(PlayerStateCodec.QuantizeNoise(0.41f)) > 0.4f && PlayerStateCodec.DequantizeNoise(PlayerStateCodec.QuantizeNoise(0.39f)) < 0.4f, "0.4 threshold side preserved");
        Expect(PlayerStateCodec.QuantizeNoise(float.NaN) == 0 && PlayerStateCodec.QuantizeNoise(-1f) == 0 && PlayerStateCodec.QuantizeNoise(9f) == 255, "clamped");
        var old = new NetDataWriter(); old.Put(new byte[36]);
        var rr = new NetDataReader(old.Data, 0, old.Length); rr.GetByte(); PlayerSnapshot o;
        Expect(!PlayerStateCodec.TryRead(rr, out o), "an alpha.2 (36 B) snapshot is refused, not misread");

        // production: sender reads the original values, the view carries them, both contexts swap and restore them
        var sync = Src("Plugin", "PlayerSync.cs");
        Expect(sync.Contains("Fast.Getter<float>(_psType, \"MakeNoise\")") && Method(sync, "void SendSnapshot(").Contains("ReadNoise(ref s);"), "sender: original PlayerScript.MakeNoise each snapshot");
        Expect(Method(sync, "public TeammateView Teammate(").Contains("v.Noise = PlayerStateCodec.DequantizeNoise(n.Noise)") && Method(sync, "public TeammateView Teammate(").Contains("v.Crouching ="), "teammate view: noise + crouch");
        var ctx = Src("Plugin", "NerContext.cs");
        Expect(Method(ctx, "internal static bool Enter(").Contains("SwapInputs(ps, tv, flags);") && Method(ctx, "internal static void Exit(").Contains("RestoreInputs();"), "generic context swaps and restores");
        var sw = Method(ctx, "internal static void SwapInputs(");
        foreach (var f in new[] { "_noiseSet(ps, tv.Noise)", "_extraSet(ps, tv.ExtraNoise)", "_stepsSet(ps, tv.Footsteps)", "_crouchSet(_sPmb, tv.Crouching)", "NerPerception.PsOnPossession", "NerPerception.PsInPossessionRange" })
            Expect(sw.Contains(f), "swap " + f);
        Expect(Method(ctx, "internal static void RestoreInputs(").Contains("_crouchSet(_sPmb, _sCrouch)"), "crouch restored");
        var res = Src("Plugin", "NerResidents.cs");
        Expect(Method(res, "bool EnterContext(").Contains("NerContext.SwapInputs(ps, _rv, e.Perc[actor])") && Method(res, "void ExitContext(").Contains("NerContext.RestoreInputs();"), "resident context swaps and restores");
        Expect(Method(res, "void Forward(").Contains("NerContext.LocalPsPossession(ps)") && Method(res, "byte LocalPerception(").Contains("NerContext.LocalPsPossession(ps)"), "perceiving PC reports its own possession triggers");
        Expect((NerPerception.PsOnPossession & (NerPerception.OnPossession | NerPerception.InPossessionRange | NerPerception.Invisible | NerPerception.Illegal | NerPerception.Recognized | NerPerception.Inside)) == 0
            && (NerPerception.PsInPossessionRange & (NerPerception.PsOnPossession | 63)) == 0, "Ps bits are free bits");
    }

    // R6: a contact of THIS PC's player that fires while the NPC runs in the remote player's context
    static void OwnSensorInRemoteContext()
    {
        // the sensors are pulsed inside AI.Update, i.e. inside the remote context of the simulator
        var upd = Body("AI", "Update");
        Expect(upd.Count(i => IsCall(i, "Pulse")) >= 2, "AI.Update pulses its sensors (ray IL_01fb, hearing IL_00c8)");
        var res = Src("Plugin", "NerResidents.cs");
        var allow = Method(res, "bool SimulatorAllows(");
        int guard = allow.IndexOf("NerContext.Depth > 0 && NerContext.Actor != me", StringComparison.Ordinal), plain = allow.IndexOf("Record(g, me, k.Value, LocalPerception(ai), now);", StringComparison.Ordinal);
        Expect(guard > 0 && plain > guard, "guard before the ordinary record (alpha.2: recorded with the swapped inputs)");
        var block = allow.Substring(guard, plain - guard);
        Expect(block.Contains("TruePerception(ai)") && block.Contains("g.Resel = true") && block.Contains("return false;"), "true inputs, deferred selection, never runs inside the wrong context");
        var tp = Method(res, "byte TruePerception(");
        Expect(tp.Contains("_savPoss") && tp.Contains("_savPossRange") && tp.Contains("_savInvis"), "saved originals of the context NPC");
        Expect(Method(res, "static void UpdateFinalizer(").Contains("s.Reselect(e)") && Method(res, "void Reselect(").Contains("Switched(g, prev, sel, \"own sensor (after remote context)\", true)"), "selection after the exit re-applies the contact (Retrigger)");
        Expect(Src("Plugin", "NerContext.cs").Contains("bool poss = _inputsSwapped && ps == _sPs ? _sPoss"), "own possession bits from the saved originals inside a context");
    }

    // R7 / R6: the end of a life on the SIMULATING PC returns the NPC's alarm memory of that encounter to the scene values
    static void LifeEndReset()
    {
        // original facts
        var ctor = Body("AI", ".ctor");
        int ip = ctor.FindIndex(i => i.OpCode == OpCodes.Stfld && IsField(i, "peace_amount")), id = ctor.FindIndex(i => i.OpCode == OpCodes.Stfld && IsField(i, "maxTimesDisturb"));
        Expect(ip > 0 && ctor[ip - 1].OpCode == OpCodes.Ldc_R4 && (float)ctor[ip - 1].Operand == EncounterLifeEnd.CtorPeace, "AI..ctor peace_amount = 248");
        Expect(id > 0 && ctor[id - 1].OpCode == OpCodes.Ldc_I4_4 && EncounterLifeEnd.CtorMaxDisturb == 4, "AI..ctor maxTimesDisturb = 4");
        var hsa = Types()["AI"].Methods.First(m => m.Name == "HeardSoundAction" && m.HasBody).Body.Instructions.ToList();
        Expect(hsa.Any(i => IsField(i, "maxTimesDisturb")) && hsa.Any(i => IsField(i, "peaceBelow70SecondsTime")) && hsa.Any(i => IsCall(i, "Delayed_Police_Call")), "disturbance branch: memory -> Delayed_Police_Call");
        Expect(AiUpdateHas(i => IsField(i, "peaceBelow70SecondsTime")), "AI.Update accumulates peaceBelow70SecondsTime");

        // rule matrix
        var enc = new NpcEncounter(); enc.Offence(2, 1);
        Expect(EncounterLifeEnd.Bound(enc, 2, 1, 2, true, 1), "alarm owned by the ended life");
        Expect(!EncounterLifeEnd.Bound(enc, 2, 2, 2, true, 2), "alarm of another life of that player: not reset");
        Expect(!EncounterLifeEnd.Bound(enc, 1, 1, 0, true, 1), "alarm owned by the other player: never reset by this life end");
        Expect(EncounterLifeEnd.Bound(null, 2, 1, 0, false, 1), "calm NPC disturbed during the ended life (the NPCQA1 respawn star)");
        Expect(EncounterLifeEnd.Bound(null, 2, 1, 2, true, 0), "busy with the ended player, no offence owner");
        Expect(!EncounterLifeEnd.Bound(null, 2, 1, 1, true, 1), "reacting to the other player now: its memory stays");
        Expect(!EncounterLifeEnd.Bound(null, 2, 1, 0, false, 2) && !EncounterLifeEnd.Bound(null, 2, 1, 0, false, 0), "no contact in the ended life");
        Expect(!EncounterLifeEnd.Bound(null, 0, 1, 0, true, 1) && !EncounterLifeEnd.Bound(null, 2, 0, 0, true, 0), "invalid player / life");
        Expect(EncounterLifeEnd.Peace(true, 230f) == 230f && EncounterLifeEnd.Peace(false, 30f) == 248f && EncounterLifeEnd.Peace(true, float.NaN) == 248f, "scene peace");
        Expect(EncounterLifeEnd.MaxDisturb(true, 3) == 3 && EncounterLifeEnd.MaxDisturb(false, -2) == 4, "scene maxTimesDisturb");

        // no relabel: a call stamped with the ended life stays stale after the reset
        byte owner; ushort life; Func<byte, ushort> lifeOf = p => (ushort)(p == 2 ? 2 : 1);
        Expect(!CallOwnerRule.Resolve(2, 1, null, 0, 1, lifeOf, out owner, out life) && owner == 2 && life == 1, "resumed call of life 1 rejected after the respawn");
        var bound = new NpcEncounter(); bound.Offence(2, 1);
        Expect(!CallOwnerRule.Resolve(0, 0, bound, 2, 1, lifeOf, out owner, out life) && life == 1, "bound alarm keeps the ended life (never relabelled)");
        // negative control (alpha.2): the alarm calmed and re-owned by the next mere noise of the respawned player = a valid call
        var calmed = new NpcEncounter(); calmed.Calm(); calmed.Busy(2, 2);
        Expect(CallOwnerRule.Resolve(0, 0, calmed, 2, 1, lifeOf, out owner, out life) && life == 2, "alpha.2 path: residual alarm re-owned by life 2 -> accepted call (the defect)");

        // production wiring: both lives (own at GotCaught, teammate from its encounter message), simulated NPCs only
        var encs = Src("Plugin", "NerEncounters.cs");
        Expect(Method(encs, "internal void LifeEnded(").Contains("NerResidents.PlayerLifeEnded(W.Me, was)"), "own life end");
        Expect(Method(encs, "internal void OnMessage(").Contains("if (life && before.Life != 0) NerResidents.PlayerLifeEnded(s.Slot, before.Life)"), "teammate life end (alpha.2: nothing on the simulating PC)");
        var res = Src("Plugin", "NerResidents.cs"); var le = Method(res, "internal void OnPlayerLifeEnded(");
        foreach (var f in new[] { "!e.Local", "EncounterLifeEnd.Bound(WantedGate.EncounterOf(o), player, ended, g.Actor, busy, g.ContactLife[player])", "WantedGate.ArmEnded(o, player, ended)", "_setCalledCops(o, true)", "_setBelow70(o, 0f)", "_setDisturb(o, EncounterLifeEnd.MaxDisturb(", "_setPeace(o, EncounterLifeEnd.Peace(", "ForgetPlayer(g, player)" })
            Expect(le.Contains(f), "life end: " + f);
        Expect(!le.Contains("Offence(") && !le.Contains("Busy(o, "), "never re-owns an alarm with a new life");
        Expect(Method(res, "void Record(").Contains("g.ContactLife[p] = WantedGate.Life(p)"), "contact life recorded");
        var ai = Types()["AI"];
        foreach (var f in new[] { "peaceBelow70SecondsTime", "maxTimesDisturb", "calledCops", "peace_amount" }) Expect(FindField(ai, f) != null, "AI." + f);
        Expect(FindField(ai, "peaceBelow70SecondsTime").FieldType.FullName == "System.Single" && FindField(ai, "maxTimesDisturb").FieldType.FullName == "System.Int32", "field types");
    }
    static bool AiUpdateHas(Func<Instruction, bool> p) { return Body("AI", "Update").Any(p); }

    // R2: observer wheels of traffic cars
    static void TrafficWheels()
    {
        var job = Body("TurnTheGameOn.SimpleTrafficSystem.AITrafficCarWheelJob", "Execute");
        Expect(IsField(job[1], "canProcessNA") && job[4].OpCode == OpCodes.Brfalse_S, "wheel job skips cars with canProcess off (IL_0000..IL_000c)");
        var fu = Body("TurnTheGameOn.SimpleTrafficSystem.AITrafficController", "FixedUpdate");
        Expect(fu.Count(i => IsCall(i, "set_steerAngle")) == 2, "controller steers two (front) colliders");
        var wt = Types()["TurnTheGameOn.SimpleTrafficSystem.AITrafficCarWheels"];
        Expect(FindField(wt, "meshTransform") != null && FindField(wt, "collider") != null && FindField(Types()["TurnTheGameOn.SimpleTrafficSystem.AITrafficCar"], "_wheels") != null, "wheel members");

        ushort aux = NerTrafficBits.AuxLights | NerTrafficBits.AuxDriving;
        foreach (var deg in new[] { 0f, 12.4f, -30.6f, 127f, -127f })
        {
            ushort a = NerTrafficBits.PackSteer(aux, deg);
            Expect((a & 0xFF) == aux && Math.Abs(NerTrafficBits.Steer(a) - (float)Math.Round(deg)) < 0.01f, "steer " + deg + " round trip, other bits kept");
        }
        Expect(NerTrafficBits.Steer(NerTrafficBits.PackSteer(0, 400f)) == 127f && NerTrafficBits.Steer(NerTrafficBits.PackSteer(0, -400f)) == -127f && NerTrafficBits.Steer(NerTrafficBits.PackSteer(0, float.NaN)) == 0f, "clamped");
        Expect(Math.Abs(NerWheelRules.Roll(0f, 0.36f * (float)Math.PI * 2f, 0.36f)) < 0.01f || Math.Abs(NerWheelRules.Roll(0f, 0.36f * (float)Math.PI * 2f, 0.36f) - 360f) < 0.01f, "one circumference = one turn");
        Expect(Math.Abs(NerWheelRules.Roll(10f, 0.36f, 0.36f) - (10f + 57.29578f)) < 0.01f, "1 rad per radius");
        Expect(NerWheelRules.Roll(10f, 6f, 0.36f) == 10f && NerWheelRules.Roll(10f, 1f, 0.01f) == 10f, "teleport / degenerate radius do not spin");
        Expect(NerWheelRules.Roll(10f, 0f, 0.36f) == 10f, "negative control: a still car (alpha.2 wheels) does not turn");
        Expect(NerWheelRules.SteerToward(0f, 30f, 0.1f) == 18f && NerWheelRules.SteerToward(29f, 30f, 0.1f) == 30f, "steer rate 180 deg/s");

        var tr = Src("Plugin", "NerTraffic.cs");
        Expect(Method(tr, "public override bool Read(").Contains("NerTrafficBits.PackSteer(aux, SimSteer(x))"), "simulator streams the steer");
        Expect(Method(tr, "public override void Present(").Contains("WheelFrame(x, dt)") && Method(tr, "void WheelFrame(").Contains("NerWheelRules.Roll(w.Spin, d, w.Radius)"), "observer rolls the original wheel meshes");
        Expect(Method(tr, "void Gate(").Contains("_setProcess.Invoke(ctrl, new object[] { x.Index, false })"), "observer still never re-enables the controller (no second physics)");
    }

    // R3: traffic driver marker on the observer
    static void TrafficDriverMarker()
    {
        var sw = Body("SidewalkAI", "Update");
        Expect(sw.Any(i => IsField(i, "exclamation_sprite")) && sw.Any(i => IsCall(i, "set_enabled")) && sw.Any(i => IsField(i, "exclamationIcon")) && sw.Any(i => IsField(i, "exclamationQuestion")), "marker block of SidewalkAI.Update");
        var calm = NerPedestrianRules.Marker(255); var alarmed = NerPedestrianRules.Marker(100); var curious = NerPedestrianRules.Marker(200);
        Expect(!calm.SpriteOn && alarmed.SpriteOn && alarmed.Alert && curious.SpriteOn && !curious.Alert, "calm off, below 250 on, below 140 exclamation");
        Expect(calm.Key != alarmed.Key && NerPedestrianRules.Marker(255).Key == calm.Key, "written on change only");
        var tr = Src("Plugin", "NerTraffic.cs");
        Expect(Method(tr, "public override bool Read(").Contains("peace = NerConvert.Peace(_drvPeace(x.Driver))") && Method(tr, "public override bool Read(").Contains("Peace = peace"), "simulator streams the driver's peace (alpha.2: Peace 0 = always alarmed)");
        Expect(Method(tr, "public override void Apply(").Contains("DriverMarker(x, s.Peace)") && Method(tr, "void DriverMarker(").Contains("sr.enabled = m.SpriteOn"), "observer presents the original rule");
        Expect(NerPedestrianRules.Marker(default(byte)).SpriteOn, "negative control: an unset peace (0) shows the marker - the alpha.2 symptom");
    }

    // R1 / R5: original NPC voice on the observing PC
    static void NpcVoice()
    {
        var ai = Types()["AI"]; int sites = 0;
        foreach (var m in new[] { "Update", "HeardSound", "HeardSoundAction", "SurpriseMotherfucka", "EscapeHomeAndCallCops" })
        {
            var b = ai.Methods.First(x => x.Name == m && x.HasBody).Body.Instructions.ToList();
            for (int i = 0; i < b.Count; i++)
            {
                if (b[i].OpCode != OpCodes.Callvirt || !(IsCall(b[i], "PlayOneShot") || IsCall(b[i], "Play")) || ((MethodReference)b[i].Operand).DeclaringType.Name != "AudioSource") continue;
                bool voice = false; for (int k = i - 1; k >= 0 && k >= i - 12; k--) if (b[k].OpCode == OpCodes.Ldfld && IsField(b[k], "VoiceSource")) { voice = true; break; }
                if (voice && (((MethodReference)b[i].Operand).Parameters.Count == (IsCall(b[i], "PlayOneShot") ? 1 : 0))) sites++;
            }
        }
        Expect(sites == 7, "seven original VoiceSource call sites (got " + sites + ")");
        foreach (var f in new[] { "VoiceSource", "huh_sounds", "surprise_sounds", "scream_sounds", "spotted_sounds_armed", "caught_sounds_armed", "wake_scared_sounds" }) Expect(FindField(ai, f) != null, "AI." + f);

        Expect(NerEvent.NerEventMax == 11 && (byte)NerEventKind.Voice == 11, "Voice event kind 11");
        var ev = new NerEvent { Region = 5, Owner = 1, Epoch = 2, Seq = 3, Kind = NerEventKind.Voice, Key = NerKinds.Key(NerKind.Resident, 7), Life = 1, Arg = unchecked((int)NerHash.Of("huh_01")), F = 1f };
        var w = new NetDataWriter(); ev.Write(w); var r = new NetDataReader(w.Data, 0, w.Length); r.GetByte(); NerEvent d;
        Expect(NerEvent.TryRead(r, out d) && d.Kind == NerEventKind.Voice && (uint)d.Arg == NerHash.Of("huh_01") && d.F == 1f, "voice event round trip");

        var res = Src("Plugin", "NerResidents.cs");
        Expect(Method(res, "static void VoiceOneShot(").Contains("src.PlayOneShot(clip);") && Method(res, "static void VoicePlay(").Contains("src.Play();"), "the original call always runs");
        Expect(Method(res, "static void Voice(").Contains("!e.Local") && Method(res, "static void Voice(").Contains("NerEventKind.Voice"), "only the simulating PC sends");
        Expect(Method(res, "void PlayVoice(").Contains("if (!e.Observed") && Method(res, "void PlayVoice(").Contains("NerHash.Of(arr[i].name) == h"), "observer plays the same clip of its own NPC");
        Expect(Method(res, "static IEnumerable<CodeInstruction> VoiceTranspiler(").Contains("Equals(list[k].operand, _voiceF)"), "only VoiceSource calls are routed");
    }

    static void NpcQa2Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 69 && ProtocolInfo.ModVersion == "0.1.0-alpha.4", "protocol 69 / mod 0.1.0-alpha.4");
    }
}
