// F8 multiplayer session lifecycle (Unity-free; the plugin glue in src/Plugin/MultiplayerMenu.cs feeds it real game
// facts and executes the actions it returns). Rules (W4.2B.3: main-menu-only workflow):
//  - The F8 menu exists only in the original main menu; in a loaded world F8 does nothing (no window, no input change).
//  - Host is prepared ONLY in the main menu (port + join code; listening + session systems start there, exactly like the
//    developer launcher host since M1). The player then loads through the original Continue / New Game; joins stay
//    refused (HostNotReady, retryable) until HostReadiness reports the host's loaded world as gameplay-ready.
//    Never a late attach into a running world (W4.2B.3 root cause of the "host from inside a car" defect).
//  - Join only from the original main menu; never from an active solo world (no live migration).
//  - Returning to the main menu after the world was loaded ends the session (host at once; Player 2 after a short grace
//    so its exit report reaches the host).
//  - Save isolation is armed only after authentication + host readiness and before any client gameplay message or
//    scene load; once armed it stays armed for the rest of the process (solo play again = restart the game).
//  - The client never loads into the world before ClientReady was sent and the host's world snapshot arrived.
using System;

namespace TS2MP.Shared
{
    // HostArmed = W4.2B.3: host session prepared in the main menu, listening, waiting for the host's world to load.
    public enum MpState { Offline, HostStarting, HostArmed, HostReady, HostWaiting, ClientConnecting, ClientPreparing, ClientSynchronizing, Connected, Disconnecting, Error }

    public enum GameContext { Unknown, MainMenu, Loading, InWorld }

    // Real game state sampled by the plugin for the host readiness gate.
    public struct HostFacts
    {
        public GameContext Context;
        public bool LoadedMap;          // GameManager.loadedMap (ContinueButtonActivate finished)
        public bool PlayerPresent;      // GameManager.PS != null
        public bool ProfileValid;       // PlayerPrefs Profile 0..4 and FBPP initialised on the real save file
        public bool RegionKnown;        // WorldSync resolved the region (expected additive scene loaded)
        public bool PersistenceReady;   // Player2Sync host book bound to this profile (p2inv loaded)
        public bool SystemsReady;       // session systems constructed without fatal init errors
        public bool VehiclesPending;    // W4.2B.3: vehicle sync runs but the host fleet of this profile is not registered / its holders not assigned yet
        public bool Prologue;           // IntroHouse or an intro step, even while the two story readings disagree
        public bool StoryReady;         // fail closed until the live and published steps agree
        public double SecondsSinceSceneLoad;

        public void SetStory(int region, int committed, int live)
        {
            Prologue = HostReadiness.IsPrologue(region, committed) || HostReadiness.IsPrologue(region, live);
            StoryReady = committed == live && committed >= 0 && committed < StoryCatalog.Count;
        }
    }

    public static class HostReadiness
    {
        public const double SettleSeconds = 3.0;
        // W9.3.5: the prologue (StoryCatalog 0..2, IntroHouse) is host-only; joins open at the first regular story stage (3).
        public const string PrologueText = "Prologue in progress (host only)";
        public const int FirstCoopStoryIndex = 3;
        public const int IntroRegion = -1;   // Regions table: -1 = IntroHouse
        public static bool IsPrologue(int localRegion, int committedStoryIndex)
        {
            return localRegion == IntroRegion || (committedStoryIndex >= 0 && committedStoryIndex < FirstCoopStoryIndex);
        }

        // Null = gameplay-ready. Missing story data is temporary, never proof that the intro is over.
        public static string Check(HostFacts f)
        {
            if (f.Context == GameContext.MainMenu) return "Load your save first";
            if (f.Context != GameContext.InWorld) return "Loading";
            if (!f.LoadedMap || !f.PlayerPresent) return "Loading the world";
            if (!f.ProfileValid) return "No valid save loaded";
            if (f.SecondsSinceSceneLoad < SettleSeconds) return "Initializing the world";
            if (!f.SystemsReady) return "Starting multiplayer";
            if (!f.RegionKnown) return "Detecting region";
            if (f.Prologue) return PrologueText;
            if (!f.StoryReady) return "Checking story progress";
            if (!f.PersistenceReady) return "Loading Player 2 data";
            if (f.VehiclesPending) return "Assigning vehicles";
            return null;
        }
    }

