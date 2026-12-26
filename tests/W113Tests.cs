// W11.3 tests: wanted state, police targeting & respawn integrity (0.38.3). Every case reproduces a defect of the 0.38.2 two-PC run
// (host log of P1 + client plugin.log 20261213-024242_game_22060, quoted in internal W11.3 plan §1) with the
// 0.38.2 rule as a negative control where it still exists as code, checks the original IL the fix is anchored to (Mono.Cecil,
// Assembly-CSharp 1.27c) and scans the production path that applies the rule. Boundary (stated, not hidden): the original AI / police
// objects only exist inside the game; the gameplay is verified on two PCs (internal QA checklist §83).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W113Tests
{
    static int _passed, _failed;
    static string _managed;
    static Dictionary<string, TypeDefinition> _types;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("01 encounter wire: MsgType 45 codec (slot / life / pursuit / active / stars), malformed rejected, book monotonic (old life / old pursuit ignored, wrap-around), life end and pursuit change reported once", EncounterWire);
        Run("02 consequence stamps: NerConsequence carries life + pursuit (protocol 61); target PC verdicts - stale life, caught screen, Tazed without / with an old pursuit rejected, Marked always; 0.38.2 accepted every consequence (negative control); production path validates before the original runs", ConsequenceStamps);
        Run("03 escalation IL: every policeStarsAmount site (ctor = 1, AI.Update 2 reads, Delayed_Police_Call read / increment AFTER the call), legitimate escalations kept (PolicemanKilledResponse 3 stars, AddNewStar, StartPoliceChase severity), wanted writers instrumented and refused inside a remote context", EscalationIl);
        Run("04 escalation memory: 0.38.2 one field per NPC reached 3 stars across lives / players (negative control); per NPC, player and life; refused calls do not escalate; new life starts at 1; original 1 -> 2 -> 3 kept inside one encounter", EscalationMemory);
        Run("05 NPC encounter owner: P1 alarm + P1 arrest + target switch to innocent P2 -> delayed call rejected (0.38.2 charged P2: negative control); new offence after respawn works; reversed roles; calm; E4 stale 3-star calls; one decision for every origin; no timer", EncounterOwner);
        Run("06 replicated / duplicate calls: repeat gate on replicated calls, higher level and later calls kept, 0.38.2 Replaying bypass removed", ReplayGate);
        Run("07 police cannot target a remote player", PoliceEligibility);
        Run("08 officer / police car IL: Player_Is_Seen / Update taser / CopCar ram + CarCompromised have no wanted check, police never start a pursuit themselves, AllBoolsFalse / SendBackToCar return path; production disengage", OfficerIl);
        Run("09 respawn lifecycle: repeated local arrest and escape without police transfer", RespawnLifecycle);
        Console.WriteLine(_failed == 0 ? "W11.3 TESTS PASSED (" + _passed + ")" : "W11.3 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }
    static void Info(string s) { Console.WriteLine("      " + s); }

    // ---- original IL / source helpers ----
    static Dictionary<string, TypeDefinition> Types()
    {
        if (_types != null) return _types;
        string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
        if (path == null || !File.Exists(path)) throw new Exception("Managed folder required (Assembly-CSharp.dll)");
        var asm = AssemblyDefinition.ReadAssembly(path);
        _types = new Dictionary<string, TypeDefinition>();
        foreach (var t in asm.MainModule.GetTypes()) _types[t.FullName] = t;
        return _types;
    }
    static TypeDefinition Nested(string owner, string prefix) { return Types()[owner].NestedTypes.First(n => n.Name.StartsWith(prefix, StringComparison.Ordinal)); }
    static List<Instruction> Body(TypeDefinition t, string m) { return t.Methods.First(x => x.Name == m && x.HasBody).Body.Instructions.ToList(); }
    static List<Instruction> Body(string t, string m) { return Body(Types()[t], m); }
    static bool IsCall(Instruction i, string name) { var r = i.Operand as MethodReference; return r != null && r.Name == name; }
    static bool IsField(Instruction i, string name) { var r = i.Operand as FieldReference; return r != null && r.Name == name; }
    static int At(List<Instruction> b, int offset) { return b.FindIndex(x => x.Offset == offset); }
    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)); }
        if (Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "src"))) return Directory.GetCurrentDirectory();
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
    static NetDataReader Reader(NetDataWriter w) { var r = new NetDataReader(w.CopyData()); return r; }

    // ---- 01 ----
    static void EncounterWire()
    {
        var s = new EncounterState { Slot = 2, Life = 3, Pursuit = 7, Active = true, Stars = 2 };
        var w = new NetDataWriter(); EncounterCodec.Write(w, s);
        Expect(w.Length == 1 + EncounterCodec.Size, "size 1 + " + EncounterCodec.Size);
        var r = Reader(w); Expect(r.GetByte() == (byte)MsgType.Encounter && (byte)MsgType.Encounter == 45, "MsgType 45 Encounter");
        EncounterState d; Expect(EncounterCodec.TryRead(r, out d) && d.Slot == 2 && d.Life == 3 && d.Pursuit == 7 && d.Active && d.Stars == 2, "round trip");
        var bad = new NetDataWriter(); EncounterCodec.Write(bad, new EncounterState { Slot = 9, Life = 1 }); r = Reader(bad); r.GetByte();
        Expect(!EncounterCodec.TryRead(r, out d), "slot 9 rejected");
        bad.Reset(); EncounterCodec.Write(bad, new EncounterState { Slot = 1, Life = 0 }); r = Reader(bad); r.GetByte();
        Expect(!EncounterCodec.TryRead(r, out d), "life 0 (never) rejected");
        var shortW = new NetDataWriter(); shortW.Put((byte)1); shortW.Put((ushort)1); r = Reader(shortW); Expect(!EncounterCodec.TryRead(r, out d), "truncated rejected");

        var book = new EncounterBook(); bool life, pur;
        Expect(book.Apply(new EncounterState { Slot = 2, Life = 1, Pursuit = 0 }, out life, out pur) && !life, "first state accepted, no life end");
        Expect(book.Apply(new EncounterState { Slot = 2, Life = 1, Pursuit = 1, Active = true, Stars = 1 }, out life, out pur) && pur && !life, "pursuit 1 opened");
        Expect(book.Apply(new EncounterState { Slot = 2, Life = 2, Pursuit = 1 }, out life, out pur) && life && !pur, "arrest: life 1 -> 2 reported once");
        Expect(!book.Apply(new EncounterState { Slot = 2, Life = 1, Pursuit = 1, Active = true }, out life, out pur), "late state of the ended life ignored");
        Expect(!book.Apply(new EncounterState { Slot = 2, Life = 2, Pursuit = 0 }, out life, out pur), "older pursuit of the same life ignored");
        Expect(book.Apply(new EncounterState { Slot = 2, Life = 2, Pursuit = 1 }, out life, out pur) && !life && !pur, "heartbeat repeat: no change reported");
        Expect(book.Get(2).Life == 2 && !book.Get(2).Active && book.Get(1).Life == 0, "per-slot book");
        Expect(EncounterRules.Newer(1, 65535) && !EncounterRules.Newer(65535, 1) && EncounterRules.Next(65535) == 1, "u16 wrap-around (0 = never is skipped)");
        Expect(book.Apply(new EncounterState { Slot = 2, Life = 65535 }, out life, out pur) == false, "a life far behind (wrapped backwards) is ignored");
    }

    // ---- 02 ----
    static void ConsequenceStamps()
    {
        var c = new NerConsequence { Region = 2, Key = NerKinds.Key(NerKind.Resident, 9), Kind = NerConsequenceKind.PoliceCall, Target = 2, Arg = 2, Life = 4, Pursuit = 3 };
        var w = new NetDataWriter(); c.Write(w); Expect(w.Length == 1 + NerConsequence.Size && NerConsequence.Size == 21, "consequence size 21 (+ life / pursuit u16, 0.1.4 jail attempt u16)");
        var r = Reader(w); r.GetByte(); NerConsequence d; Expect(NerConsequence.TryRead(r, out d) && d.Life == 4 && d.Pursuit == 3 && d.Arg == 2, "stamps round trip");
        Expect(ProtocolInfo.ProtocolVersion == 74 && ProtocolInfo.ModVersion == "0.1.11", "protocol 74 / mod 0.1.11");

        var own = new EncounterState { Slot = 2, Life = 5, Pursuit = 3, Active = true, Stars = 1 };
        // E3 / E5: P2 was innocent - a PoliceCall decided for P1's ended alarm reaches P2 with P2's life? the owner is P1, so it is
        // never sent to P2 (NerContext / NerResidents route to the owner); a call stamped with a life that ended is rejected:
        Expect(EncounterRules.Accept(NerConsequenceKind.PoliceCall, 4, 3, own, false) == ConsequenceVerdict.StaleLife, "delayed call of the previous life (before the arrest) rejected after the respawn");
        Expect(EncounterRules.Accept(NerConsequenceKind.PoliceCall, 5, 0, own, false) == ConsequenceVerdict.Accept, "call of the current life accepted (a new offence after respawn works)");
        Expect(EncounterRules.Accept(NerConsequenceKind.PoliceCall, 5, 3, own, true) == ConsequenceVerdict.Down, "nothing new during the caught screen");
        Expect(EncounterRules.Accept(NerConsequenceKind.Tazed, 5, 3, own, false) == ConsequenceVerdict.Accept, "taser of the current pursuit");
        Expect(EncounterRules.Accept(NerConsequenceKind.Tazed, 5, 2, own, false) == ConsequenceVerdict.StalePursuit, "taser decided in an earlier pursuit rejected");
        var innocent = own; innocent.Active = false;
        Expect(EncounterRules.Accept(NerConsequenceKind.Tazed, 5, 3, innocent, false) == ConsequenceVerdict.NotPursued, "E2: an innocent player is never tased");
        Expect(EncounterRules.Accept(NerConsequenceKind.Tazed, 4, 3, own, false) == ConsequenceVerdict.StaleLife, "E2: taser decided before the arrest (life 4) rejected after the respawn");
        Expect(EncounterRules.Accept(NerConsequenceKind.Marked, 0, 0, own, true) == ConsequenceVerdict.Accept, "Marked (world fact) always");
        Expect(EncounterRules.Accept(NerConsequenceKind.Spotted, 0, 0, own, false) == ConsequenceVerdict.NoStamp, "unstamped rejected");
        Expect(EncounterRules.Accept0382() == ConsequenceVerdict.Accept, "NEGATIVE CONTROL 0.38.2: the stale taser / call ran on the respawned player");

        var world = Src("Plugin", "NerWorld.cs");
        int acc = world.IndexOf("EncounterRules.Accept(NerKinds.KindOf(c.Key), c.Kind, c.Life, c.Pursuit, Enc.Own, DeathSync.LocalDown)", StringComparison.Ordinal);   // W11.4: source-aware overload
        int run = world.IndexOf("a.OnConsequence(c);", StringComparison.Ordinal);
        Expect(acc > 0 && run > acc, "NerWorld.OnConsequence validates before the adapter runs the original player method");
        Expect(world.Contains("Life = life != 0 ? life : t.Life, Pursuit = t.Pursuit"), "NerWorld.SendConsequence stamps the target's encounter");
        var ds = Src("Plugin", "DeathSync.cs"); int oc = ds.IndexOf("pol.OnCaught(reason", StringComparison.Ordinal), le = ds.IndexOf("nw.Enc.LifeEnded(", StringComparison.Ordinal);
        Expect(oc > 0 && le > oc, "DeathSync: the life ends at the first GotCaught of the episode, after the pursuit ended with its own generation");
        Expect(Src("Plugin", "NerPolice.cs").Contains("W.Enc.PursuitOpened(\"original Activate_Chase"), "NerPolice.OnChase (Activate_Chase postfix) opens the pursuit generation");
    }

    // ---- 03 ----
    static void EscalationIl()
    {
        var mv = Body(Nested("AI", "<Delayed_Police_Call>"), "MoveNext");
        Expect(IsField(mv[At(mv, 0x0081)], "policeStarsAmount") && IsCall(mv[At(mv, 0x0087)], "StartPoliceChase"), "Delayed_Police_Call IL_0081 reads policeStarsAmount for the call at IL_0087");
        Expect(mv[At(mv, 0x006b)].Operand is FieldReference && IsField(mv[At(mv, 0x006b)], "feel_asleep") && IsField(mv[At(mv, 0x0073)], "canCallPolice"), "IL_006b feel_asleep / IL_0073 canCallPolice skip only the call");
        Expect(At(mv, 0x0093) > At(mv, 0x0087) && IsField(mv[At(mv, 0x0094)], "policeStarsAmount") && mv[At(mv, 0x0099)].OpCode == OpCodes.Ldc_I4_3 && mv[At(mv, 0x00a4)].OpCode == OpCodes.Add && mv[At(mv, 0x00a5)].OpCode == OpCodes.Stfld && IsField(mv[At(mv, 0x00a5)], "policeStarsAmount"),
            "E4: IL_0093..IL_00a5 `if (policeStarsAmount < 3) policeStarsAmount++` runs AFTER the call whatever happened to it (0.38.2: the refused stale call and the misrouted call escalated too)");
        var ctor = Body("AI", ".ctor"); var st = ctor.FindIndex(i => i.OpCode == OpCodes.Stfld && IsField(i, "policeStarsAmount"));
        Expect(st > 0 && ctor[st - 1].OpCode == OpCodes.Ldc_I4_1, "AI..ctor sets policeStarsAmount = 1 (the value a new life starts with)");
        int sites = 0;
        foreach (var t in Types().Values) foreach (var m in t.Methods) if (m.HasBody) foreach (var i in m.Body.Instructions) if ((i.OpCode == OpCodes.Ldfld || i.OpCode == OpCodes.Stfld) && IsField(i, "policeStarsAmount") && m.Name != ".ctor") sites++;
        Expect(sites == 6, "6 non-constructor policeStarsAmount sites (AI.Update 2 reads, MoveNext 3 reads + 1 write) = WantedGate.ExpectedSites; found " + sites);
        var up = Body("AI", "Update");
        Expect(IsField(up[At(up, 0x2ef1)], "policeStarsAmount") && IsField(up[At(up, 0x3622)], "policeStarsAmount"), "AI.Update IL_2ef1 (wake-up call) / IL_3622 (escape-point call) read the memory");
        // legitimate escalations kept (L1): officer down -> 3 stars after 1 s; another house during a pursuit -> AddNewStar below 2
        var pk = Body(Nested("Police_Manager", "<PolicemanKilledResponse>"), "MoveNext");
        int ac = pk.FindIndex(i => IsCall(i, "Activate_Chase"));
        Expect(ac > 0 && pk.Take(ac).Any(i => i.OpCode == OpCodes.Ldc_I4_3) && pk.Any(i => IsCall(i, "One_Police_Less")), "L1: PolicemanKilledResponse = One_Police_Less, wait, Activate_Chase(3, null, true) (kept; its steps are cancelled with the pursuit epoch)");
        var sp = Body("PlayerScript", "StartPoliceChase");
        Expect(sp.Any(i => IsCall(i, "Activate_Chase")) && sp.Any(i => IsCall(i, "NewHouseCalled")) && sp.Any(i => IsField(i, "isPoliceChase")), "StartPoliceChase: !isPoliceChase -> Activate_Chase(stars) else NewHouseCalled (severity = the caller's stars)");
        var add = Body("Police_Manager", "AddNewStar");
        Expect(add.Any(i => IsField(i, "current_stars")) && add.Any(i => i.OpCode == OpCodes.Ldc_I4_2), "AddNewStar below 2 stars only");
        var g = Src("Plugin", "WantedGate.cs");
        Expect(g.Contains("public const int ExpectedSites = 6;") && g.Contains("c.opcode == OpCodes.Ldfld) { c.opcode = OpCodes.Call; c.operand = read;") && g.Contains("c.opcode == OpCodes.Stfld) { c.opcode = OpCodes.Call; c.operand = write;"), "production: transpiler bridges every read / write");
        var pg = Src("Plugin", "PursuitGuard.cs");
        foreach (var m in new[] { "Activate_Chase", "AddNewStar", "One_Police_Less", "SpawnPoliceSimple", "PolicemanKilled" }) Expect(pg.Contains("\"" + m + "\""), "WANTED diagnostics on " + m);
        Expect(pg.Contains("if (NerContext.Depth > 0)") && pg.Contains("never leaks into P"), "wanted writers refused inside a remote context");
    }

    // ---- 04 ----
    static void EscalationMemory()
    {
        // 0.38.2 host log, one NPC 'NPC': 1-star call (P1), stale call skipped (still incremented), PoliceCall(2) routed to the innocent P2,
        // then 3-star calls 9 / 11 s after P1's respawn (pursuits #5 / #6)
        var old = new NpcStarField0382();
        int c1 = old.Call(), c2 = old.Call(), c3 = old.Call(), c4 = old.Call();
        Info("0.38.2 one field per NPC object: calls " + c1 + ", " + c2 + " (stale, skipped), " + c3 + " (misrouted P2), " + c4 + " (P1 after the respawn)");
        Expect(c1 == 1 && c3 == 3 && c4 == 3, "NEGATIVE CONTROL 0.38.2: the same NPC reached 3 stars across lives and players");
        var m = new NpcStarMemory(); const int npc = 4711;
        // P1 life 1: first call accepted -> next call 2 stars (original rule)
        Expect(m.Get(npc, 1, 1) == 1, "first call 1 star (ctor value)");
        m.Store(npc, 1, 1, NpcStarMemory.Escalate(m.Get(npc, 1, 1)));
        Expect(m.Get(npc, 1, 1) == 2, "original escalation inside one encounter kept (1 -> 2)");
        // a refused call does not store (WantedGate.StarsWrite skips the write after MarkRefused) - nothing to do
        Expect(m.Get(npc, 2, 1) == 1, "the teammate's encounter with the same NPC starts at 1 (never raised by P1's calls)");
        Expect(m.Get(npc, 1, 2) == 1, "P1's next life starts at 1 again (= the original scene reload on arrest)");
        m.Store(npc, 1, 1, 3); m.Store(npc, 1, 1, 5); Expect(m.Get(npc, 1, 1) == 3 && NpcStarMemory.Escalate(3) == 3, "max 3");
        var g = Src("Plugin", "WantedGate.cs");
        Expect(g.Contains("if (iid != 0 && _refusedIid == iid) { _refusedIid = 0; StarWritesSkipped++; return; }"), "production: the increment after a refused call is skipped");
        Expect(g.Contains("return Stars.Get(Sid(ai), o, l);"), "production: reads come from the memory of the call's owner and life (W11.4: stable NPC id)");
    }

    // ---- 05 ----
    static void EncounterOwner()
    {
        // E3: NPC alarm by P1 (offence), P1 arrested (life 1 -> 2), the busy NPC switches to the innocent P2, its Delayed_Police_Call is
        // created inside P2's context and resumes after P1's respawn
        var lives = new Dictionary<byte, ushort> { { 1, 1 }, { 2, 1 } }; Func<byte, ushort> lifeOf = p => lives[p];
        var enc = new NpcEncounter(); enc.Offence(1, lifeOf(1));
        lives[1] = 2;   // P1 caught
        enc.Busy(2, lifeOf(2));
        Expect(enc.Owner == 1 && enc.Life == 1, "a later target never takes over an open encounter");
        byte owner; ushort life;
        bool ok = CallOwnerRule.Resolve(0, 0, enc, 2, 2, lifeOf, out owner, out life);   // created in P2's context (fallback = context target P2)
        Expect(!ok && owner == 1 && life == 1, "W11.3: captured owner P1 life 1 -> rejected at resume (P1 is in life 2)");
        Expect(NerCallAttribution.AtCreation(true, 2, 0) == 2, "NEGATIVE CONTROL 0.38.2: AtCreation charged the context target P2 (client: 'pursuit #1 of P2 opened at 2 star(s)')");
        ok = CallOwnerRule.Resolve(1, 1, null, 2, 2, lifeOf, out owner, out life);
        Expect(!ok && owner == 1, "a resumed delayed call keeps the encounter it was created in");
        // new offence after the respawn: the original response
        enc.Offence(1, lifeOf(1)); ok = CallOwnerRule.Resolve(0, 0, enc, 2, 1, lifeOf, out owner, out life);
        Expect(ok && owner == 1 && life == 2, "P1's new offence after the respawn re-owns the encounter: the call goes to P1 (original response)");
        enc.Offence(2, lifeOf(2)); ok = CallOwnerRule.Resolve(0, 0, enc, 1, 1, lifeOf, out owner, out life);
        Expect(ok && owner == 2, "the innocent P2 committing an offence becomes the owner (reversed roles)");
        enc.Calm(); ok = CallOwnerRule.Resolve(0, 0, enc, 0, 1, lifeOf, out owner, out life);
        Expect(ok && owner == 1 && life == 2 && !enc.Open, "calm NPC: next alarm fresh (no timer, no immunity)");
        // E4 on the simulator's own player: engaged at the respawn, no owner -> bound to the ended life
        var e4 = new NpcEncounter(); lives[1] = 3; e4.Offence(1, 2);
        Expect(e4.Stale(lifeOf(1)) && !CallOwnerRule.Resolve(0, 0, e4, 0, 1, lifeOf, out owner, out life), "E4: the 3-star calls 9 / 11 s after the respawn are rejected (0.38.2 window: 180 s timer)");
        var pg = Src("Plugin", "PursuitGuard.cs");
        Expect(!pg.Contains("PursuitRules.Refuse(") && !pg.Contains("PursuitRules.StaleSeconds"), "no post-respawn timer left in the production gate");
        Expect(pg.Contains("{ priority = Priority.First }") && pg.Contains("WantedGate.Handling = true;") && pg.Contains("StartFinalizer"), "one decision for every origin (Priority.First; Harmony runs every prefix)");
        Expect(pg.Contains("WantedGate.ArmEnded(o, me, ended);") && pg.Contains("if (!WantedGate.OwnedByEnded(o)) continue;"), "respawn: engaged NPCs bound to the ended life; the teammate's valid encounters keep their escape / call");
        var res = Src("Plugin", "NerResidents.cs");
        Expect(res.Contains("WantedGate.Resolve(__instance, fb, out owner, out life);") && res.Contains("s._delay[__result] = (uint)owner << 16 | life;"), "delayed call captures owner + life at creation");
        Expect(res.Contains("if (Illegal(flags)) WantedGate.Offence(g.E.Native, p,") && res.Contains("WantedGate.Offence(g.E.Native, p, \"knockout\")") && res.Contains("WantedGate.Offence(o, a.Sender, \"knockout\")"), "offences re-own: seen in a possession, knockout (local + replayed)");
        Expect(res.Contains("if (WantedGate.Handling) return true;"), "the resident prefix defers to the decision");
        Expect(Src("Plugin", "NerContext.cs").Contains("bool valid = WantedGate.Resolve(ai, Actor, out target, out life);"), "remote context: call queued for the owner, stale rejected");
    }

    // ---- 06 ----
    static void ReplayGate()
    {
        var gate = new PoliceCallGate();
        Expect(gate.Accept(7, 2, 10.0) && !gate.Accept(7, 2, 11.0) && gate.Duplicates == 1, "duplicate replicated call within 2 s skipped (no double escalation)");
        Expect(gate.Accept(7, 3, 11.5), "a higher level is not a duplicate (original escalation)");
        Expect(gate.Accept(7, 2, 14.0), "after 2 s a new call is legitimate");
        var pg = Src("Plugin", "PursuitGuard.cs");
        int cons = pg.IndexOf("if (NerWorld.ApplyingConsequence)", StringComparison.Ordinal);
        Expect(cons > 0 && pg.IndexOf("_calls.Accept(u.GetInstanceID(), stars, Now)", cons, StringComparison.Ordinal) > cons, "replicated calls pass the repeat gate");
        Expect(!pg.Contains("if (NerWorld.Replaying) return true;"), "NEGATIVE CONTROL 0.38.2 removed: `if (NerWorld.Replaying) return true;` bypassed the gates");
        var w = Src("Plugin", "NerWorld.cs");
        Expect(w.Contains("_replaying = true; _applyingCons = true;"), "consequence application marked for the gate");
    }

    // ---- 07 ----
    static void PoliceEligibility()
    {
        foreach (bool active in new[] { false, true })
        foreach (var k in new[] { NerKind.Officer, NerKind.PoliceCar, NerKind.Helicopter })
        foreach (NerConsequenceKind c in Enum.GetValues(typeof(NerConsequenceKind)))
            Expect(EncounterRules.Accept(k, c, 2, 1, new EncounterState { Life = 2, Pursuit = 1, Active = active }, false)
                == ConsequenceVerdict.RemotePolice, "no remote police effects even during simultaneous pursuits");
    }
    // ---- 08 ----
    static void OfficerIl()
    {
        var seen = Body("PolicemanAI", "Player_Is_Seen");
        Expect(seen.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "sees_player")) && !seen.Any(i => IsField(i, "isPoliceChase") || IsField(i, "illegal")), "E1: Player_Is_Seen sets sees_player without any wanted check (eligibility must come from the mod)");
        var up = Body("PolicemanAI", "Update");
        Expect(IsCall(up[At(up, 0x1139)], "GetTazed") && IsField(up[At(up, 0x0f14)], "tryShooting"), "taser IL_1139 GetTazed, taser pose loop IL_0f14 tryShooting (E2)");
        Expect(!up.Any(i => IsField(i, "isPoliceChase")), "PolicemanAI.Update never reads PlayerScript.isPoliceChase");
        var ab = Body("PolicemanAI", "AllBoolsFalse");
        Expect(ab.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "tryShooting")) && ab.Any(i => i.OpCode == OpCodes.Stfld && IsField(i, "chase")), "AllBoolsFalse clears tryShooting / chase (SendBackToCar = original return path)");
        Expect(Body("PolicemanAI", "SendBackToCar").Any(i => IsCall(i, "AllBoolsFalse")), "SendBackToCar calls AllBoolsFalse");
        var car = Body("CopCar", "Update");
        Expect(IsField(car[At(car, 0x013d)], "sees_player") && IsField(car[At(car, 0x014a)], "isPoliceChase"), "CopCar.Update IL_013d / IL_014a: one branch checks isPoliceChase");
        int comp = At(car, 0x0295), ram = At(car, 0x02a3);
        Expect(IsCall(car[comp], "CarCompromised") && IsField(car[ram], "driveAtPlayer") && !car.Skip(At(car, 0x0233)).Take(comp - At(car, 0x0233)).Any(i => IsField(i, "isPoliceChase")), "E1 car: CarCompromised IL_0295 + ram IL_02a3 without an isPoliceChase check");
        foreach (var t in new[] { "PolicemanAI", "CopCar" })
            Expect(!Types()[t].Methods.Where(m => m.HasBody).Any(m => m.Body.Instructions.Any(i => IsCall(i, "StartPoliceChase"))), t + " never calls StartPoliceChase: police only serve pursuits opened by an offence");
        var rep = Src("Plugin", "NerPolice.Replication.cs");
        Expect(rep.Contains("return !observed;") && !rep.Contains("NerActors") && !rep.Contains("NerContext.Patch"), "local AI unmodified, observed decisions suppressed");
    }

    // ---- 09 ----
    static void RespawnLifecycle()
    {
        // repeated arrests / escapes
        var own = new EncounterState { Slot = 1, Life = 1, Pursuit = 0 };
        for (int n = 0; n < 5; n++)
        {
            own.Pursuit = EncounterRules.Next(own.Pursuit); own.Active = true; ushort life = own.Life;
            if (n % 2 == 0) { own.Life = EncounterRules.Next(own.Life); own.Active = false; }   // arrest
            else own.Active = false;                                                             // escape
            Expect(EncounterRules.Accept(NerKind.Officer, NerConsequenceKind.Tazed, life, own.Pursuit, own, false) == ConsequenceVerdict.RemotePolice, "no remote attack after arrest or escape");
        }
        Expect(Src("Plugin","NerPolice.cs").Contains("RemoveEntities(_pm, out o, out c, out h)") && !Src("Plugin","NerPolice.cs").Contains("HandOver("), "local arrest removes only own pursuit");
    }
}
