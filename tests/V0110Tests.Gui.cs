// 0.1.10 item 4: no GUILayout pass while no panel is open. What Unity does with the switch is read from the game's own IMGUI module.
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

static partial class V0110Tests
{
    static partial void RegisterGui()
    {
        Run("G.01 IL: the layout pass allocates two GUILayoutGroups per frame and only runs with useGUILayout", GuiCost);
        Run("G.02 source: GUILayout is used by the panel files only; notices, status, name tag and hearts draw into fixed rectangles", GuiUsers);
        Run("G.03 wiring: switched in Update after the menu, before OnGUI; a panel never draws without its layout pass", GuiWiring);
    }
    static void GuiCost()
    {
        var mod = AssemblyDefinition.ReadAssembly(Path.Combine(_managed, "UnityEngine.IMGUIModule.dll")).MainModule;
        var begin = mod.GetType("UnityEngine.GUIUtility").Methods.First(m => m.Name == "BeginGUI").Body.Instructions; int call = begin.ToList().FindIndex(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "Begin");
        Expect(call > 0 && begin.Take(call).Any(i => i.OpCode == OpCodes.Ldarg_2) && begin.Take(call).Any(i => i.OpCode.FlowControl == FlowControl.Cond_Branch), "Begin only with useGUILayout");
        Expect(mod.GetType("UnityEngine.GUILayoutUtility").Methods.First(m => m.Name == "Begin").Body.Instructions.Count(i => i.OpCode == OpCodes.Newobj && ((MethodReference)i.Operand).DeclaringType.Name == "GUILayoutGroup") == 2, "two groups");
    }
    static void GuiUsers()
    {
        foreach (var f in Directory.GetFiles(Path.Combine(RepoSrc(), "Plugin"), "*.cs")) if (File.ReadAllText(f).Split('\n').Any(l => l.Contains("GUILayout.") && !l.TrimStart().StartsWith("//"))) Expect(Path.GetFileName(f).StartsWith("MultiplayerMenu."), Path.GetFileName(f));
        Expect(!Member(Src(@"Plugin\MultiplayerMenu.Ui.cs"), "void DrawNotice()").Contains("GUILayout") && !Member(Src(@"Plugin\MultiplayerMenu.Dev.cs"), "void DrawDevStatus()").Contains("GUILayout"), "drawn without a panel");
        Expect(Member(Src(@"Plugin\MultiplayerMenu.Ui.cs"), "public void OnGUI()").Contains("if (!_open) { DrawNotice(); if (_devStatus) DrawDevStatus(); return; }"), "nothing else is drawn while closed");
    }
    static void GuiWiring()
    {
        var p = Src(@"Plugin\Plugin.cs"); var u = Member(p, "void UpdateBody()"); int menu = u.IndexOf("_menu.Update();"), sync = u.IndexOf("SyncLayout();");
        Expect(menu > 0 && sync > menu && sync < u.IndexOf("LoadGate.Suspended"), "every frame, also while loading"); Expect(p.Contains("if (_menu != null && (_layout || !_menu.PanelOpen)) _menu.OnGUI();"), "guard");
        Expect(Member(p, "void SyncLayout()").Contains("bool want = _menu != null && _menu.PanelOpen;") && Src(@"Plugin\MultiplayerMenu.cs").Contains("internal bool PanelOpen { get { return _open; } }"), "follows the panel");
    }
}