    // Presentation only. The combined gate is the sole source of readiness.
    public enum HostNotice { None, Locked, Unlocked }

    public sealed class HostNotices
    {
        bool _locked, _unlocked;
        public HostNotice Next(GameContext context, string gate, bool connected)
        {
            if (context != GameContext.InWorld || _unlocked) return HostNotice.None;
            if (gate == HostReadiness.PrologueText && !_locked)
            {
                _locked = true;
                return HostNotice.Locked;
            }
            if (gate != null) return HostNotice.None;
            _unlocked = true;
            return connected ? HostNotice.None : HostNotice.Unlocked;
        }
    }

    public struct Availability
    {
        public bool Enabled; public string Reason;
        public static Availability Yes { get { return new Availability { Enabled = true }; } }
        public static Availability No(string why) { return new Availability { Enabled = false, Reason = why }; }
    }

    public static class MenuRules
    {
        // W9.3.4 join-code field: null while empty or valid; otherwise a short German hint (no secret is ever echoed).
        public static string JoinCodeHint(string input)
        {
            if (string.IsNullOrEmpty(input) || input.Trim().Length == 0) return null;
            if (JoinAuth.Normalize(input) != null) return null;
            int n = 0, bad = 0;
            foreach (char c0 in input) { char c = char.ToUpperInvariant(c0); if (c == '-' || c == ' ' || c == '\t') continue; if ("0123456789ABCDEFGHJKMNPQRSTVWXYZOIL".IndexOf(c) < 0) bad++; else n++; }
            if (bad > 0) return "The code contains invalid characters. Use letters and numbers with optional hyphens.";
            if (n < JoinAuth.CodeChars) return "Code incomplete (" + n + " of " + JoinAuth.CodeChars + " characters).";
            if (n > JoinAuth.CodeChars) return "Code too long (" + n + " of " + JoinAuth.CodeChars + " characters).";
            return "Check the code for typos. The check characters don't match.";
        }

        // W9.3.4 paste: the clipboard may hold the code with surrounding text ("Code: XXXXX-..."): the first 25-character
        // run of code characters (dashes / spaces between groups allowed) is taken; null when there is none.
        public static string ExtractCode(string clip)
        {
            if (string.IsNullOrEmpty(clip) || clip.Length > 4096) return null;
            if (JoinAuth.Normalize(clip) != null) return clip;
            const string ok = "0123456789ABCDEFGHJKMNPQRSTVWXYZOILabcdefghjkmnpqrstvwxyzoil";
            for (int start = 0; start < clip.Length; start++)
            {
                if (ok.IndexOf(clip[start]) < 0 || (start > 0 && ok.IndexOf(clip[start - 1]) >= 0)) continue;
                var sb = new System.Text.StringBuilder(32); int chars = 0;
                for (int i = start; i < clip.Length && chars < JoinAuth.CodeChars; i++)
                {
                    char c = clip[i];
                    if (ok.IndexOf(c) >= 0) { sb.Append(c); chars++; }
                    else if ((c == '-' || c == ' ') && chars > 0) sb.Append(c);
                    else break;
                }
                if (chars == JoinAuth.CodeChars && JoinAuth.Normalize(sb.ToString()) != null) return sb.ToString();
            }
            return null;
        }

        public const string JoinFromWorldText = "Return to the main menu to join a multiplayer game.";
        // W4.2B.3: hosting is prepared in the main menu only (before the save is loaded).
        public const string HostFromWorldText = "Return to the main menu and prepare the session before loading your save.";

        // W4.2B.3: the F8 window opens only in the original main menu; in a loaded world (or while loading) F8 does nothing.
        public static bool MenuOpens(GameContext ctx) { return ctx == GameContext.MainMenu; }
        public const string ClientModeStickyText = "You've joined as Player 2. Restart the game before hosting or playing solo.";
        public const string LegacyText = "The developer launcher assigned your role. You can't change it here.";
        public const string IsolationUnavailableText = "Joining is disabled because save protection for Player 2 is unavailable. Check the log.";

        public static bool Busy(MpState s) { return s != MpState.Offline && s != MpState.Error; }

