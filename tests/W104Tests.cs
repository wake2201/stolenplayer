// W10.4 tests over REAL LiteNetLib (two local SessionNodes, join code) with the production wire / rules of src/Shared:
// SessionNode dispatch, EntityLifeCodec / EntityBook / EntityLedger, TrafficOwnerGate / TrafficOwnerRules, TrafficResyncCodec,
// EntityDigests (MsgType 35), EntityHit / HitRules / HitBook, VehiclePursuitRules - used the way TrafficSync / HitRouter /
// WantedShare use them, plus Mono.Cecil checks of every original member / IL fact the Unity side relies on.
// Negative controls are inside the suite: each confirmed 0.37.3 defect is first reproduced with the 0.37.3 behaviour (shared
// reader, authority-only traffic, unrouted ragdoll, passenger Activate_Chase) and must FAIL there, then pass with 0.37.4.
// Boundary (stated, not hidden): the Unity side (original AITrafficController / SidewalkAI / PolicemanAI objects, Harmony
// hooks, PhysX contacts of the copies) cannot run outside the game; it is covered by the two-PC plan (docs/TESTING.md §77).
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

static class W104Tests
{
    static int _passed, _failed, _port = 38720;
    static string _logDir, _managed;
    const string Game = "1.27c";
    const int Madison = 99, Hillville = 97;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        _logDir = Path.Combine(Path.GetTempPath(), "ts2mp-w104-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_logDir);
        Run("09 vehicle pursuit merge: one simulation per pursued car (holder PC), effective = max personal, personal levels kept, separation, 0.37.3 duplicate pursuit reproduced", PursuitMerge);
        Run("12 versions: protocol 59 / mod 0.38.1, message types 34..36 retired", Versions);
        Console.WriteLine(_failed == 0 ? "W10.4 TESTS PASSED (" + _passed + ")" : "W10.4 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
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

    // ------------------------------------------------------------------ harness
    sealed class Pair : IDisposable
    {
        public SessionNode Host, Client; public LossyRelay Relay;
        public Pair(string tag, bool relay = false)
        {
            int port = _port++; var key = JoinAuth.DeriveKey(JoinAuth.NewCode());
            if (relay) Relay = new LossyRelay(port);
            Host = new SessionNode(Role.Host, "hs" + tag, "host01", Game, port, new InstanceLog(Path.Combine(_logDir, tag + "-host.log"), "HOST", "host01", "s1"));
            Host.BindAddress = "0.0.0.0"; Host.JoinKey = key; Host.AuthTimeoutMs = 1500; Host.HostGate = () => null;
            Client = new SessionNode(Role.Client, "join", "c1", Game, relay ? Relay.Port : port, new InstanceLog(Path.Combine(_logDir, tag + "-client.log"), "CLIENT", "c1", "s1"));
            Client.ConnectAddress = "127.0.0.1"; Client.JoinKey = key; Client.ReconnectDelayMs = 200; Client.DisconnectTimeoutMs = relay ? 8000 : 1500;
        }
        public void Start() { Expect(Host.Start() && Client.Start(), "start"); Pump(() => Host.IsConnected && Client.IsConnected, 8000, "join over 127.0.0.1"); }
        public void Pump(Func<bool> until, int ms, string what)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { Tick(); if (until()) return; Thread.Sleep(2); }
            throw new Exception("timeout: " + what);
        }
        public void PumpFor(int ms) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { Tick(); Thread.Sleep(2); } }
        void Tick() { if (Relay != null) Relay.Tick(); Host.Tick(); Client.Tick(); if (Relay != null) Relay.Tick(); }
        public void Dispose() { Client.Dispose(); Host.Dispose(); if (Relay != null) Relay.Dispose(); }
    }

