// QA3 supersedes all shared pursuit and passenger star presentation requirements.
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
        Run("09 no cross-player changes on simultaneous pursuit or arrest", Independent);
        Run("12 versions: protocol 67 / mod 0.1.0-alpha.2, message types 34..36 retired", Versions);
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

    // ------------------------------------------------------------------ 10

    // ------------------------------------------------------------------ 11

    // ------------------------------------------------------------------ 12
    static void Independent()
    {
        var book = new EncounterBook();
        bool life, pursuit;
        var a = new EncounterState { Slot = 1, Life = 1, Pursuit = 1, Active = true, Stars = 3 };
        var b = new EncounterState { Slot = 2, Life = 1, Pursuit = 1, Active = true, Stars = 1 };
        Expect(book.Apply(a, out life, out pursuit) && book.Apply(b, out life, out pursuit), "simultaneous");
        Expect(book.Get(1).Stars == 3 && book.Get(2).Stars == 1, "personal levels");
        var old = a;
        a.Life++; a.Active = false; a.Stars = 0;
        Expect(book.Apply(a, out life, out pursuit) && life && !book.Apply(old, out life, out pursuit), "arrest and stale report");
        Expect(book.Get(2).Stars == 1 && book.Get(2).Active && !book.Get(1).Active, "P2 unchanged");
    }

    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 67 && ProtocolInfo.ModVersion == "0.1.0-alpha.2", "protocol 67 / mod 0.1.0-alpha.2");
        var values = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(values.Count == values.Distinct().Count(), "message types unique");
        Expect(!values.Any(v => v >= 34 && v <= 36), "34..36 retired with the 0.37.x traffic sync (W11)");
    }
}
