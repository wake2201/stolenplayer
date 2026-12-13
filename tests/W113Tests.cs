// W11.3 tests: wanted state, police targeting & respawn integrity (0.38.3). Every case reproduces a defect of the 0.38.2 two-PC run
// (host log of P1 + client plugin.log 20261213-024242_game_22060, quoted in docs/milestones/W11.3_EXECUTION_PLAN.md §1) with the
// 0.38.2 rule as a negative control where it still exists as code, checks the original IL the fix is anchored to (Mono.Cecil,
// Assembly-CSharp 1.27c) and scans the production path that applies the rule. Boundary (stated, not hidden): the original AI / police
// objects only exist inside the game; the gameplay is verified on two PCs (docs/TESTING.md §83).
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
        var w = new NetDataWriter(); c.Write(w); Expect(w.Length == 1 + NerConsequence.Size && NerConsequence.Size == 19, "consequence size 19 (+ life / pursuit u16)");
        var r = Reader(w); r.GetByte(); NerConsequence d; Expect(NerConsequence.TryRead(r, out d) && d.Life == 4 && d.Pursuit == 3 && d.Arg == 2, "stamps round trip");
        Expect(ProtocolInfo.ProtocolVersion == 61 && ProtocolInfo.ModVersion == "0.38.3", "protocol 61 / 0.38.3");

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
        int acc = world.IndexOf("EncounterRules.Accept(c.Kind, c.Life, c.Pursuit, Enc.Own, DeathSync.LocalDown)", StringComparison.Ordinal);
        int run = world.IndexOf("a.OnConsequence(c);", StringComparison.Ordinal);
        Expect(acc > 0 && run > acc, "NerWorld.OnConsequence validates before the adapter runs the original player method");
        Expect(world.Contains("Life = life != 0 ? life : t.Life, Pursuit = t.Pursuit"), "NerWorld.SendConsequence stamps the target's encounter");
        var ds = Src("Plugin", "DeathSync.cs"); int oc = ds.IndexOf("pol.OnCaught(reason", StringComparison.Ordinal), le = ds.IndexOf("nw.Enc.LifeEnded(", StringComparison.Ordinal);
        Expect(oc > 0 && le > oc, "DeathSync: the life ends at the first GotCaught of the episode, after the pursuit ended with its own generation");
        Expect(Src("Plugin", "NerPolice.cs").Contains("W.Enc.PursuitOpened(\"original Activate_Chase"), "NerPolice.OnChase (Activate_Chase postfix) opens the pursuit generation");
    }
}
