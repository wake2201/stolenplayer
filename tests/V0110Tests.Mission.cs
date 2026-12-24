// 0.1.10 item 3: the mission catalogue and the job rows stay valid while the hacking minigame is open; every real scene load reads them again.
using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class V0110Tests
{
    static partial void RegisterMission()
    {
        Run("M.01 IL: nothing replaces, extends or shrinks SelectResidence.residence_missions at runtime", MissionListFixed);
        Run("M.02 IL: HackingPuzzle is loaded additively and closed again; no other minigame scene exists", MissionPuzzleScene);
        Run("M.03 rule: kept only for that scene, additive, complete and alive", MissionKeepRule);
        Run("M.04 source: every other load clears catalogue and rows; the client's book reset is unchanged for all scenes", MissionWiring);
    }
    static void MissionListFixed()
    {
        int reads = 0;
        foreach (var u in Uses("residence_missions"))
        {
            Expect(u.Value.OpCode != OpCodes.Stfld || u.Key.IsConstructor, "assigned in " + u.Key.FullName); if (u.Value.OpCode == OpCodes.Stfld) continue;
            Expect(u.Value.OpCode == OpCodes.Ldfld, u.Key.FullName + " " + u.Value.OpCode); reads++;
            for (var i = u.Value.Next; i != null; i = i.Next)
            {   // the first List<Mission_Inventory> call after the load is the use of this list
                var r = i.Operand as MethodReference; if (r == null || !r.DeclaringType.FullName.StartsWith("System.Collections.Generic.List`1<Mission_Inventory>")) continue;
                Expect(r.Name == "get_Item" || r.Name == "get_Count", u.Key.FullName + " calls " + r.Name); break;
            }
        }
        Expect(reads > 30, "reads " + reads);
        foreach (var t in Types().Values) foreach (var m in t.Methods) if (m.HasBody) foreach (var i in m.Body.Instructions)
        {
            var r = i.Operand as MethodReference; if (r == null || !r.DeclaringType.FullName.StartsWith("System.Collections.Generic.List`1<Mission_Inventory>")) continue;
            Expect(!new[] { "Add", "AddRange", "Insert", "Remove", "RemoveAt", "RemoveAll", "Clear", "set_Item" }.Contains(r.Name) || !m.Body.Instructions.Any(x => x.Operand is FieldReference && ((FieldReference)x.Operand).Name == "residence_missions"), m.FullName + " changes a mission list");
        }
    }
    static void MissionPuzzleScene()
    {
        var load = Types()["GameManager"].Methods.First(m => m.Name == "LoadHackingPuzzle").Body.Instructions; int at = load.ToList().FindIndex(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "LoadScene");
        Expect(at >= 2 && load[at - 1].OpCode == OpCodes.Ldc_I4_1 && (string)load[at - 2].Operand == MissionBoardRules.OverlayScene, "LoadScene(\"HackingPuzzle\", Additive)");
        Expect(Types()["GameManager"].Methods.First(m => m.Name == "CloseHackingPuzzle").Body.Instructions.Any(i => i.Operand as string == MissionBoardRules.OverlayScene), "closed by name");
        var additive = Uses("LoadScene").Where(u => u.Key.DeclaringType.FullName == "GameManager").Select(u => u.Key.Name).OrderBy(x => x).ToArray(); Expect(additive.SequenceEqual(new[] { "LoadHackingPuzzle", "LoadMenu" }), "GameManager.LoadScene users: " + string.Join(",", additive));
    }
    static void MissionKeepRule()
    {
        Expect(MissionBoardRules.KeepCatalog(true, "HackingPuzzle", 40, 40), "minigame");
        Expect(!MissionBoardRules.KeepCatalog(false, "HackingPuzzle", 40, 40), "single load destroys the world"); Expect(!MissionBoardRules.KeepCatalog(true, "HackingPuzzle", 40, 39), "a residence is gone"); Expect(!MissionBoardRules.KeepCatalog(true, "HackingPuzzle", 0, 0), "never read");
        foreach (var s in new[] { "MainScene", "MadisonSt", "Hillville", "PlayerHideout", "Jail", "MainMenuNew", "hackingpuzzle", "" }) Expect(!MissionBoardRules.KeepCatalog(true, s, 40, 40) && !MissionBoardRules.KeepCatalog(false, s, 40, 40), s);
    }
    static void MissionWiring()
    {
        var h = Member(Src(@"Plugin\MissionSync.cs"), "void OnSceneLoaded(");
        Expect(h.Contains("if (x.R != null) alive++") && h.Contains("else { _catalog.Clear(); if (_board != null) _board.SceneChanged(); _nextCatalog = 0; }"), "rebuild for all others");
        Expect(h.Contains("\n            _head = uint.MaxValue; _book = _host ? _book : new MissionBook(); _live = false;"), "book reset outside the branch");
    }
}
