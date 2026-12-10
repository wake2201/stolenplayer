// W9.3.4 offline tests: per reported defect - real Shared code (rules, codecs, host decisions), the source wiring of the Unity
// side, and original-IL facts read from the installed Assembly-CSharp with Mono.Cecil (first argument = the game's Managed
// folder). The real-socket join retry case is NetAuthTests 17. Gameplay is PENDING MANUAL TWO-PC QA (TESTING.md section 71).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W934Tests
{
    static int _passed, _failed;
    static string _managed; static AssemblyDefinition _game;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("01 join code: hint while typing (incomplete / invalid chars / typo), paste extraction from surrounding text, entropy unchanged (115 bits)", JoinCodeRules);
        Run("02 F8 menu wiring: selectable fitted code field, Copy with clipboard read-back, Paste button, Connect only with a valid code, panel fits narrow windows", MenuGlue);
        Run("03 join nonce: consumed only on acceptance (checked before the gate, added after it), F8 key = join code, F10 key never on F8, campaign kinds kept apart", NonceGlue);
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        if (_failed > 0) Console.WriteLine("W9.3.4 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        else Console.WriteLine("W9.3.4 TESTS PASSED (" + _passed + ")");
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ------------------------------------------------------------------ 1-3 F8 connection
    static void JoinCodeRules()
    {
        string code = JoinAuth.NewCode(), shown = JoinAuth.Format(code);
        Expect(code.Length == 25 && shown.Length == 29 && JoinAuth.RandomChars * 5 == 115, "25 chars (23 random x 5 bits = 115 bits + 2 check), shown in 5 groups");
        Expect(MenuRules.JoinCodeHint(null) == null && MenuRules.JoinCodeHint("") == null && MenuRules.JoinCodeHint("   ") == null, "empty: no hint");
        Expect(MenuRules.JoinCodeHint(shown) == null && MenuRules.JoinCodeHint(code.ToLowerInvariant()) == null && MenuRules.JoinCodeHint(shown.Replace("-", " ")) == null, "valid formats: no hint");
        Expect(MenuRules.JoinCodeHint(shown.Substring(0, 11)).Contains("unvollständig"), "incomplete");
        Expect(MenuRules.JoinCodeHint(shown.Substring(0, 28) + "!").Contains("ungültige Zeichen"), "invalid character");
        Expect(MenuRules.JoinCodeHint(code + "7").Contains("zu lang"), "too long");
        char last = code[24]; string typo = code.Substring(0, 24) + (last == '0' ? '1' : '0');
        Expect(MenuRules.JoinCodeHint(typo).Contains("Tippfehler"), "check characters catch a typo");
        Expect(JoinAuth.Normalize(MenuRules.ExtractCode(shown)) == code, "plain code pasted");
        Expect(JoinAuth.Normalize(MenuRules.ExtractCode("Beitrittscode: " + shown + "\r\nPort 27960")) == code, "code inside a chat message");
        Expect(JoinAuth.Normalize(MenuRules.ExtractCode("  " + code.ToLowerInvariant() + "  ")) == code, "lower case + spaces");
        Expect(MenuRules.ExtractCode("hallo welt") == null && MenuRules.ExtractCode(null) == null && MenuRules.ExtractCode(typo) == null, "no code / typo: nothing pasted");
        Expect(MenuRules.ExtractCode(new string('A', 5000)) == null, "oversized clipboard ignored");
    }

    static void MenuGlue()
    {
        var ui = Src("Plugin", "MultiplayerMenu.Ui.cs");
        var host = Between(ui, "void DrawHostingPublic(", "void DrawClientPublic(");
        Expect(host.Contains("GUILayout.TextField(_hostCode, st.Code") && !host.Contains("GUILayout.Label(_hostCode"), "code is a selectable field (no clipped label)");
        Expect(host.Contains("FitCode(st, _hostCode, PanelW - 64)"), "font fitted to the panel width");
        Expect(host.IndexOf("CopyCode()") > host.IndexOf("GUILayout.TextField(_hostCode"), "Copy button below the code (inside the panel)");
        var copy = Between(ui, "void CopyCode()", "void PasteCode()");
        Expect(copy.Contains("GUIUtility.systemCopyBuffer = code") && copy.Contains("back = GUIUtility.systemCopyBuffer") && copy.Contains("back == code"), "clipboard write verified by read-back");
        Expect(copy.Contains("CopiedText") && copy.Contains("Strg+C") && !copy.Contains("_log.Info(\"MENU join code copied to the clipboard: \" + code"), "confirmation / fallback text, code never logged");
        var fit = Between(ui, "void FitCode(", "void CopyCode()");
        Expect(fit.Contains("code == _fitFor && width == _fitWidth") && fit.Contains("CalcSize"), "fit computed once per code / width");
        var join = Between(ui, "void DrawJoinTab(", "void DrawHostingPublic(");
        Expect(join.Contains("PasteCode()") && join.Contains("MenuRules.JoinCodeHint(_joinCode)") && join.Contains("GUI.enabled = codeHint == null && !string.IsNullOrEmpty(_joinCode)"), "Paste button, hint, Connect only with a valid code");
        Expect(join.Contains("TextField(_joinCode ?? \"\", 64"), "field long enough for a formatted code with spaces");
        var paste = Between(ui, "void PasteCode()", "void DisposeUi()");
        Expect(paste.Contains("MenuRules.ExtractCode(clip)") && paste.Contains("JoinAuth.Format(n)"), "paste extracts + formats");
        Expect(ui.Contains("Screen.width / (PanelW + 24f)") && ui.Contains("Screen.height / (PanelH + 24f)"), "panel scaled down for small windows");
    }

    static void NonceGlue()
    {
        var sn = Src("Shared", "SessionNode.cs");
        var req = Between(sn, "void OnConnectionRequest(", "static string Trim(");
        int check = req.IndexOf("_seenClientNonces.Contains(hello.ClientNonce)"), gate = req.IndexOf("GateReason()"), add = req.IndexOf("_seenClientNonces.Add(hello.ClientNonce)"), accept = req.IndexOf("req.Accept()");
        Expect(check > 0 && gate > check && add > gate && accept > add, "contains-check before the gate; add only after every refusal and right before Accept");
        Expect(req.Substring(add - 40, 40).Contains("JoinKey != null"), "nonce cache only with a join key");
        var c = new NonceCache(4); var n = new byte[] { 1, 2 };
        Expect(!c.Contains(n) && c.Add(n) && c.Contains(n) && !c.Add(n) && !c.Contains(null), "NonceCache.Contains / Add");
        Expect(MenuRouting.JoinMismatch(JoinKind.Public, true) != null && MenuRouting.JoinMismatch(JoinKind.Developer, false) != null && MenuRouting.JoinMismatch(JoinKind.Public, false) == null, "F8 never joins a test campaign, F10 never a normal one");
        var menu = Src("Plugin", "MultiplayerMenu.cs");
        Expect(menu.Contains("node.JoinKey = kind == JoinKind.Developer ? MenuRouting.SessionKey(true, null) : JoinAuth.DeriveKey(req.Code)"), "F8 client key = join code");
        Expect(!Equal(JoinAuth.DevTestKey(ProtocolInfo.ProtocolVersion), JoinAuth.DeriveKey(JoinAuth.NewCode())), "developer key differs from every code key");
        Expect(!Validation.IsFatal(RejectCode.HostNotReady) && Validation.IsFatal(RejectCode.AuthFailed), "HostNotReady retryable, wrong code fatal");
    }

    // ------------------------------------------------------------------ helpers
    static bool Equal(byte[] a, byte[] b) { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }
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
