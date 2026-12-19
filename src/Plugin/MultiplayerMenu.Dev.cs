// W6A.1: developer menu (F10, only with Developer.EnableDeveloperMenu = true; plain IMGUI, function first). Everything the
// former F8 "multiplayer test campaign" offered, plus a story-step selector and a scenario reset:
//   - Dev Host: prepares the isolated test campaign (W4.2B.2: SaveGuard.PrepareTestHostSave = redirect + guards onto
//     <data>\testcampaign\host-save, a COPY of the real save folder made once), optionally sets the selected story step in that
//     copy, then prepares the host session exactly like F8 (same StartHost path, Welcome carries the test flag).
//   - Dev Join: the normal join path with JoinKind.Developer (MenuRouting.JoinMismatch: only a test-campaign host is accepted;
//     the client then uses the test sandbox, W4.2B.2).
//   - Story step (0..80, StoryCatalog): written as the copy's "Story" / "StoryBackup" keys only while the copy is armed and
//     verified (SaveGuard.Armed + DevHost + RuntimeCheck) and only for steps StoryCatalog does not refuse. The original
//     MainMenu.Continue then loads the copy: StoryManager.BeginStory reads the key and runs InitiateStory for that step - the
//     same path as loading any save at that step (its start effects once, earlier steps never replayed). Player 2 receives
//     the host's campaign (CampaignBootstrap) and the live index (W6A "story" state).
//   - Reset: the whole <data>\testcampaign folder is moved aside to testcampaign.reset-<time> (never deleted) while nothing
//     uses it; the next Dev Host copies the real save again = clean, repeatable starting point.
using System;
using System.IO;
using System.Linq;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class MultiplayerMenu
    {
        int _devStory = 18, _appliedStory = -1;   // W6A.3: default index 18 = story14 (W6A note_103 test)
        Rect _devRect; Vector2 _devScroll, _stepScroll; string[] _stepLabels; string _devInfo; float _devInfoAt;
        static readonly string[] SupportMark = { "OK ", "~  ", "X  " };

        // ---------------------------------------------------------------- W6A.3 story-test scenario (src/Shared/DevScenario.cs)
        string _devError;           // visible in F10 until the next start attempt
        bool _readyLogged;

        void DevError(string why)
        {
            _devError = "TEST CAMPAIGN FAILED TO START – " + why + " No test campaign is active. Stay at the main menu without loading a save. Fix the issue and select Start Test Campaign again.";
            _log.Error("TEST_CAMPAIGN start failed: " + why + " (no test campaign is active; the sandbox was released)");
        }

        // Plan, move the previous story folder aside, arm + verify the isolated sandbox, check the seed source. false = nothing
        // is active (sandbox released), _devError says why.
        bool DevPrepare(out DevPlan plan)
        {
            _devError = null; _readyLogged = false; ClearScenario();
            string why, storyDir = DevScenario.StoryDataDir(_settings.DataDir);
            why = DevScenario.Plan(_devStory, _settings.DataDir, storyDir != null && Directory.Exists(storyDir), SaveGuard.RealDir, SaveGuard.GameDir, DateTime.Now.ToString("yyyyMMdd-HHmmss"), out plan);
            if (why != null) { DevError(why); return false; }
            if (!ResolvePrefs()) { DevError("Couldn't find the game's save API (SPrefs / FBPP)."); plan = null; return false; }
            if (!_lc.TestPrepared)
            {
                if (plan.MoveAsideTo != null)
                {
                    if (SaveGuard.Armed) { DevError("The test folder is already in use. Restart the game."); plan = null; return false; }
                    try { Directory.Move(plan.DataDir, plan.MoveAsideTo); _log.Info("TEST_CAMPAIGN previous story-test folder moved aside (not deleted): " + plan.DataDir + " -> " + plan.MoveAsideTo); }
                    catch (Exception ex) { DevError("Couldn't move the previous story test folder: " + ex.Message); plan = null; return false; }
                }
                if (!PrepareTestCampaign(plan)) { DevError(_hint ?? "Couldn't prepare isolated storage. Check the log."); plan = null; return false; }
            }
            if (!SaveGuard.Armed || !SaveGuard.DevHost || !SaveGuard.RuntimeCheck())
            { DevError("Couldn't verify test save protection. Check the log."); ReleaseTestIfDue("sandbox not verified"); plan = null; return false; }
            if (plan.Mode == DevMode.StorySeed)
            {
                if (!ResolveSeed()) { DevError("Couldn't find MainMenu.StartNewGame or skipIntro."); ReleaseTestIfDue("seed API missing"); plan = null; return false; }
            }
            else
            {
                bool hasSave = false;
                try { hasSave = _fbppExists != null && (bool)_fbppExists.Invoke(null, null); } catch { }
                string r = MenuRouting.DevCopyRefusal(hasSave);
                if (r != null) { DevError(r); ReleaseTestIfDue("copy has no save"); plan = null; return false; }
            }
            _log.Info("TEST_CAMPAIGN prepared: " + (plan.Mode == DevMode.StorySeed ? "story seed " + DevScenario.Label(plan.Story) + " in " + SaveGuard.SandboxDir + " (fresh, never seeded from the real save)" : "copy of the real save in " + SaveGuard.SandboxDir) + "; host session next");
            return true;
        }

        bool PrepareTestCampaign(DevPlan plan)
        {
            var a = MenuRules.PrepareTest(Context(), _lc.State, _legacy, _lc.ClientModeSticky, _isolationAvailable, _lc.TestPrepared, _worldLoadedOnce);
            if (!a.Enabled) { _hint = a.Reason; return false; }
            string dir = plan.DataDir, why;
            try { Directory.CreateDirectory(dir); } catch (Exception ex) { _hint = "Couldn't create the test folder: " + ex.Message; return false; }
            bool wasArmed = SaveGuard.Armed;
            if (!SaveGuard.PrepareTestHostSave(dir, plan.SeedFromReal, out why))
            {
                _log.Error("TEST_CAMPAIGN save isolation could not be verified: " + why);
                _hint = "Couldn't safely prepare the test campaign. Check the log.";
                if (SaveGuard.Armed || wasArmed) _runner.RequestQuit("SAVE_GUARD_FAILED after arming the test campaign: quitting to protect the real saves (fail closed).");
                return false;
            }
            _runner.EnableTestCampaign(dir, "developer menu host");
            _lc.TestCampaignPrepared(); _hint = null;
            RefreshContinueText();
            return true;
        }

        static Action<object, bool> _setSkipIntro; static Func<object, bool> _skipIntro; static System.Reflection.MethodInfo _startNewGame, _continue; static bool _seedResolved;
        bool ResolveSeed()
        {
            if (!_seedResolved)
            {
                _seedResolved = true;
                _skipIntro = Fast.Getter<bool>(_menuType, "skipIntro"); _setSkipIntro = Fast.Setter<bool>(_menuType, "skipIntro");
                _startNewGame = _menuType != null ? AccessTools.Method(_menuType, "StartNewGame", Type.EmptyTypes) : null;
            }
            return _skipIntro != null && _setSkipIntro != null && _startNewGame != null;
        }

        // The host session listens; now the original load runs by itself (no click in the original menu).
        void DevAutoLoad(DevPlan plan)
        {
            if (plan == null) return;
            try
            {
                var mm = _menuType != null ? UnityEngine.Object.FindObjectOfType(_menuType) : null;   // once
                if (mm == null) throw new InvalidOperationException("Game main menu not found");
                if (!SaveGuard.Armed || !SaveGuard.DevHost || !SaveGuard.RuntimeCheck()) throw new InvalidOperationException("Couldn't verify save protection");
                CloseMenu("test campaign start");
                if (plan.Mode == DevMode.SaveCopy)
                {
                    if (_continue == null) _continue = AccessTools.Method(_menuType, "Continue");
                    _log.Info("TEST_CAMPAIGN loading the copy through the original MainMenu.Continue()");
                    _continue.Invoke(mm, null);
                    return;
                }
                // Original new game inside the verified sandbox (MainMenu.StartNewGame, skip-intro branch IL_001a..IL_002c).
                // W9.3.1 (WP3): index 0 = the original New Game WITH the intro (skipIntro false, IntroHouse, CurrentLocation -1).
                bool prev = _skipIntro(mm), intro = plan.Intro;
                _setSkipIntro(mm, !intro);
                try { _startNewGame.Invoke(mm, null); } finally { _setSkipIntro(mm, prev); }
                if (intro)
                {
                    _appliedStory = 0;
                    string ib = DevScenario.VerifySeed(0, _spGet, plan.Launch);
                    ScenarioInvalid(ib != null ? "Invalid intro save: " + ib : "The intro (index 0) is single-player only. Choose index 3 or higher for co-op.");
                    if (ib != null) { _devError = "Invalid intro save: " + ib; _log.Error("TEST_STORY intro seed invalid: " + ib); }
                    else _log.Info("TEST_STORY original MainMenu.StartNewGame WITH intro in the sandbox (selected " + DevScenario.Label(plan.Selected) + ", launched at index 0, CurrentLocation -1); host only: Player 2 joins are refused (the intro is single-player in the original)");
                    return;
                }
                // Before the scene's StoryManager.BeginStory / ItemID.Start / DroneManager.<FindDrone> read them (the scene loads
                // asynchronously): story index + the verified prerequisites of earlier steps (DevScenario.SeedKeys, ScenarioPrereqs).
                var keys = new System.Collections.Generic.List<string>(); var vals = new System.Collections.Generic.List<int>();
                DevScenario.SeedKeys(plan.Story, keys, vals, plan.Launch);
                for (int k = 0; k < keys.Count; k++) _spSet(keys[k], vals[k]);
                _fbppSave();
                _appliedStory = plan.Story; StartScenarioCheck(plan.Story);
                string bad = DevScenario.VerifySeed(plan.Story, _spGet, plan.Launch);
                if (bad != null) { _devError = "Invalid story test save: " + bad; ScenarioInvalid("Save: " + bad); _log.Error("TEST_STORY seed invalid: " + bad); }
                if (bad == null && plan.Launch != null && plan.Selected != plan.Story) _log.Info("TEST_STORY staged launch: selected " + DevScenario.Label(plan.Selected) + ", seeded at " + DevScenario.Label(plan.Story) + " - play forward into the selected step (" + plan.Launch.Note + ")");
                if (bad == null) _log.Info("TEST_STORY seed: original MainMenu.StartNewGame (skip intro) in the sandbox, then " + string.Join(", ", keys.Select((kk, ii) => kk + " = " + vals[ii]).ToArray()) + " (" + DevScenario.Label(plan.Story) + "), FreeMode 0, CurrentLocation " + DevScenario.SeedLocation + "; loading MainScene");
            }
            catch (Exception ex)
            {
                string why = ex is System.Reflection.TargetInvocationException && ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                _log.Error("TEST_CAMPAIGN automatic load failed: " + why);
                if (!_worldLoadedOnce && !_worldSceneLoaded) { CancelHost("automatic test load failed"); DevError("Automatic loading failed: " + why + "."); }
                else _devError = "Automatic loading failed: " + why + " (see log).";
            }
        }

        // ---------------------------------------------------------------- W6A.4 / W6A.5 scenario check (gates joins + HOST READY)
        // Active story-test scenario of this process (-1 = none): read by CampaignBootstrap (Player-2 spawn) and Player2Sync
        // (Player 2's fresh record) on the host. Set only by the developer story start, cleared when the session stops.
        internal static int ActiveScenario = -1;
        // W6A.5: scenario part of the ONE readiness state (JoinGate). None = no story test; Waiting = world not ready yet; Checking
        // = critical check pending (retried); Valid; Invalid = permanent (RejectCode.ScenarioInvalid, client stops retrying).
        ScenarioState _scenarioState = ScenarioState.None; string _scenarioDetail, _actionsLine;
        int _checkIndex = -1; bool _pendingLogged; double _checkSince, _nextCheck;

        void StartScenarioCheck(int index)
        {
            ActiveScenario = index; _checkIndex = index; _pendingLogged = false; _checkSince = -1; _nextCheck = 0;
            _scenarioState = ScenarioState.Waiting; _scenarioDetail = null; _actionsLine = null;
            _log.Info("TEST_SCENARIO " + DevScenario.Label(index) + ": prerequisites " + string.Join(", ", ScenarioPrereqs.For(index).Select(p => p.Id).ToArray()) + "; story actions (diagnostic, never gate joins) " + string.Join(", ", ScenarioActions.For(index).Select(a => a.Id).ToArray()) + "; joins wait until the critical scenario check passes");
        }

        void ScenarioInvalid(string why)
        {
            if (_scenarioState == ScenarioState.Invalid) return;
            _scenarioState = ScenarioState.Invalid; _scenarioDetail = why;
        }

        void ClearScenario() { ActiveScenario = -1; _checkIndex = -1; _scenarioState = ScenarioState.None; _scenarioDetail = null; _actionsLine = null; _devCheck = null; }

        static Func<object, object> _gmStoryMgr, _smCurrent, _psDrone, _dmAssigned; static Func<object, int> _smStory, _itemId; static Func<object, bool> _smFree; static Func<object, string> _scriptKey; static bool _liveResolved;
        static void ResolveLive(Type gmType)
        {
            if (_liveResolved) return;
            _liveResolved = true;
            var sm = AccessTools.TypeByName("StoryManager"); var ss = AccessTools.TypeByName("StoryScript"); var ps = AccessTools.TypeByName("PlayerScript");
            var dm = AccessTools.TypeByName("DroneManager"); var item = AccessTools.TypeByName("ItemID");
            _gmStoryMgr = Fast.Getter<object>(gmType, "story_manager"); _smCurrent = Fast.Getter<object>(sm, "currentStoryScript");
            _smStory = Fast.Getter<int>(sm, "story"); _smFree = Fast.Getter<bool>(sm, "isFreeMode"); _scriptKey = Fast.Getter<string>(ss, "story_description");
            _psDrone = Fast.Getter<object>(ps, "droneManager"); _dmAssigned = Fast.Getter<object>(dm, "assigned_drone_script"); _itemId = Fast.Getter<int>(item, "item_ID");
        }

        int EquippedDrone()
        {
            var ps = _gm != null && _gmPs != null ? _gmPs(_gm) : null;
            var dm = ps != null && _psDrone != null ? _psDrone(ps) : null;
            var it = dm != null && _dmAssigned != null ? _dmAssigned(dm) as UnityEngine.Object : null;
            return it != null && it && _itemId != null ? _itemId(it) : 0;
        }

        // Host in the loaded world: the CRITICAL scenario check (index + objective, region, prerequisites, Player-2 record,
        // Player-2 spawn plan) every 0.5 s once the world is ready (HOST_READINESS), at most 20 s; joins stay closed until it
        // passes. Story actions (ScenarioActions) are reported once as diagnostics and never close the gate.
        void DevHostTick(GameContext ctx)
        {
            if (ctx != GameContext.InWorld) return;
            if (_checkIndex < 0)
            {
                if (!_readyLogged && _hostGateReason == null) { _readyLogged = true; _log.Info("TEST_CAMPAIGN HOST READY: Player 2 can join now with F10 -> Join Test Campaign (address of this PC, UDP " + _port + ", no code)"); }
                return;
            }
            if (_scenarioState == ScenarioState.Valid || _scenarioState == ScenarioState.Invalid) return;
            double now = Time.realtimeSinceStartup;
            if (_hostGateReason != null) { _scenarioState = ScenarioState.Waiting; return; }   // StoryManager / scene not initialised yet
            if (now < _nextCheck) return;
            _nextCheck = now + 0.5;
            if (_checkSince < 0) _checkSince = now;
            ResolveLive(_gmType);
            var f = GatherFacts(_checkIndex);
            string bad = f == null ? "StoryManager isn't ready yet" : DevScenario.Check(f);
            if (bad == null)
            {
                _scenarioState = ScenarioState.Valid; _scenarioDetail = null;
                _actionsLine = ActionsLine(_checkIndex);
                _devCheck = DevScenario.Label(_checkIndex) + " – Checks passed" + (_actionsLine != null ? "\n" + _actionsLine : "");
                _log.Info("TEST_STORY scenario check OK after " + (now - _checkSince).ToString("0.0") + " s: live " + DevScenario.Label(_checkIndex) + ", region " + Regions.Name(f.Region) + ", drone " + f.EquippedDrone + ", Player-2 record ok, spawn: " + f.SpawnNote);
                if (_actionsLine != null) _log.Info("TEST_STORY story actions (diagnostic, not a join condition): " + _actionsLine);
                _readyLogged = true;
                _log.Info("TEST_CAMPAIGN HOST READY: Player 2 can join now with F10 -> Join Test Campaign (address of this PC, UDP " + _port + ", no code)");
            }
            else if (now - _checkSince > 20)
            {
                ScenarioInvalid(bad);
                _devCheck = "ERROR – " + bad; _devError = "Invalid story test: " + bad + "\nPlayer 2 can't join. Automatic retries have stopped.";
                _log.Error("TEST_STORY scenario check FAILED (final after 20 s): " + bad + " - joins refused permanently (ScenarioInvalid), no HOST READY");
            }
            else
            {
                _scenarioState = ScenarioState.Checking; _scenarioDetail = bad;
                if (!_pendingLogged) { _pendingLogged = true; _log.Info("TEST_STORY scenario check pending (retried every 0.5 s, max 20 s): " + bad); }
            }
        }

        // One diagnostic pass over the scenario's story actions (<= 2 GameObject.Find per scenario, once).
        static string ActionsLine(int index)
        {
            var acts = ScenarioActions.For(index);
            if (acts.Length == 0) return null;
            var parts = new string[acts.Length];
            for (int i = 0; i < acts.Length; i++)
            {
                bool active = false;
                if (acts[i].StaticUnavailable == null && acts[i].FindPath != null) { var go = GameObject.Find(acts[i].FindPath); active = go != null && go.activeInHierarchy; }
                parts[i] = ScenarioActions.Describe(acts[i], active);
            }
            return string.Join("; ", parts);
        }

        ScenarioFacts GatherFacts(int index)
        {
            var mgr = _gm != null && _gmStoryMgr != null ? _gmStoryMgr(_gm) : null; var cur = mgr != null && _smCurrent != null ? _smCurrent(mgr) : null;
            if (cur == null || _smStory == null || _smFree == null || _scriptKey == null) return null;
            var f = new ScenarioFacts { Expected = index, LiveIndex = _smStory(mgr), LiveKey = _scriptKey(cur), FreeMode = _smFree(mgr) };
            var w = _runner.World; f.Region = w != null ? w.LocalRegion : Regions.None;
            foreach (var p in ScenarioPrereqs.For(index)) foreach (var k in p.SeedKeys) if (!f.Prefs.ContainsKey(k)) f.Prefs[k] = _spGet(k);
            f.EquippedDrone = EquippedDrone();
            var p2 = Player2Sync.Instance; var rec = p2 != null ? p2.HostRecord : null;
            f.P2RecordKnown = rec != null;
            if (rec != null) foreach (var kv in rec.Items) f.P2Items[kv.Key] = kv.Value;
            var cb = _runner.Campaign; Vec3 hp = default(Vec3); bool ok = cb != null && cb.HostLivePosition(out hp);
            string note; var plan = SpawnRules.TestScenario(new SpawnPlan { Mode = SpawnMode.OriginalSpawn, Reason = SpawnReason.FirstJoin, Region = SpawnRegions.Fallback }, f.Region, ok, hp, out note);
            f.SpawnOk = plan.Mode == SpawnMode.RestoreNear && plan.Region == f.Region; f.SpawnNote = note;
            return f;
        }

        // Player 2 (developer join) in the world: its own drone check once (log + in-world F10 status), no gameplay effect.
        int _p2CheckState; double _p2CheckSince;
        void DevClientTick(GameContext ctx)
        {
            if (ctx != GameContext.InWorld || _p2CheckState == 2) return;
            double now = Time.realtimeSinceStartup;
            if (_p2CheckState == 0) { _p2CheckState = 1; _p2CheckSince = now; _nextCheck = now + 2; return; }
            if (now < _nextCheck) return;
            _nextCheck = now + 1;
            ResolveLive(_gmType);
            var mgr = _gm != null && _gmStoryMgr != null ? _gmStoryMgr(_gm) : null;
            if (mgr == null || _smStory == null) return;
            int idx = _smStory(mgr); int need = 0;
            foreach (var p in ScenarioPrereqs.For(idx)) if (p.EquippedDroneId != 0) need = p.EquippedDroneId;
            int have = EquippedDrone();
            if (need == 0) { _p2CheckState = 2; _devCheck = DevScenario.Label(idx) + " (no gear needed)"; return; }
            if (have == need) { _p2CheckState = 2; _devCheck = DevScenario.Label(idx) + " – Drone " + have + " equipped"; _log.Info("TEST_SCENARIO Player 2 check OK: own drone " + have + " equipped (original FindDrone / AssignDrone)"); }
            else if (now - _p2CheckSince > 20) { _p2CheckState = 2; _devCheck = "Player 2: ERROR – Drone " + need + " isn't equipped"; _log.Error("TEST_SCENARIO Player 2 check FAILED: drone " + need + " not equipped (have " + have + ")"); }
        }

        // The main menu's save info was read from the real folder; the original LoadContinueTxt re-reads it (now redirected).
        void RefreshContinueText()
        {
            try
            {
                var mm = _menuType != null ? UnityEngine.Object.FindObjectOfType(_menuType) : null;   // once
                var m = _menuType != null ? AccessTools.Method(_menuType, "LoadContinueTxt") : null;
                if (mm != null && m != null && m.GetParameters().Length == 0) m.Invoke(mm, null);
            }
            catch (Exception ex) { _log.Warn("TEST_CAMPAIGN main-menu save info not refreshed: " + ex.Message); }
        }

        // ---------------------------------------------------------------- story step in the isolated copy
        static Func<string, int> _spGet; static Action<string, int> _spSet; static Action _fbppSave; static bool _spResolved;
        static bool ResolvePrefs()
        {
            if (_spResolved) return _spGet != null && _spSet != null && _fbppSave != null;
            _spResolved = true;
            var sp = AccessTools.TypeByName("SPrefs"); var fbpp = AccessTools.TypeByName("FBPP");
            var g = sp != null ? AccessTools.Method(sp, "GetInt", new[] { typeof(string) }) : null;
            var s = sp != null ? AccessTools.Method(sp, "SetInt", new[] { typeof(string), typeof(int) }) : null;
            var sv = fbpp != null ? AccessTools.Method(fbpp, "Save", Type.EmptyTypes) : null;
            if (g != null) _spGet = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), g);
            if (s != null) _spSet = (Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), s);
            if (sv != null) _fbppSave = (Action)Delegate.CreateDelegate(typeof(Action), sv);
            return _spGet != null && _spSet != null && _fbppSave != null;
        }

        // ---------------------------------------------------------------- reset
        void ResetScenario()
        {
            var a = MenuRouting.DevReset(Context(), _lc.State, _legacy, SaveGuard.Armed, _worldLoadedOnce);
            if (!a.Enabled) { _hint = a.Reason; return; }
            string dir = SaveIsolation.TestCampaignDataDir(_settings.DataDir), why;
            if (!Directory.Exists(dir)) { _hint = "No test scenario found. The next test host will use a fresh copy of your save."; return; }
            string dst = SaveIsolation.ResetDestination(dir, SaveGuard.RealDir, SaveGuard.GameDir, DateTime.Now.ToString("yyyyMMdd-HHmmss"), out why);
            if (dst == null) { _hint = "Can't reset the scenario: " + why; _log.Error("TEST_RESET refused: " + why); return; }
            try
            {
                Directory.Move(dir, dst);
                _hint = "Scenario reset. The next test host will use a fresh copy of your save. Previous data moved to " + Path.GetFileName(dst) + ".";
                _log.Info("TEST_RESET test campaign folder moved aside (not deleted): " + dir + " -> " + dst + "; the next developer host seeds a fresh copy of the real save");
            }
            catch (Exception ex) { _hint = "Reset failed: " + ex.Message; _log.Error("TEST_RESET move failed", ex); }
        }

        // ---------------------------------------------------------------- window (function first)
        // W6A.2: a plain area instead of GUI.Window - IMGUI draws windows above every later control, which would hide the
        // mod's pointer (DrawPointer is the last call of the frame). Fixed, centred, clamped to the screen.
        void DrawDeveloper()
        {
            float w = Mathf.Min(720, Screen.width - 20), h = Mathf.Min(780, Screen.height - 20);
            _devRect = new Rect(Mathf.Round((Screen.width - w) / 2f), Mathf.Round((Screen.height - h) / 2f), w, h);
            GUI.Box(_devRect, "TS2MP Developer Menu (" + _settings.DevMenuKey + ")");
            GUI.Box(_devRect, GUIContent.none);   // second pass: opaque enough over the main menu
            GUILayout.BeginArea(new Rect(_devRect.x + 10, _devRect.y + 24, _devRect.width - 20, _devRect.height - 34));
            DevWindow();
            GUILayout.EndArea();
        }

        void DevWindow()
        {
            var ctx = Context();
            _devScroll = GUILayout.BeginScrollView(_devScroll);
            if (_devError != null) { GUILayout.Label("!! " + _devError); GUILayout.Space(4); }
            GUILayout.Label(DevInfo());
            if (_lc.State == MpState.Error && _lc.Error != null) GUILayout.Label("Error: " + _lc.Error);
            if (_hint != null) GUILayout.Label(">> " + _hint);
            GUILayout.Space(6);

            if (_legacy) GUILayout.Label(MenuRules.LegacyText);
            else if (_hostCode != null && (_lc.IsHostState || _lc.State == MpState.Connected))
            {
                GUILayout.Label(HostLine(true));
                GUILayout.Label("UDP " + _port + (_runner.TestCampaignActive ? " – TEST CAMPAIGN" : " – Regular campaign") + (_appliedStory >= 0 ? " – " + DevScenario.Label(_appliedStory) : ""));
                if (GUILayout.Button("Stop Hosting")) CancelHost("cancelled in the developer menu");
                DevSelfTestButton();
            }
            else if (_lc.Busy() && !_lc.IsHostState)
            {
                GUILayout.Label("CLIENT: " + _lc.Status);
                if (GUILayout.Button(_lc.State == MpState.Connected ? "Disconnect" : "Cancel")) StopSession("disconnected in the developer menu");
                DevSelfTestButton();
            }
            else
            {
                DevHostSection(ctx);
                GUILayout.Space(10);
                DevJoinSection(ctx);
                GUILayout.Space(10);
                var ra = MenuRouting.DevReset(ctx, _lc.State, _legacy, SaveGuard.Armed, _worldLoadedOnce);
                GUILayout.Label("— Reset Test Scenario —");
                GUILayout.Label("Moves <TS2MP>\\testcampaign (story test saves, save copy, test records and sandbox) to testcampaign.reset-<timestamp>. This keeps all files and leaves your original saves untouched. Each story test starts with a fresh save.");
                GUI.enabled = ra.Enabled;
                if (GUILayout.Button("Reset Test Scenario")) ResetScenario();
                GUI.enabled = true;
                if (!ra.Enabled) GUILayout.Label(ra.Reason);
            }
            GUILayout.EndScrollView();
            if (GUILayout.Button("Close (" + _settings.DevMenuKey + ")")) CloseMenu("button");
        }

        // W10.5: in-game sync self-test on the real objects (traffic copies, police copies, passenger HUD stars); result in the
        // BepInEx log only ("SELFTEST PASS|FAIL f10 | ..."), the developer menu shows only that it ran.
        string _selfTestNote;
        void DevSelfTestButton()
        {
            if (_lc.State != MpState.Connected) return;
            if (GUILayout.Button("Run Sync Self-Test (See Log)"))
            {
                var w = NerWorld.Instance;
                _selfTestNote = w == null ? "Self-test unavailable. The NPC system is off." : (w.SelfTest("f10") ? "Self-test passed. See the log for details." : "Self-test failed. See the log for details.");
            }
            if (_selfTestNote != null) GUILayout.Label(_selfTestNote);
        }

        void DevHostSection(GameContext ctx)
        {
            GUILayout.Label("— Host Test Campaign —");
            var a = MenuRules.PrepareTest(ctx, _lc.State, _legacy, _lc.ClientModeSticky, _isolationAvailable, _lc.TestPrepared, _worldLoadedOnce);
            GUILayout.BeginHorizontal();
            GUILayout.Label("UDP port:", GUILayout.Width(80));
            _portText = Digits(GUILayout.TextField(_portText ?? "", 5, GUILayout.Width(80)));
            GUILayout.EndHorizontal();
            DevStorySelector();
            DevOptionsSection();
            var selLaunch = _devStory >= 0 ? StoryLaunch.For(_devStory) : null;
            bool refused = selLaunch != null && !selLaunch.Startable;   // W9.3.1 (WP3): a step without a start path cannot be started (no click that silently fails)
            GUI.enabled = (a.Enabled || _lc.TestPrepared) && !refused;
            if (GUILayout.Button(_devStory < 0 ? "Start Test Campaign (Save Copy)" : "Start Test Campaign – Index " + _devStory, GUILayout.Height(34))) StartHost(true);
            GUI.enabled = true;
            if (!a.Enabled && !_lc.TestPrepared) GUILayout.Label(a.Reason);
            if (refused) GUILayout.Label("Can't start story index " + _devStory + " – " + selLaunch.Note);
            GUILayout.Label(_devStory < 0
                ? "Automatically loads an isolated copy of your save with its current story progress or Free Mode settings."
                : selLaunch != null && selLaunch.Intro
                ? IntroHostOnlyNote
                : "Creates a separate test save using New Game, skips the intro and applies the options above for story index " + _devStory + ". Your original save stays intact. Wait for the world to load automatically.");
            GUILayout.Label("Player 2 can join when F10 or the log shows HOST READY. Early connections wait automatically.");
        }

        // W9.3.3: the prologue stays host-only (original single-player intro, StoryCatalog 0..2 Unsupported).
        internal const string IntroHostOnlyNote = "Prologue (index 0) – HOST ONLY. Player 2 can't join during the single-player intro. Finish the prologue or select index 3 or higher, then host the campaign as usual.";

        void DevStorySelector()
        {
            if (_stepLabels == null)
            {
                _stepLabels = new string[StoryCatalog.Count];
                foreach (var s in StoryCatalog.Steps) _stepLabels[s.Index] = SupportMark[(int)StoryLaunch.For(s.Index).Support] + DevScenario.Label(s.Index);   // W9.3.1: effective support of the start path   // W6A.3: index and original objective together
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label("Story index:", GUILayout.Width(90));
            if (GUILayout.Button("Copy My Save", GUILayout.Width(170))) _devStory = -1;
            if (GUILayout.Button("−10", GUILayout.Width(40))) _devStory = Mathf.Clamp(_devStory - 10, 0, StoryCatalog.Count - 1);
            if (GUILayout.Button("−1", GUILayout.Width(34))) _devStory = Mathf.Clamp(_devStory - 1, 0, StoryCatalog.Count - 1);
            if (GUILayout.Button("+1", GUILayout.Width(34))) _devStory = Mathf.Clamp(_devStory + 1, 0, StoryCatalog.Count - 1);
            if (GUILayout.Button("+10", GUILayout.Width(40))) _devStory = Mathf.Clamp(_devStory + 10, 0, StoryCatalog.Count - 1);
            GUILayout.EndHorizontal();
            var sel = StoryCatalog.Get(_devStory);
            if (sel == null) GUILayout.Label("Selected: Copy My Save. The copy keeps your current progress without a story index override.");
            else
            {
                GUILayout.Label("Selected: " + _stepLabels[sel.Index]);
                var ln = StoryLaunch.For(sel.Index);
                GUILayout.Label(ln.Support == StepSupport.Supported ? "Supported. Start directly at this step." + (sel.Reason.Length > 0 ? " " + sel.Reason : "") : (ln.Support == StepSupport.Limited ? "Limited support: " : "Can't start: ") + (ln.Kind == LaunchKind.Seed ? sel.Reason : ln.Note));
                GUILayout.Label("The scenario starts with a new game at the launch index. Earlier steps are skipped, including their items, tasks, debt payments and counters.");
            }
            GUILayout.Label("OK Supported   ·   ~ Limited support   ·   X Unsupported");
            _stepScroll = GUILayout.BeginScrollView(_stepScroll, GUILayout.Height(190));
            for (int i = 0; i < _stepLabels.Length; i++)
                if (GUILayout.Button(_stepLabels[i], _devStory == i ? SelectedRow() : RowStyle())) _devStory = i;   // W6A.2: one selectable row per step (no checkboxes)
            GUILayout.EndScrollView();
        }

        void DevJoinSection(GameContext ctx)
        {
            GUILayout.Label("— Join Test Campaign (Second PC) —");
            var a = MenuRules.Join(ctx, _lc.State, _legacy, _isolationAvailable, _lc.TestPrepared);
            if (!a.Enabled) { GUILayout.Label(a.Reason); return; }
            GUILayout.BeginHorizontal();
            GUILayout.Label("Host", GUILayout.Width(40)); _joinHost = GUILayout.TextField(_joinHost ?? "", 253, GUILayout.Width(220));
            GUILayout.Label("Port", GUILayout.Width(36)); _joinPort = Digits(GUILayout.TextField(_joinPort ?? "", 5, GUILayout.Width(60)));
            GUILayout.EndHorizontal();
            if (GUILayout.Button("Join Test Campaign")) StartJoin(JoinKind.Developer);
            GUILayout.Label("The host selects the scenario and test options. Player 2 receives them automatically on joining.");
            GUILayout.Label("Test sessions use a fixed developer key. No code is needed. Regular F8 hosts reject this key.");
        }

        // W9.3.1 (WP4): the host's developer test options (replace the W9.1 economy QA toggle). Host only: chosen before
        // the start, sent to Player 2 with Welcome; locked once the test host is prepared (seeds run once per fresh scenario).
        string _optCash, _optBank;
        void DevOptionsSection()
        {
            var o = DevTestMode.Options;
            bool locked = _lc.TestPrepared || _devHosting;
            GUILayout.Label("— Test Options (Set by Host for Both Players) —");
            GUILayout.Label("Current: " + (o.PresetName ?? "Custom") + " – " + o.GermanText);
            GUI.enabled = !locked;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Default", GUILayout.Width(110))) SetOptions(DevTestOptions.Defaults());
            if (GUILayout.Button("Test Hearts, Money and XP", GUILayout.Width(210))) SetOptions(DevTestOptions.HeartsMoneyXp());
            if (GUILayout.Button("Normal Progression", GUILayout.Width(160))) SetOptions(DevTestOptions.Normal());
            GUILayout.EndHorizontal();
            o = DevTestMode.Options;
            if (_optCash == null) _optCash = AmountText(o.StartCash);
            if (_optBank == null) _optBank = AmountText(o.StartBank);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Starting cash ($):", GUILayout.Width(120));
            string c = Digits(GUILayout.TextField(_optCash, 9, GUILayout.Width(110)));
            GUILayout.Label("Bank balance ($):", GUILayout.Width(150));
            string b = Digits(GUILayout.TextField(_optBank, 9, GUILayout.Width(110)));
            GUILayout.EndHorizontal();
            GUILayout.Label("Leave a field blank to keep the saved amount. Starting amounts apply once per new scenario.");
            if (c != _optCash || b != _optBank)
            {
                _optCash = c; _optBank = b;
                var n = o.Clone(); n.StartCash = ParseAmount(c); n.StartBank = ParseAmount(b);
                SetOptions(n, false);
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Auto-refill cash: " + (o.AutoRefill ? "ON" : "OFF"), GUILayout.Width(260))) { var n = o.Clone(); n.AutoRefill = !o.AutoRefill; SetOptions(n, false); }
            if (GUILayout.Button("Unlock all skills: " + (o.AllSkills ? "ON" : "OFF"), GUILayout.Width(200))) { var n = o.Clone(); n.AllSkills = !o.AllSkills; SetOptions(n, false); }
            GUILayout.EndHorizontal();
            GUI.enabled = true;
            if (locked) GUILayout.Label("Options locked. The test session is ready. Changes apply to the next new scenario.");
        }

        void SetOptions(DevTestOptions n, bool refreshText = true)
        {
            if (n == null || !n.Valid || n.Same(DevTestMode.Options)) return;
            DevTestMode.Options = n;
            if (refreshText) { _optCash = null; _optBank = null; }
            _log.Info("TEST_OPTIONS host selected " + (n.PresetName ?? "custom") + ": " + n.LogText);
        }

        static string AmountText(int v) { return v == DevTestOptions.Keep ? "" : v.ToString(System.Globalization.CultureInfo.InvariantCulture); }
        static int ParseAmount(string s)
        {
            long v;
            if (string.IsNullOrEmpty(s) || !long.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out v)) return DevTestOptions.Keep;
            return DevTestOptions.ClampAmount(v > int.MaxValue ? int.MaxValue : (int)v);
        }

        GUIStyle _row, _rowSel;
        GUIStyle RowStyle() { if (_row == null) { _row = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, wordWrap = false }; _row.hover.textColor = Color.white; _row.normal.textColor = new Color(0.82f, 0.82f, 0.82f); } return _row; }
        GUIStyle SelectedRow() { if (_rowSel == null) { _rowSel = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, wordWrap = false, fontStyle = FontStyle.Bold }; } return _rowSel; }

        // W6A.3: read-only developer status in the world (F10 with the developer menu enabled): host readiness, story check.
        bool _devStatus; string _devCheck, _statusText; float _statusAt;
        void DrawDevStatus()
        {
            if (Context() != GameContext.InWorld) { _devStatus = false; return; }
            float now = Time.realtimeSinceStartup;
            if (_statusText == null || now >= _statusAt)
            {
                _statusAt = now + 0.5f;
                var n = _runner.Node;
                string host = !_lc.IsHostState && !_devHosting ? (n != null ? "Player 2: " + _lc.Status : "No session")
                    : HostLine(false);
                _statusText = "TS2MP Developer Status (" + _settings.DevMenuKey + ")\n" + host
                    + "\nStory: " + (_devCheck ?? (_appliedStory >= 0 ? DevScenario.Label(_appliedStory) + " (checking)" : "–"))
                    + "\nPlayer 2: " + (n != null && n.IsConnected ? "connected" : "disconnected") + (_devError != null ? "\n!! " + _devError : "");
            }
            GUI.Box(new Rect(10, 10, Mathf.Min(760, Screen.width - 20), _devError != null ? 120 : 80), _statusText);
        }

        // W6A.5: F10 host line from the ONE readiness state (the same string the network gate refuses with).
        string HostLine(bool menu)
        {
            string g = _gateNow;
            if (g == null) return menu ? ">>> HOST READY – Player 2 can join via F10 (UDP " + _port + ", no code) <<<" : "HOST READY – Player 2 can join via F10 (UDP " + _port + ", no code)";
            if (JoinGate.Fatal(_scenarioState)) return "JOIN BLOCKED – " + g;
            return "HOST NOT READY – Player 2 will retry automatically.\n" + g;
        }

        // Technical status, rebuilt at most twice per second (no per-frame string building).
        string DevInfo()
        {
            float now = Time.realtimeSinceStartup;
            if (_devInfo != null && now < _devInfoAt) return _devInfo;
            _devInfoAt = now + 0.5f;
            var n = _runner.Node;
            _devInfo = "Mod " + ProtocolInfo.ModVersion + " / Protocol " + ProtocolInfo.ProtocolVersion + "   State: " + _lc.State + (n != null ? " (" + n.Role + " " + n.State + ")" : "")
                + "\nSave protection: " + (SaveGuard.Armed ? "ON" + (SaveGuard.DevHost ? " (test host copy)" : SaveGuard.TestSandbox ? " (test sandbox)" : " (Player 2 sandbox)") : "off") + (SaveGuard.Armed ? "  " + SaveGuard.SandboxDir : "")
                + "\nTest campaign: " + (_runner.TestCampaignActive ? "active" : "off") + (_lc.TestPrepared ? ", prepared" : "") + "   World loaded in this process: " + (_worldLoadedOnce ? "yes" : "no")
                + "\nStory step: " + (_appliedStory >= 0 ? DevScenario.Label(_appliedStory) : "–") + "   Data folder: " + _settings.DataDir;
            return _devInfo;
        }
    }
}
