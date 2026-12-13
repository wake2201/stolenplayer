// W10 offline tests: NPC, police and world AI synchronization. Per phase: real Shared code (rules, codecs, books, host
// decisions with reordered / delayed / duplicated messages), the source wiring of the Unity side, and original-IL facts read
// from the installed Assembly-CSharp with Mono.Cecil (first argument = the game's Managed folder). Gameplay is PENDING MANUAL
// TWO-PC QA (TESTING.md section 73).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W10Tests
{
    static int _passed, _failed;
    static string _managed; static AssemblyDefinition _game;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("01 original IL: resident arrow sprite = GameManager.newNPCicon (AI.Start), visible size 8 / hidden 0 (AI.Update), IconControl sizes by Size, CreateIcon sets sprite + colour on the item's own Image", MinimapIl);
        Run("02 minimap glue: only newNPCicon, Size 8 + OffScreenSize 8, layout-only fields copied, no fallback icon, one object per scene, slot colours", MinimapGlue);
        foreach (var c in Cases) Run(c.Key, c.Value);
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        if (_failed > 0) Console.WriteLine("W10 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        else Console.WriteLine("W10 TESTS PASSED (" + _passed + ")");
        return _failed == 0 ? 0 : 1;
    }

    // later phases append their cases here (partial files would need build changes; one list keeps the order explicit)
    static readonly List<KeyValuePair<string, Action>> Cases = new List<KeyValuePair<string, Action>>();
    static void Add(string name, Action a) { Cases.Add(new KeyValuePair<string, Action>(name, a)); }
    static W10Tests() { Phases(); }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ------------------------------------------------------------------ phase 1 minimap
    static void MinimapIl()
    {
        var start = Method("AI", "Start");
        Expect(Loads(start, "newNPCicon") && Stores(start, "Icon"), "AI.Start: minimapItem.Icon = GM.newNPCicon");
        var upd = Method("AI", "Update");
        var ins = upd.Body.Instructions;
        bool size8 = false, size0 = false;
        for (int i = 1; i < ins.Count; i++)
        {
            if (ins[i].OpCode != OpCodes.Stfld || ((FieldReference)ins[i].Operand).Name != "Size") continue;
            if (ins[i - 1].OpCode == OpCodes.Ldc_R4 && (float)ins[i - 1].Operand == 8f) size8 = true;
            if (ins[i - 1].OpCode == OpCodes.Ldc_R4 && (float)ins[i - 1].Operand == 0f) size0 = true;
        }
        Expect(size8 && size0, "AI.Update: Size 8 while spotted, 0 otherwise");
        var ic = Method("bl_MiniMapItem", "IconControl");
        Expect(Loads(ic, "Size") && Calls(ic, "RectTransform", "set_sizeDelta"), "IconControl: sizeDelta from Size");
        var ci = Method("bl_MiniMapItem", "CreateIcon");
        Expect(Calls(ci, "Image", "set_sprite") && Calls(ci, "Graphic", "set_color") && Calls(ci, "Object", "Instantiate"), "CreateIcon: own instance, sprite + colour on its Image");
        var fu = Method("bl_MiniMapItem", "FixedUpdate");
        Expect(Loads(fu, "IconColor") && Calls(fu, "Graphic", "set_color"), "FixedUpdate keeps IconColor (vertex colour, no material)");
        // nobody in the game ever swaps an item's sprite after creation (SetIcon has no caller)
        Expect(!CallersOf("bl_MiniMapItem", "SetIcon").Any(), "bl_MiniMapItem.SetIcon is never called by the game");
    }

    static void MinimapGlue()
    {
        var l = Src("Plugin", "PlayerLabels.cs");
        var up = Between(l, "public void Update()", "string ReadLayout()");
        Expect(up.Contains("_gmNpcIcon(gm) as Sprite") && up.Contains("_itemIcon.SetValue(item, arrow);"), "sprite = newNPCicon only");
        Expect(up.Contains("_itemSize.SetValue(item, ArrowSize);") && up.Contains("_itemOffSize.SetValue(item, ArrowSize);") && l.Contains("public const float ArrowSize = 8f;"), "original visible arrow size 8 (on and off screen)");
        Expect(up.Contains("if (arrow == null)") && up.IndexOf("return;", up.IndexOf("if (arrow == null)")) < up.IndexOf("new GameObject(\"TS2MP_PlayerBlip\")"), "no sprite -> no blip");
        Expect(!l.Contains("FindTemplate()") && !l.Contains("FindObjectsOfType(_itemT)") && !l.Contains("any = o"), "no fallback to an unrelated original icon (no search over every minimap item)");
        var lf = Between(l, "LayoutFields = {", "};");
        foreach (var f in new[] { "\"Icon\"", "\"Size\"", "\"IconColor\"", "\"OffScreenSize\"", "\"DeathIcon\"", "\"CustomIconPrefab\"", "\"useCustomIconPrefab\"", "\"Target\"", "\"Graphic\"", "\"cacheItem\"" })
            Expect(!lf.Contains(f), "layout copy never takes " + f);
        Expect(up.Contains("_itemCircle.SetValue(item, false)") && up.Contains("_itemHoofd.SetValue(item, false)"), "no circle area, not the minimap's main point");
        Expect(up.Contains("SlotColor(_remoteSlot)") && l.Contains("P1Color = new Color(0xEC / 255f, 0x48 / 255f, 0x99 / 255f, 1f)") && l.Contains("P2Color = new Color(1f, 0x4C / 255f, 0x4C / 255f, 1f)"), "slot colours P1 #EC4899, P2 #FF4C4C");
        Expect(up.Contains("if (_blipGo != null)") && up.Contains("_nextBlip = now + 1.0;"), "one object, creation at most once per second");
    }

    // ------------------------------------------------------------------ helpers
    static bool Stores(MethodDefinition m, string field) { return m.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == field); }
    static bool Loads(MethodDefinition m, string field) { return m.Body.Instructions.Any(i => (i.OpCode == OpCodes.Ldfld || i.OpCode == OpCodes.Ldflda) && ((FieldReference)i.Operand).Name == field); }
    static bool Calls(MethodDefinition m, string type, string name)
    {
        return m.Body.Instructions.Any(i => (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) && i.Operand is MethodReference
            && ((MethodReference)i.Operand).Name == name && (((MethodReference)i.Operand).DeclaringType.Name == type || ((MethodReference)i.Operand).DeclaringType.FullName == type));
    }
    static IEnumerable<string> CallersOf(string type, string name)
    {
        Method("AI", "Start");
        foreach (var t in _game.MainModule.GetTypes())
            foreach (var m in t.Methods)
            {
                if (!m.HasBody) continue;
                foreach (var i in m.Body.Instructions)
                {
                    var r = i.Operand as MethodReference;
                    if (r != null && (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) && r.Name == name && r.DeclaringType.Name == type) { yield return t.FullName + "::" + m.Name; break; }
                }
            }
    }
    static IEnumerable<string> FieldWriters(string type, string field)
    {
        Method("AI", "Start");
        foreach (var t in _game.MainModule.GetTypes())
            foreach (var m in t.Methods)
            {
                if (!m.HasBody) continue;
                foreach (var i in m.Body.Instructions)
                {
                    var r = i.Operand as FieldReference;
                    if (r != null && i.OpCode == OpCodes.Stfld && r.Name == field && r.DeclaringType.Name == type) { yield return t.FullName + "::" + m.Name; break; }
                }
            }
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
        if (nested != null) { t = t.NestedTypes.FirstOrDefault(x => x.Name.StartsWith(nested, StringComparison.Ordinal)); Expect(t != null, "original nested type " + type + "/" + nested); }
        var m = t.Methods.FirstOrDefault(x => x.Name == name && x.HasBody);
        Expect(m != null, "original method " + type + "." + name);
        return m;
    }
    static TypeDefinition Type(string type)
    {
        Method("AI", "Start");
        var t = _game.MainModule.GetTypes().FirstOrDefault(x => x.FullName == type);
        Expect(t != null, "original type " + type);
        return t;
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

    // phase cases (filled in by later phases)
    static void Phases()
    {
        Add("03 original IL: marking branch gates (prompt alpha < 0.2, SpotNPCMaskActual ray, tag NPC, markingSkill, block_habit_learning, feel_asleep, mark_npc) and DiscoverHabit(10)", MarkIl);
        Add("04 mark diagnostics: read-only, only on the original mark_npc press, gates in IL order, rate-limited, discovery counted by the original postfix", MarkGlue);
        Add("05 planning stays personal: PlanningMode + spotted / highlight computed from the local GameManager.PS; the mod never opens planning mode or writes another player's selection", PlanningPersonal);
        Phases3();
    }
    static partial void Phases3();

    // ------------------------------------------------------------------ phase 2 discovery / planning
    static void MarkIl()
    {
        var u = Method("PlayerScript", "Update"); var ins = u.Body.Instructions;
        int disc = ins.ToList().FindIndex(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "DiscoverHabit");
        Expect(disc > 0 && ins[disc - 1].OpCode == OpCodes.Ldc_I4_S && (sbyte)ins[disc - 1].Operand == 10, "DiscoverHabit(10) on the mark press");
        var before = ins.Take(disc).Reverse().Take(260).ToList();
        Func<string, bool> ld = f => before.Any(i => (i.OpCode == OpCodes.Ldfld) && ((FieldReference)i.Operand).Name == f);
        Expect(ld("alphaInteractPrompts") && ld("SpotNPCMaskActual") && ld("noticeDist") && ld("markingSkill") && ld("block_habit_learning") && ld("feel_asleep"), "gates read before the call");
        Expect(before.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "mark_npc") && before.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "NPC"), "mark_npc button + NPC tag");
        Expect(Calls(Method("AI", "DiscoverHabit"), "SPrefs", "SetInt") && Stores(Method("AI", "DiscoverHabit"), "spottedPeople"), "DiscoverHabit writes the routine keys + spot reward");
    }

    static void MarkGlue()
    {
        var m = Src("Plugin", "MarkDiag.cs");
        Expect(m.Contains("_buttonDown(rw, \"mark_npc\")") && m.Contains("if (!down) return;"), "only on the original mark_npc press");
        Expect(!m.Contains("Fast.Setter") && !m.Contains(".alpha =") && !m.Contains("SetActive(") && !m.Contains("DiscoverHabit\")"), "read-only: no field write, no UI change, no discovery call");
        var g = Between(m, "string Gates(object gm, object ps)", "public string Stats");
        string[] order = { "drone active", "PlayerMotorBehavior disabled", "phone call", "keyfob", "EnterWindowInfo", "radial menu", "timeScale 0", "interaction prompt visible", "ray hit nothing", "pickpocketing", "(not an NPC)", "no AI component", "marking skill", "block_habit_learning", "feel_asleep" };
        int last = -1; foreach (var o in order) { int i = g.IndexOf(o, StringComparison.Ordinal); Expect(i > last, "gate order: " + o); last = i; }
        Expect(m.Contains("_nextLog = now + 2.0;") && m.Contains("KnowledgeSync.DiscoverCalls > _discBefore"), "one line per 2 s; discovery seen through the original postfix");
        var k = Src("Plugin", "KnowledgeSync.cs");
        Expect(Between(k, "static void HabitPostfix(object __instance)", "static bool _applying;").Contains("DiscoverCalls++;"), "postfix counts every original discovery");
        var w = Src("Plugin", "NerWorld.cs"); var p = Src("Plugin", "Plugin.cs");
        Expect(w.Contains("_mark = new MarkDiag(log, world)") && p.Contains("_ner.Update();") && p.Contains("_ner.LateUpdate();") && p.Contains("Release(ref _ner, \"NER\")"), "hub wired (W11 NER: init, update, late update, dispose)");
    }

    static void PlanningPersonal()
    {
        var pu = Method("PlanningMode", "Update");
        Expect(Loads(pu, "PS") && Loads(pu, "GM") && Calls(pu, "AI", "SpotNPC"), "PlanningMode follows GameManager.PS (the local player)");
        var callers = CallersOf("PlanningMode", "ActivatePlanning").ToList();
        Expect(callers.Count == 1 && callers[0] == "PlayerScript::Update", "planning opens only from the local PlayerScript.Update");
        var u = Method("AI", "Update");
        Expect(Loads(u, "detectNPCDistance") && Loads(u, "closeUp") && Calls(u, "HighlightEffect", "set_highlighted"), "spotted / highlight from the local player's distance + binoculars");
        foreach (var f in Directory.GetFiles(Path.Combine(Root(), "src", "Plugin"), "*.cs"))
        {
            var s = File.ReadAllText(f);
            Expect(!s.Contains("\"ActivatePlanning\"") && !s.Contains("\"DisablePlanningMode\"") && !s.Contains("\"planningActive\""), Path.GetFileName(f) + " never drives PlanningMode");
            if (Path.GetFileName(f) == "NerResidents.cs")   // W11: reads this PC's own spotted flag for the original indicator, never writes it
                Expect(s.Contains("Fast.Getter<bool>(ai, \"spotted\")") && !s.Contains("Setter<bool>(ai, \"spotted\")"), "NerResidents.cs never writes a resident's spotted state directly");
            if (Path.GetFileName(f) == "NerResidents.cs")   // W11.2 (D2): a teammate's mark is applied with the ORIGINAL AI.SpotNPC(false) on this PC's copy (its own gates, no sound); planning mode itself stays personal
                Expect(s.Contains("AccessTools.Method(ai, \"SpotNPC\", new[] { typeof(bool) })") && s.Contains("_spotM.Invoke(e.Native, new object[] { false })"), "NerResidents.cs marks only through the original SpotNPC(false)");
            else Expect(!s.Contains("\"spotted\"") && !s.Contains("\"SpotNPC\""), Path.GetFileName(f) + " never writes a resident's spotted state");
        }
    }
}