        // v0.16.1: Player 2's join shows the ORIGINAL main-menu loading state (MainMenu.Deactivate hidden, ActivateLoad shown,
        // menu input blocked; src/Plugin/JoinLoadingScreen.cs) from the join request until the original MainMenu.Continue takes
        // over. Never for the host (a prepared host keeps a usable main menu until it loads its save itself), never outside the
        // main menu, never after Continue was issued (the original owns the screen then). Cancel / failure / timeout = Offline
        // or Error = the main menu is restored.
        public static bool JoinLoadingScreen(MpState s, GameContext ctx, bool continueIssued)
        {
            if (ctx != GameContext.MainMenu || continueIssued) return false;
            return s == MpState.ClientConnecting || s == MpState.ClientPreparing || s == MpState.ClientSynchronizing;
        }

        public static Availability Host(GameContext ctx, MpState s, bool legacy, bool clientModeSticky)
        {
            if (legacy) return Availability.No(LegacyText);
            if (clientModeSticky) return Availability.No(ClientModeStickyText);
            if (Busy(s)) return Availability.No("A multiplayer session is already active.");
            if (ctx != GameContext.MainMenu) return Availability.No(HostFromWorldText);
            return Availability.Yes;
        }

        // W4.2B.2 multiplayer test campaign (host side): prepared ONLY in the main menu before any save is loaded (the original
        // Continue / New Game then loads the isolated copy), never in a process that already acted as Player 2, once per process.
        // W4.2B.3: preparing it now also prepares the host session (same button), see MultiplayerMenu.StartHost(true).
        public const string TestPrepareMenuText = "Restart the game and prepare the test campaign at the main menu before loading a save.";
        public const string TestHostJoinText = "You prepared a test campaign as host. Restart the game before joining.";
        public static Availability PrepareTest(GameContext ctx, MpState s, bool legacy, bool clientModeSticky, bool isolationAvailable, bool prepared, bool worldLoadedBefore)
        {
            if (legacy) return Availability.No(LegacyText);
            if (prepared) return Availability.No("The test campaign is already prepared.");
            if (clientModeSticky) return Availability.No(ClientModeStickyText);
            if (Busy(s)) return Availability.No("A multiplayer session is already active.");
            if (ctx != GameContext.MainMenu || worldLoadedBefore) return Availability.No(TestPrepareMenuText);
            if (!isolationAvailable) return Availability.No("Test campaigns are disabled because save protection is unavailable. Check the log.");
            return Availability.Yes;
        }

        public static Availability Join(GameContext ctx, MpState s, bool legacy, bool isolationAvailable, bool testHostPrepared)
        {
            if (testHostPrepared && !legacy) return Availability.No(TestHostJoinText);
            return Join(ctx, s, legacy, isolationAvailable);
        }

        public static Availability Join(GameContext ctx, MpState s, bool legacy, bool isolationAvailable)
        {
            if (legacy) return Availability.No(LegacyText);
            if (ctx == GameContext.InWorld && (s == MpState.Offline || s == MpState.Error)) return Availability.No(JoinFromWorldText);
            if (Busy(s)) return Availability.No("A multiplayer session is already active.");
            if (ctx != GameContext.MainMenu) return Availability.No(JoinFromWorldText);
            if (!isolationAvailable) return Availability.No(IsolationUnavailableText);
            return Availability.Yes;
        }
    }

    public sealed class JoinRequest { public string Host; public int Port; public string Code; }

    // EndSession = W4.2B.3: Player 2 returned to the main menu after the world was loaded (clean session end).
    // W6A.1: two windows on one session controller. F8 = public multiplayer menu (normal Host / Join only); F10 = developer
    // menu (isolated test campaign, story-step selector, reset), present only with Developer.EnableDeveloperMenu = true.
    public enum MenuPanel : byte { None, Public, Developer, Update, WhatsNew }   // 0.1.4 Update: shown once per new version, never by a hotkey; WhatsNew: once per installed version
    public enum JoinKind : byte { Public, Developer, Any }   // Any = the DEV_AUTOJOIN environment hook (launcher tests)

