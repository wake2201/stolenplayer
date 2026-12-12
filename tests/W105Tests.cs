// W10.5 tests: the 0.37.4 two-PC failures reproduced with the 0.37.4 rules (negative controls - each must FAIL there) and fixed
// with the production rules of src/Shared (TrafficVariants / TrafficCatalog / TrafficFleetRules / ReplicaAudit / WantedHudRules /
// PursuitTracker.Display) over REAL LiteNetLib (two local SessionNodes, join code), plus Mono.Cecil checks of every original
// member / IL fact the Unity side relies on.
// Evidence being reproduced (logs 20261211-211347_game_9588 host, 20261211-211403_game_6272 client, MadisonSt, 0.37.4):
//   owners "missedEnable 4 variantUnknown 4", viewers "copyFailed 4 replicated 0", client "unmapped 7514", digest "match";
//   client "gatePooled 4 activeOriginals 0" (own fleet parked for good); P2 "merged ... this PC suppresses its own" and no stars.
// Boundary (stated, not hidden): Instantiate / Strip / renderers of real traffic prefabs, the original HUD objects and the
// AITrafficController job system only exist inside the game. Those run in the in-game SELFTEST (NpcWorld.SelfTest, every 30 s
// and F10) and the two-PC plan (docs/TESTING.md section 78).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LiteNetLib;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W105Tests
{
    static int _passed, _failed, _port = 38920;
    static string _logDir, _managed;
    const string Game = "1.27c";
    const int Madison = 99;
    // Names as the original produces them: route prefab instances ("(Clone)") vs the controller's trafficPrefabs. The real prefab
    // names are scene data (not in IL); the rule under test is independent of the actual strings.
    static readonly string[] ControllerPrefabs = { "Sedan_Blue", "Van_White" };
    static readonly string[] RouteCars = { "Taxi_Route(Clone)", "Hatch_Route(Clone)", "Taxi_Route(Clone)", "Pickup_Route(Clone)" };

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        _logDir = Path.Combine(Path.GetTempPath(), "ts2mp-w105-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_logDir);
        Run("06 passenger wanted HUD: 0.37.4 passenger displays nothing (reproduced); Display = holder's vehicle level, HUD plan show / update / hide / release, separation", WantedHud);
        Run("09 versions: protocol 58 / mod 0.38.0", Versions);
        Console.WriteLine(_failed == 0 ? "W10.5 TESTS PASSED (" + _passed + ")" : "W10.5 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        Console.WriteLine("      logs: " + _logDir);
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }
    static void Info(string s) { Console.WriteLine("      " + s); }

    sealed class Pair : IDisposable
    {
        public SessionNode Host, Client;
        public Pair(string tag)
        {
            int port = _port++; var key = JoinAuth.DeriveKey(JoinAuth.NewCode());
            Host = new SessionNode(Role.Host, "hs" + tag, "host01", Game, port, new InstanceLog(Path.Combine(_logDir, tag + "-host.log"), "HOST", "host01", "s1"));
            Host.BindAddress = "0.0.0.0"; Host.JoinKey = key; Host.AuthTimeoutMs = 1500; Host.HostGate = () => null;
            Client = new SessionNode(Role.Client, "join", "c1", Game, port, new InstanceLog(Path.Combine(_logDir, tag + "-client.log"), "CLIENT", "c1", "s1"));
            Client.ConnectAddress = "127.0.0.1"; Client.JoinKey = key; Client.ReconnectDelayMs = 200; Client.DisconnectTimeoutMs = 1500;
        }
        public void Start() { Expect(Host.Start() && Client.Start(), "start"); Pump(() => Host.IsConnected && Client.IsConnected, 8000, "join over 127.0.0.1"); }
        public void Pump(Func<bool> until, int ms, string what)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { Host.Tick(); Client.Tick(); if (until()) return; Thread.Sleep(2); }
            throw new Exception("timeout: " + what);
        }
        public void PumpFor(int ms) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { Host.Tick(); Client.Tick(); Thread.Sleep(2); } }
        public void Dispose() { Client.Dispose(); Host.Dispose(); }
    }



    // ------------------------------------------------------------------ 01

    // ------------------------------------------------------------------ 02

    // ------------------------------------------------------------------ 03

    // ------------------------------------------------------------------ 04

    // ------------------------------------------------------------------ 05

    // ------------------------------------------------------------------ 06
    static void WantedHud()
    {
        // 0.37.4 passenger: merged, holder P1 reports 2 -> passenger tracker Report = its personal 0, nothing shown (no Display)
        var pass = new PursuitTracker(); int lvl;
        pass.Step(true, false, false, 0, 1, true, false, 3, out lvl);
        var a = pass.Step(true, false, false, 0, 2, true, false, 3, out lvl);
        Expect(pass.Merged && !pass.Holder && pass.Report == 0 && a == PursuitAction.None, "passenger never raises (W10.4 kept)");
        Info("0.37.4 passenger HUD source: Report " + pass.Report + " (the only level 0.37.4 had) -> nothing shown; 0.37.5 Display " + pass.Display);
        Expect(pass.Report == 0, "negative control: the 0.37.4 passenger had only level 0 to show");
        Expect(pass.Display == 2, "Display = holder's vehicle level");
        // holder shows its own pursuit
        var hold = new PursuitTracker();
        hold.Step(true, true, true, 2, 0, true, false, 3, out lvl);
        Expect(hold.Display == 2 && hold.Report == 2, "holder display = own");
        // HUD plan
        Expect(WantedHudRules.Plan(0, 2, false) == HudAction.Show && WantedHudRules.Plan(2, 2, false) == HudAction.None && WantedHudRules.Plan(1, 2, false) == HudAction.Update, "show / none / update");
        Expect(WantedHudRules.Plan(2, 0, false) == HudAction.Hide && WantedHudRules.Plan(0, 0, false) == HudAction.None, "hide once");
        Expect(WantedHudRules.Plan(2, 2, true) == HudAction.Release && WantedHudRules.Plan(0, 2, true) == HudAction.None, "own pursuit owns the HUD (release, no hide)");
        // separation: passenger with personal 0 -> display 0 (hide); passenger with personal 1 -> Resume, own UI
        a = pass.Step(false, false, false, 0, 2, true, false, 3, out lvl);
        Expect(!pass.Merged && pass.Display == 0 && a == PursuitAction.None, "separated innocent passenger: nothing shown");
        var guilty = new PursuitTracker();
        guilty.Step(false, false, true, 1, 0, true, false, 3, out lvl);
        guilty.Step(true, false, true, 1, 2, true, false, 3, out lvl);   // -> Suppress (own pursuit ended)
        guilty.Step(true, false, false, 0, 2, true, false, 3, out lvl);
        Expect(guilty.Display == 2 && guilty.Personal == 1, "suppressed passenger shows the vehicle level, keeps personal 1");
        a = guilty.Step(false, false, false, 0, 2, true, false, 3, out lvl);
        Expect(a == PursuitAction.Resume && lvl == 1 && guilty.Display == 0, "separation resumes its own pursuit (own UI)");
        // a stale snapshot inside the shared car holds the display
        pass.Reset(); pass.Step(true, false, false, 0, 2, true, false, 3, out lvl); pass.Step(true, false, false, 0, 0, false, false, 3, out lvl);
        Expect(pass.Display == 2, "stale snapshot holds the shown level");
        // simulation: passenger HUD over a full merged pursuit (levels 1 -> 2 -> escape 0)
        int shown = 0; var seq = new List<HudAction>();
        pass.Reset();
        foreach (var t in new[] { 0, 1, 1, 2, 2, 0 })
        {
            pass.Step(true, false, false, 0, t, true, false, 3, out lvl);
            var act = WantedHudRules.Plan(shown, pass.Display, false); seq.Add(act);
            if (act == HudAction.Show || act == HudAction.Update) shown = pass.Display; else if (act == HudAction.Hide || act == HudAction.Release) shown = 0;
        }
        Expect(string.Join(",", seq.Select(x => x.ToString()).ToArray()) == "None,Show,None,Update,None,Hide", "HUD sequence " + string.Join(",", seq.Select(x => x.ToString()).ToArray()));
    }

    // ------------------------------------------------------------------ 07

    // ------------------------------------------------------------------ 08

    // ------------------------------------------------------------------ 09
    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 58 && ProtocolInfo.ModVersion == "0.38.0", "protocol 58 / mod 0.38.0");
        var values = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(values.Count == values.Distinct().Count(), "message types unique");
    }
}
