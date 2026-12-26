// F8 multiplayer menu (Unity IMGUI, drawn only while the player has it open) and the session glue that feeds real game
// state into the Unity-free Lifecycle (src/Shared/MultiplayerLifecycle.cs) and executes its actions.
// W4.2B.3: the window exists ONLY in the original main menu (MainMenuNew). In a loaded world F8 does nothing: no window,
// no player motor / camera / cursor / Rewired change (the former in-world input lock is gone).
//  Host : prepared in the main menu (normal or isolated test campaign). Starts the SessionNode (UDP 0.0.0.0:<port>, new
//         join code) and the sync systems right away - the developer launcher host's proven order: the systems see the
//         save load from the start, no late attach into a running world. The player then loads through the original
//         Continue / New Game. Joins are refused (HostNotReady, retryable) until HostReadiness reports the loaded world
//         ready. Back in the main menu after the world was loaded = the session ends.
//  Join : only in the original main menu. Connect + authenticate; after Welcome the save isolation is installed, armed
//         and verified (SaveGuard.Arm), then the client systems are built and ClientReady is sent; once the host's world
//         snapshot arrived and (W4.2) the host's campaign was written into the sandbox (CampaignBootstrap), the original
//         MainMenu.Continue() loads it - never the client's own solo save. Back in the main menu after playing = the
//         session ends (rejoin with F8). v0.16.1: from the join request until that Continue the main menu shows its ORIGINAL
//         loading state and its buttons take no input (JoinLoadingScreen, MenuRules.JoinLoadingScreen); cancel, timeout or
//         a failed verification restores the menu. The host's prepared menu is never locked.
// The join code is shown only inside this window and never written to a log.
// W6A.1: two windows on this one session controller (one Lifecycle -> never two sessions): F8 = the public multiplayer menu
// (normal Host / Join only, styled: MultiplayerMenu.Ui.cs), F10 = the developer menu (isolated test campaign host / join,
// story-step selector, scenario reset, technical status: MultiplayerMenu.Dev.cs), present only with
// Developer.EnableDeveloperMenu = true. MenuRouting (src/Shared/MultiplayerLifecycle.cs) decides the open panel, the join
// kind check after the host's Welcome and the availability of each action.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TS2MP.Plugin
{
    internal sealed partial class MultiplayerMenu : IDisposable
    {
        const string MenuScene = "MainMenuNew", WorldScene = "MainScene";
        readonly NetRunner _runner; readonly InstanceLog _log; readonly SessionSettings _settings; readonly Harmony _saveHarmony;
        readonly Lifecycle _lc = new Lifecycle();
        readonly bool _legacy;
        bool _isolationAvailable;
        SessionNode _pendingClient;   // client node until it is attached to the runner (ticked here)
        string _hostCode;             // formatted join code of the running host session (memory only)
        int _port;
        string _joinHost = "", _joinPort, _joinCode = "";
        string _hostGateReason = "Host starting";
        string _hint;
        // Developer test hook (not used by players): TS2MP_DEV_AUTOJOIN="host|port|code" in this process's environment
        // performs one Join from the main menu without UI input. Read and cleared at startup; the code is never logged.
        string _devJoin; float _devJoinAt;

        // game context
        bool _menuSceneLoaded, _worldSceneLoaded, _introSceneLoaded;
        float _lastSceneLoad;
        object _gm; float _nextGmProbe;
        Type _gmType, _menuType;
        Func<object, bool> _gmLoaded; Func<object, object> _gmPs;
        FieldInfo _fbppConfig; MethodInfo _fbppExists;

        // windows (main menu only)
        MenuPanel _panel; bool _open { get { return _panel != MenuPanel.None; } } internal bool PanelOpen { get { return _open; } }
        readonly bool _devAllowed; JoinKind _joinKind = JoinKind.Public;
        double _nextIgnoredLog;

        public MultiplayerMenu(NetRunner runner, InstanceLog log, SessionSettings settings, Harmony saveHarmony, bool legacy)
        {
            _runner = runner; _log = log; _settings = settings; _saveHarmony = saveHarmony; _legacy = legacy;
            _lc.Legacy = legacy;
            _port = settings.HostPort; _joinPort = NetConfig.DefaultPort.ToString(); _portText = _port.ToString();
            _devAllowed = MenuRouting.DevMenuAllowed(settings.DevMenuEnabled, legacy);
            ResolveTypes();
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            for (int i = 0; i < SceneManager.sceneCount; i++) Mark(SceneManager.GetSceneAt(i).name, true);
            if (!legacy) _isolationAvailable = SaveGuard.Precheck(saveHarmony, settings.DataDir, log);
            if (!legacy) _loading = new JoinLoadingScreen(log);
            if (!legacy) { InitUpdates(settings); InitWhatsNew(settings); }
            if (!legacy)
            {
                _devJoin = Environment.GetEnvironmentVariable("TS2MP_DEV_AUTOJOIN");
                if (_devJoin != null) { try { Environment.SetEnvironmentVariable("TS2MP_DEV_AUTOJOIN", null); } catch { } log.Info("DEV_AUTOJOIN test hook armed (one join from the main menu)"); }
            }
            // W4.2B.1: the developer launcher's fixed-role host listens from startup. Without this gate a client was accepted
            // in the host's main menu before the host save / Player-2 record were bound (CAMPAIGN snapshot NOT sent, the
            // client waited forever). Same readiness rules as the F8 host; the client keeps retrying (HostNotReady).
            var n = runner.Node;
            if (legacy && n != null && n.Role == Role.Host) { n.HostGate = ReadHostGate; _legacyHostGate = true; log.Info("MENU launcher host: joins wait until the host is gameplay-ready (" + _hostGateReason + ")"); }
            log.Info("MENU ready key=" + settings.MenuKey + (legacy ? " (launcher mode: status only)" : " isolationAvailable=" + _isolationAvailable)
                + "; developer menu " + (_devAllowed ? "ENABLED key=" + settings.DevMenuKey + " (Developer.EnableDeveloperMenu)" : "off"));
        }
        bool _legacyHostGate; float _nextGate;
        JoinLoadingScreen _loading;   // v0.16.1 (F8 mode only)
        bool _worldLoadedOnce, _mismatchChecked;   // W4.2B.2 multiplayer test campaign (prepared flag: _lc.TestPrepared, W4.2C.A)

        void LegacyHostGate() { if (_legacyHostGate) { RefreshHostGate(Context()); UpdateGate(); } }

        // PollEvents runs on the main thread. Never admit a peer using a cached pre-transition sample.
        string ReadHostGate()
        {
            _nextGate = 0;
            RefreshHostGate(Context());
            UpdateGate();
            return _gateNow;
        }

        // The menu and host notices also sample this gate at 4 Hz between join attempts.
        void RefreshHostGate(GameContext ctx)
        {
            if (Time.realtimeSinceStartup < _nextGate) return;
            _nextGate = Time.realtimeSinceStartup + 0.25f;
            _hostGateReason = HostReadiness.Check(Facts(ctx));
        }

        // W6A.5: the ONE readiness state (JoinGate) = world readiness + developer scenario state. The network gate (HostGate /
        // HostGateFatal), HOST_READINESS log, lifecycle status, F8 chip and F10 status all read _gateNow; it changes reference
        // only on a real transition (logged once). Before: the log / F10 read the world gate alone ("Player 2 may join") while
        // the network also applied the scenario gate and refused every join.
        string _gateNow = "Host starting";
        void UpdateGate()
        {
            string g = JoinGate.Reason(_hostGateReason, _scenarioState, _scenarioDetail);
            if (string.Equals(g, _gateNow)) return;
            _gateNow = g;
            _log.Info("HOST_READINESS " + JoinGate.LogLine(g, JoinGate.Fatal(_scenarioState)));
        }

        void ResolveTypes()
        {
            _gmType = AccessTools.TypeByName("GameManager"); _menuType = AccessTools.TypeByName("MainMenu");
            _gmLoaded = Fast.Getter<bool>(_gmType, "loadedMap"); _gmPs = Fast.Getter<object>(_gmType, "PS");
            var fbpp = AccessTools.TypeByName("FBPP"); _fbppConfig = fbpp != null ? AccessTools.Field(fbpp, "_config") : null; _fbppExists = fbpp != null ? AccessTools.Method(fbpp, "DoesSaveFileExist") : null;
        }

        // ---------------------------------------------------------------- game context
        void Mark(string name, bool loaded)
        {
            if (name == MenuScene) { _menuSceneLoaded = loaded; _menuHint = loaded && !_legacy; }
            else if (name == Regions.ExpectedScene(HostReadiness.IntroRegion)) _introSceneLoaded = loaded;
            else if (name == WorldScene) { _worldSceneLoaded = loaded; _gm = null; _nextGmProbe = 0; if (loaded) _worldLoadedOnce = true; }
        }

        void OnSceneLoaded(Scene s, LoadSceneMode mode)
        {
            if (mode == LoadSceneMode.Single) { _menuSceneLoaded = _worldSceneLoaded = _introSceneLoaded = false; _gm = null; }
            Mark(s.name, true);
            SceneChanged();
            if (_open && mode == LoadSceneMode.Single) CloseMenu("scene change");   // e.g. the original Continue started loading
        }

        void OnSceneUnloaded(Scene s) { Mark(s.name, false); SceneChanged(); }

        void SceneChanged()
        {
            _lastSceneLoad = Time.realtimeSinceStartup;
            _nextGate = 0;
            _notice = HostNotice.None;
        }

        GameContext Context()
        {
            if (_menuSceneLoaded && !_worldSceneLoaded) return GameContext.MainMenu;
            if (!_worldSceneLoaded || _gmType == null) return GameContext.Loading;
            if (_gm == null || (_gm is UnityEngine.Object && !(UnityEngine.Object)_gm))
            {
                _gm = null;
                if (Time.realtimeSinceStartup < _nextGmProbe) return GameContext.Loading;
                _nextGmProbe = Time.realtimeSinceStartup + 0.5f;   // at most twice per second, only while loading
                _gm = UnityEngine.Object.FindObjectOfType(_gmType);
                if (_gm == null) return GameContext.Loading;
            }
            return _gmLoaded != null && _gmPs != null && _gmLoaded(_gm) && Alive(_gmPs(_gm)) ? GameContext.InWorld : GameContext.Loading;
        }

        static bool Alive(object o) { var u = o as UnityEngine.Object; return u != null && u; }

        HostFacts Facts(GameContext ctx)
        {
            var f = new HostFacts { Context = ctx, SecondsSinceSceneLoad = Time.realtimeSinceStartup - _lastSceneLoad };
            if (ctx == GameContext.InWorld) { f.LoadedMap = true; f.PlayerPresent = true; }
            int profile = PlayerPrefs.GetInt("Profile", 0);
            f.ProfileValid = profile >= 0 && profile <= 4 && _fbppConfig != null && _fbppConfig.GetValue(null) != null;
            var w = _runner.World; var p2 = _runner.P2; var v = _runner.Vehicles;
            f.SystemsReady = LoadGate.Ready && w != null && p2 != null && p2.Ready;
            f.RegionKnown = w != null && w.RegionKnown && ReferenceEquals(w.GameManagerObject, _gm);
            f.PersistenceReady = p2 != null && p2.HostBookReady;
            f.VehiclesPending = v != null && !v.HostFleetReady;   // W4.2B.3: the host's cars are bound and their holders assigned
            if (ctx == GameContext.InWorld && f.SystemsReady && f.RegionKnown)
            {
                var story = StorySync.Instance;
                int live; string key; bool free;
                if (story == null || !story.Ready || !story.TryCurrent(out live, out key, out free)) live = -1;
                f.SetStory(_introSceneLoaded ? HostReadiness.IntroRegion : w.LocalRegion, StorySync.HostCommittedIndex, live);
            }
            return f;
        }

        // ---------------------------------------------------------------- per frame
        public void Update()
        {
            if (Input.GetKeyDown(_settings.MenuKey)) Hotkey(MenuPanel.Public);
            else if (_devAllowed && Input.GetKeyDown(_settings.DevMenuKey)) Hotkey(MenuPanel.Developer);
            if (_open && !MenuRules.MenuOpens(Context())) CloseMenu("left the main menu");
            SyncInputBlock();

            double now = Time.realtimeSinceStartup;
            if (_legacy) { LegacyHostGate(); return; }
            WhatsNewTick(); UpdateTick();
            if (_pendingClient != null) _pendingClient.Tick();
            if (_devJoin != null && !_lc.Busy() && Context() == GameContext.MainMenu)
            {
                if (_devJoinAt == 0) _devJoinAt = Time.realtimeSinceStartup + 5f;
                else if (Time.realtimeSinceStartup >= _devJoinAt)
                {
                    var parts = _devJoin.Split('|'); _devJoin = null;
                    if (parts.Length == 3)
                    {
                        _log.Info("DEV_AUTOJOIN joining " + parts[0] + ":" + parts[1]);
                        _joinHost = parts[0]; _joinPort = parts[1]; _joinCode = parts[2];
                        StartJoin(JoinKind.Any);
                    }
                    else _log.Warn("DEV_AUTOJOIN malformed (expected host|port|code)");
                }
            }
            if (!_lc.Busy()) { SyncLoading(); return; }
            var ctx = Context();
            if (_lc.IsHostState || (_lc.State == MpState.Connected && _hostCode != null)) HostFrame(ctx, now);
            else ClientFrame(ctx, now);
            SyncLoading();
        }

        // v0.16.1: original loading presentation + menu input lock while Player 2 joins (MenuRules.JoinLoadingScreen).
        void SyncLoading()
        {
            if (_loading == null) return;
            var s = _lc.State;   // cheap state test first: no context probe unless Player 2 is joining
            bool joining = _hostCode == null && (s == MpState.ClientConnecting || s == MpState.ClientPreparing || s == MpState.ClientSynchronizing);
            bool show = joining && MenuRules.JoinLoadingScreen(s, Context(), _lc.ContinueIssued);
            if (show && !_loading.Shown) ReleaseInputBlock();   // the loading screen records + owns the EventSystem state from here
            if (show || _loading.Shown)
            {
                _loading.Sync(show);
                // Hand input back to the open F8/F10 panel without a frame of clicks reaching the original menu.
                if (!show && _open) SyncInputBlock();
            }
        }

        void HostFrame(GameContext ctx, double now)
        {
            var node = _runner.Node;
            if (node == null) { _lc.Fail("Host session not found.", now); _hostCode = null; return; }
            bool entered = _lc.HostWorldEntered;
            RefreshHostGate(ctx);
            if (_devHosting) DevHostTick(ctx);   // W6A.3: verify the loaded story index once, report "host ready"
            UpdateGate();                         // W6A.5: world + scenario -> one readiness state
            if (_lc.HostTick(ctx, _gateNow, node.IsConnected, now)) { StopSession("host returned to the main menu"); return; }
            if (_hostNotices != null) UpdateHostNotice(ctx, node.IsConnected);
            if (!entered && _lc.HostWorldEntered) _log.Info("HOST world loading started: the multiplayer systems were attached in the main menu; joins open once HOST_READINESS reports ready");
        }

        void ClientFrame(GameContext ctx, double now)
        {
            var node = _pendingClient ?? _runner.Node;
            if (node == null) { _lc.Fail("Client session not found.", now); return; }
            // W4.2B.2: a re-join in an already isolated process skips the preparation - the campaign type must still match.
            if (_pendingClient == null && !_mismatchChecked && (node.State == ConnState.Connected || node.State == ConnState.Preparing))
            {
                _mismatchChecked = true;
                string kindErr = MenuRouting.JoinMismatch(_joinKind, node.HostTestCampaign);
                if (kindErr != null)
                {
                    _log.Error("JOIN refused: host test campaign=" + node.HostTestCampaign + ", join started from the " + _joinKind + " menu");
                    _lc.Fail(kindErr, now); EndClient("campaign kind mismatch"); return;
                }
                if (SaveGuard.Armed && (SaveGuard.DevHost || SaveGuard.TestSandbox != node.HostTestCampaign))
                {
                    _log.Error("JOIN refused: host test campaign=" + node.HostTestCampaign + " but this process is isolated for " + (SaveGuard.TestSandbox ? "the test campaign" : "a normal campaign"));
                    _lc.Fail("Restart the game to switch campaign types.", now);
                    EndClient("campaign type mismatch");
                    return;
                }
            }
            var w = _runner.World;
            var cb = _runner.Campaign;   // W4.2: the host's campaign must be written into the sandbox before the original Continue
            var action = _lc.ClientTick(ctx, node.State, node.LastReject, node.FatalReason, node.HostWaitReason, w != null && w.Synced && cb != null && cb.Applied, node.LastFailure, now);
            switch (action)
            {
                case ClientAction.ArmIsolation: Prepare(node, ctx, now); break;
                case ClientAction.ContinueGame: if (!ContinueOriginal()) { _lc.Fail(_hint ?? "Couldn't load the game. Check the log.", now); EndClient("continue failed"); } break;
                case ClientAction.Abort: node.AbortPreparation("aborted"); EndClient("aborted: " + _lc.Error); break;
                case ClientAction.GiveUp:
                    // W7.2.1: one summary line that separates "no reply at all" from rejections / handshake problems
                    _log.Warn("JOIN_GAVE_UP (" + _joinKind + " join) -> " + node.ConnectAddress + ":" + node.Port + ": " + _lc.Error + " | failure=" + node.LastFailure + " attempts=" + node.ConnectAttempts + " noResponse=" + node.NoResponseCount + " transportConnects=" + node.TransportConnects + (node.LastReject.HasValue ? " lastReject=" + node.LastReject.Value : "") + " protocol=" + ProtocolInfo.ProtocolVersion + " mod=" + ProtocolInfo.ModVersion);
                    if (_lc.WaitingForPrologue)
                    {
                        _hint = null;
                        _tab = 1;
                        var panel = _joinKind == JoinKind.Developer ? MenuPanel.Developer : MenuPanel.Public;
                        if (_panel != panel) OpenPanel(panel);
                    }
                    else if (_joinKind == JoinKind.Developer && node.LastReject == RejectCode.AuthFailed) { _hint = MenuRouting.DevAuthFailedText; _log.Warn("JOIN developer test join refused by the host (AuthFailed): no developer test host at that address"); }
                    else if (_joinKind == JoinKind.Developer) _hint = MenuRouting.DevHostUnreachableText;
                    // W9.3.5: no reply at all -> the likely cause for this destination; a reachable host is never reported as a code problem
                    if (node.LastFailure == ConnectFailure.NoResponse && node.TransportConnects == 0)
                    {
                        string why = Endpoints.NoResponseHint(node.ConnectAddress, node.Port, _joinPortLocal, _joinOwnAddress);
                        if (_joinKind != JoinKind.Developer) _hint = why;
                        _log.Warn("JOIN_DIAGNOSIS no UDP reply from " + node.ConnectAddress + ":" + node.Port + " (" + Endpoints.ClassName(Endpoints.Classify(node.ConnectAddress)) + "): " + why);
                    }
                    if (_lastCode != null && node.LastReject != RejectCode.AuthFailed) _joinCode = JoinAuth.Format(_lastCode);
                    _lastCode = null;
                    EndClient("connection ended: " + _lc.Error); break;
                case ClientAction.EndSession: StopSession("player 2 returned to the main menu"); break;
            }
            if (_lc.State != _lastClientState)
            {
                // W9.3.5: one line per join stage (transport / authentication / save isolation / campaign loaded)
                _log.Info("JOIN_STAGE " + _lastClientState + " -> " + _lc.State + ": " + (_lc.State == MpState.Error ? _lc.Error : _lc.Status));
                _lastClientState = _lc.State;
                if (_lc.State == MpState.Connected) _lastCode = null;
            }
            if (_joinKind == JoinKind.Developer && _lc.State == MpState.Connected) DevClientTick(ctx);   // W6A.4
        }

        // Authenticated + welcomed by a gameplay-ready host, still in the main menu: arm the isolation BEFORE anything
        // client-side touches persistence or loads a scene, then build the client systems and confirm.
        void Prepare(SessionNode node, GameContext ctx, double now)
        {
            if (ctx != GameContext.MainMenu) { node.AbortPreparation("left the main menu"); _lc.Fail("You left the main menu.", now); EndClient("left main menu"); return; }
            string why;
            bool wasArmed = SaveGuard.Armed;
            // W4.2B.2: a test-campaign host -> test sandbox + test records; a normal host -> the normal sandbox. Fixed per process.
            bool test = node.HostTestCampaign;
            string kindErr = MenuRouting.JoinMismatch(_joinKind, test);   // W6A.1: F8 never joins a test campaign, F10 only test campaigns
            if (kindErr != null)
            {
                _log.Error("JOIN refused: host test campaign=" + test + ", join started from the " + _joinKind + " menu");
                node.AbortPreparation("campaign kind differs from the menu");
                _lc.Fail(kindErr, now); EndClient("campaign kind mismatch");
                return;
            }
            string dataDir = test ? SaveIsolation.TestCampaignDataDir(_settings.DataDir) : _settings.DataDir;
            if (!SaveGuard.SelectClientSandbox(dataDir, test, out why))
            {
                _log.Error("JOIN refused: " + why);
                node.AbortPreparation("campaign type differs from this process");
                _lc.Fail(test ? "The host is running a test campaign. Restart the game and join again." : "You've already played a test campaign. Restart the game.", now);
                EndClient("campaign type mismatch");
                return;
            }
            if (!SaveGuard.Arm(out why))
            {
                _log.Error("JOIN save isolation could not be verified: " + why);
                node.AbortPreparation("save isolation not verified");
                _lc.IsolationFailed(why, now);
                EndClient("isolation failed");
                if (SaveGuard.Armed || wasArmed) _runner.RequestQuit("SAVE_GUARD_FAILED after arming: quitting to protect the real saves (fail closed).");
                return;
            }
            _lc.IsolationArmed(now);
            if (test) { try { Directory.CreateDirectory(dataDir); } catch { } DevTestMode.HostOptions = node.HostTestOptions; _runner.EnableTestCampaign(dataDir, "Player 2"); _log.Info("TEST_OPTIONS from the host: " + (node.HostTestOptions != null ? node.HostTestOptions.LogText + " (host-authoritative; Player 2 applies no grant of its own)" : "none sent (older host): Player 2 applies no grant of its own")); }
            _log.Info("JOIN save isolation armed and verified; building client systems" + (test ? " (multiplayer test campaign)" : ""));
            _pendingClient = null;
            if (!_runner.AttachSession(node))
            {
                node.AbortPreparation("client systems failed");
                _lc.Fail("Multiplayer failed to start. Check the log.", now);
                EndClient("systems failed");
                return;
            }
            node.ConfirmReady();
            _lc.SystemsConfirmed(now);
        }

        // v0.16.1: false = the original load could not be started; the caller ends the join (the main menu is restored - the
        // player never has to click Continue behind the loading screen, and Continue stays gated by CampaignBootstrap).
        bool ContinueOriginal()
        {
            bool hasSave = false;
            try { hasSave = _fbppExists != null && (bool)_fbppExists.Invoke(null, null); } catch { }
            if (!hasSave)
            {
                _hint = "Couldn't apply the host's world data. Check the log.";
                _log.Error("JOIN no sandbox save after the host campaign was written: not continuing (Player 2 never starts a world of its own)");
                return false;
            }
            var mm = _menuType != null ? UnityEngine.Object.FindObjectOfType(_menuType) : null;   // once
            var cont = _menuType != null ? AccessTools.Method(_menuType, "Continue") : null;
            if (mm == null || cont == null) { _hint = "Couldn't find the game's main menu. Check the log."; _log.Error("JOIN MainMenu.Continue not found: join ended"); return false; }
            CloseMenu("continue");
            if (_loading != null) _loading.HandOff();
            _log.Info("JOIN host world synchronized: loading the save through the original MainMenu.Continue()");
            try { cont.Invoke(mm, null); return true; }
            catch (Exception ex) { _log.Error("JOIN MainMenu.Continue failed", ex); _hint = "Couldn't load the game. Check the log."; return false; }
        }

        void EndClient(string why)
        {
            if (_pendingClient != null) { _pendingClient.Dispose(); _pendingClient = null; }
            else _runner.DetachSession(why);
        }

        void StopSession(string why)
        {
            _hostNotices = null; _notice = HostNotice.None; _lastCode = null;
            _lc.BeginStop(Time.realtimeSinceStartup);
            if (_pendingClient != null) { _pendingClient.Dispose(); _pendingClient = null; }
            _runner.DetachSession(why);
            _hostCode = null; _hint = null; _devHosting = false; ClearScenario(); _p2CheckState = 0;
            _lc.Stopped(Time.realtimeSinceStartup);
        }

        // W4.2C.A: "Hosten abbrechen" in the main menu. Root cause of the vanished Join option: the session itself was ended
        // (listening socket closed, systems disposed, state Offline), but the test-campaign preparation of "Testkampagne
        // hosten" (test save copy armed, test records, prepared flag) stayed, and MenuRules.Join refuses a test-host process.
        // Now the cancel releases it again while no world was ever loaded in this process.
        void CancelHost(string why)
        {
            StopSession(why);
            ReleaseTestIfDue("prepared host cancelled");
            _log.Info("HOST cancelled in the main menu: state " + _lc.State + ", test campaign " + (_lc.TestPrepared ? "still prepared" : "not prepared") + ", save isolation " + (SaveGuard.Armed ? "ARMED" : "off"));
        }

        void ReleaseTestIfDue(string why)
        {
            if (!_lc.TestReleaseDue(_worldLoadedOnce)) return;
            string err;
            if (!SaveGuard.ReleaseTestHostSave(out err))
            {
                _log.Error("TEST_CAMPAIGN not released (" + why + "): " + err + " - the test campaign stays active in this process");
                _hint = "The test campaign is still active. Restart the game before joining or playing solo.";
                if (SaveGuard.ReArmFailed) _runner.RequestQuit("SAVE_GUARD_FAILED re-arming the test campaign after a failed release: quitting to protect the real saves (fail closed).");
                return;
            }
            _runner.DisableTestCampaign(why);
            _lc.TestCampaignReleased();
            RefreshContinueText();
            _log.Info("TEST_CAMPAIGN released (" + why + "): main menu back to the offline state (Join, Host and Test Host available); test copy kept");
        }

        // ---------------------------------------------------------------- actions
        // W4.2B.3: main menu only (MenuRules.Host / Lifecycle.RequestHost refuse any other context). test = prepare the
        // isolated multiplayer test campaign first: its save redirect and test records must exist before the systems are built.
        void StartHost(bool test)
        {
            double now = Time.realtimeSinceStartup;
            var ctx = Context();
            var a = test ? MenuRules.Host(ctx, _lc.State, _legacy, _lc.ClientModeSticky) : MenuRouting.PublicHost(ctx, _lc.State, _legacy, _lc.ClientModeSticky, TestActive);
            if (!a.Enabled) { _hint = a.Reason; return; }
            if (test && !_devAllowed) { _hint = "The developer menu is disabled."; return; }   // never reachable from F8
            int port;
            if (!NetConfig.TryParsePort(_portText, out port)) { _hint = "Enter a port from 1024 to 65535."; return; }
            _port = port;
            // W6A.3: plan -> isolated sandbox armed + verified -> seed source checked; any failure is a visible F10 error and the
            // sandbox is released (no test campaign is active then). The listener starts only after this succeeded.
            DevPlan plan = null;
            if (test && !DevPrepare(out plan)) return;
            string deny = _lc.RequestHost(ctx, _port, now);
            if (deny != null) { _hint = deny; if (test) DevError(deny); ReleaseTestIfDue("host request refused"); return; }
            string code = JoinAuth.NewCode();
            var node = new SessionNode(Role.Host, RandomHex(6), RandomHex(4), Application.version, _port, _log);
            node.BindAddress = "0.0.0.0";
            if (test) node.JoinKey = MenuRouting.SessionKey(true, null);   // W6A.2: developer key, no code (F10 Test Join)
            else node.JoinKey = JoinAuth.DeriveKey(code);
            node.HostGate = ReadHostGate;
            node.HostGateFatal = () => JoinGate.Fatal(_scenarioState);         // invalid story test: permanent refusal, client stops
            node.TestCampaign = _lc.TestPrepared && SaveGuard.DevHost && _runner.TestCampaignActive;   // W4.2B.2: told to Player 2 in Welcome
            node.TestOptions = node.TestCampaign ? DevTestMode.Options.Clone() : null;   // W9.3.1: the host decides the developer test options
            _hostGateReason = "Host starting"; _gateNow = _hostGateReason;
            if (!node.Start())
            {
                node.Dispose();
                _lc.HostStarted(false, "UDP port " + _port + " is in use or blocked. Choose another port.", now);
                if (test) DevError("UDP port " + _port + " is in use or blocked. Choose another port.");
                ReleaseTestIfDue("host start failed");
                return;
            }
            if (!_runner.AttachSession(node))
            {
                _runner.DetachSession("host systems failed");
                _lc.HostStarted(false, "Multiplayer failed to start. Check the log.", now);
                if (test) DevError("Multiplayer failed to start. Check the log.");
                ReleaseTestIfDue("host systems failed");
                return;
            }
            _hostCode = test ? DevHostLabel : JoinAuth.Format(code); _devHosting = test;
            _hint = null;
            _nextGate = 0;
            _lc.HostStarted(true, null, now);
            _hostNotices = test ? null : new HostNotices();
            _log.Info("HOST prepared in the main menu: UDP 0.0.0.0:" + _port + " listening, session systems attached before the save loads (join code shown in the menu only)"
                + (node.TestCampaign ? " - MULTIPLAYER TEST CAMPAIGN" : "") + "; joins wait for the loaded world (HOST_READINESS)");
            if (test) DevAutoLoad(plan);   // W6A.3: the original load starts by itself (no click in the original menu)
            else ScanHostEndpoints();
        }

        // ---------------------------------------------------------------- W9.3.5 endpoints + join diagnostics
        // The mod never guesses a public address (a web lookup would report a VPN exit such as Cloudflare WARP): it lists
        // this PC's real addresses, names VPN adapters, and lets the host enter the router address / DNS name by hand.
        List<EndpointCandidate> _endpoints = new List<EndpointCandidate>(); List<string> _vpns = new List<string>();
        string _inviteText = "";
        string _lastCode; bool _joinPortLocal, _joinOwnAddress; MpState _lastClientState = MpState.Offline;

        void ScanHostEndpoints()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var adapters = Endpoints.Scan();
            _endpoints = Endpoints.Candidates(adapters); _vpns = Endpoints.VpnAdapters(adapters);
            sw.Stop();
            _inviteText = _settings.InviteAddress != null ? (_settings.InviteAddress.Value ?? "").Trim() : "";
            var inv = Endpoints.Invite(_endpoints, _inviteText);
            var list = new System.Text.StringBuilder();
            foreach (var c in _endpoints) list.Append(list.Length > 0 ? ", " : "").Append(c.Scope).Append(' ').Append(c.Address).Append(" (").Append(c.Adapter).Append(')');
            _log.Info("HOST_ENDPOINTS listening=UDP 0.0.0.0:" + _port + " candidates=[" + list + "] invite=" + inv.Address + ":" + _port + " (" + inv.Scope + ", " + Endpoints.ClassName(Endpoints.Classify(inv.Address)) + ")"
                + " adapters=" + adapters.Count + " scan=" + sw.Elapsed.TotalMilliseconds.ToString("0.0") + "ms");
            if (_vpns.Count > 0)
                _log.Warn("HOST_VPN_ACTIVE " + string.Join(", ", _vpns.ToArray()) + ": a 'what is my IP' page now shows the VPN exit address - Player 2 cannot reach this PC there."
                    + " Internet joins also need the VPN off (replies would leave through the tunnel); same-PC and LAN joins are normally unaffected.");
            if (Endpoints.Classify(inv.Address) == AddressClass.Cloudflare) _log.Warn("HOST_INVITE_SUSPECT " + inv.Address + " is a Cloudflare address (VPN exit / proxy), not this PC");
        }

        EndpointCandidate InviteEndpoint { get { return Endpoints.Invite(_endpoints, _inviteText); } }

        void JoinDiagnostics(JoinRequest req)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var adapters = Endpoints.Scan();
            _joinPortLocal = Endpoints.PortInUseLocally(req.Port);
            _joinOwnAddress = Endpoints.IsOwnAddress(req.Host, adapters);
            var vpn = Endpoints.VpnAdapters(adapters);
            sw.Stop();
            _log.Info("CONNECT_TARGET " + req.Host + ":" + req.Port + " class=" + Endpoints.ClassName(Endpoints.Classify(req.Host)) + " ownAddress=" + _joinOwnAddress
                + " udpPortInUseOnThisPc=" + _joinPortLocal + (vpn.Count > 0 ? " vpnAdapters=[" + string.Join(", ", vpn.ToArray()) + "]" : "") + " check=" + sw.Elapsed.TotalMilliseconds.ToString("0.0") + "ms");
            string warn = Endpoints.DestinationWarning(req.Host, req.Port, _joinPortLocal);
            if (warn != null) _log.Warn("CONNECT_TARGET_SUSPECT " + warn);
        }

        void StartJoin(JoinKind kind)
        {
            double now = Time.realtimeSinceStartup;
            JoinRequest req;
            if (_lc.TestPrepared) { _hint = MenuRules.TestHostJoinText; return; }
            if (kind == JoinKind.Public && TestActive) { _hint = MenuRouting.DevActiveText; return; }
            if (kind == JoinKind.Developer && !_devAllowed) { _hint = "The developer menu is disabled."; return; }
            _joinKind = kind;
            string deny = kind == JoinKind.Developer ? _lc.RequestDevJoin(Context(), _isolationAvailable, _joinHost, _joinPort, out req, now)
                : _lc.RequestJoin(Context(), _isolationAvailable, _joinHost, _joinPort, _joinCode, out req, now);
            if (deny != null) { _hint = deny; return; }
            var node = new SessionNode(Role.Client, "join", RandomHex(4), Application.version, req.Port, _log);
            node.ConnectAddress = req.Host;
            node.JoinKey = kind == JoinKind.Developer ? MenuRouting.SessionKey(true, null) : JoinAuth.DeriveKey(req.Code);
            node.AutoReady = SaveGuard.Armed;   // already isolated earlier in this process: no new preparation needed
            _mismatchChecked = false;
            JoinDiagnostics(req);   // W9.3.5: destination class, same-PC host, VPN adapters (log only, never changes the target)
            if (!node.Start()) { node.Dispose(); _lc.Fail("Couldn't start the network connection.", now); return; }
            _lastCode = req.Code;   // W9.3.5: put back into the field after a failure that was not a wrong code
            _lastClientState = MpState.ClientConnecting;
            _joinCode = "";   // the code is not kept in the field after use
            _hint = null;
            if (node.AutoReady)
            {
                // Isolation already active: attach the systems now so they see the connection from the start.
                if (!_runner.AttachSession(node)) { _runner.DetachSession("client systems failed"); _lc.Fail("Multiplayer failed to start.", now); return; }
                _lc.IsolationArmed(now);
            }
            else _pendingClient = node;
            _log.Info("JOIN started from the " + (kind == JoinKind.Developer ? "developer" : kind == JoinKind.Public ? "F8" : "DEV_AUTOJOIN") + " menu -> " + req.Host + ":" + req.Port + (node.AutoReady ? " (isolation already armed)" : ""));
        }

        // W6A.1: a process that prepared / played the isolated test campaign never offers the normal F8 Host / Join.
        bool TestActive { get { return _lc.TestPrepared || _runner.TestCampaignActive || (SaveGuard.Armed && SaveGuard.DevHost); } }

        static string RandomHex(int bytes)
        {
            var b = new byte[bytes];
            using (var r = System.Security.Cryptography.RandomNumberGenerator.Create()) r.GetBytes(b);
            return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
        }

        public void Dispose()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            if (_open) CloseMenu("shutdown");
            ReleaseInputBlock();
            DisposeUi();
            if (_loading != null && _loading.Shown) _loading.Sync(false);
            if (_pendingClient != null) { _pendingClient.Dispose(); _pendingClient = null; }
        }
    }
}
