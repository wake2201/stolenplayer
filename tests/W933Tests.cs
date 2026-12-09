// W9.3.3 offline tests: per reported defect - real Shared code (rules, codecs, host decisions), source glue of the Unity side,
// and original-IL facts read from the installed Assembly-CSharp with Mono.Cecil (first argument = the game's Managed folder).
// They prove rules / codecs / wiring / original facts only: gameplay is PENDING MANUAL TWO-PC QA (TESTING.md section 70).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W933Tests
{
    static int _passed, _failed;
    static string _managed; static AssemblyDefinition _game;
    const int Madison = 99;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("01 original IL: AI.DogSmellMeat(Dog_Meat) is the dog's claim (meat_object, eat_meat, feed-dog Mission_Complete); only caller Dog_Meat.DetectedDogs", OriginalDogIl);
        Run("02 item ops: Place = settled item without inventory change, Consume removes, one winner between pickup / dog, ops 5..6 on the wire only", PlaceConsumeRules);
        Run("03 meat glue: rest -> RegisterThrown (host in place + HostDropMark, client Place proposal), Gone after the commit, copies not pickable, dog claim hook", MeatGlue);
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        if (_failed > 0) Console.WriteLine("W9.3.3 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        else Console.WriteLine("W9.3.3 TESTS PASSED (" + _passed + ")");
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ------------------------------------------------------------------ 1-3 Dog Meat
    static void OriginalDogIl()
    {
        var smell = Method("AI", "DogSmellMeat");
        Expect(smell.Parameters.Count == 1 && smell.Parameters[0].ParameterType.Name == "Dog_Meat", "DogSmellMeat(Dog_Meat)");
        Expect(Stores(smell, "meat_object") && Stores(smell, "eat_meat"), "the dog takes the meat (meat_object, eat_meat)");
        Expect(Calls(smell, "Mission_Item", "Mission_Complete"), "feed-dog mission step on the smelling dog");
        int callers = 0;
        foreach (var t in _game.MainModule.GetTypes()) foreach (var m in t.Methods) if (m.HasBody && Calls(m, "AI", "DogSmellMeat")) { callers++; Expect(t.Name == "Dog_Meat" && m.Name == "DetectedDogs", "unexpected caller " + t.Name + "." + m.Name); }
        Expect(callers == 1, "exactly one caller (Dog_Meat.DetectedDogs), found " + callers);
        Expect(Calls(Method("PlayerScript", "<Attack>d__703", "MoveNext"), "UnityEngine.Object", "Instantiate"), "the throw instantiates the original prefab");
    }

    static void PlaceConsumeRules()
    {
        var wh = new WorldHost(7);
        wh.SetPlayerRegion(1, Madison, 0); wh.SetPlayerRegion(2, Madison, 0);
        wh.ItemTxnHook = (s, t) => ProposalCode.Accepted;
        string why;
        var place = new ItemTxnRequest { Op = ItemOp.Place, Txn = 0x80000001u, ItemId = 42, Region = Madison, Pos = new Vec3(1, 2, 3), Rot = Quat16.From(0, 0, 0, 1) };
        ItemTxnRequest back; Expect(ItemTxnRequest.TryParse(place.Encode(), out back) && back.Op == ItemOp.Place && back.Txn == 0x80000001u, "Place round trip");
        var bad = place.Encode(); bad[0] = 7; Expect(!ItemTxnRequest.TryParse(bad, out back), "op 7 refused");
        Expect(wh.ItemTransaction(2, place, 1, out why) == ProposalCode.Accepted, "P2 places its resting meat");
        var l = wh.Items.InRegion(Madison);
        Expect(l.Count == 1 && l[0].Settled && l[0].Origin == 2 && l[0].OriginTxn == 0x80000001u && l[0].Sim == 2, "placed item is settled at the reported pose, origin P2");
        uint id = l[0].Id;
        Expect(wh.ItemTransaction(1, new ItemTxnRequest { Op = ItemOp.Place, ItemId = 42, Region = 97, Pos = new Vec3(0, 0, 0), Rot = Quat16.From(0, 0, 0, 1) }, 1, out why) == ProposalCode.NotAuthorized, "place only in the own region");
        // dog first, then a pickup: the pickup loses
        Expect(wh.ItemTransaction(1, new ItemTxnRequest { Op = ItemOp.Consume, WorldId = id, Region = Madison, ItemId = 42 }, 2, out why) == ProposalCode.Accepted, "P1's dog claims it");
        Expect(wh.ItemTransaction(2, new ItemTxnRequest { Op = ItemOp.Pickup, WorldId = id, Region = Madison, ItemId = 42 }, 2, out why) == ProposalCode.Stale, "pickup after the dog claim refused");
        Expect(wh.Items.InRegion(Madison).Count == 0 && wh.Items.Consumed == 1 && wh.Items.Placed == 1, "registry empty, counters");
        // pickup first, then a dog: the dog loses; two pieces stay independent
        wh.ItemTransaction(1, new ItemTxnRequest { Op = ItemOp.Place, ItemId = 42, Region = Madison, Pos = new Vec3(5, 0, 5), Rot = Quat16.From(0, 0, 0, 1) }, 3, out why);
        wh.ItemTransaction(1, new ItemTxnRequest { Op = ItemOp.Place, ItemId = 42, Region = Madison, Pos = new Vec3(6, 0, 5), Rot = Quat16.From(0, 0, 0, 1) }, 3, out why);
        var two = wh.Items.InRegion(Madison); Expect(two.Count == 2 && two[0].Id != two[1].Id, "two pieces, two ids");
        Expect(wh.ItemTransaction(2, new ItemTxnRequest { Op = ItemOp.Pickup, WorldId = two[0].Id, Region = Madison, ItemId = 42 }, 4, out why) == ProposalCode.Accepted, "P2 picks up piece 1");
        Expect(wh.ItemTransaction(1, new ItemTxnRequest { Op = ItemOp.Pickup, WorldId = two[0].Id, Region = Madison, ItemId = 42 }, 4, out why) == ProposalCode.Stale, "P1 simultaneous pickup of piece 1 loses");
        Expect(wh.ItemTransaction(2, new ItemTxnRequest { Op = ItemOp.Consume, WorldId = two[0].Id, Region = Madison, ItemId = 42 }, 4, out why) == ProposalCode.Stale, "a dog after the pickup loses");
        Expect(wh.Items.InRegion(Madison).Count == 1 && wh.Items.InRegion(Madison)[0].Id == two[1].Id, "piece 2 untouched");
    }

    static void MeatGlue()
    {
        var wis = Src("Plugin", "WorldItemSync.cs"); var ts = Src("Plugin", "ThrowSync.cs");
        var reg = Between(wis, "internal bool RegisterThrown(", "static bool DogSmellPrefix(");
        Expect(reg.Contains("ItemOp.Place") && reg.Contains("HostDropMark") && reg.Contains("_world.Host.ItemTransaction") && reg.Contains("SendProposal") && reg.Contains("0x80000000u"), "host commits in place (drop mark), client proposes Place with a nonce outside the record txn range");
        Expect(reg.Contains("MeatShowable(itemId)") && wis.Contains("_itemDrop(it) as GameObject != null"), "only the original meat item with a drop_object");
        var hook = Between(wis, "case ItemOp.Place:", "case ItemOp.Convert:");
        Expect(hook.Contains("MeatShowable(t.ItemId)") && hook.Contains("case ItemOp.Consume:") && hook.Contains("Stale"), "host validates Place / Consume");
        Expect(!hook.Contains("HostP2ItemTxn"), "Place / Consume never change the Player-2 record");
        Expect(wis.Contains("AccessTools.Method(aiT, \"DogSmellMeat\", new[] { meatT })") && wis.Contains("\"DogSmellPrefix\""), "dog claim hook on the original AI.DogSmellMeat");
        var dog = Between(wis, "bool AllowDogMeat(", "void ApplyThrow(");
        Expect(dog.Contains("_eatOk.Contains(go)") && dog.Contains("ItemOp.Consume") && dog.Contains("Unbind(wid, false)") && dog.Contains("return false;"), "dog waits for / takes the claim, keeps the original object it eats");
        Expect(wis.Contains("if (ThrowSync.IsCopy(pick.gameObject)) return false;"), "in-flight copies are not pickable (no WLOOT refusal)");
        Expect(wis.Contains("if (t.Op == ItemOp.Place || t.Op == ItemOp.Consume) { ApplyThrow(t, why); return; }"), "client acknowledgments bypass the record path");
        Expect(wis.Contains("(_txn.Op == ItemOp.Drop || _txn.Op == ItemOp.Place) && it.Origin == _me"), "own pending Place not spawned twice");
        Expect(ts.Contains("WorldItemSync.ThrownRegistered = OnRegistered;") && ts.Contains("if (o.Rested) { TryRegister(o, now); continue; }"), "owner registers at rest");
        var on = Between(ts, "static void OnRegistered(", "internal static bool IsCopy(");
        Expect(on.Contains("ThrowOp.Gone") && on.Contains("o.Shared = true") && !on.Contains("_own.Remove"), "copy removed on the other PC after the commit, no removal while enumerating");
    }

    // ------------------------------------------------------------------ helpers
    static bool Stores(MethodDefinition m, string field) { return m.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == field); }
    static bool Loads(MethodDefinition m, string field) { return m.Body.Instructions.Any(i => (i.OpCode == OpCodes.Ldfld || i.OpCode == OpCodes.Ldflda) && ((FieldReference)i.Operand).Name == field); }
    static bool Calls(MethodDefinition m, string type, string name)
    {
        return m.Body.Instructions.Any(i => (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) && i.Operand is MethodReference
            && ((MethodReference)i.Operand).Name == name && (((MethodReference)i.Operand).DeclaringType.Name == type || ((MethodReference)i.Operand).DeclaringType.FullName == type));
    }
    static MethodDefinition Method(string type, string name) { return Method(type, null, name); }
    static MethodDefinition Method(string type, string nested, string name)
    {
        if (_game == null)
        {
            Expect(_managed != null && File.Exists(Path.Combine(_managed, "Assembly-CSharp.dll")), "game Managed folder required (first argument)");
            var res = new DefaultAssemblyResolver(); res.AddSearchDirectory(_managed);
            _game = AssemblyDefinition.ReadAssembly(Path.Combine(_managed, "Assembly-CSharp.dll"), new ReaderParameters { AssemblyResolver = res });
        }
        var t = _game.MainModule.GetTypes().FirstOrDefault(x => x.FullName == type);
        Expect(t != null, "original type " + type);
        if (nested != null) { t = t.NestedTypes.FirstOrDefault(x => x.Name == nested); Expect(t != null, "original nested type " + type + "/" + nested); }
        var m = t.Methods.FirstOrDefault(x => x.Name == name && x.HasBody);
        Expect(m != null, "original method " + type + "." + name);
        return m;
    }
    static string Between(string s, string a, string b)
    {
        int i = s.IndexOf(a, StringComparison.Ordinal); if (i < 0) throw new Exception("missing: " + a);
        int j = s.IndexOf(b, i + a.Length, StringComparison.Ordinal); if (j < 0) throw new Exception("missing end: " + b);
        return s.Substring(i, j - i);
    }
    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)); }
        if (Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "src"))) return Directory.GetCurrentDirectory();
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
}
