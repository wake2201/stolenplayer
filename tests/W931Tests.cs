// W9.3.1 offline tests: client load gate + lifecycle markers, ImpactDeformable apply rules, host developer test options
// (codec, presets, seed / refill rules, Welcome trailer), F10 story catalog launch plans - real Shared code + source-glue scans
// of the Unity side. They prove rules / codecs / wiring only: the Player 2 load, audio, damage and story starts in the game
// are PENDING MANUAL TWO-PC QA (TESTING.md §67).
using System;
using System.Collections.Generic;
using System.IO;
using LiteNetLib.Utils;
using TS2MP.Shared;

static class W931Tests
{
    static int _passed, _failed;

    static int Main()
    {
        Run("01 load lifecycle: Menu -> Loading (suspended) -> SceneLoaded -> Ready; region scenes keep Ready; menu resets; world lost", Lifecycle);
        Run("02 load lifecycle: repeated load begin counted once, Ready needs loadedMap AND the local player, slow load reported only while loading", LifecycleEdges);
        Run("03 breadcrumbs: ring of 48, lines capped at 300 chars, null ignored; 9 CLIENT_* markers unique", Crumbs);
        Run("04 deform apply rules: no upload for an empty state on a clean mesh; entries only on a same-size mesh, in range", DeformRules);
        Run("05 dev test options: defaults 2,000,000 / 0 / refill / skills; presets; validation; preset names", OptionsPresets);
        Run("06 dev test options codec: round trip, wrong version / flag bits / invalid amounts / truncated refused", OptionsCodec);
        Run("07 seed + refill rules: seed once per fresh scenario (marker), nothing with Keep / Keep; refill only below half, never when off", SeedRefill);
        Run("08 Welcome trailer: options round trip for a test host; normal host / older host without trailer; garbage trailer refused", WelcomeTrailer);
        Run("09 load gate glue: original LoadNewSceneAsync prefix, NetRunner skips gameplay while suspended, markers in bootstrap / vehicles / damage / progression", GateGlue);
        Run("10 W9.3 lifecycle glue: no UpdateMeshFilter invoke, bind waits for the original Awake, damage + audio only when Ready, diagnostic switches", W93Glue);
        Run("11 dev options glue: Player 2 grants nothing (no skill hook, no money), host options sent with Welcome, F10 host-only section, no Wirtschafts-QA toggle", OptionsGlue);
        Run("12 story selector glue: unsupported step cannot be started, reason shown next to the button", SelectorGlue);
        Run("13 launch plans 0..80: intro 0, staged 1 2 20 27 28 39 47 59 73 74, item seeds 35 42 52 75, free mode 80 refused, all others direct seed", LaunchPlans);
        Run("14 launch seeds: item key in the seed + verification, intro verification (CurrentLocation -1, Story 0), staged plan seeds the earlier index", LaunchSeeds);
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        if (_failed > 0) Console.WriteLine("W9.3.1 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        else Console.WriteLine("W9.3.1 TESTS PASSED (" + _passed + ")");
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    static void Lifecycle()
    {
        var l = new LoadLifecycle();
        Expect(l.Phase == LoadPhase.Menu && !l.Suspended && !l.GameplayReady, "starts in the menu");
        Expect(l.OnLoadBegin(10) && l.Phase == LoadPhase.Loading && l.Suspended, "load begin suspends");
        Expect(!l.OnWorld(true, true) && l.Phase == LoadPhase.Loading, "no Ready while the async loader runs");
        Expect(!l.OnSceneLoaded("MadisonSt") && l.Suspended, "a region scene does not end Loading");
        Expect(l.OnSceneLoaded(LoadLifecycle.WorldScene) && l.Phase == LoadPhase.SceneLoaded && !l.Suspended && !l.GameplayReady, "MainScene loaded: subsystems resume, mesh state waits");
        Expect(l.OnWorld(true, true) && l.GameplayReady, "loadedMap + local player = Ready");
        Expect(!l.OnSceneLoaded("Hillville") && l.GameplayReady, "region travel (additive) keeps Ready");
        Expect(!l.OnSceneLoaded(LoadLifecycle.WorldScene) && l.GameplayReady, "MainScene again while Ready: no change");
        Expect(l.OnWorldLost() && l.Phase == LoadPhase.SceneLoaded, "world lost -> SceneLoaded");
        Expect(l.OnSceneLoaded(LoadLifecycle.MenuScene) && l.Phase == LoadPhase.Menu, "main menu resets");
        Expect(!l.OnSceneLoaded(LoadLifecycle.MenuScene), "menu twice: no change");
    }

    static void LifecycleEdges()
    {
        var l = new LoadLifecycle();
        Expect(l.OnLoadBegin(5) && !l.OnLoadBegin(6) && l.Loads == 1 && l.LoadingSince == 5, "second prefix call during the same load ignored");
        Expect(!l.SlowLoad(5 + LoadLifecycle.SlowLoadSeconds) && l.SlowLoad(5.5 + LoadLifecycle.SlowLoadSeconds), "slow load after 90 s");
        l.OnSceneLoaded(LoadLifecycle.WorldScene);
        Expect(!l.SlowLoad(1000), "slow load only while loading");
        Expect(!l.OnWorld(true, false) && !l.OnWorld(false, true) && !l.GameplayReady, "Ready needs both");
        Expect(!l.OnWorldLost(), "world lost only from Ready");
        var m = new LoadLifecycle();
        Expect(m.OnSceneLoaded(LoadLifecycle.WorldScene) && m.Phase == LoadPhase.SceneLoaded, "attach inside a loaded world (F8 host) starts as SceneLoaded");
    }

    static void Crumbs()
    {
        var b = new Breadcrumbs();
        b.Add(null);
        Expect(b.Count == 0, "null ignored");
        for (int i = 0; i < 100; i++) b.Add("line " + i);
        var lines = b.Lines();
        Expect(lines.Length == Breadcrumbs.Capacity && lines[0] == "line 52" && lines[lines.Length - 1] == "line 99", "ring keeps the last 48");
        b.Add(new string('x', 1000));
        var last = b.Lines()[Breadcrumbs.Capacity - 1];
        Expect(last.Length == 300, "line capped");
        var set = new HashSet<string>(LifecycleMarkers.All);
        Expect(LifecycleMarkers.All.Length == 9 && set.Count == 9, "9 unique markers");
        foreach (var n in new[] { "CLIENT_CAMPAIGN_RECEIVED", "CLIENT_SAVE_VERIFIED", "CLIENT_LOAD_BEGIN", "CLIENT_SCENE_LOADED", "CLIENT_PLAYER_READY", "CLIENT_VEHICLE_BIND", "CLIENT_DAMAGE_READY", "CLIENT_PROGRESSION_READY", "CLIENT_WORLD_READY" })
            Expect(set.Contains(n), "marker " + n);
    }

    static void DeformRules()
    {
        Expect(DeformApplyRules.SkipUpload(0, true), "clean car + empty state: nothing written");
        Expect(!DeformApplyRules.SkipUpload(0, false), "locally deformed car + empty state: restore (upload)");
        Expect(!DeformApplyRules.SkipUpload(3, true), "dents: upload");
        Expect(DeformApplyRules.Applicable(0, 500, 0) && DeformApplyRules.Applicable(500, 500, 499), "in range");
        Expect(!DeformApplyRules.Applicable(500, 500, 500) && !DeformApplyRules.Applicable(500, 500, -1), "out of range refused");
        Expect(!DeformApplyRules.Applicable(400, 500, 1), "vertex count mismatch refused");
        Expect(!DeformApplyRules.Applicable(0, 0, 0), "uninitialised mesh refused");
    }

    static void OptionsPresets()
    {
        var d = DevTestOptions.Defaults();
        Expect(d.StartCash == 2000000 && d.StartBank == 0 && d.AutoRefill && d.AllSkills && d.Valid, "defaults");
        var h = DevTestOptions.HeartsMoneyXp();
        Expect(h.StartCash == 25000 && h.StartBank == 100000 && !h.AutoRefill && !h.AllSkills, "hearts / money / XP preset");
        var n = DevTestOptions.Normal();
        Expect(n.StartCash == DevTestOptions.Keep && n.StartBank == DevTestOptions.Keep && !n.AutoRefill && !n.AllSkills && n.Valid, "normal progression preset");
        Expect(d.PresetName != null && h.PresetName == "Herzen, Geld und XP testen" && n.PresetName == "Normaler Fortschritt", "preset names");
        var c = d.Clone(); c.StartCash = 5;
        Expect(c.PresetName == null && !c.Same(d) && d.StartCash == 2000000, "clone independent, custom values");
        Expect(!new DevTestOptions { StartCash = -5 }.Valid && !new DevTestOptions { StartBank = DevTestOptions.MaxAmount + 1 }.Valid, "invalid amounts");
        Expect(DevTestOptions.ClampAmount(-3) == DevTestOptions.Keep && DevTestOptions.ClampAmount(int.MaxValue) == DevTestOptions.MaxAmount, "clamp");
        Expect(h.GermanText.Contains("25.000") && h.GermanText.Contains("100.000") && n.GermanText.Contains("unverändert"), "German text: " + h.GermanText);
        Expect(d.LogText.Contains("2,000,000") && n.LogText.Contains("original"), "log text: " + d.LogText);
    }

    static byte[] Bytes(DevTestOptions o) { var w = new NetDataWriter(); o.Write(w); return w.CopyData(); }

    static void OptionsCodec()
    {
        foreach (var o in new[] { DevTestOptions.Defaults(), DevTestOptions.HeartsMoneyXp(), DevTestOptions.Normal(), new DevTestOptions { StartCash = 7, StartBank = 99, AutoRefill = true, AllSkills = false } })
        {
            var b = Bytes(o);
            Expect(b.Length == 10, "10 B");
            DevTestOptions x;
            Expect(DevTestOptions.TryRead(new NetDataReader(b), out x) && x.Same(o), "round trip " + o.LogText);
        }
        var good = Bytes(DevTestOptions.Defaults());
        var v = (byte[])good.Clone(); v[0] = 2;
        var f = (byte[])good.Clone(); f[1] = 4;
        var cash = (byte[])good.Clone(); cash[2] = 0xFE; cash[3] = 0xFF; cash[4] = 0xFF; cash[5] = 0xFF;   // -2
        var shortB = new byte[good.Length - 1]; Array.Copy(good, shortB, shortB.Length);
        DevTestOptions y;
        Expect(!DevTestOptions.TryRead(new NetDataReader(v), out y) && y == null, "wrong version");
        Expect(!DevTestOptions.TryRead(new NetDataReader(f), out y), "unknown flag bit");
        Expect(!DevTestOptions.TryRead(new NetDataReader(cash), out y), "invalid amount");
        Expect(!DevTestOptions.TryRead(new NetDataReader(shortB), out y), "truncated");
    }

    static void SeedRefill()
    {
        var d = DevTestOptions.Defaults();
        Expect(d.SeedDue(0) && !d.SeedDue(1), "seed once (marker)");
        Expect(!DevTestOptions.Normal().SeedDue(0), "Keep / Keep: nothing to seed");
        Expect(new DevTestOptions { StartCash = DevTestOptions.Keep, StartBank = 5 }.SeedDue(0), "bank only");
        int t;
        Expect(d.RefillDue(999999, out t) && t == 2000000, "refill below half to the start cash");
        Expect(!d.RefillDue(1000000, out t) && !d.RefillDue(3000000, out t), "no refill at / above half");
        Expect(!DevTestOptions.HeartsMoneyXp().RefillDue(0, out t), "refill off: never");
        Expect(!new DevTestOptions { StartCash = DevTestOptions.Keep, AutoRefill = true }.RefillDue(0, out t), "no refill target with Keep");
    }

    static Welcome RoundTrip(Welcome w)
    {
        var nw = new NetDataWriter(); w.Write(nw);
        var r = new NetDataReader(nw.CopyData()); r.GetByte();
        Welcome x; return Welcome.TryRead(r, out x) ? x : null;
    }

    static void WelcomeTrailer()
    {
        var w = new Welcome { SessionId = "s", HostInstanceId = "h", GameVersion = "1.27c", TestCampaign = true, DevOptions = DevTestOptions.HeartsMoneyXp() };
        var x = RoundTrip(w);
        Expect(x != null && x.TestCampaign && x.DevOptions != null && x.DevOptions.Same(DevTestOptions.HeartsMoneyXp()), "trailer round trip");
        var plain = RoundTrip(new Welcome { SessionId = "s", HostInstanceId = "h", GameVersion = "1.27c", DevOptions = DevTestOptions.Defaults() });
        Expect(plain != null && !plain.TestCampaign && plain.DevOptions == null, "a normal host never sends options");
        var old = RoundTrip(new Welcome { SessionId = "s", HostInstanceId = "h", GameVersion = "1.27c", TestCampaign = true });
        Expect(old != null && old.TestCampaign && old.DevOptions == null, "test host without trailer (0.36.0): no options, still valid");
        var nw = new NetDataWriter(); new Welcome { SessionId = "s", HostInstanceId = "h", GameVersion = "1.27c", TestCampaign = true }.Write(nw); nw.Put((byte)9); nw.Put((byte)0);
        var r = new NetDataReader(nw.CopyData()); r.GetByte(); Welcome g;
        Expect(!Welcome.TryRead(r, out g), "garbage trailer refused");
        Expect(ProtocolInfo.ProtocolVersion >= 47, "W9.3.1 kept protocol 47 (optional trailer; 48 = W9.3.2 messages)");
    }

    static void GateGlue()
    {
        var g = Src("Plugin", "LoadGate.cs");
        Expect(g.Contains("AccessTools.Method(mm, \"LoadNewSceneAsync\", new[] { typeof(string) })") && g.Contains("prefix: new HarmonyMethod(AccessTools.Method(typeof(LoadGate), \"LoadPrefix\"))"), "original load entry hooked (prefix only)");
        Expect(g.Contains("SceneManager.sceneLoaded += OnSceneLoaded;") && g.Contains("SceneManager.sceneLoaded -= OnSceneLoaded;") && g.Contains("_h.UnpatchSelf()"), "installed with the session, removed on detach");
        Expect(g.Contains("internal static bool Ready { get { return _h == null || _lc.GameplayReady; } }"), "no session = original behaviour");
        Expect(!g.Contains("Thread.Sleep") && !g.Contains("WaitForSeconds") && !g.Contains("allowSceneActivation"), "no sleeps, no forced delays, loader untouched");
        var p = Src("Plugin", "Plugin.cs");
        string body = Between(p, "LoadGate.Tick(", "void FixedUpdate");
        Expect(body.Contains("if (LoadGate.Suspended)") && body.IndexOf("_campaign", StringComparison.Ordinal) > 0, "NetRunner: only transport, menu + campaign bootstrap while suspended");
        Expect(p.Contains("if (LoadGate.Suspended) return;   // W9.3.1: no HUD drawing"), "no HUD over the loading screen");
        Expect(Src("Plugin", "CampaignBootstrap.cs").Contains("LoadGate.Mark(LifecycleMarkers.CampaignReceived") && Src("Plugin", "CampaignBootstrap.cs").Contains("LoadGate.Mark(LifecycleMarkers.SaveVerified"), "bootstrap markers");
        Expect(Src("Plugin", "VehicleSync.cs").Contains("LoadGate.Once(LifecycleMarkers.VehicleBind"), "vehicle bind marker");
        Expect(Src("Plugin", "DamageSync.cs").Contains("LoadGate.Once(LifecycleMarkers.DamageReady"), "damage marker");
        Expect(Src("Plugin", "PersonalSaveSync.cs").Contains("LoadGate.Once(LifecycleMarkers.ProgressionReady"), "progression marker");
        Expect(g.Contains("LifecycleMarkers.LoadBegin") && g.Contains("LifecycleMarkers.SceneLoaded") && g.Contains("LifecycleMarkers.PlayerReady") && g.Contains("LifecycleMarkers.WorldReady"), "gate markers");
        Expect(g.Contains("\"lifecycle.log\""), "breadcrumb file");
    }

    static void W93Glue()
    {
        var d = Src("Plugin", "DamageSync.cs");
        Expect(!d.Contains("_mUpdateFilter") && !d.Contains("AccessTools.Method(_idT, \"UpdateMeshFilter\""), "the mod never runs ImpactDeformable.UpdateMeshFilter itself");
        Expect(d.Contains("else if (!Initialised(def)) { def = null; why = \"not initialised by its original Awake yet\"; }") && d.Contains("return null;   // not cached"), "bind waits for the original Awake");
        foreach (var m in new[] { "void Reconstruct(", "void ApplyFull(", "void ApplyEntries(" })
            Expect(Between(d, m, "\n        }").Contains("if (!LoadGate.Ready)"), m + " gated");
        Expect(d.Contains("DeformApplyRules.SkipUpload(s.Offsets.Count, cd.Clean)"), "no upload for a clean car");
        Expect(d.Contains("internal static bool Enabled = true;"), "damage switch");
        var s = Src("Plugin", "VehicleSync.State.cs");
        Expect(Between(s, "void ObservedAudioFrame(double now)", "void StopMirroredAudio(").Contains("!LoadGate.Ready || !StateSyncEnabled"), "audio mirror gated");
        Expect(s.Contains("if (!LoadGate.Ready || !StateSyncEnabled || lc.T == null) return;"), "one-shot replay gated");
        Expect(s.Contains("internal static bool StateSyncEnabled = true;"), "state switch");
        var p = Src("Plugin", "Plugin.cs");
        Expect(p.Contains("Config.Bind(\"Diagnostics\", \"VehicleStateSync\", true") && p.Contains("Config.Bind(\"Diagnostics\", \"VehicleDamageSync\", true"), "config switches default on");
        // WP7: log lines describe the W9.2 shared progression (no "P2 queue" / personal skill spending / Player-2 book XP)
        var xp = Src("Plugin", "SharedXpSync.cs"); var ps = Src("Plugin", "PersonalSaveSync.cs");
        Expect(!xp.Contains("P2 queue") && !xp.Contains("personal: weekly cat reward, skill spending") && !ps.Contains("Player-2 book XP"), "outdated progression log text removed");
    }

    static void OptionsGlue()
    {
        var d = Src("Plugin", "DevTestMode.cs");
        Expect(d.Contains("bool skillsOk = !_client &&") && d.Contains("SkillsActive { get { return !_client && Options.AllSkills; } }") && d.Contains("TopUpActive { get { return !_client && Options.AutoRefill; } }"), "Player 2 grants nothing");
        Expect(d.Contains("if (_client || (wal != null && wal.IsClient)) return;"), "money only on the host");
        Expect(!d.Contains("EconomyQa") && !d.Contains("MoneyFloor"), "old toggle / floor removed");
        Expect(Src("Plugin", "Plugin.cs").Contains("who == \"Player 2\")"), "client flag from the join path");
        var m = Src("Plugin", "MultiplayerMenu.cs");
        Expect(m.Contains("node.TestOptions = node.TestCampaign ? DevTestMode.Options.Clone() : null;") && m.Contains("DevTestMode.HostOptions = node.HostTestOptions;"), "host sends, client receives");
        var dev = Src("Plugin", "MultiplayerMenu.Dev.cs");
        string join = Between(dev, "void DevJoinSection(", "void DevOptionsSection(");
        Expect(!join.Contains("DevOptionsSection();") && !join.Contains("Options"), "no host options in the client section");
        Expect(Between(dev, "void DevHostSection(", "void DevStorySelector(").Contains("DevOptionsSection();"), "options in the host section");
        Expect(dev.Contains("bool locked = _lc.TestPrepared || _devHosting;"), "locked once prepared");
        Expect(!dev.Contains("\"Wirtschafts-QA") && !dev.Contains("EconomyQaToggle") && !dev.Contains("GUILayout.Toggle("), "no Wirtschafts-QA toggle, no checkbox");
    }

    static void SelectorGlue()
    {
        var dev = Src("Plugin", "MultiplayerMenu.Dev.cs");
        string host = Between(dev, "void DevHostSection(", "void DevStorySelector(");
        Expect(host.Contains("bool refused = selLaunch != null && !selLaunch.Startable;") && host.Contains("&& !refused;"), "Start disabled for steps without a start path");
        Expect(host.Contains("if (refused) GUILayout.Label(\"Start gesperrt: Story-Index \" + _devStory + \" – \" + selLaunch.Note);"), "reason shown");
        Expect(dev.Contains("SupportMark[(int)StoryLaunch.For(s.Index).Support]"), "rows show the effective support");
        string load = Between(dev, "void DevAutoLoad(DevPlan plan)", "void DevHostTick(");
        Expect(load.Contains("_setSkipIntro(mm, !intro);") && load.Contains("ScenarioInvalid(") && load.Contains("DevScenario.SeedKeys(plan.Story, keys, vals, plan.Launch);") && load.Contains("DevScenario.VerifySeed(plan.Story, _spGet, plan.Launch)"), "intro via the original New Game (host only), launch-aware seed + verification");
    }

    static void LaunchPlans()
    {
        var staged = new Dictionary<int, int> { { 1, 0 }, { 2, 0 }, { 20, 19 }, { 27, 26 }, { 28, 26 }, { 39, 38 }, { 47, 46 }, { 59, 58 }, { 73, 72 }, { 74, 72 } };
        var items = new Dictionary<int, int[]> { { 35, new[] { 378, 1 } }, { 42, new[] { 17, 1 } }, { 52, new[] { 229, 1 } }, { 75, new[] { 239, 7 } } };
        for (int i = 0; i < StoryCatalog.Count; i++)
        {
            var l = StoryLaunch.For(i);
            Expect(l.Selected == i && l.Note != null, "plan " + i);
            if (i == 80) Expect(!l.Startable && l.Support == StepSupport.Unsupported && l.Note.Contains("separates Szenario"), "80 free mode refused (separate scenario)");
            else if (i == 0) Expect(l.Kind == LaunchKind.IntroNewGame && l.Intro && l.HostOnly && l.LaunchIndex == 0, "0 = intro");
            else if (staged.ContainsKey(i)) Expect(l.Kind == LaunchKind.Staged && l.LaunchIndex == staged[i] && StoryCatalog.Get(staged[i]).Support != StepSupport.Unsupported || staged[i] == 0, "staged " + i);
            else if (items.ContainsKey(i)) Expect(l.Kind == LaunchKind.ItemSeed && l.LaunchIndex == i && l.ItemId == items[i][0] && l.ItemCount == items[i][1] && l.Support == StepSupport.Limited, "item seed " + i);
            else Expect(l.Kind == LaunchKind.Seed && l.LaunchIndex == i && l.Support == StoryCatalog.Get(i).Support && StoryCatalog.Get(i).Support != StepSupport.Unsupported, "direct seed " + i);
            Expect(l.Startable == (i != 80), "only 80 is refused (" + i + ")");
        }
        Expect(!StoryLaunch.For(81).Startable && !StoryLaunch.For(-1).Startable, "out of range");
        Expect(StoryLaunch.For(1).HostOnly && StoryLaunch.For(2).HostOnly && !StoryLaunch.For(20).HostOnly, "intro stages host only");
    }

    static void LaunchSeeds()
    {
        var keys = new List<string>(); var vals = new List<int>();
        var l75 = StoryLaunch.For(75);
        DevScenario.SeedKeys(75, keys, vals, l75);
        int at = keys.IndexOf("Item_239");
        Expect(at > 0 && vals[at] == 7 && keys[0] == "Story" && vals[0] == 75, "gold bars in the seed");
        var prefs = new Dictionary<string, int>(); for (int k = 0; k < keys.Count; k++) prefs[keys[k]] = vals[k];
        prefs["CurrentLocation"] = DevScenario.SeedLocation; prefs["FreeMode"] = 0;
        Func<string, int> get = k => prefs.ContainsKey(k) ? prefs[k] : 0;
        Expect(DevScenario.VerifySeed(75, get, l75) == null, "item seed verified");
        prefs["Item_239"] = 0;
        Expect(DevScenario.VerifySeed(75, get, l75) != null, "missing item refused");
        DevScenario.SeedKeys(18, keys, vals, StoryLaunch.For(18));
        Expect(!keys.Exists(k => k.StartsWith("Item_2", StringComparison.Ordinal) || k == "Item_378"), "no story item for a direct seed");
        Expect(DevScenario.VerifyIntro(0, 0, -1) == null && DevScenario.VerifyIntro(3, 0, 99) != null && DevScenario.VerifyIntro(0, 1, -1) != null, "intro verification");
        var ip = new Dictionary<string, int> { { "CurrentLocation", -1 } };
        Expect(DevScenario.VerifySeed(0, k => ip.ContainsKey(k) ? ip[k] : 0, StoryLaunch.For(0)) == null, "intro seed check through VerifySeed");
        DevPlan p;
        string data = Dir("TS2MP"), real = Dir("real"), game = Dir("game");
        Expect(DevScenario.Plan(47, data, false, real, game, "1", out p) == null && p.Story == 46 && p.Selected == 47 && !p.Intro, "staged plan seeds 46 for 47");
        Expect(DevScenario.Plan(1, data, false, real, game, "1", out p) == null && p.Story == 0 && p.Intro, "stage 1 = intro");
        Expect(DevScenario.Plan(80, data, false, real, game, "1", out p) != null && p == null, "80 refused");
    }
    static string Dir(string n) { return Path.Combine(Path.GetTempPath(), "ts2mp-w931", n); }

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
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
}