    public static class MenuRouting
    {
        public const string DevActiveText = "A test campaign is active. Restart the game for a regular session.";
        public const string PublicJoinTestHostText = "The host is running a test campaign. Join through the developer menu.";
        public const string DevJoinNormalHostText = "The developer menu only supports test campaigns. Press F8 to join this session.";
        // W6A.2: a developer join (fixed developer key) reaching a normal F8 host fails authentication.
        public const string DevHostUnreachableText = "Can't reach the test host. On the host PC, select Start Test Campaign in F10 and wait for HOST READY. Check the address, port and port forwarding.";
        public const string DevAuthFailedText = "The host rejected developer authentication. Check the test host address. For regular sessions, press F8 and enter a join code.";

        // Key of a join / host session: normal = code-derived (unchanged), developer = JoinAuth.DevTestKey. null = refuse.
        public static byte[] SessionKey(bool developer, string normalizedCode)
        {
            if (developer) return JoinAuth.DevTestKey(ProtocolInfo.ProtocolVersion);
            return normalizedCode != null ? JoinAuth.DeriveKey(normalizedCode) : null;
        }

        // Developer menu only when explicitly configured (default off in every release) and never in launcher mode.
        public static bool DevMenuAllowed(bool configEnabled, bool legacy) { return configEnabled && !legacy; }

        // One hotkey press -> the panel that is open afterwards. Never two panels; the other panel's key is ignored while a
        // text field has keyboard focus (typing); outside the main menu nothing opens (an open panel closes).
        public static MenuPanel Toggle(MenuPanel current, MenuPanel pressed, bool devAllowed, bool typing, bool mainMenu)
        {
            if (pressed == MenuPanel.None) return current;
            if (pressed == MenuPanel.Developer && !devAllowed) return current;
            if (current == pressed) return MenuPanel.None;
            if (!mainMenu) return MenuPanel.None;
            if (typing && current != MenuPanel.None) return current;
            return pressed;
        }

        // After the host's Welcome: does the campaign type match the menu the join came from? null = yes.
        public static string JoinMismatch(JoinKind kind, bool hostTestCampaign)
        {
            if (kind == JoinKind.Public && hostTestCampaign) return PublicJoinTestHostText;
            if (kind == JoinKind.Developer && !hostTestCampaign) return DevJoinNormalHostText;
            return null;
        }

        // F8: never a test campaign. A process that prepared / played the test campaign offers no normal Host / Join.
        public static Availability PublicHost(GameContext ctx, MpState s, bool legacy, bool clientModeSticky, bool testActive)
        {
            if (testActive && !legacy) return Availability.No(DevActiveText);
            return MenuRules.Host(ctx, s, legacy, clientModeSticky);
        }
        public static Availability PublicJoin(GameContext ctx, MpState s, bool legacy, bool isolationAvailable, bool testActive)
        {
            if (testActive && !legacy) return Availability.No(DevActiveText);
            return MenuRules.Join(ctx, s, legacy, isolationAvailable);
        }

        // Reset of the isolated test scenario (the test folder is moved aside, never deleted): only while nothing uses it.
        public static Availability DevReset(GameContext ctx, MpState s, bool legacy, bool saveIsolationArmed, bool worldLoadedBefore)
        {
            if (legacy) return Availability.No(MenuRules.LegacyText);
            if (MenuRules.Busy(s)) return Availability.No("A multiplayer session is active.");
            if (saveIsolationArmed) return Availability.No("The test folder is in use. Restart the game before resetting the scenario.");
            if (ctx != GameContext.MainMenu || worldLoadedBefore) return Availability.No("Restart the game and reset the scenario at the main menu before loading a save.");
            return Availability.Yes;
        }

        // W6A.3: copy mode (no story index) only - a copy of the genuine save needs a save and must not be free mode when it is
        // meant as a story campaign; story steps never use the copy (src/Shared/DevScenario.cs).
        public static string DevCopyRefusal(bool copyHasSave)
        {
            return copyHasSave ? null : "The copy contains no save data. Select a story step to create a separate test save.";
        }
    }

    public enum ClientAction { None, ArmIsolation, BuildSystemsAndConfirm, ContinueGame, Abort, GiveUp, EndSession }

