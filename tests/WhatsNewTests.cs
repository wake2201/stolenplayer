// What's New screen and Discord integration: changelog section, once-per-version record, opening rule, embedded resources, source wiring.
// Boundary (stated, not hidden): look, fonts, mouse and keyboard behaviour exist only in the game; see docs/QA_v0.1.13_ACCEPTANCE.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mono.Cecil;
using TS2MP.Shared;

static class WhatsNewTests
{
    static int _passed, _failed; static string _tmp;

    static int Main()
    {
        _tmp = Path.Combine(Path.GetTempPath(), "ts2mp-whatsnew-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(_tmp);
        Run("N1 changelog: only the installed version's section, every kind of block, wrapped lines", Section);
        Run("N2 changelog: missing, empty, foreign version and damaged text give an empty list, never an exception", Missing);
        Run("N3 changelog: inline Markdown becomes bold text only; nothing else can become a tag", Inline);
        Run("N4 the repository's changelog has notes for the version being built", CurrentVersion);
        Run("N5 fresh installation: due, no 'updated from'; acknowledged once, then quiet at every later start", Fresh);
        Run("N6 upgrade: due again with the old version; also after a downgrade, without 'updated from'", Upgrade);
        Run("N7 closing the game with the screen open does not count as read", NotClosed);
        Run("N8 damaged, foreign or unwritable record: no exception, quiet for the rest of the run", BadRecord);
        Run("N9 separate from the update check's file and from the config", OwnFile);
        Run("N10 opening rule: only the original main page, no window, no session", Rule);
        Run("N11 F8 hotkey while the screen is open goes to the multiplayer menu, one panel at a time", Hotkey);
        Run("N12 the built plugin contains this changelog and the unmodified Discord symbol", Embedded);
        Run("N13 source: one Discord address, opened only by a button; no request in the new code", Links);
        Run("N14 source: waits for the original page, never in launcher mode, acknowledged by the player only", Wiring);
        Run("N15 source: required texts and every earlier F8 control", Texts);
        try { Directory.Delete(_tmp, true); } catch { }
        Console.WriteLine(); Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed"); return _failed == 0 ? 0 : 1;
    }
    static void Run(string name, Action t) { try { t(); _passed++; Console.WriteLine("PASS  " + name); } catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); } }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }
    static string Root()
    {
        var d = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && d != null; i++) { if (Directory.Exists(Path.Combine(d, "src", "Plugin"))) return d; d = Path.GetDirectoryName(d.TrimEnd('\\', '/')); }
        throw new Exception("repository root not found");
    }
    static string Src(params string[] p) { return File.ReadAllText(Path.Combine(new[] { Root(), "src" }.Concat(p).ToArray())).Replace("\r\n", "\n"); }
    static string Code(string s) { return string.Join("\n", s.Split('\n').Where(l => !l.TrimStart().StartsWith("//")).ToArray()); }
    static string Dir() { string d = Path.Combine(_tmp, Guid.NewGuid().ToString("N")); return d; }

    const string Sample = "# Changelog\r\n\r\n## v1.2.10\r\n\r\nWrong one.\r\n\r\n## v1.2.1 \u2014 Public Alpha\r\n\r\nFirst line\r\ncontinues here.\r\n\r\n- **One:** a\r\n  wrapped line\r\n- two\r\n\r\n### Group\r\n\r\nKnown limits: `x`.\r\n\r\n## v1.2.0\r\n\r\nOld.\r\n";

    static void Section()
    {
        var n = ReleaseNotes.For(Sample, "1.2.1");
        Expect(string.Join("|", n.Select(x => x.Kind + "=" + x.Text).ToArray()) == "Lead=First line continues here.|Bullet=<b>One:</b> a wrapped line|Bullet=two|Heading=Group|Text=Known limits: x.", string.Join("|", n.Select(x => x.Kind + "=" + x.Text).ToArray()));
        Expect(ReleaseNotes.For(Sample, "1.2.10")[0].Text == "Wrong one." && ReleaseNotes.For(Sample, "1.2.0").Single().Text == "Old.", "neighbours");
        Expect(ReleaseNotes.For("## v0.1.0-alpha.1 \u2014 Public Alpha\n\n- a", "0.1.0-alpha.1").Count == 1 && ReleaseNotes.For("## v0.1.0-alpha.1\n\n- a", "0.1.0").Count == 0, "pre-release is its own version");
    }
    static void Missing()
    {
        foreach (var t in new[] { null, "", "\n\n", "no headings at all", "## v9.9.9\n\n- a", "## \n## v\n- **\n[](", "## v1.0.0" }) Expect(ReleaseNotes.For(t, "1.0.0").Count == 0, "empty for: " + t);
        foreach (var v in new[] { null, "", "abc" }) Expect(ReleaseNotes.For(Sample, v).Count == 0, "bad version");
        Expect(ReleaseNotes.For("## v1.0.0\n- **open\n- [x](", "1.0.0").Count == 2, "broken Markdown stays text");
    }
    static void Inline()
    {
        Expect(ReleaseNotes.Rich("**A** b **C** `d` [e](https://x.y) ![f](g)") == "<b>A</b> b <b>C</b> d e f", ReleaseNotes.Rich("**A** b **C** `d` [e](https://x.y) ![f](g)"));
        Expect(!ReleaseNotes.Rich("<size=900>x</size><b>").Contains("<") && ReleaseNotes.Rich(null) == "", "tags are neutralized");
    }
    static void CurrentVersion()
    {
        var log = File.ReadAllText(Path.Combine(Root(), "CHANGELOG.md")); var n = ReleaseNotes.For(log, ProtocolInfo.ModVersion);
        Expect(n.Count > 1 && n[0].Kind == NoteKind.Lead && n.Any(x => x.Kind == NoteKind.Bullet), "notes for " + ProtocolInfo.ModVersion + ": " + n.Count);
        int sections = 0; foreach (Match m in Regex.Matches(log, @"(?m)^## v(\S+)")) { sections++; var x = ReleaseNotes.For(log, m.Groups[1].Value); Expect(x.Count > 0, "section " + m.Groups[1].Value); foreach (var i in x) Expect(!i.Text.Contains("**") && !i.Text.Contains("]("), "leftover Markdown in " + m.Groups[1].Value + ": " + i.Text); }
        Expect(sections >= 10, "every release so far");
    }

    static void Fresh()
    {
        string d = Dir(); var r = new WhatsNewRecord(d, "0.2.0"); Expect(r.Due && r.Seen == "" && r.UpdatedFrom == null && r.Error == null && !Directory.Exists(d), "reading creates nothing");
        Expect(r.Acknowledge() && !r.Due, "closed"); for (int i = 0; i < 3; i++) { var again = new WhatsNewRecord(d, "0.2.0"); Expect(!again.Due && again.Seen == "0.2.0", "start " + i); }
        var t = File.GetLastWriteTimeUtc(Path.Combine(d, WhatsNewRecord.FileName)); File.SetLastWriteTimeUtc(Path.Combine(d, WhatsNewRecord.FileName), t = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Expect(new WhatsNewRecord(d, "0.2.0").Acknowledge() && File.GetLastWriteTimeUtc(Path.Combine(d, WhatsNewRecord.FileName)) == t, "opened again from F8: nothing written");
    }
    static void Upgrade()
    {
        string d = Dir(); new WhatsNewRecord(d, "0.1.12").Acknowledge();
        var up = new WhatsNewRecord(d, "0.1.13"); Expect(up.Due && up.UpdatedFrom == "0.1.12", "upgrade"); up.Acknowledge(); Expect(!new WhatsNewRecord(d, "0.1.13").Due, "once");
        var down = new WhatsNewRecord(d, "0.1.12"); Expect(down.Due && down.UpdatedFrom == null, "downgrade is another installed version, not an update");
        Expect(new WhatsNewRecord(d, "0.1.9").UpdatedFrom == null && new WhatsNewRecord(d, "0.1.100").UpdatedFrom == "0.1.13", "numeric order");
    }
    static void NotClosed() { string d = Dir(); var a = new WhatsNewRecord(d, "0.2.0"); Expect(a.Due, "shown"); Expect(new WhatsNewRecord(d, "0.2.0").Due, "shown again"); }
    static void BadRecord()
    {
        foreach (var text in new[] { "", "garbage", "seen=", "seen=<b>", "\0\0\0", "seen" })
        {
            string d = Dir(); Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, WhatsNewRecord.FileName), text);
            var r = new WhatsNewRecord(d, "0.2.0"); Expect(r.Due && r.UpdatedFrom == null && r.Acknowledge() && !new WhatsNewRecord(d, "0.2.0").Due, "repaired: " + text);
        }
        string locked = Dir(); Directory.CreateDirectory(locked); string f = Path.Combine(locked, WhatsNewRecord.FileName); File.WriteAllText(f, "seen=0.1.0\n");
        using (File.Open(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var r = new WhatsNewRecord(locked, "0.2.0"); Expect(r.Due && r.Error != null, "unreadable"); Expect(!r.Acknowledge() && r.Error != null && !r.Due, "not written, but not shown again in this run");
        }
    }
    static void OwnFile()
    {
        string d = Dir(); Directory.CreateDirectory(d); string u = Path.Combine(d, "update-check.txt"); File.WriteAllText(u, "dismissed=0.3.0\n");
        var r = new WhatsNewRecord(d, "0.2.0"); Expect(r.Due, "a dismissed offer is not a read changelog"); r.Acknowledge(); Expect(File.ReadAllText(u) == "dismissed=0.3.0\n", "untouched");
        Expect(!Src("Plugin", "UpdateService.cs").Contains("whats-new") && !Src("Plugin", "Plugin.cs").Contains("WhatsNew"), "no new config entry");
    }

    static void Rule()
    {
        Expect(WhatsNewRules.AutoOpen(true, GameContext.MainMenu, true, false, false, 2), "main page");
        Expect(!WhatsNewRules.AutoOpen(false, GameContext.MainMenu, true, false, false, 2), "already read");
        foreach (GameContext c in Enum.GetValues(typeof(GameContext))) if (c != GameContext.MainMenu) Expect(!WhatsNewRules.AutoOpen(true, c, true, false, false, 99), "never in " + c);
        Expect(!WhatsNewRules.AutoOpen(true, GameContext.MainMenu, false, false, false, 99), "company logos / options page"); Expect(!WhatsNewRules.AutoOpen(true, GameContext.MainMenu, true, true, false, 99), "another window");
        Expect(!WhatsNewRules.AutoOpen(true, GameContext.MainMenu, true, false, true, 99), "session"); Expect(!WhatsNewRules.AutoOpen(true, GameContext.MainMenu, true, false, false, 0.5), "scene just loaded");
    }
    static void Hotkey()
    {
        Expect(MenuRouting.Toggle(MenuPanel.WhatsNew, MenuPanel.Public, false, false, true) == MenuPanel.Public, "F8"); Expect(MenuRouting.Toggle(MenuPanel.WhatsNew, MenuPanel.Developer, false, false, true) == MenuPanel.WhatsNew, "F10 off");
        Expect(MenuRouting.Toggle(MenuPanel.WhatsNew, MenuPanel.Public, false, false, false) == MenuPanel.None, "outside the main menu it closes");
        Expect((byte)MenuPanel.Update == 3 && (byte)MenuPanel.WhatsNew == 4, "existing panels unchanged");
    }

    static void Embedded()
    {
        var res = AssemblyDefinition.ReadAssembly(Path.Combine(Root(), "build", "plugin", "TS2MP.Plugin.dll")).MainModule.Resources.OfType<EmbeddedResource>().ToDictionary(x => x.Name, x => x.GetResourceData());
        Expect(res.ContainsKey(ReleaseNotes.Resource) && res[ReleaseNotes.Resource].SequenceEqual(File.ReadAllBytes(Path.Combine(Root(), "CHANGELOG.md"))), "changelog");
        string png = Path.Combine(Root(), "assets", "discord", "discord-symbol-white.png"); Expect(File.Exists(png), "assets/discord/discord-symbol-white.png missing");
        Expect(res.ContainsKey("TS2MP.discord-symbol.png") && res["TS2MP.discord-symbol.png"].SequenceEqual(File.ReadAllBytes(png)), "symbol");
        string src = File.ReadAllText(Path.Combine(Root(), "assets", "discord", "SOURCE.txt")); using (var sha = System.Security.Cryptography.SHA256.Create()) Expect(src.Contains(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(png))).Replace("-", "").ToLowerInvariant()) && src.Contains("https://discord.com/branding"), "source and hash recorded");
    }
    static void Links()
    {
        Expect(Community.DiscordInvite == "https://discord.gg/gkaJA4qNeU", "official invitation"); int inSrc = 0, opens = 0;
        foreach (var f in Directory.GetFiles(Path.Combine(Root(), "src"), "*.cs", SearchOption.AllDirectories)) { var s = File.ReadAllText(f); inSrc += Regex.Matches(s, @"discord\.(gg|com)/", RegexOptions.IgnoreCase).Count; opens += Regex.Matches(s, @"OpenURL\(Community\.DiscordInvite\)").Count; }
        Expect(inSrc == 1 && opens == 1, "address " + inSrc + ", opened at " + opens);
        string w = Code(Src("Plugin", "MultiplayerMenu.WhatsNew.cs")); Expect(Regex.Matches(w, @"OpenDiscord\(\)").Count == 2 && w.Contains("if (GUI.Button(r, GUIContent.none, st.Discord)) OpenDiscord();"), "button only");
        foreach (var bad in new[] { "UnityWebRequest", "WebClient", "HttpWebRequest", "Socket", "http://", "https://", "Process" }) Expect(!w.Contains(bad) && !Code(Src("Shared", "ReleaseNotes.cs")).Contains(bad), "no " + bad);
    }
    static void Wiring()
    {
        string m = Code(Src("Plugin", "MultiplayerMenu.cs")), w = Code(Src("Plugin", "MultiplayerMenu.WhatsNew.cs")), u = Code(Src("Plugin", "MultiplayerMenu.Ui.cs"));
        Expect(m.Contains("if (!legacy) { InitUpdates(settings); InitWhatsNew(settings); }"), "not in launcher mode");
        Expect(m.IndexOf("if (_legacy) { LegacyHostGate(); return; }") < m.IndexOf("WhatsNewTick(); UpdateTick();"), "before the update window");
        Expect(w.Contains("_menuLogos(_menuObj)) return false;") && w.Contains("page.activeInHierarchy"), "waits for the original main page");
        Expect(Regex.Matches(w + u, @"AcknowledgeNews\(\);").Count == 2 && u.Contains("if (_panel == MenuPanel.WhatsNew && p != MenuPanel.WhatsNew) AcknowledgeNews();"), "read = closed by the player or replaced with F8");
        Expect(u.Contains("if (!_open) { DrawNotice(); if (_devStatus) DrawDevStatus(); return; }") && m.Contains("if (_open && !MenuRules.MenuOpens(Context())) CloseMenu(\"left the main menu\");"), "never drawn in a loaded world");
        Expect(w.Contains("age < NewsClickGuard"), "a click for the original menu hits no button of a window that just opened");
    }
    static void Texts()
    {
        string w = Src("Plugin", "MultiplayerMenu.WhatsNew.cs"), u = Src("Plugin", "MultiplayerMenu.Ui.cs");
        foreach (var t in new[] { "\"We're on Discord!\"", "\"Find other players, report bugs, share feedback and follow the development of StolenPlayer.\"", "\"Join our Discord\"", "\"Continue to Game\"", "\"Close\"", "ReleaseVersion.Stage", "ProtocolInfo.ModVersion" }) Expect(w.Contains(t), t);
        Expect(ReleaseVersion.Stage == "Public Alpha", "alpha status");
        foreach (var t in new[] { "HeaderDiscord(st);", "\"What's New\"", "\"Host Game\"", "\"Join Game\"", "\"Default\"", "\"Prepare Session\"", "\"Paste\"", "\"Connect\"", "\"Copy Invitation\"", "\"Code Only\"", "\"Stop Hosting\"", "\"Disconnect\"", "\"Cancel\"", "\"Try again\"", "\"Close\"", "DrawUpdateLine(st);", "DrawFooter(st);" }) Expect(u.Contains(t), t);
    }
}
