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
        Run("06 personal stars and pursuit flag remain distinct on wire", Personal);
        Run("09 versions: protocol 67 / mod 0.1.0-alpha.1", Versions);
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

    // ------------------------------------------------------------------ 07

    // ------------------------------------------------------------------ 08

    // ------------------------------------------------------------------ 09
    static void Personal()
    {
        for (byte stars = 0; stars <= 3; stars++)
        foreach (bool active in new[] { true, false })
        {
            var a = new PlayerSnapshot { Slot = 1, Stars = stars, Life = active ? LifeFlags.Pursuit : (LifeFlags)0 };
            var w = new LiteNetLib.Utils.NetDataWriter();
            PlayerStateCodec.Write(w, a);
            var r = new LiteNetLib.Utils.NetDataReader(w.CopyData()); r.GetByte();
            PlayerSnapshot b;
            Expect(PlayerStateCodec.TryRead(r, out b) && b.Stars == stars && b.Life == a.Life, "personal level round trip");
            Expect(SeatSafety.Clear(b.Stars, (b.Life & LifeFlags.Pursuit) != 0) == (!active && stars == 0), "seat guard");
        }
    }

    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 67 && ProtocolInfo.ModVersion == "0.1.0-alpha.1", "protocol 67 / mod 0.1.0-alpha.1");
        var values = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(values.Count == values.Distinct().Count(), "message types unique");
    }
}