    public sealed class Lifecycle
    {
        public MpState State { get; private set; }
        public string Status { get; private set; }
        public bool WaitingForPrologue { get; private set; }
        public string Error { get; private set; }
        public bool ClientModeSticky { get; private set; }   // save isolation armed in this process
        public bool Legacy;                                   // launcher dev mode: role fixed at startup
        public double ConnectTimeoutSeconds = 30, SyncTimeoutSeconds = 30, HostWaitTimeoutSeconds = 180;
        public double MenuLeaveGraceSeconds = 1.5;           // W4.2B.3: Player 2's exit report (SaveGame.LoseGame) is sent before the scene change; give it time to leave
        double _since; bool _continued, _hostWaitSeen; string _lastReason;
        bool _hostWorldEntered, _clientWorldEntered; double _clientMenuSince = -1;
        public bool HostWorldEntered { get { return _hostWorldEntered; } }
        public bool ContinueIssued { get { return _continued; } }   // v0.16.1: ClientAction.ContinueGame was returned for this join

        public Lifecycle() { State = MpState.Offline; Status = "Offline"; }

        void Set(MpState s, string status, double now) { State = s; Status = status; _since = now; WaitingForPrologue = false; }

        public void Fail(string error, double now) { Error = error; Set(MpState.Error, "Error: " + error, now); }
        public void ClearError() { if (State == MpState.Error) { Error = null; State = MpState.Offline; Status = "Offline"; WaitingForPrologue = false; } }

        // ---- host ----
        public string RequestHost(GameContext ctx, int port, double now)
        {
            var a = MenuRules.Host(ctx, State, Legacy, ClientModeSticky);
            if (!a.Enabled) return a.Reason;
            if (!NetConfig.ValidPort(port)) return "Enter a port from 1024 to 65535.";
            Error = null; _hostWorldEntered = false;
            Set(MpState.HostStarting, "Preparing session...", now);
            return null;
        }

        public void HostStarted(bool ok, string error, double now)
        {
            if (State != MpState.HostStarting) return;
            if (!ok) { Fail(error ?? "Couldn't start hosting.", now); return; }
            Set(MpState.HostArmed, ArmedText, now);
        }

        public const string ArmedText = "Session prepared. Load your save.";

        // Called every frame while hosting. Returns true when the session must end (host returned to the main menu after its
        // world was loaded). W4.2B.3: in the main menu before any world load the prepared session simply waits (HostArmed).
        public bool HostTick(GameContext ctx, string readinessReason, bool clientConnected, double now)
        {
            if (State != MpState.HostArmed && State != MpState.HostReady && State != MpState.HostWaiting && State != MpState.Connected) return false;
            if (ctx == GameContext.MainMenu)
            {
                if (!_hostWorldEntered) { if (State != MpState.HostArmed) Set(MpState.HostArmed, ArmedText, now); return false; }
                Set(MpState.Disconnecting, "Back at the main menu. Ending session...", now); return true;
            }
            _hostWorldEntered = true;   // loading or in the world
            if (clientConnected) { if (State != MpState.Connected) Set(MpState.Connected, "Player 2 connected", now); }
            else if (readinessReason == null) { if (State != MpState.HostReady) Set(MpState.HostReady, "Ready for Player 2", now); }
            else if (State != MpState.HostWaiting || !ReferenceEquals(_lastReason, readinessReason)) { _lastReason = readinessReason; Set(MpState.HostWaiting, "Joining paused: " + readinessReason, now); }
            return false;
        }

        // ---- client ----
        // W6A.2: developer test join (F10): address + port only; the developer key (JoinAuth.DevTestKey) replaces the code.
        public string RequestDevJoin(GameContext ctx, bool isolationAvailable, string host, string portText, out JoinRequest req, double now)
        {
            req = null;
            var a = MenuRules.Join(ctx, State, Legacy, isolationAvailable);
            if (!a.Enabled) return a.Reason;
            host = (host ?? "").Trim();
            if (!NetConfig.ValidConnectAddress(host)) return "Enter an IPv4 address or DNS name without a port.";
            int port;
            if (!NetConfig.TryParsePort(portText, out port)) return "Enter a port from 1024 to 65535.";
            req = new JoinRequest { Host = host, Port = port, Code = null };
            Error = null; _continued = false; _hostWaitSeen = false; _clientWorldEntered = false; _clientMenuSince = -1;
            Set(MpState.ClientConnecting, "Connecting to test host " + host + ":" + port + "...", now);
            return null;
        }