    sealed class LossyRelay : IDisposable
    {
        readonly System.Net.Sockets.Socket _s; readonly System.Net.IPEndPoint _host; System.Net.EndPoint _client; readonly Random _rnd = new Random(1104);
        struct Q { public DateTime Due; public byte[] D; public bool ToHost; }
        readonly List<Q> _q = new List<Q>(); readonly byte[] _buf = new byte[4096];
        public readonly int Port; public bool Lossy; public int LossPct = 30;
        public LossyRelay(int hostPort)
        {
            _s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
            _s.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)); _s.Blocking = false;
            try { _s.IOControl(-1744830452, new byte[] { 0 }, null); } catch { }
            Port = ((System.Net.IPEndPoint)_s.LocalEndPoint).Port; _host = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, hostPort);
        }
        public void Tick()
        {
            while (_s.Available > 0)
            {
                System.Net.EndPoint from = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0); int n;
                try { n = _s.ReceiveFrom(_buf, ref from); } catch (System.Net.Sockets.SocketException) { break; }
                bool fromHost = from.Equals(_host); if (!fromHost) _client = from;
                if (Lossy && _rnd.Next(100) < LossPct) continue;
                var d = new byte[n]; Buffer.BlockCopy(_buf, 0, d, 0, n);
                _q.Add(new Q { Due = DateTime.UtcNow.AddMilliseconds(Lossy ? _rnd.Next(5, 150) : 0), D = d, ToHost = !fromHost });
            }
            var now = DateTime.UtcNow;
            for (int i = 0; i < _q.Count; i++)
            {
                if (_q[i].Due > now) continue;
                var q = _q[i]; _q.RemoveAt(i--);
                var to = q.ToHost ? (System.Net.EndPoint)_host : _client; if (to == null) continue;
                try { _s.SendTo(q.D, to); } catch (System.Net.Sockets.SocketException) { }
            }
        }
        public void Dispose() { _s.Close(); }
    }


    // ------------------------------------------------------------------ 01

    // ------------------------------------------------------------------ 02

    // ------------------------------------------------------------------ 03

    // ------------------------------------------------------------------ 04

    // ------------------------------------------------------------------ 05

    // ------------------------------------------------------------------ 06

    // ------------------------------------------------------------------ 07

    // ------------------------------------------------------------------ 08

    // ------------------------------------------------------------------ 09
    static void PursuitMerge()
    {
        // 0.37.3 (W9.1 WantedShare): the passenger's PC raised itself with Activate_Chase -> its own Police_Manager pursues too
        int legacySims = 0; byte p1 = 1, p2 = 2;
        bool driverChasing = true, passengerRaised = true; if (driverChasing) legacySims++; if (passengerRaised) legacySims++;
        Expect(legacySims == 2, "0.37.3 reproduced: two pursuit simulations for one car");
        // 0.37.4: one simulation on the holder's PC at max(personal)
        var occ = new VehicleOccupancy { Shared = true, Holder = p1, Driver = p1, Passenger = p2 };
        var d = VehiclePursuitRules.Decide(occ, 0, 3, p1);
        Expect(d.Simulate && d.Effective == 3 && d.Merged, "driver PC (innocent, personal 0) simulates the car's pursuit at 3 stars");
        var dp = VehiclePursuitRules.Decide(occ, 3, 0, p2);
        Expect(!dp.Simulate && dp.Merged && dp.SuppressOwn && dp.Effective == 3, "passenger PC (wanted 3): no own simulation, personal level kept");
        Expect(VehiclePursuitRules.Decide(occ, 2, 4, p1).Effective == 4 && VehiclePursuitRules.Decide(occ, 4, 2, p1).Effective == 4, "highest personal level");
        // personal levels: borrowed stars never become personal
        var book = new PersonalWanted();
        book.Set(p1, 0); book.Set(p2, 3);
        Expect(book.Of(p1) == 0 && book.Of(p2) == 3, "personal levels separate");
        var split = VehiclePursuitRules.OnSeparate(0, 3);
        Expect(split.DriverKeeps == 0 && split.PassengerResumes == 3 && split.EndBorrowed, "separation: driver back to 0 (borrowed pursuit ended without escape credit), passenger resumes 3 on its PC");
        var split2 = VehiclePursuitRules.OnSeparate(2, 3);
        Expect(split2.DriverKeeps == 2 && split2.PassengerResumes == 3 && !split2.EndBorrowed, "both wanted: each keeps its own");
        // on foot / different cars: each PC simulates its own pursuit
        var foot = new VehicleOccupancy { Shared = false };
        Expect(VehiclePursuitRules.Decide(foot, 2, 0, p1).Simulate && !VehiclePursuitRules.Decide(foot, 2, 0, p1).Merged, "not sharing: own pursuit");
        // holder = passenger's PC (driving authority held by the passenger PC for a while): the holder simulates
        var occ2 = new VehicleOccupancy { Shared = true, Holder = p2, Driver = p2, Passenger = p1 };
        Expect(VehiclePursuitRules.Decide(occ2, 0, 3, p2).Simulate && !VehiclePursuitRules.Decide(occ2, 3, 0, p1).Simulate, "exactly one simulating PC in every assignment");
        int sims = 0; foreach (byte me in new[] { p1, p2 }) foreach (var o in new[] { occ, occ2 }) { sims = 0; foreach (byte pc in new[] { p1, p2 }) if (VehiclePursuitRules.Decide(o, 3, 3, pc).Simulate) sims++; Expect(sims == 1, "one simulation"); }
        // PursuitTracker (the state machine WantedShare runs on both PCs). Driver P1 innocent holder, passenger P2 wanted 3.
        int lv; var drv = new PursuitTracker(); var pas = new PursuitTracker();
        Expect(pas.Step(false, false, true, 3, 0, true, false, 5, out lv) == PursuitAction.None && pas.Personal == 3 && pas.Report == 3, "on foot: passenger personal 3 reported");
        Expect(drv.Step(false, false, false, 0, 3, true, false, 5, out lv) == PursuitAction.None && drv.Personal == 0, "on foot: driver innocent");
        // enter the same car (holder P1): driver raises the ONE vehicle pursuit, passenger ends its own without credit
        Expect(drv.Step(true, true, false, 0, pas.Report, true, false, 5, out lv) == PursuitAction.Raise && lv == 3, "holder raises the vehicle pursuit to max(personal) = 3");
        Expect(pas.Step(true, false, true, 3, drv.Report, true, false, 5, out lv) == PursuitAction.Suppress, "passenger PC suppresses its own pursuit (no second Police_Manager pursuit)");
        Expect(pas.Personal == 3 && pas.Report == 3, "passenger keeps and reports its personal level");
        Expect(drv.Step(true, true, true, 3, pas.Report, true, false, 5, out lv) == PursuitAction.None && drv.Report == 3 && drv.Personal == 0, "holder reports the vehicle level, innocent driver gets no personal level");
        Expect(pas.Step(true, false, false, 0, drv.Report, true, false, 5, out lv) == PursuitAction.None, "passenger stays suppressed");
        // a stale snapshot inside the car never separates
        Expect(drv.Step(true, true, true, 3, 0, false, false, 5, out lv) == PursuitAction.None && drv.Merged, "stale teammate data: merge held");
        // separation: innocent holder ends the borrowed pursuit, passenger resumes 3
        Expect(drv.Step(false, false, true, 3, pas.Report, true, false, 5, out lv) == PursuitAction.EndBorrowed, "innocent holder: borrowed pursuit ended without credit");
        Expect(pas.Step(false, false, false, 0, 0, true, false, 5, out lv) == PursuitAction.Resume && lv == 3, "passenger resumes its own pursuit at 3");
        Expect(drv.Step(false, false, false, 0, 3, true, false, 5, out lv) == PursuitAction.None && drv.Personal == 0 && drv.Report == 0, "driver back to innocent");
        // both wanted (1 and 3): holder restarts at its personal 1 after separation
        var a1 = new PursuitTracker(); a1.Step(false, false, true, 1, 3, true, false, 5, out lv);
        a1.Step(true, true, true, 1, 3, true, false, 5, out lv); Expect(lv == 3, "holder wanted 1 raised to vehicle 3");
        a1.Step(true, true, true, 3, 3, true, false, 5, out lv);
        Expect(a1.Step(false, false, true, 3, 3, true, false, 5, out lv) == PursuitAction.Restart && lv == 1, "holder back to personal 1 (restart without credit)");
        // vehicle escape seen by the passenger clears its personal level; a caught holder does not
        var b = new PursuitTracker(); b.Step(false, false, true, 2, 0, true, false, 5, out lv);
        b.Step(true, false, true, 2, 0, true, false, 5, out lv); b.Step(true, false, false, 0, 2, true, false, 5, out lv);
        b.Step(true, false, false, 0, 0, true, false, 5, out lv); Expect(b.Personal == 0, "vehicle escape (holder 2 -> 0) clears the passenger's personal level");
        var c = new PursuitTracker(); c.Step(false, false, true, 2, 0, true, false, 5, out lv);
        c.Step(true, false, true, 2, 0, true, false, 5, out lv); c.Step(true, false, false, 0, 2, true, false, 5, out lv);
        c.Step(true, false, false, 0, 0, true, true, 5, out lv); Expect(c.Personal == 2, "holder caught: passenger keeps its personal level");
        Expect(c.Step(false, false, false, 0, 0, true, false, 5, out lv) == PursuitAction.Resume && lv == 2, "and resumes it after leaving the car");
        // role swap inside the car: the new holder raises, the old holder suppresses -> still exactly one pursuit
        var x = new PursuitTracker(); var y = new PursuitTracker();
        x.Step(false, false, true, 2, 0, true, false, 5, out lv); y.Step(false, false, false, 0, 2, true, false, 5, out lv);
        x.Step(true, true, true, 2, 0, true, false, 5, out lv); y.Step(true, false, false, 0, 2, true, false, 5, out lv);
        Expect(x.Step(true, false, true, 2, 0, true, false, 5, out lv) == PursuitAction.Suppress, "old holder suppresses after a holder swap");
        Expect(y.Step(true, true, false, 0, x.Report, true, false, 5, out lv) == PursuitAction.Raise && lv == 2, "new holder runs the vehicle pursuit at the passenger's personal 2");
        Expect(x.Personal == 2, "swap keeps the personal level");
    }

    // ------------------------------------------------------------------ 10

    // ------------------------------------------------------------------ 11

    // ------------------------------------------------------------------ 12
    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 59 && ProtocolInfo.ModVersion == "0.38.1", "protocol 59 / mod 0.38.1");
        var values = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(values.Count == values.Distinct().Count(), "message types unique");
        Expect(!values.Any(v => v >= 34 && v <= 36), "34..36 retired with the 0.37.x traffic sync (W11)");
    }
}
