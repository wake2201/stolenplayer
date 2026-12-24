// 0.1.10 item 1: one transport wake-up per sending frame, over the real SessionNode and real UDP loopback sockets.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;

static partial class V0110Tests
{
    static partial void RegisterNet()
    {
        Run("N.01 Flush: at most one wake-up per frame, only after a queued packet; none before start, after stop or without a peer", FlushOnce);
        Run("N.02 25 % loss both ways through a UDP relay: every reliable message once and in order, sequenced never goes back, with Flush every frame", FlushLoss);
        Run("N.03 handshake, disconnect and a second join work with Flush every frame", FlushLifecycle);
        Run("N.04 wiring: one Flush per LateUpdate, also while loading; every send path marks the frame", FlushWiring);
    }

    static SessionNode Node(Role role, int port, string id)
    {
        var n = new SessionNode(role, "s", id, "1.27c", port, new InstanceLog(Path.Combine(_logDir, id + port + ".log"), "T", id, "s"));
        n.BindAddress = "127.0.0.1"; n.ConnectAddress = "127.0.0.1"; n.ReconnectDelayMs = 200; n.DisconnectTimeoutMs = 3000;
        return n;
    }
    static int FreePort() { using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)) { s.Bind(new IPEndPoint(IPAddress.Loopback, 0)); return ((IPEndPoint)s.LocalEndPoint).Port; } }
    static void Frames(Func<bool> until, int ms, string what, params SessionNode[] nodes)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { foreach (var n in nodes) n.Tick(); foreach (var n in nodes) n.Flush(); if (until()) return; Thread.Sleep(5); }
        throw new Exception("timeout: " + what);
    }
    static NetDataWriter Msg(int v) { var w = new NetDataWriter(); w.Put((byte)200); w.Put(v); return w; }

    static void FlushOnce()
    {
        int port = FreePort();
        using (var h = Node(Role.Host, port, "h")) using (var c = Node(Role.Client, port, "c"))
        {
            h.Flush(); Expect(h.Flushes == 0, "not started");
            Expect(h.Start() && c.Start(), "start"); h.Flush(); Expect(h.Flushes == 0, "nothing queued");
            c.Send(Msg(1), DeliveryMethod.ReliableOrdered, 0); c.Flush(); Expect(c.Flushes == 0, "a refused send (not connected) wakes nothing");
            Frames(() => h.IsConnected && c.IsConnected, 5000, "connect", h, c);
            int got = 0; h.MessageReceived += (p, t, r) => { if (t == 200) got++; };
            long f = c.Flushes; for (int i = 0; i < 40; i++) c.Send(Msg(i), DeliveryMethod.ReliableOrdered, 0);
            c.Flush(); c.Flush(); c.Flush(); Expect(c.Flushes == f + 1, "40 packets, three calls: one wake-up, was " + (c.Flushes - f));
            Frames(() => got == 40, 3000, "40 messages", h);
            c.Send(Msg(1), DeliveryMethod.ReliableOrdered, 0); long before = c.Flushes; c.Dispose(); c.Flush(); Expect(c.Flushes == before, "queued, then disposed: no wake-up on a stopped socket");
        }
    }

    // Client -> relay -> host. Drops datagrams at random after the join.
    sealed class Relay : IDisposable
    {
        readonly Socket _front, _back; readonly IPEndPoint _host; EndPoint _client; readonly Random _rnd = new Random(7); volatile bool _stop; public volatile bool Lossy; public int Dropped;
        public readonly int Port;
        public Relay(int hostPort)
        {
            _host = new IPEndPoint(IPAddress.Loopback, hostPort);
            _front = New(); _back = New(); Port = ((IPEndPoint)_front.LocalEndPoint).Port;
            new Thread(() => Pump(_front, true)) { IsBackground = true }.Start(); new Thread(() => Pump(_back, false)) { IsBackground = true }.Start();
        }
        static Socket New() { var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveTimeout = 200 }; s.Bind(new IPEndPoint(IPAddress.Loopback, 0)); return s; }
        void Pump(Socket from, bool up)
        {
            var b = new byte[2048];
            while (!_stop)
            {
                EndPoint ep = new IPEndPoint(IPAddress.Any, 0); int n;
                try { n = from.ReceiveFrom(b, ref ep); } catch (SocketException) { continue; } catch (ObjectDisposedException) { return; }
                if (up) _client = ep;
                bool drop; lock (_rnd) drop = Lossy && _rnd.Next(100) < 25; if (drop) { Interlocked.Increment(ref Dropped); continue; }
                try { if (up) _back.SendTo(b, n, SocketFlags.None, _host); else if (_client != null) _front.SendTo(b, n, SocketFlags.None, _client); } catch { }
            }
        }
        public void Dispose() { _stop = true; _front.Close(); _back.Close(); }
    }

    static void FlushLoss()
    {
        int port = FreePort();
        using (var h = Node(Role.Host, port, "lh")) using (var relay = new Relay(port)) using (var c = Node(Role.Client, relay.Port, "lc"))
        {
            Expect(h.Start() && c.Start(), "start"); Frames(() => h.IsConnected && c.IsConnected, 5000, "connect", h, c);
            var rel = new List<int>(); int lastSeq = -1, seqGot = 0; bool back = false;
            h.MessageReceived += (p, t, r) => { if (t != 200) return; int v = r.GetInt(); if (v < 100000) rel.Add(v); else { v -= 100000; if (v <= lastSeq) back = true; lastSeq = v; seqGot++; } };
            relay.Lossy = true; int sent = 0;
            Frames(() => { if (sent < 300) { c.Send(Msg(sent), DeliveryMethod.ReliableOrdered, 0); c.Send(Msg(100000 + sent), DeliveryMethod.Sequenced, 1); sent++; } return rel.Count >= 300; }, 20000, "300 reliable messages, got " + rel.Count, h, c);
            for (int i = 0; i < 300; i++) Expect(rel[i] == i, "reliable order at " + i);
            for (int i = 0; i < 60; i++) { h.Tick(); c.Tick(); h.Flush(); c.Flush(); Thread.Sleep(5); }   // late duplicates would arrive now
            Expect(rel.Count == 300 && !back && seqGot > 100 && relay.Dropped > 50, "once, sequenced forward only: rel " + rel.Count + " seq " + seqGot + " dropped " + relay.Dropped);
            Expect(h.IsConnected && c.IsConnected, "still connected");
        }
    }

    static void FlushLifecycle()
    {
        int port = FreePort();
        using (var h = Node(Role.Host, port, "rh"))
        {
            Expect(h.Start(), "host");
            for (int round = 1; round <= 2; round++)
                using (var c = Node(Role.Client, port, "rc" + round))
                {
                    Expect(c.Start(), "client " + round); Frames(() => h.IsConnected && c.IsConnected, 5000, "join " + round, h, c);
                    c.Send(Msg(1), DeliveryMethod.ReliableOrdered, 0); c.Flush(); c.Dispose(); c.Dispose();
                    Frames(() => !h.IsConnected, 5000, "leave " + round, h);
                    h.Send(Msg(2), DeliveryMethod.ReliableOrdered, 0); long f = h.Flushes; h.Flush(); Expect(h.Flushes == f, "no peer: nothing queued");
                }
            Expect(h.HandshakesCompleted == 2, "two joins");
        }
    }

    static void FlushWiring()
    {
        var p = Src(@"Plugin\Plugin.cs"); var late = Member(p, "void LateUpdate()");
        Expect(late.Contains("LoadGate.Suspended) { FlushNode(); return; }") && late.IndexOf("LateBody();") < late.LastIndexOf("FlushNode();"), "after all sends of the frame, and while loading");
        Expect(p.Split(new[] { "_node.Flush()" }, StringSplitOptions.None).Length == 2, "one call site");
        var s = Src(@"Shared\SessionNode.cs");
        foreach (var line in s.Split('\n')) if (line.Contains("eer.Send(w,")) Expect(line.Contains("_queued = true"), "send path without the mark: " + line.Trim());
        Expect(s.Split(new[] { "TriggerUpdate()" }, StringSplitOptions.None).Length == 2, "one trigger, never per packet");
    }
}