        public string RequestJoin(GameContext ctx, bool isolationAvailable, string host, string portText, string codeText, out JoinRequest req, double now)
        {
            req = null;
            var a = MenuRules.Join(ctx, State, Legacy, isolationAvailable);
            if (!a.Enabled) return a.Reason;
            host = (host ?? "").Trim();
            if (!NetConfig.ValidConnectAddress(host)) return "Enter an IPv4 address or DNS name without a port.";
            int port;
            if (!NetConfig.TryParsePort(portText, out port)) return "Enter a port from 1024 to 65535.";
            string code = JoinAuth.Normalize(codeText);
            if (code == null) return "Invalid join code. Check for typos.";
            req = new JoinRequest { Host = host, Port = port, Code = code };
            Error = null; _continued = false; _hostWaitSeen = false; _clientWorldEntered = false; _clientMenuSince = -1;
            Set(MpState.ClientConnecting, "Connecting to " + host + ":" + port + "...", now);
            return null;
        }

        // Called every frame while joining/connected. The caller executes the returned action and reports back with
        // IsolationArmed / IsolationFailed / SystemsConfirmed / GameContinued.
        public ClientAction ClientTick(GameContext ctx, ConnState node, RejectCode? lastReject, string fatal, string hostWait, bool worldSynced, double now)
        {
            return ClientTick(ctx, node, lastReject, fatal, hostWait, worldSynced, ConnectFailure.None, now);
        }

        // W7.2.1: `failure` = SessionNode.LastFailure; only the connect-timeout text depends on it.
        public ClientAction ClientTick(GameContext ctx, ConnState node, RejectCode? lastReject, string fatal, string hostWait, bool worldSynced, ConnectFailure failure, double now)
        {
            if (node == ConnState.Failed && (State == MpState.ClientConnecting || State == MpState.ClientPreparing
                || State == MpState.ClientSynchronizing || State == MpState.Connected))
            {
                Fail(Explain(fatal, lastReject), now);
                WaitingForPrologue = ctx == GameContext.MainMenu && lastReject == RejectCode.HostInPrologue;
                return ClientAction.GiveUp;
            }
            switch (State)
            {
                case MpState.ClientConnecting:
                    if (node == ConnState.Preparing) { Set(MpState.ClientPreparing, "Connected. Enabling save protection...", now); return ClientAction.ArmIsolation; }
                    if (node == ConnState.Connected && ClientModeSticky) { Set(MpState.ClientSynchronizing, "Syncing world data...", now); return ClientAction.None; }
                    if (ctx != GameContext.MainMenu) { Fail("You left the main menu while connecting.", now); return ClientAction.GiveUp; }
                    if (hostWait != null) { _hostWaitSeen = true; Status = "Host not ready yet. Retrying..."; }
                    if (now - _since > (_hostWaitSeen ? HostWaitTimeoutSeconds : ConnectTimeoutSeconds))
                    { Fail(_hostWaitSeen ? "Timed out waiting for the host to get ready." : TimeoutText(failure), now); return ClientAction.GiveUp; }
                    return ClientAction.None;
                case MpState.ClientPreparing:
                    return ClientAction.None;
                case MpState.ClientSynchronizing:
                    if (node == ConnState.Connected && worldSynced && ctx == GameContext.MainMenu && !_continued) { _continued = true; return ClientAction.ContinueGame; }
                    if (ctx == GameContext.Loading || ctx == GameContext.InWorld) { _clientWorldEntered = true; Set(MpState.Connected, "Connected as Player 2", now); return ClientAction.None; }
                    if (!worldSynced && now - _since > SyncTimeoutSeconds) { Fail("Didn't receive world data from the host.", now); return ClientAction.Abort; }
                    return ClientAction.None;
                case MpState.Connected:
                    if (ctx != GameContext.MainMenu) { _clientWorldEntered = true; _clientMenuSince = -1; }
                    else if (_clientWorldEntered)
                    {
                        // W4.2B.3: back in the main menu after playing = the session ends (rejoin from the main menu with F8)
                        if (_clientMenuSince < 0) { _clientMenuSince = now; Status = "Back at the main menu. Ending session..."; }
                        if (now - _clientMenuSince >= MenuLeaveGraceSeconds) { Set(MpState.Disconnecting, "Back at the main menu. Ending session...", now); return ClientAction.EndSession; }
                        return ClientAction.None;
                    }
                    Status = node == ConnState.Connected ? "Connected as Player 2" : "Connection lost. Reconnecting...";
                    return ClientAction.None;
            }
            return ClientAction.None;
        }

