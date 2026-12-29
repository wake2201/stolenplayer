// BepInEx 5 plugin entry.
// N1.2: a normally started game (Steam) runs in F8 mode: no patch and no network until the player opens the F8 menu in the
// main menu and prepares a host (W4.2B.3: before the save loads) or joins; see MultiplayerMenu.cs. The developer launcher
// (-ts2mp-role argument) keeps the fixed-role mode used for local two-instance tests.
using System;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    [BepInPlugin(Guid, "TS2 Multiplayer", ReleaseVersion.Numeric)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.ts2mp.multiplayer";
        internal static ManualLogSource Log;

        void Awake()
        {
            Log = Logger;
            LaunchArgs args;
            string parseError;
            // N1: in launcher mode the join code arrives in this process's environment only (never on the command line).
            // Take it and remove it immediately so no child process inherits it; only the derived HMAC key stays in memory.
            string joinCodeRaw = Environment.GetEnvironmentVariable(JoinAuth.EnvVar);
            if (joinCodeRaw != null) { try { Environment.SetEnvironmentVariable(JoinAuth.EnvVar, null); } catch { } }
            bool legacy = LaunchArgs.TryParse(Environment.GetCommandLineArgs(), out args, out parseError);

            // Read-only per-machine tuning (BepInEx/config/com.ts2mp.multiplayer.cfg, created with defaults on first run).
            var settings = new SessionSettings();
            settings.Sync = new SyncSettings
            {
                SendRateHz = Mathf.Clamp(Config.Bind("Sync", "SendRateHz", 20, "Movement snapshots per second (10-30).").Value, 10, 30),
                InterpolationDelayMs = Mathf.Clamp(Config.Bind("Sync", "InterpolationDelayMs", 100, "Remote rendering delay used for interpolation (50-300 ms).").Value, 50, 300),
                YawOffset = Config.Bind("Avatar", "YawOffsetDegrees", 0f, "Rotation correction if the remote model faces the wrong way.").Value,
                ShowNameTag = Config.Bind("Avatar", "ShowNameTag", true, "Show a label above the remote player (diagnostics; only with Debug.ShowOverlay = true).").Value
            };
            settings.World = new WorldSettings
            {
                ClockRefreshSeconds = Mathf.Clamp(Config.Bind("World", "ClockRefreshSeconds", 10f, "Max seconds between region clock re-anchors while the clock runs normally (5-60). Changes are sent immediately.").Value, 5f, 60f),
                IdentityCensus = Config.Bind("World", "IdentityCensus", true, "M5 W1: once per scene load, record stable ids of world objects (diagnostic log WORLD_CENSUS; no gameplay effect). Off only for performance comparison.").Value,
                CensusExport = Config.Bind("World", "CensusExport", false, "Diagnostics: write every census identity (id, kind, category, hierarchy path) to census-*.tsv in the instance log folder.").Value,
                KeyMirror = Config.Bind("World", "KeyMirror", true, "M5 W2: the host's world keys (loot respawn days, daily events, hot item, day count) are mirrored to the client. Must be the same on both instances; off only for performance comparison.").Value,
                SharedLoot = Config.Bind("World", "SharedLoot", true, "M5 W4.1: pre-placed world loot (Madison Street subset) is host-authoritative and shared. Must be the same on both instances; needs World.IdentityCensus.").Value,
                SharedDoors = Config.Bind("World", "SharedDoors", true, "W4.2B / W4.2C: doors, furniture (drawers, cupboards, fridges, cabinets), locks (lockpicking) and windows in Madison Street, Hillville and the hideout are host-authoritative and shared. Must be the same on both instances; needs World.IdentityCensus.").Value
            };
            KeyCode travelKey, menuKey;
            var keyName = Config.Bind("Vehicles", "TravelMenuKey", "F7", "Opens the original travel menu on foot in the hideout / Auto Shop when you have no car there (another player simulates it or it is parked elsewhere).").Value;
            try { travelKey = (KeyCode)Enum.Parse(typeof(KeyCode), keyName, true); } catch { travelKey = KeyCode.F7; }
            var seatAdjust = Config.Bind("Vehicles", "DriverSeatAdjust", "", "Manual correction of the remote driver's seat in car-local metres, format carNr:dx,dy,dz;... (0 = Ranger, 1 = Shadowhawk), each value within +-0.5. Empty = automatic anchor from the car's own seat transforms.").Value;
            var passengerAdjust = Config.Bind("Vehicles", "PassengerSeatAdjust", "", "Manual correction of YOUR first-person passenger seat (player root, car-local metres), format carNr:dx,dy,dz;... (0 = Ranger, 1 = Shadowhawk, 224..231 = stealable cars), each within +-0.5. Empty = derived from the car's original companion seat (associateSitPos).").Value;
            settings.Vehicles = new VehicleSettings { TravelMenuKey = travelKey, DriverSeatAdjust = seatAdjust ?? "", PassengerSeatAdjust = passengerAdjust ?? "", InteractDebug = Config.Bind("Vehicles", "InteractDebug", false, "Diagnostics: on each E press near another player's car (max 1/s) log what the original interaction ray hits.").Value,
                GroundDiagnostics = Config.Bind("Vehicles", "GroundDiagnostics", true, "Diagnostics (W4.2B.3 QA): VEHICLE_GROUND lines in plugin.log comparing body clearance and wheel contact of a driven car on the driving and the observing PC (max 1 line per car per 5 s while it moves, 240 per session).").Value };
            var menuKeyName = Config.Bind("Network", "MenuKey", "F8", "Opens / closes the multiplayer menu in the main menu (prepare Host before loading the save, or Join). Does nothing in a loaded world.").Value;
            try { menuKey = (KeyCode)Enum.Parse(typeof(KeyCode), menuKeyName, true); } catch { menuKey = KeyCode.F8; }
            settings.MenuKey = menuKey;
            // W9.3.5: manual invitation address (router public IPv4 / DNS name); empty = this PC's LAN address. Set from the F8 host panel.
            settings.InviteAddress = Config.Bind("Network", "InviteAddress", "", "F8 host: address written into the invitation for Player 2 (your router's public IPv4 or a DNS name for internet play). Empty = this PC's LAN address. Never the address of a VPN such as Cloudflare WARP.");
            // W6A.1: developer menu (isolated test campaign, story-step selector). Off by default; release packages ship no
            // config, so players never see it unless they switch it on here explicitly.
            settings.DevMenuEnabled = Config.Bind("Developer", "EnableDeveloperMenu", false, "Developers / testers only: enables the developer menu in the main menu (isolated multiplayer test campaign on a COPY of the save, story-step selector, scenario reset). Off for normal play.").Value;
            KeyCode devKey;
            try { devKey = (KeyCode)Enum.Parse(typeof(KeyCode), Config.Bind("Developer", "DeveloperMenuKey", "F10", "Opens / closes the developer menu in the main menu (only with EnableDeveloperMenu = true). F12 is avoided: Steam screenshots.").Value, true); } catch { devKey = KeyCode.F10; }
            settings.DevMenuKey = devKey == settings.MenuKey ? KeyCode.F10 : devKey;
            DevTestMode.MoneyTopUpEnabled = Config.Bind("Developer", "DevTestMoneyTopUp", true, "Developer test campaign only: keep the test money >= 1,000,000 (host). false = real economy (bank, death penalty and XP tests without automatic grants).").Value;
            DevTestMode.SkillUnlockEnabled = Config.Bind("Developer", "DevTestSkillUnlock", true, "Developer test campaign only: learn all skills on every world load. false = real XP / skill progression.").Value;
            // W9.3.1: diagnostic isolation of the W9.3 vehicle state (default on = intended behaviour; off only to bisect a two-PC problem)
            VehicleSync.StateSyncEnabled = Config.Bind("Diagnostics", "VehicleStateSync", true, "W9.3 vehicle audio / headlight / one-shot mirror on the observer. false = each PC keeps its own original vehicle audio and lights (diagnostic isolation only).").Value;
            DamageSync.Enabled = Config.Bind("Diagnostics", "VehicleDamageSync", true, "W9.3 shared ImpactDeformable vehicle damage. false = damage stays local per PC (diagnostic isolation only).").Value;
            int hostPort;
            settings.HostPort = NetConfig.TryParsePort(Config.Bind("Network", "HostPort", NetConfig.DefaultPort, "Default UDP port for Host Game (forward exactly this UDP port in the router). Can also be changed in the F8 menu.").Value.ToString(), out hostPort) ? hostPort : NetConfig.DefaultPort;
            settings.DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TS2MP");

            settings.CheckForUpdates = Config.Bind("Updates", "CheckForUpdates", true, "Look for a newer StolenPlayer release on GitHub once per game launch, in the main menu (no personal data is sent). false = no request at all.").Value;
            settings.PreReleaseUpdates = Config.Bind("Updates", "IncludePreReleases", false, "Also offer public alpha / beta releases. Always on while an alpha / beta version is installed.").Value;

            var go = new GameObject("TS2MP_Runner");
            go.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(go);
            var runner = go.AddComponent<NetRunner>();
            // M4.3.2a permanent rule: no mod text in the gameplay UI by default. The status lines and the name tag above the other
            // player are diagnostics, shown only when this is switched on (BepInEx log has the same information). The F8 menu
            // (N1.2) is drawn only while the player has opened it.
            runner.PerfStats = Config.Bind("Debug", "PerfStats", false, "Diagnostics: log frame-time statistics (avg FPS, P50/P95/P99, 1% low), mod main-thread cost, GC and network rates as PERF lines in plugin.log.").Value;
            runner.PerfIntervalSeconds = Mathf.Clamp(Config.Bind("Debug", "PerfIntervalSeconds", 30, "Seconds per PERF report window (10-300).").Value, 10, 300);
            runner.ShowPlayerNames = Config.Bind("UI", "ShowPlayerNames", true, "W7.2: name tag above the other player (game font; independent of Debug.ShowOverlay).").Value;
            runner.ShowPlayerBlip = Config.Bind("UI", "ShowPlayerBlip", true, "W7.2: the other player on the original minimap (an original minimap item copied from the scene).").Value;
            runner.ShowHearts = Config.Bind("UI", "ShowHearts", true, "W9: your two hearts beside the original minimap (next death costs -5% / -10% of the shared bank; thin bar = heart regenerating).").Value;
            runner.ShowRegenTime = Config.Bind("UI", "ShowRegenTime", false, "W9: also show the exact remaining regeneration time (mm:ss) beside the heart bar.").Value;
            runner.ShowDebugOverlay = Config.Bind("Debug", "ShowOverlay", false, "Diagnostics only: draw the TS2MP status lines and the name tag above the other player (Avatar.ShowNameTag) on screen. Off = the game looks unmodified; everything is in the BepInEx log.").Value;

            if (!legacy)
            {
                string logDir = Path.Combine(settings.DataDir, "logs", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "_game_" + System.Diagnostics.Process.GetCurrentProcess().Id);
                var flog = NewLog(logDir, "GAME", "-", "-");
                flog.Info("PLUGIN_INIT mode=F8 mod=" + ProtocolInfo.ModVersion + " protocol=" + ProtocolInfo.ProtocolVersion + " game=" + Application.version
                    + " unity=" + Application.unityVersion + " pid=" + System.Diagnostics.Process.GetCurrentProcess().Id
                    + " bepinex=" + typeof(BaseUnityPlugin).Assembly.GetName().Version + " logDir=" + logDir + " (no patch, no network until F8 Host/Join in the main menu)");
                settings.LogDir = logDir;
                runner.InitMenu(flog, settings, new Harmony(Guid + ".saveguard"));
                return;
            }

            var log = NewLog(args.LogDir, args.Role.ToString().ToUpperInvariant(), args.InstanceId, args.SessionId);
            log.Info("PLUGIN_INIT mode=launcher mod=" + ProtocolInfo.ModVersion + " protocol=" + ProtocolInfo.ProtocolVersion + " game=" + Application.version
                + " unity=" + Application.unityVersion + " pid=" + System.Diagnostics.Process.GetCurrentProcess().Id
                + " bepinex=" + typeof(BaseUnityPlugin).Assembly.GetName().Version + " port=" + args.Port + " logDir=" + args.LogDir);
            if (joinCodeRaw != null)
            {
                string code = JoinAuth.Normalize(joinCodeRaw);
                if (code != null) { args.JoinKey = JoinAuth.DeriveKey(code); log.Info("JOIN_CODE received from the launcher (join-code authentication on)"); }
                else log.Error("JOIN_CODE_INVALID: the join code passed by the launcher is malformed; authentication cannot be used");
            }
            else log.Info("JOIN_CODE none (only a loopback host may run without one)");

            // W4.2B.1 developer test mode: loopback Local Test only; every TS2MP file goes to <data>\devtest and the host plays
            // an isolated copy of its save (see DevTestMode.cs). Refused (normal Local Test) for any network session.
            if (args.DevTest)
            {
                if (!DevTestMode.LoopbackOnly(args)) { args.DevTest = false; log.Error("DEVTEST refused: only for the loopback Local Test without a join code (bind " + args.BindAddress + ", connect " + args.ConnectAddress + ")"); }
                else
                {
                    args.DataDir = DevTestMode.IsolatedDataDir(args.DataDir);
                    try { Directory.CreateDirectory(args.DataDir); } catch (Exception ex) { log.Error("DEVTEST data folder not created", ex); }
                    log.Warn("DEVTEST isolated data folder " + args.DataDir + " (Player-2 record, spawn, fleet, sandboxes; production files are not used)");
                }
            }
            bool saveSafe = true;
            if (args.Role == Role.Client) saveSafe = SaveGuard.Install(new Harmony(Guid + ".saveguard"), args, log);
            else if (args.DevTest) saveSafe = SaveGuard.InstallDevHost(new Harmony(Guid + ".saveguard"), args.DataDir, log);
            else log.Info("SAVE_OWNER: host keeps normal game persistence (real save folder). No save patches applied.");
            settings.DataDir = args.DataDir; settings.LogDir = args.LogDir;
            runner.Init(args, log, saveSafe, settings);
        }

        static InstanceLog NewLog(string dir, string role, string inst, string session)
        {
            var log = new InstanceLog(Path.Combine(dir, "plugin.log"), role, inst, session);
            log.Mirror = delegate(string level, string msg)
            {
                if (level == "ERROR") Log.LogError(msg); else if (level == "WARN") Log.LogWarning(msg); else Log.LogInfo(msg);
            };
            return log;
        }
    }

    public sealed class SessionSettings
    {
        public SyncSettings Sync; public WorldSettings World; public VehicleSettings Vehicles;
        public KeyCode MenuKey = KeyCode.F8; public int HostPort = NetConfig.DefaultPort;
        public bool DevMenuEnabled; public KeyCode DevMenuKey = KeyCode.F10;   // W6A.1 developer menu (default off)
        public BepInEx.Configuration.ConfigEntry<string> InviteAddress;      // W9.3.5 F8 invitation address override (null in tests)
        public string DataDir, LogDir;
        public bool CheckForUpdates, PreReleaseUpdates;   // 0.1.4
    }

    public sealed class LaunchArgs
    {
        public Role Role;
        public string SessionId, InstanceId, LogDir, DataDir;
        public string BindAddress = "127.0.0.1", ConnectAddress = "127.0.0.1";
        public int Port;
        public byte[] JoinKey;   // N1: from the environment, never from argv
        public bool DevTest;     // W4.2B.1: -ts2mp-devtest 1 (developer launcher "devtest" command only)

        public static bool TryParse(string[] argv, out LaunchArgs a, out string error)
        {
            a = new LaunchArgs();
            error = null;
            string role = null, port = null;
            for (int i = 0; i < argv.Length - 1; i++)
            {
                string k = argv[i], v = argv[i + 1];
                if (k == "-ts2mp-role") role = v;
                else if (k == "-ts2mp-session") a.SessionId = v;
                else if (k == "-ts2mp-instance") a.InstanceId = v;
                else if (k == "-ts2mp-port") port = v;
                else if (k == "-ts2mp-logdir") a.LogDir = v;
                else if (k == "-ts2mp-data") a.DataDir = v;
                else if (k == "-ts2mp-bind") a.BindAddress = v;
                else if (k == "-ts2mp-connect") a.ConnectAddress = v;
                else if (k == "-ts2mp-devtest") a.DevTest = v == "1";
            }
            if (role == null) { error = "no -ts2mp-role argument"; return false; }
            if (role == "host") a.Role = Role.Host;
            else if (role == "client") a.Role = Role.Client;
            else { error = "invalid role '" + role + "'"; return false; }
            if (string.IsNullOrEmpty(a.SessionId) || string.IsNullOrEmpty(a.InstanceId) || string.IsNullOrEmpty(a.LogDir) || string.IsNullOrEmpty(a.DataDir))
            { error = "missing -ts2mp-session/-instance/-logdir/-data"; return RoleOnlyFallback(a); }
            if (!int.TryParse(port, out a.Port) || a.Port < 1 || a.Port > 65535)
            { error = "invalid -ts2mp-port '" + port + "'"; return RoleOnlyFallback(a); }
            return true;
        }

        // A client with broken arguments must still get save protection, so keep it active with a fallback log dir.
        static bool RoleOnlyFallback(LaunchArgs a)
        {
            if (a.Role != Role.Client) return false;
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TS2MP");
            if (string.IsNullOrEmpty(a.DataDir)) a.DataDir = root;
            if (string.IsNullOrEmpty(a.LogDir)) a.LogDir = Path.Combine(root, "logs", "orphan-client-" + System.Diagnostics.Process.GetCurrentProcess().Id);
            if (string.IsNullOrEmpty(a.SessionId)) a.SessionId = "invalid";
            if (string.IsNullOrEmpty(a.InstanceId)) a.InstanceId = "c" + System.Diagnostics.Process.GetCurrentProcess().Id;
            a.Port = 0; // NetRunner will not start networking
            return true;
        }
    }

    public sealed class NetRunner : MonoBehaviour
    {
        LaunchArgs _args;
        InstanceLog _log;
        SessionSettings _settings;
        SessionNode _node;
        PlayerSync _sync;
        WorldSync _world;
        VehicleSync _vehicles;
        CarBoxSync _carbox;
        WorldItemSync _items;
        Player2Sync _p2;
        HeistPlanSync _plans;     // 0.1.15 shared heist plans (shop guard, board / shop refresh; decisions in Player2Sync)
        WalletSync _wallet;       // W4.1B shared money (hooks + client mirror; host side lives in Player2Sync)
        WorldCensus _census;
        WorldKeyMirror _mirror;
        WorldLootSync _loot;
        HeavySync _heavy;    // H1 heavy-object leases (needs WorldLootSync: its PickUpHeavy hook + host catalogs)
        MedkitSync _medkit;      // V1.4.1 shared single-use car medkit
        ParcelSync _parcels;     // W2B shared parcel-locker codes
        VanSync _vans;           // 0.1.9 one parked robbable van per town for both players
        InteractSync _interact;  // W11.4 shared security panels, light switches, fuse boxes, garages, safes
        GasSync _gas;            // W11.4 teammate sleeping gas (original particle + fog clouds)
        ShopSync _shop;          // W11.4 host shop transactions (car / tool / drone upgrades, paint, drone restore, shares)
        RecognitionSync _recog;  // 0.1.2 shared location police alert (wanted posters) for the original recognition
        StorySync _story;        // W6A shared story progression
        MissionSync _missions;   // W9.3.3 shared residence missions (all original missions, host campaign) + original stars
        KnowledgeSync _knowledge; // W9.3.3 shared resident routines + RobTips
        MenuPause _menuPause;    // 0.1.8 personal menus do not pause a session
        JailSync _jail;          // 0.1.4 cooperative Jail attempt
        DeathSync _death;        // W6C.1 multiplayer death / arrest: Respawn instead of the checkpoint reload
        PersonalSaveSync _personal;   // W7.2 personal checkpoints / rollback, session pause menu (no save, quit to menu)
        DamageSync _damage;      // W9 (WP13.2) vehicle damage by original impact replay
        SharedXpSync _xpShare;   // W9.1 (WP3) shared cooperative XP rewards
        ProgressionSync _progress;   // W9.2 (WP1) shared skill purchases
        CatSync _cat;            // W9 (WP12) one hideout cat (owner simulates, observer presents)
        LootMarkers _lootMarkers; // W9.3.2 original loot diamonds: DestroyMarker on mod removals + orphan audit
        ThrowSync _throw;         // W9.3.2 thrown Dog Meat (thrower owns the original projectile, observer kinematic copy)
        CountSync _counts; // 0.1.3 campaign counters and thief contracts of both players
        StolenCarSync _cars; // 0.1.3 stolen campaign cars (delivery, sale, dismantling)
        TheftSync _theft; // 0.1.8 locks, alarms and ignitions of the stealable cars
        LiftSync _liftSync; ProcessSync _process; // 0.1.8 garage lift; jewelry / electronics
        AssociateSync _assoc; // 0.1.3 the original associate as one shared entity
        CameraSweepSync _camSweep; // W9.3.2 security-camera sweep (region simulation owner supplies the original state)
        NerWorld _ner;            // W11 native entity replication (region lease, baselines, ordered events, residents / pedestrians / traffic / police on the original entities)
        readonly RecoveryGate _nerGate = new RecoveryGate();
        LifeSync _life;          // W9 hearts, exactly-once death penalty on the shared cash (% of cash + bank), regeneration, shared bank authority
        bool _deathErr;
        HideoutSync _hideout;    // W1 shared hideout purchases / renovations (before WalletSync: it claims its money writers)
        HeavyCargoSync _cargo;   // H2 shared heavy vehicle cargo (needs HeavySync: loads / unloads are heavy-lease operations)
        CampaignBootstrap _campaign;
        WorldObjectSync _doors;   // W4.2B doors / locks / windows
        DevTestMode _devTest;     // W4.2B.1 developer launcher "devtest" only
        MultiplayerMenu _menu;
        bool _quitRequested, _shutdown;
        // M5 performance instrumentation (Debug.PerfStats; off = one null check per frame)
        public bool PerfStats; public int PerfIntervalSeconds = 30;
        FrameStats _frameStats; readonly CostMeter _modCost = new CostMeter(); double _nextPerf;
        int _gc0, _gc1, _gc2; long _netOut0, _netIn0; long _frameTicks;
        GUIStyle _style;

        // W4.2B.2 F8 multiplayer test campaign: every TS2MP record of this process (Player-2 record, spawn, fleet, client
        // pending file) moves to <data>\testcampaign, and the test conveniences start. Called by the F8 menu after the save
        // isolation is armed and BEFORE the session's systems are built; process-sticky.
        internal void EnableTestCampaign(string testDataDir, string who)
        {
            if (!_testCampaign) _dataDirBeforeTest = _settings.DataDir;
            _settings.DataDir = testDataDir;
            if (_devTest == null)
            {
                try { _devTest = new DevTestMode(_log, "F8 multiplayer test campaign, " + who, who == "Player 2"); }
                catch (Exception ex) { _log.Error("DEVTEST init failed (test conveniences off; isolation stays active)", ex); _devTest = null; }
            }
            _testCampaign = true;
            _log.Warn("TEST_CAMPAIGN active (" + who + "): records in " + testDataDir + "; genuine saves and normal multiplayer records are not used by this process");
        }
        bool _testCampaign; string _dataDirBeforeTest;
        internal bool TestCampaignActive { get { return _testCampaign; } }

        // W4.2C.A: undo EnableTestCampaign after the F8 test host was cancelled in the main menu before any world loaded and
        // SaveGuard released the test copy. Only between sessions (no systems attached); records return to the normal folder.
        internal bool DisableTestCampaign(string why)
        {
            if (!_testCampaign) return true;
            if (_node != null || _world != null) { _log.Error("TEST_CAMPAIGN not disabled: a session is still attached"); return false; }
            if (_devTest != null) { _devTest.Dispose(); _devTest = null; }
            if (_dataDirBeforeTest != null) _settings.DataDir = _dataDirBeforeTest;
            _testCampaign = false;
            _log.Info("TEST_CAMPAIGN disabled (" + why + "): records back in " + _settings.DataDir + "; test conveniences off");
            return true;
        }

        internal SessionNode Node { get { return _node; } }
        internal WorldSync World { get { return _world; } }
        internal VehicleSync Vehicles { get { return _vehicles; } }   // W4.2B.3 host readiness (fleet bound)
        internal Player2Sync P2 { get { return _p2; } }
        internal CampaignBootstrap Campaign { get { return _campaign; } }
        internal InstanceLog Log { get { return _log; } }

        // Launcher developer mode: role fixed at startup (M1-N1 behaviour).
        public void Init(LaunchArgs args, InstanceLog log, bool saveSafe, SessionSettings settings)
        {
            _args = args;
            _log = log;
            _settings = settings;
            LoadGate.Init(log, settings.LogDir);
            if (!saveSafe)
            {
                _log.Error("SAVE_GUARD_FAILED: client save protection could not be verified. Quitting this instance to protect the real saves.");
                _quitRequested = true;
                return;
            }
            if (args.Port == 0)
            {
                _log.Error("ARGS_INVALID: networking disabled (save protection is active). Start the game via TS2-Multiplayer-Launcher.exe.");
                return;
            }
            var node = new SessionNode(args.Role, args.SessionId, args.InstanceId, Application.version, args.Port, log);
            node.BindAddress = args.BindAddress;
            node.ConnectAddress = args.ConnectAddress;
            node.JoinKey = args.JoinKey;
            _node = node;
            log.StateProvider = delegate { return _node != null ? _node.StateText : "state -"; };
            if (node.Start()) { LoadGate.Attach(node.Role == Role.Client); BuildSystems(node); }
            if (args.DevTest) { try { _devTest = new DevTestMode(log); } catch (Exception ex) { log.Error("DEVTEST init failed (test conveniences off; isolation stays active)", ex); _devTest = null; } }
            _menu = new MultiplayerMenu(this, log, settings, null, true);
            StartPerf();
        }

        // N1.2 F8 mode: nothing runs until the player hosts or joins from the menu.
        public void InitMenu(InstanceLog log, SessionSettings settings, Harmony saveGuardHarmony)
        {
            _log = log;
            _settings = settings;
            LoadGate.Init(log, settings.LogDir);
            log.StateProvider = delegate { return _node != null ? _node.StateText : "state -"; };
            _menu = new MultiplayerMenu(this, log, settings, saveGuardHarmony, false);
            StartPerf();
        }

        void StartPerf()
        {
            if (!PerfStats) return;
            _frameStats = new FrameStats(8192);
            _nextPerf = Time.realtimeSinceStartup + PerfIntervalSeconds;
            _gc0 = GC.CollectionCount(0); _gc1 = GC.CollectionCount(1); _gc2 = GC.CollectionCount(2);
            _log.Info("PERF stats ON: window " + PerfIntervalSeconds + " s; 1% low = mean of the slowest 1% frame times; mod cost = TS2MP Update+LateUpdate+FixedUpdate main-thread time only (not game/GPU time)");
        }

        // N1.2: attach a started session node and construct every sync system for its role. False = core systems missing.
        internal bool AttachSession(SessionNode node)
        {
            if (_node != null && _node != node) { _log.Error("SESSION attach refused: another session is active"); return false; }
            _node = node;
            LoadGate.Attach(node.Role == Role.Client);   // W9.3.1: before the systems (their first frames already see the gate)
            BuildSystems(node);
            return _sync != null && _world != null;
        }

        void BuildSystems(SessionNode node)
        {
            var log = _log; var world = _settings.World;
            try { _sync = new PlayerSync(node, log, _settings.Sync); }
            catch (Exception ex) { log.Error("SYNC init failed", ex); _sync = null; }
            try { _world = new WorldSync(node, log, world) { StatusText = ShowDebugOverlay }; }
            catch (Exception ex) { log.Error("WORLD init failed", ex); _world = null; }
            if (_world == null) return;
            try { _vehicles = new VehicleSync(node, log, _world, _sync, _settings.DataDir, _settings.Vehicles); }
            catch (Exception ex) { log.Error("VEHICLE init failed (vehicle sync disabled)", ex); _vehicles = null; }
            try { _menuPause = new MenuPause(log, _world); if (!_menuPause.Ready) _menuPause = null; } catch (Exception ex) { log.Error("MENU init failed (menus pause this PC)", ex); _menuPause = null; }
            try { _hideout = new HideoutSync(node, log, _world, _sync); if (!_hideout.Ready) { _hideout.Dispose(); _hideout = null; } }
            catch (Exception ex) { log.Error("HIDEOUT init failed (shared hideout purchases disabled)", ex); _hideout = null; }
            try { _medkit = new MedkitSync(node, log, _world); if (!_medkit.Ready) { _medkit.Dispose(); _medkit = null; } }
            catch (Exception ex) { log.Error("MEDKIT init failed (shared medkit disabled)", ex); _medkit = null; }
            try { _parcels = new ParcelSync(node, log, _world); if (!_parcels.Ready) { _parcels.Dispose(); _parcels = null; } }
            catch (Exception ex) { log.Error("PARCEL init failed (shared parcel codes disabled)", ex); _parcels = null; }
            try { _vans = new VanSync(node, log, _world); if (!_vans.Ready) { _vans.Dispose(); _vans = null; } }
            catch (Exception ex) { log.Error("VAN init failed (parked vans stay different per PC)", ex); _vans = null; }
            try { _interact = new InteractSync(node, log, _world); if (!_interact.Ready) { _interact.Dispose(); _interact = null; } }
            catch (Exception ex) { log.Error("INTERACT init failed (shared interactables disabled)", ex); _interact = null; }
            try { _gas = new GasSync(node, log, _world); if (!_gas.Ready) { _gas.Dispose(); _gas = null; } }
            catch (Exception ex) { log.Error("GAS init failed (shared sleeping gas disabled)", ex); _gas = null; }
            try { _story = new StorySync(node, log, _world); if (!_story.Ready) { _story.Dispose(); _story = null; } else _story.Players = _sync; }
            catch (Exception ex) { log.Error("STORY init failed (shared story disabled)", ex); _story = null; }
            try { _missions = new MissionSync(node, log, _world); if (!_missions.Ready) { _missions.Dispose(); _missions = null; } } catch (Exception ex) { log.Error("MISSION init failed (missions stay per PC)", ex); _missions = null; }
            try { _knowledge = new KnowledgeSync(node, log, _world); if (!_knowledge.Ready) { _knowledge.Dispose(); _knowledge = null; } } catch (Exception ex) { log.Error("KNOW init failed (routines / RobTips stay per PC)", ex); _knowledge = null; }
            try { _shop = new ShopSync(node, log, _world); if (!_shop.Ready) { _shop.Dispose(); _shop = null; } } catch (Exception ex) { log.Error("SHOP init failed (those purchases stay refused on Player 2)", ex); _shop = null; }   // before WalletSync: claims its HostTxn rows
            try { _recog = new RecognitionSync(node, log, _world); if (!_recog.Ready) { _recog.Dispose(); _recog = null; } } catch (Exception ex) { log.Error("RECOGNITION init failed (location alerts stay per PC)", ex); _recog = null; }
            try { if (_sync != null && (ShowPlayerNames || ShowPlayerBlip)) _labels = new PlayerLabels(log, _sync, _world, node.Role == Role.Host, ShowPlayerNames, ShowPlayerBlip); }
            catch (Exception ex) { log.Error("LABELS init failed (no name tag / blip)", ex); _labels = null; }
            try { _drone = new DroneRecovery(log, node.Role == Role.Host); if (!_drone.Ready) { _drone.Dispose(); _drone = null; } }
            catch (Exception ex) { log.Error("DRONE recovery init failed (original rules)", ex); _drone = null; }
            try { _death = new DeathSync(node, log, _world, _sync, _vehicles); if (!_death.Ready) { _death.Dispose(); _death = null; } }
            catch (Exception ex) { log.Error("DEATH init failed (multiplayer respawn NOT installed)", ex); _death = null; }
            try { if (_death != null) _jail = new JailSync(node, log, _world, _death); } catch (Exception ex) { log.Error("JAIL init failed (an arrest inside the Jail resets only that player)", ex); _jail = null; }
            try { _life = new LifeSync(node, log, _world, _sync); if (!_life.Ready) { _life.Dispose(); _life = null; } }   // claims the Darkbank host transactions before WalletSync
            catch (Exception ex) { log.Error("LIFE init failed (hearts / death penalty disabled)", ex); _life = null; }
            try { if (_life != null && ShowHearts) _hearts = new HeartHud(_world, ShowRegenTime); } catch (Exception ex) { log.Error("HEARTS HUD init failed (no heart display)", ex); _hearts = null; }
            try { _cat = new CatSync(log, _world, node.Role == Role.Host); if (!_cat.Ready) { _cat.Dispose(); _cat = null; } } catch (Exception ex) { log.Error("CAT init failed (cat stays local)", ex); _cat = null; }
            try { _lootMarkers = new LootMarkers(log); if (!_lootMarkers.Ready) { _lootMarkers.Dispose(); _lootMarkers = null; } } catch (Exception ex) { log.Error("MARKER init failed (loot diamonds unmanaged)", ex); _lootMarkers = null; }
            try { if (_vehicles != null) { _damage = new DamageSync(node, log, _world, _vehicles); if (!_damage.Ready) { _damage.Dispose(); _damage = null; } } } catch (Exception ex) { log.Error("VDAMAGE init failed (damage stays local)", ex); _damage = null; }
            try { _xpShare = new SharedXpSync(node, log, _world); if (!_xpShare.Ready) { _xpShare.Dispose(); _xpShare = null; } } catch (Exception ex) { log.Error("XP init failed (XP stays personal)", ex); _xpShare = null; }
            try { _progress = new ProgressionSync(node, log, _world); if (!_progress.Ready) { _progress.Dispose(); _progress = null; } } catch (Exception ex) { log.Error("PROGRESS init failed (shared skill purchases disabled)", ex); _progress = null; }
            try { _wallet = new WalletSync(node, log, _world); }
            catch (Exception ex) { log.Error("WALLET init failed (shared money disabled)", ex); _wallet = null; }
            try { _p2 = new Player2Sync(node, log, _world, _settings.DataDir); }
            catch (Exception ex) { log.Error("P2INV init failed (Player-2 persistence disabled)", ex); _p2 = null; }
            try { _plans = new HeistPlanSync(log, _world, node.Role == Role.Host); if (!_plans.Ready) { _plans.Dispose(); _plans = null; } }
            catch (Exception ex) { log.Error("HEISTPLAN init failed (heist plans stay per player)", ex); _plans = null; }
            try { _personal = new PersonalSaveSync(node, log, _world); if (!_personal.Ready) { _personal.Dispose(); _personal = null; } }
            catch (Exception ex) { log.Error("PERSONAL init failed (personal checkpoints disabled; the death menu respawns without a rollback)", ex); _personal = null; }
            try { _carbox = new CarBoxSync(node, log, _world); }
            catch (Exception ex) { log.Error("CARBOX init failed (shared car storage disabled)", ex); _carbox = null; }
            try { _items = new WorldItemSync(node, log, _world); }
            catch (Exception ex) { log.Error("WITEM init failed (shared dropped items disabled)", ex); _items = null; }
            try { _throw = new ThrowSync(node, log, _world); if (!_throw.Ready) { _throw.Dispose(); _throw = null; } } catch (Exception ex) { log.Error("THROW init failed (thrown meat stays local)", ex); _throw = null; }
            try { _camSweep = new CameraSweepSync(node, log, _world); if (!_camSweep.Ready) { _camSweep.Dispose(); _camSweep = null; } } catch (Exception ex) { log.Error("CAMSWEEP init failed (camera sweeps stay per PC)", ex); _camSweep = null; }
            try { _counts = new CountSync(node, log, _world); if (!_counts.Ready) { _counts.Dispose(); _counts = null; } } catch (Exception ex) { log.Error("COUNT init failed (campaign counters stay per PC)", ex); _counts = null; }
            try { _cars = new StolenCarSync(node, log, _world, _vehicles); if (!_cars.Ready) { _cars.Dispose(); _cars = null; } } catch (Exception ex) { log.Error("CARS init failed (stolen cars stay per PC)", ex); _cars = null; }
            try { if (_vehicles != null) { _theft = new TheftSync(node, log, _world, _vehicles); if (!_theft.Ready) { _theft.Dispose(); _theft = null; } } } catch (Exception ex) { log.Error("THEFT init failed (locks, alarms and ignitions stay per PC)", ex); if (_theft != null) _theft.Dispose(); _theft = null; }
            try { if (_cars != null) { _liftSync = new LiftSync(node, log, _world, _cars); if (!_liftSync.Ready) { _liftSync.Dispose(); _liftSync = null; } } } catch (Exception ex) { log.Error("LIFT init failed (the garage lift stays per PC)", ex); if (_liftSync != null) _liftSync.Dispose(); _liftSync = null; }
            try { _process = new ProcessSync(node, log); if (!_process.Ready) { _process.Dispose(); _process = null; } } catch (Exception ex) { log.Error("PROCESS init failed (original rules)", ex); _process = null; }
            try { _assoc = new AssociateSync(node, log, _world, _vehicles); if (!_assoc.Ready) { _assoc.Dispose(); _assoc = null; } } catch (Exception ex) { log.Error("ASSOCIATE init failed (the associate stays per PC)", ex); _assoc = null; }
            try { _ner = new NerWorld(node, log, _world, _sync); } catch (Exception ex) { log.Error("NER init failed (NPCs, traffic and police stay per PC)", ex); _ner = null; }
            if (world.KeyMirror)
            {
                try { _mirror = new WorldKeyMirror(node, log, _world); if (!_mirror.Ready) { _mirror.Dispose(); _mirror = null; } }
                catch (Exception ex) { log.Error("MIRROR init failed (world-key mirror disabled)", ex); _mirror = null; }
            }
            else log.Info("MIRROR disabled by config (World.KeyMirror = false)");
            if (world.IdentityCensus)
            {
                try { _census = new WorldCensus(log, _settings.LogDir, world.CensusExport); }
                catch (Exception ex) { log.Error("CENSUS init failed (identity census disabled)", ex); _census = null; }
            }
            else log.Info("CENSUS disabled by config (World.IdentityCensus = false)");
            if (_census != null && world.SharedLoot)
            {
                try { _loot = new WorldLootSync(node, log, _world); }
                catch (Exception ex) { log.Error("WLOOT init failed (shared world loot disabled)", ex); _loot = null; }
            }
            else log.Info("WLOOT disabled (" + (!world.SharedLoot ? "World.SharedLoot = false" : "no identity census") + "): original local loot pickups");
            if (_loot != null)
            {
                try { _heavy = new HeavySync(node, log, _world); }
                catch (Exception ex) { log.Error("HEAVY init failed (heavy-object sync disabled; Player 2 heavy pickups stay refused)", ex); _heavy = null; }
            }
            if (_heavy != null)
            {
                try { _cargo = new HeavyCargoSync(log, _world, node.Role == Role.Host); if (!_cargo.Ready) { _cargo.Dispose(); _cargo = null; } }
                catch (Exception ex) { log.Error("CARGO init failed (shared heavy cargo disabled)", ex); _cargo = null; }
            }
            else log.Info("HEAVY disabled (no shared world loot): Player 2 heavy pickups stay refused");
            // W4.2: host campaign bootstrap + Player-2 spawn (needs Player2Sync for the record / campaign id, VehicleSync for checked placement)
            try { _campaign = new CampaignBootstrap(node, log, _world, _settings.DataDir, _args != null); _campaign.Vehicles = _vehicles; if (!_campaign.Ready) { _campaign.Dispose(); _campaign = null; } }
            catch (Exception ex) { log.Error("CAMPAIGN init failed (Player 2 cannot load a host campaign; joins time out safely)", ex); _campaign = null; }
            if (_census != null && world.SharedDoors)
            {
                try { _doors = new WorldObjectSync(node, log, _world); }
                catch (Exception ex) { log.Error("WOBJ init failed (shared doors / locks / windows disabled)", ex); _doors = null; }
            }
            else log.Info("WOBJ disabled (" + (!world.SharedDoors ? "World.SharedDoors = false" : "no identity census") + "): original local doors / locks / windows");
        }

        // N1.2: end the session: final writes (fleet, Player-2 record) happen in the systems' Dispose, then the network stops.
        internal void DetachSession(string why)
        {
            if (_node == null && _world == null) return;
            _log.Info("SESSION_END (" + why + ")");
            DisposeSystems();
            LoadGate.Detach();
            if (_node != null) { _node.Dispose(); _node = null; }
        }

        // Order unchanged. W4.2B.3: a failing Dispose no longer disappears silently - the final writes (fleet, Player-2 record,
        // CarBox release, door/loot state) live in these Dispose methods, so every failure is logged once with the system
        // name (bounded: at most one line per system per session end) and the remaining systems are still disposed.
        void DisposeSystems()
        {
            Release(ref _doors, "WOBJ"); Release(ref _campaign, "CAMPAIGN"); Release(ref _cargo, "CARGO"); Release(ref _heavy, "HEAVY"); Release(ref _loot, "WLOOT"); Release(ref _mirror, "MIRROR");
            Release(ref _vans, "VAN"); Release(ref _menuPause, "MENU"); Release(ref _counts, "COUNT"); Release(ref _process, "PROCESS"); Release(ref _liftSync, "LIFT"); Release(ref _theft, "THEFT"); Release(ref _cars, "CARS"); Release(ref _assoc, "ASSOCIATE"); Release(ref _census, "CENSUS"); Release(ref _items, "WITEM"); Release(ref _carbox, "CARBOX"); Release(ref _personal, "PERSONAL"); Release(ref _plans, "HEISTPLAN"); Release(ref _hearts, "HEARTS"); Release(ref _cat, "CAT"); Release(ref _lootMarkers, "MARKER"); Release(ref _throw, "THROW"); Release(ref _ner, "NER"); Release(ref _camSweep, "CAMSWEEP"); Release(ref _damage, "VDAMAGE"); Release(ref _progress, "PROGRESS"); Release(ref _xpShare, "XP"); Release(ref _life, "LIFE"); Release(ref _p2, "P2INV"); Release(ref _wallet, "WALLET"); Release(ref _hideout, "HIDEOUT"); Release(ref _medkit, "MEDKIT"); Release(ref _parcels, "PARCEL"); Release(ref _interact, "INTERACT"); Release(ref _gas, "GAS"); Release(ref _shop, "SHOP"); Release(ref _recog, "RECOGNITION"); Release(ref _story, "STORY"); Release(ref _missions, "MISSION"); Release(ref _knowledge, "KNOW"); Release(ref _jail, "JAIL"); Release(ref _death, "DEATH"); Release(ref _labels, "LABELS"); Release(ref _drone, "DRONE");
            Release(ref _vehicles, "VEHICLE"); Release(ref _world, "WORLD"); Release(ref _sync, "SYNC");
        }

        // W11: an exception in the replication hub recovers (logged, retried after RecoveryGate.BackoffSeconds; the hub keeps its
        // lease view and asks for a fresh baseline); disabled only after RecoveryGate.MaxFailures exceptions within WindowSeconds.
        void NerUpdate()
        {
            double now = UnityEngine.Time.realtimeSinceStartup;
            try
            {
                _ner.Update();
                if (_nerGate.OnSuccess()) _log.Info("NER recovered after " + _nerGate.Failures + " exception(s) this session (recovery #" + _nerGate.Recoveries + ")");
            }
            catch (Exception ex)
            {
                bool retry = _nerGate.OnFailure(now);
                _log.Error("NER update exception #" + _nerGate.Failures + (retry ? " - retry in " + RecoveryGate.BackoffSeconds + " s" : " - " + RecoveryGate.MaxFailures + " failures within " + RecoveryGate.WindowSeconds + " s: replication OFF for this session (NPCs, traffic and police per PC)"), ex);
                if (!retry) { _ner.Dispose(); _ner = null; }
            }
        }

        void Release<T>(ref T system, string name) where T : class, IDisposable
        {
            if (system == null) return;
            try { system.Dispose(); }
            catch (Exception ex) { if (_log != null) _log.Error("SESSION_CLEANUP " + name + " dispose failed (final writes of this system may be incomplete)", ex); }
            system = null;
        }

        internal void RequestQuit(string why) { _log.Error(why); _quitRequested = true; }

        float _nextSaveCheck;

        void Update()
        {
            if (_frameStats == null) { UpdateBody(); return; }
            _frameStats.Add(Time.unscaledDeltaTime);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            UpdateBody();
            _frameTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            _modCost.Add(_frameTicks); _frameTicks = 0;   // per frame: this Update + the previous frame's LateUpdate/FixedUpdate
            if (Time.realtimeSinceStartup >= _nextPerf) PerfReport();
        }

        void PerfReport()
        {
            float now = Time.realtimeSinceStartup;
            _nextPerf = now + PerfIntervalSeconds;
            var r = _frameStats.Compute(); _frameStats.Reset();
            long f = System.Diagnostics.Stopwatch.Frequency;
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            long outB = _node != null ? _node.BytesSent : 0, inB = _node != null ? _node.BytesReceived : 0;
            double secs = Math.Max(1, r.Seconds);
            _log.Info("PERF " + r + " | mod " + _modCost.Text(f) + " | gc0+" + (g0 - _gc0) + " gc1+" + (g1 - _gc1) + " gc2+" + (g2 - _gc2)
                + " heap=" + (GC.GetTotalMemory(false) / (1024 * 1024)) + "MB | net out=" + ((outB - _netOut0) / secs).ToString("0") + "B/s in=" + ((inB - _netIn0) / secs).ToString("0")
                + "B/s | focus=" + Application.isFocused + " vsync=" + QualitySettings.vSyncCount + " targetFps=" + Application.targetFrameRate + " res=" + Screen.width + "x" + Screen.height
                + " scenes=" + UnityEngine.SceneManagement.SceneManager.sceneCount);
            if (_census != null) _log.Info("PERF " + _census.Stats);
            if (_mirror != null) _log.Info("PERF " + _mirror.Stats);
            if (_campaign != null) _log.Info("PERF " + _campaign.Stats);
            if (_doors != null) _log.Info("PERF " + _doors.Stats);
            if (_medkit != null) _log.Info("PERF " + _medkit.Stats);
            if (_parcels != null) _log.Info("PERF " + _parcels.Stats);
            if (_interact != null) _log.Info("PERF " + _interact.Stats);
            if (_menuPause != null) _log.Info("PERF " + _menuPause.Stats);
            if (_gas != null) _log.Info("PERF " + _gas.Stats);
            if (_shop != null) _log.Info("PERF " + _shop.Stats);
            if (_recog != null) _log.Info("PERF " + _recog.Stats);
            if (_story != null) _log.Info("PERF " + _story.Stats);
            if (_missions != null) _log.Info("PERF " + _missions.Stats);
            if (_knowledge != null) _log.Info("PERF " + _knowledge.Stats);
            if (_death != null) _log.Info("PERF " + _death.Stats);
            if (_jail != null) _log.Info("PERF " + _jail.Stats);
            if (_personal != null) _log.Info("PERF " + _personal.Stats);
            if (_life != null) _log.Info("PERF " + _life.Stats);
            if (_cat != null) _log.Info("PERF " + _cat.Stats);
            if (_lootMarkers != null) _log.Info("PERF " + _lootMarkers.Stats);
            if (_throw != null) _log.Info("PERF " + _throw.Stats);
            if (_camSweep != null) _log.Info("PERF " + _camSweep.Stats);
            if (_assoc != null) _log.Info("PERF " + _assoc.Stats);
            if (_cars != null) _log.Info("PERF " + _cars.Stats);
            if (_theft != null) _log.Info("PERF " + _theft.Stats);
            if (_liftSync != null) _log.Info("PERF " + _liftSync.Stats);
            if (_process != null) _log.Info("PERF " + _process.Stats);
            if (_counts != null) _log.Info("PERF " + _counts.Stats);
            if (_ner != null) _log.Info("PERF " + _ner.Stats);
            if (_damage != null) _log.Info("PERF " + _damage.Stats);
            if (_xpShare != null) _log.Info("PERF " + _xpShare.Stats);
            if (_progress != null) _log.Info("PERF " + _progress.Stats);
            if (_labels != null) _log.Info("PERF " + _labels.Stats);
            if (_drone != null) _log.Info("PERF " + _drone.Stats);
            _modCost.Reset(); _gc0 = g0; _gc1 = g1; _gc2 = g2; _netOut0 = outB; _netIn0 = inB;
        }

        void UpdateBody()
        {
            if (_quitRequested) { _quitRequested = false; Application.Quit(); return; }
            if (_menu != null) _menu.Update();
            SyncLayout();
            if (SaveGuard.Armed && Time.unscaledTime >= _nextSaveCheck)
            {
                _nextSaveCheck = Time.unscaledTime + 2f;
                if (!SaveGuard.RuntimeCheck())
                {
                    _log.Error("SAVE_GUARD_FAILED at runtime: quitting client to protect the real saves.");
                    _quitRequested = true;
                    return;
                }
            }
            if (_node != null) _node.Tick();
            // W9.3.1 load gate: while the original async loader integrates MainScene only transport, menu and campaign bootstrap run
            LoadGate.Tick(_world != null ? _world.GameManagerObject : null);
            if (LoadGate.Suspended)
            {
                if (_campaign != null && _world != null) { try { _campaign.Update(); } catch (Exception ex) { _log.Error("CAMPAIGN update exception (bootstrap disabled)", ex); _campaign.Dispose(); _campaign = null; } }
                return;
            }
            if (_sync != null)
            {
                try { _sync.Update(); }
                catch (Exception ex) { _log.Error("SYNC update exception (sync disabled)", ex); _sync.Dispose(); _sync = null; }
            }
            if (_world != null)
            {
                try { _world.Update(Time.unscaledDeltaTime); }
                catch (Exception ex) { _log.Error("WORLD update exception (world sync disabled)", ex); _world.Dispose(); _world = null; }
            }
            if (_vehicles != null)
            {
                if (_world == null) { _vehicles.Dispose(); _vehicles = null; }
                else
                {
                    try { _vehicles.Update(); }
                    catch (Exception ex) { _log.Error("VEHICLE update exception (vehicle sync disabled)", ex); _vehicles.Dispose(); _vehicles = null; }
                }
            }
            if (_p2 != null && _world != null)
            {
                try { _p2.Update(); }
                catch (Exception ex) { _log.Error("P2INV update exception (Player-2 persistence disabled)", ex); _p2.Dispose(); _p2 = null; }
            }
            if (_drone != null)
            {
                try { _drone.Update(); }
                catch (Exception ex) { _log.Error("DRONE recovery update exception (original rules)", ex); _drone.Dispose(); _drone = null; }
            }
            if (_labels != null && _world != null)
            {
                try { _labels.Update(); }
                catch (Exception ex) { _log.Error("LABELS update exception (name tag / blip disabled)", ex); _labels.Dispose(); _labels = null; }
            }
            if (_personal != null && _world != null)
            {
                try { _personal.Update(); }
                catch (Exception ex) { _log.Error("PERSONAL update exception (personal checkpoints disabled)", ex); _personal.Dispose(); _personal = null; }
            }
            if (_xpShare != null && _world != null)
            {
                try { _xpShare.Update(); }
                catch (Exception ex) { _log.Error("XP update exception (XP back to personal)", ex); _xpShare.Dispose(); _xpShare = null; }
            }
            if (_damage != null && _world != null)
            {
                try { _damage.Update(); }
                catch (Exception ex) { _log.Error("VDAMAGE update exception (damage back to local)", ex); _damage.Dispose(); _damage = null; }
            }
            if (_cat != null && _world != null)
            {
                try { _cat.Update(); }
                catch (Exception ex) { _log.Error("CAT update exception (cat back to local)", ex); _cat.Dispose(); _cat = null; }
            }
            if (_lootMarkers != null)
            {
                try { _lootMarkers.Update(); }
                catch (Exception ex) { _log.Error("MARKER audit exception (loot diamonds unmanaged)", ex); _lootMarkers.Dispose(); _lootMarkers = null; }
            }
            if (_throw != null && _world != null)
            {
                try { _throw.Update(); }
                catch (Exception ex) { _log.Error("THROW update exception (thrown meat back to local)", ex); _throw.Dispose(); _throw = null; }
            }
            if (_counts != null && _world != null)
            {
                try { _counts.Update(); }
                catch (Exception ex) { _log.Error("COUNT update exception (campaign counters back to per PC)", ex); _counts.Dispose(); _counts = null; }
            }
            if (_theft != null && _world != null)
            {
                try { _theft.Update(); }
                catch (Exception ex) { _log.Error("THEFT update exception (locks, alarms and ignitions back to per PC)", ex); _theft.Dispose(); _theft = null; }
            }
            if (_cars != null && _world != null)
            {
                try { _cars.Update(); }
                catch (Exception ex) { _log.Error("CARS update exception (stolen cars back to per PC)", ex); _cars.Dispose(); _cars = null; }
            }
            if (_liftSync != null && _world != null)
            {
                try { _liftSync.Update(); }
                catch (Exception ex) { _log.Error("LIFT update exception (the garage lift back to per PC)", ex); _liftSync.Dispose(); _liftSync = null; }
            }
            if (_assoc != null && _world != null)
            {
                try { _assoc.Update(); }
                catch (Exception ex) { _log.Error("ASSOCIATE update exception (the associate back to per PC)", ex); _assoc.Dispose(); _assoc = null; }
            }
            if (_camSweep != null && _world != null)
            {
                try { _camSweep.Update(); }
                catch (Exception ex) { _log.Error("CAMSWEEP update exception (camera sweeps back to per PC)", ex); _camSweep.Dispose(); _camSweep = null; }
            }
            if (_ner != null && _world != null && _nerGate.CanRun(UnityEngine.Time.realtimeSinceStartup)) NerUpdate();
            if (_life != null && _world != null)
            {
                try { _life.Update(); }
                catch (Exception ex) { _log.Error("LIFE update exception (hearts disabled)", ex); _life.Dispose(); _life = null; }
            }
            if (_plans != null && _world != null)
            {
                try { _plans.Update(); }
                catch (Exception ex) { _log.Error("HEISTPLAN update exception (heist plans stay per player)", ex); _plans.Dispose(); _plans = null; }
            }
            if (_wallet != null && _world != null)
            {
                try { _wallet.Update(); }
                catch (Exception ex) { _log.Error("WALLET update exception (shared money mirror disabled)", ex); _wallet.Dispose(); _wallet = null; }
            }
            if (_medkit != null)
            {
                try { _medkit.Update(); }
                catch (Exception ex) { _log.Error("MEDKIT update exception (shared medkit disabled)", ex); _medkit.Dispose(); _medkit = null; }
            }
            if (_parcels != null)
            {
                try { _parcels.Update(); }
                catch (Exception ex) { _log.Error("PARCEL update exception (shared parcel codes disabled)", ex); _parcels.Dispose(); _parcels = null; }
            }
            if (_menuPause != null) _menuPause.Update();
            if (_vans != null)
            {
                try { _vans.Update(); }
                catch (Exception ex) { _log.Error("VAN update exception (parked vans stay as they are)", ex); _vans.Dispose(); _vans = null; }
            }
            if (_interact != null)
            {
                try { _interact.Update(); }
                catch (Exception ex) { _log.Error("INTERACT update exception (shared interactables disabled)", ex); _interact.Dispose(); _interact = null; }
            }
            if (_gas != null)
            {
                try { _gas.Update(); }
                catch (Exception ex) { _log.Error("GAS update exception (shared sleeping gas disabled)", ex); _gas.Dispose(); _gas = null; }
            }
            if (_shop != null)
            {
                try { _shop.Update(); }
                catch (Exception ex) { _log.Error("SHOP update exception (shop transactions disabled)", ex); _shop.Dispose(); _shop = null; }
            }
            if (_recog != null)
            {
                try { _recog.Update(); }
                catch (Exception ex) { _log.Error("RECOGNITION update exception (shared alert disabled)", ex); _recog.Dispose(); _recog = null; }
            }
            if (_story != null)
            {
                try { _story.Update(); }
                catch (Exception ex) { _log.Error("STORY update exception (shared story disabled)", ex); _story.Dispose(); _story = null; }
            }
            if (_missions != null)
            {
                try { _missions.Update(); }
                catch (Exception ex) { _log.Error("MISSION update exception (shared missions disabled)", ex); _missions.Dispose(); _missions = null; }
            }
            if (_knowledge != null)
            {
                try { _knowledge.Update(); }
                catch (Exception ex) { _log.Error("KNOW update exception (shared routines / RobTips disabled)", ex); _knowledge.Dispose(); _knowledge = null; }
            }
            if (_death != null)
            {
                try { _death.Update(); }
                catch (Exception ex) { if (!_deathErr) { _deathErr = true; _log.Error("DEATH update exception (completion / timeout diagnostics off; the hooks stay installed: checkpoint loads stay refused)", ex); } }
            }
            if (_jail != null)
            {
                try { _jail.Update(); }
                catch (Exception ex) { _log.Error("JAIL update exception (attempt reset disabled, the original caught screen decides)", ex); _jail.Dispose(); _jail = null; }
            }
            if (_hideout != null)
            {
                try { _hideout.Update(); }
                catch (Exception ex) { _log.Error("HIDEOUT update exception (shared hideout disabled)", ex); _hideout.Dispose(); _hideout = null; }
            }
            if (_carbox != null && _world != null)
            {
                try { _carbox.Update(); }
                catch (Exception ex) { _log.Error("CARBOX update exception (shared car storage disabled)", ex); _carbox.Dispose(); _carbox = null; }
            }
            if (_items != null && _world != null)
            {
                try { _items.Update(); }
                catch (Exception ex) { _log.Error("WITEM update exception (shared dropped items disabled)", ex); _items.Dispose(); _items = null; }
            }
            if (_mirror != null && _world != null)
            {
                try { _mirror.Update(); }
                catch (Exception ex) { _log.Error("MIRROR update exception (world-key mirror disabled)", ex); _mirror.Dispose(); _mirror = null; }
            }
            if (_loot != null && _world != null)
            {
                try { _loot.Update(); }
                catch (Exception ex) { _log.Error("WLOOT update exception (shared world loot disabled)", ex); _loot.Dispose(); _loot = null; }
            }
            if (_heavy != null && _world != null)
            {
                try { _heavy.Update(); }
                catch (Exception ex) { _log.Error("HEAVY update exception (heavy-object sync disabled)", ex); _heavy.Dispose(); _heavy = null; }
            }
            if (_cargo != null)
            {
                if (_heavy == null || _world == null) { _cargo.Dispose(); _cargo = null; }
                else
                {
                    try { _cargo.Update(); }
                    catch (Exception ex) { _log.Error("CARGO update exception (shared heavy cargo disabled)", ex); _cargo.Dispose(); _cargo = null; }
                }
            }
            if (_campaign != null && _world != null)
            {
                try { _campaign.Update(); }
                catch (Exception ex) { _log.Error("CAMPAIGN update exception (bootstrap disabled)", ex); _campaign.Dispose(); _campaign = null; }
            }
            if (_doors != null && _world != null)
            {
                try { _doors.Update(); }
                catch (Exception ex) { _log.Error("WOBJ update exception (shared doors / locks / windows disabled)", ex); _doors.Dispose(); _doors = null; }
            }
            if (_devTest != null)
            {
                try { _devTest.Update(); }
                catch (Exception ex) { _log.Error("DEVTEST update exception (test conveniences off)", ex); _devTest.Dispose(); _devTest = null; }
            }
        }

        // M5.0: observed cars are kinematic bodies moved in the physics step.
        void FixedUpdate()
        {
            if (LoadGate.Suspended || (_vehicles == null && _ner == null)) return;
            long t0 = _frameStats != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            if (_vehicles != null)
            {
                try { _vehicles.FixedStep(); }
                catch (Exception ex) { _log.Error("VEHICLE fixed step exception (vehicle sync disabled)", ex); _vehicles.Dispose(); _vehicles = null; }
            }
            if (_ner != null) { try { _ner.FixedUpdate(); } catch (Exception ex) { _log.Error("NER fixed step exception", ex); } }
            if (_frameStats != null) _frameTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }

        // M4.2: client proposals are applied here, after this frame's UI events (host's own travel click wins a same-frame tie).
        void LateUpdate()
        {
            if (_world == null || LoadGate.Suspended) { FlushNode(); return; }   // handshake, campaign bootstrap and join messages while loading
            long t0 = _frameStats != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            LateBody();
            FlushNode();
            if (_frameStats != null) _frameTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }

        // 0.1.10: at most one transport wake-up per frame, only when this frame queued a packet (SessionNode.Flush).
        void FlushNode() { if (_node != null) _node.Flush(); }

        void LateBody()
        {
            try { _world.LateUpdate(); }
            catch (Exception ex) { _log.Error("WORLD late update exception", ex); }
            if (_vehicles != null)
            {
                try { _vehicles.LateUpdate(); }
                catch (Exception ex) { _log.Error("VEHICLE late update exception (vehicle sync disabled)", ex); _vehicles.Dispose(); _vehicles = null; }
            }
            if (_sync != null)
            {
                try { _sync.LateUpdate(); }                         // W3.1: remote arm pose (after the legacy Animation posed the avatar)
                catch (Exception ex) { _log.Error("SYNC late update exception", ex); }
            }
            if (_ner != null) { try { _ner.LateUpdate(); } catch (Exception ex) { _log.Error("NER late update exception (observed poses paused this frame)", ex); } }
        }

        public bool ShowDebugOverlay;
        public bool ShowPlayerNames = true, ShowPlayerBlip = true;
        public bool ShowHearts = true, ShowRegenTime;   // W9 heart HUD
        HeartHud _hearts;
        PlayerLabels _labels;    // W7.2 name tag + minimap blip of the other player
        DroneRecovery _drone;    // W7.2 crashed-drone recovery (Player 2 own drop object, exactly once)

        // 0.1.10: only the F8 / F10 panels use GUILayout. With useGUILayout on, Unity sends a Layout event every frame and allocates two
        // GUILayoutGroups for it (IL GUIUtility.BeginGUI IL_0019, GUILayoutUtility.Begin IL_001b..IL_0070). Notices, name tag, hearts and
        // the status lines draw into fixed rectangles. Set in Update, before the GUI events of the same frame.
        bool _layout = true;
        void SyncLayout()
        {
            bool want = _menu != null && _menu.PanelOpen;
            if (want != _layout) { _layout = want; useGUILayout = want; }
        }

        void OnGUI()
        {
            if (_menu != null && (_layout || !_menu.PanelOpen)) _menu.OnGUI();   // a panel opened after Update waits one frame for its layout pass
            if (LoadGate.Suspended) return;   // W9.3.1: no HUD drawing over the original loading screen
            // W7.2 name tag (UI.ShowPlayerNames): requested player-facing label, game font, Repaint only
            if (_labels != null && _world != null && Event.current.type == EventType.Repaint)
            {
                Vector2 c; GUIStyle st, sh;
                try
                {
                    if (_labels.TryTag(out c, out st, out sh))
                    {
                        var r = new Rect(c.x - 120, c.y - 12, 240, 24);
                        GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), _labels.Label, sh);
                        GUI.Label(r, _labels.Label, st);
                    }
                }
                catch { }
            }
            // W9 heart HUD (UI.ShowHearts): beside the original minimap only
            if (_hearts != null && _life != null) { try { _hearts.OnGUI(_life); } catch { } }
            if (_node == null || !ShowDebugOverlay) return;
            if (_style == null) { _style = new GUIStyle(GUI.skin.label); _style.fontSize = 12; }
            string s = "TS2MP " + _node.Role.ToString().ToUpperInvariant() + " " + _node.InstanceId + " | "
                + (_node != null ? _node.State.ToString() + (_node.RemoteInstanceId != null ? " <-> " + _node.RemoteInstanceId : "") : "network off")
                + (_sync != null ? " | " + _sync.StatusLine : "");
            GUI.Label(new Rect(6, 2, 1400, 20), s, _style);
            if (_world != null) GUI.Label(new Rect(6, 18, 1400, 20), "TS2MP world | " + _world.StatusLine, _style);
            if (_vehicles != null) GUI.Label(new Rect(6, 34, 1400, 20), "TS2MP vehicles | " + _vehicles.StatusLine, _style);
            // W11.4 (phase 7): the debug overlay no longer draws a second name tag (0.38.3: "Host <id>" / "Player 2 <id>" projected
            // from Camera.main beside the PlayerLabels tag = two tags, one floating while a minigame / drone camera rendered).
            // Exactly one renderer: PlayerLabels.TryTag above.
        }

        void OnApplicationQuit() { Shutdown("application quit"); }
        void OnDestroy() { Shutdown("runner destroyed"); }

        void Shutdown(string why)
        {
            if (_shutdown) return;
            _shutdown = true;
            if (_log == null) return;
            _log.Info("PLUGIN_SHUTDOWN (" + why + ")");
            if (_menu != null) { try { _menu.Dispose(); } catch (Exception ex) { _log.Error("SESSION_CLEANUP menu dispose failed", ex); } }
            DisposeSystems();
            if (_node != null) { _node.Dispose(); _node = null; }
            _log.Dispose();
        }
    }
}