        public void IsolationArmed(double now) { ClientModeSticky = true; if (State == MpState.ClientPreparing) Status = "Save protection active. Starting multiplayer..."; }
        public void IsolationFailed(string why, double now) { Fail("Couldn't verify save protection: " + why, now); }
        public void SystemsConfirmed(double now) { if (State == MpState.ClientPreparing) Set(MpState.ClientSynchronizing, "Syncing world data...", now); }

        // ---- W4.2C.A multiplayer test campaign (host side) ----
        // True while THIS process has the isolated test-campaign host copy armed (MultiplayerMenu.PrepareTestCampaign).
        // Cancelling the prepared host in the main menu before any world was loaded releases it again (TestReleaseDue), so
        // the menu returns to the complete offline state: Join, normal Host and Test Host available. After a world was
        // loaded from the copy it stays process-sticky (restart for solo / Join), unchanged since W4.2B.2.
        public bool TestPrepared { get; private set; }
        public void TestCampaignPrepared() { TestPrepared = true; }
        public void TestCampaignReleased() { TestPrepared = false; }
        public bool TestReleaseDue(bool worldLoadedBefore) { return TestPrepared && !worldLoadedBefore && !ClientModeSticky && !Legacy && !Busy(); }

        public void Stopped(double now) { if (State != MpState.Error) Set(MpState.Offline, ClientModeSticky ? "Offline (Player 2 mode stays active until you restart)" : "Offline", now); }
        public void BeginStop(double now) { if (Busy()) Set(MpState.Disconnecting, "Ending session...", now); }
        public bool Busy() { return MenuRules.Busy(State); }
        public bool IsHostState { get { return State == MpState.HostStarting || State == MpState.HostArmed || State == MpState.HostReady || State == MpState.HostWaiting; } }

        // W9.3.5: shown to Player 2 when the host is still in the original single-player intro.
        public const string PrologueJoinText = "The host is currently completing the single-player prologue.\nYou can join once the prologue is finished.";

        public static string Explain(string fatal, RejectCode? reject)
        {
            if (reject.HasValue)
                switch (reject.Value)
                {
                    case RejectCode.AuthFailed: return "Incorrect or expired join code. Ask the host for a new invitation.";
                    case RejectCode.ProtocolMismatch: return "Network protocol mismatch. Both players need the same mod version. This PC is running " + ProtocolInfo.ModVersion + ".";
                    case RejectCode.ModVersionMismatch: return "Both players need the same mod version. This PC is running " + ProtocolInfo.ModVersion + ".";
                    case RejectCode.GameVersionMismatch: return "Both players need the same game version.";
                    case RejectCode.SessionFull: return "Player 2 is already connected.";
                    case RejectCode.RateLimited: return "Too many failed attempts. Wait 2 minutes and try again.";
                    case RejectCode.HostNotReady: return "The host is still preparing the session.";
                    case RejectCode.ScenarioInvalid: return "The host's story test is invalid. No more retries. Check F10 on the host PC.";
                    case RejectCode.HostInPrologue: return PrologueJoinText;
                }
            if (fatal != null)
            {
                if (fatal.StartsWith("AUTH_REQUIRED")) return "The host requires a join code.";
                if (fatal.StartsWith("HOST_NOT_AUTHENTICATED")) return "Couldn't verify the host's identity. Check the address.";
                if (fatal.StartsWith("PREPARATION_FAILED")) return "Session setup failed.";
                return "Connection refused.";
            }
            return "Connection failed.";
        }

        // W7.2.1: connect timeout text by the last observed failure. NoResponse names every possible cause because the client
        // cannot tell a host that is not listening from packets dropped on the way (only the host log can).
        public static string TimeoutText(ConnectFailure failure)
        {
            switch (failure)
            {
                case ConnectFailure.NoResponse: return "No response from the host. Check the host session, address, UDP port, router and firewall settings.";
                case ConnectFailure.DnsFailed: return "Couldn't resolve the host address. Check the name or use an IPv4 address.";
                case ConnectFailure.HandshakeTimeout: return "Reached the host, but the handshake timed out.";
                case ConnectFailure.ConnectionLost: return "Lost connection to the host during the handshake.";
                default: return "Connection timed out. Check the address, port and port forwarding.";
            }
        }
    }
}
