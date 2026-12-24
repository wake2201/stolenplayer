// 0.1.4 micro-measurements of shared hot paths (not a pass / fail suite; .NET Framework x64, not the game's Mono runtime: compare
// before / after, do not read the numbers as in-game cost). Usage: TS2MP.PerfBench.exe [net]
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;

static class PerfBench
{
    static void M(string name, int n, Action a)
    {
        for (int i = 0; i < n / 10 + 1; i++) a(); double best = double.MaxValue; long bytes = 0;
        for (int round = 0; round < 7; round++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); long b0 = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize, t0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < n; i++) a();
            double us = (Stopwatch.GetTimestamp() - t0) * 1e6 / Stopwatch.Frequency / n; GC.Collect(); bytes = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - b0; if (us < best) best = us;
        }
        Console.WriteLine(name.PadRight(64) + best.ToString("0.000").PadLeft(10) + " us" + ((double)bytes / n).ToString("0").PadLeft(8) + " B");
    }
    static World2 w;
    static string Fmt(float h) { return string.Format("{0:00}:{1:00}", (int)h, (int)((h % 1) * 60)); }
    sealed class Flags { public bool A = true, B, C = true, D, E, F; }
    sealed class World2
    {
        readonly WorldHost _wh = new WorldHost(5) { FallbackHours = 8f }; double _now = 1; int _serial = 1;
        public World2() { _wh.SetPlayerRegion(1, 93, 0); _wh.SetPlayerRegion(2, 93, 0); Enter(1); Enter(2); Init(); }
        void Enter(byte s) { string why; _wh.ObjectScene(s, new ObjectSceneReport { Ns = 93, Serial = ++_serial, Digest = 1 }, _now, out why); }
        void Init() { string why; _wh.ObjectInit(1, new ObjectInitChunk { Ns = 93, Epoch = _wh.Objects.EpochOf(93), Index = 0, Count = 1 }, _now, out why); }
        public void Reset(ref ushort at) { string why; _now += 1; if (_wh.JailCaught(1, at, _now, out why) != ProposalCode.Accepted) throw new Exception(why); at = _wh.JailAttemptNow.Attempt; Enter(1); Init(); Enter(2); _wh.JailReady(1, at, out why); _wh.JailReady(2, at, out why); if (_wh.JailAttemptNow.Phase != JailPhase.Active) throw new Exception(why); _wh.Outbox.Clear(); }
    }
    // 0.1.10: one-way delay Send -> receiving SessionNode over loopback, without (0.1.9) and with one Flush per frame. Streams of one driving
    // player: 39 B snapshot + 71 B vehicle at 20 Hz, 360 B NPC states at 10 Hz. The receiver polls in a tight loop (its frame wait is not included).
    static void Net(int fps, int mode, int seconds)   // 0 = 0.1.9, 1 = + Flush, 2 = + SendSchedule
    {
        bool flush = mode > 0, plan = mode > 1; string dir = Path.Combine(Path.GetTempPath(), "ts2mp-bench-" + Guid.NewGuid().ToString("N")); int port;
        using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)) { s.Bind(new IPEndPoint(IPAddress.Loopback, 0)); port = ((IPEndPoint)s.LocalEndPoint).Port; }
        var h = new SessionNode(Role.Host, "s", "h", "1.27c", port, new InstanceLog(Path.Combine(dir, "h.log"), "T", "h", "s")); var c = new SessionNode(Role.Client, "s", "c", "1.27c", port, new InstanceLog(Path.Combine(dir, "c.log"), "T", "c", "s"));
        h.Start(); c.Start(); while (!h.IsConnected || !c.IsConnected) { h.Tick(); c.Tick(); Thread.Sleep(5); }
        var lat = new System.Collections.Generic.List<double>(200 * seconds); bool stop = false;
        c.MessageReceived += (p, t, r) => { if (t == 200) lat.Add((Stopwatch.GetTimestamp() - r.GetLong()) * 1000.0 / Stopwatch.Frequency); };
        var rx = new Thread(() => { while (!Volatile.Read(ref stop)) { c.Tick(); Thread.SpinWait(200); } }) { IsBackground = true }; rx.Start(); Thread.Sleep(300);
        var w = new NetDataWriter(); Action<int, DeliveryMethod, byte> put = (n, m, ch) => { w.Reset(); w.Put((byte)200); w.Put(Stopwatch.GetTimestamp()); while (w.Length < n) w.Put((byte)1); h.TrySend(w, m, ch); };
        long p0 = h.PacketsOut, b0 = h.BytesSent, f0 = h.Flushes, ft = 0; double n1 = 0, n2 = 0; var sw = Stopwatch.StartNew();
        for (int k = 1; sw.ElapsedMilliseconds < seconds * 1000; k++)
        {
            double now = sw.Elapsed.TotalMilliseconds; h.Tick();
            if (now >= n1) { n1 = plan ? SendSchedule.Next(n1, now, 50) : now + 50; put(39, DeliveryMethod.Sequenced, 1); put(71, DeliveryMethod.Sequenced, 2); }
            if (now >= n2) { n2 = now + 100; put(360, DeliveryMethod.Unreliable, 1); }
            if (flush) { long t0 = Stopwatch.GetTimestamp(); h.Flush(); ft += Stopwatch.GetTimestamp() - t0; }
            while (sw.Elapsed.TotalMilliseconds < k * 1000.0 / fps) Thread.SpinWait(50);
        }
        long fl = h.Flushes - f0; double pps = (h.PacketsOut - p0) / (double)seconds, bps = (h.BytesSent - b0) / (double)seconds; Thread.Sleep(100); Volatile.Write(ref stop, true); rx.Join(); lat.Sort();
        Console.WriteLine(("transport delay " + fps + " fps " + (plan ? "0.1.10 Flush + schedule" : flush ? "Flush only" : "0.1.9")).PadRight(46) + " n=" + lat.Count + " mean=" + lat.Average().ToString("0.00") + " p50=" + lat[lat.Count / 2].ToString("0.00") + " p95=" + lat[(int)(lat.Count * .95)].ToString("0.00") + " max=" + lat[lat.Count - 1].ToString("0.0")
            + " ms | " + pps.ToString("0.0") + " datagrams/s " + bps.ToString("0") + " B/s" + (fl > 0 ? " | " + (fl / (double)seconds).ToString("0.0") + " wake-ups/s, " + (ft * 1e6 / Stopwatch.Frequency / fl).ToString("0.0") + " us each" : ""));
        h.Dispose(); c.Dispose(); try { Directory.Delete(dir, true); } catch { }
    }
    static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "net") { foreach (int fps in new[] { 30, 60, 110, 144 }) for (int m = 0; m < 3; m++) Net(fps, m, 10); return; }
        AppDomain.MonitoringIsEnabled = true;
        var wh = new WorldHost(5) { FallbackHours = 8f }; wh.SetPlayerRegion(1, 99, 0); wh.SetPlayerRegion(2, 93, 0);
        for (int i = 0; i < 55; i++) wh.Reg.Commit(StateScope.Session, i, "bench" + i % 7, new byte[] { (byte)i, 1, 2, 3 });
        var v = new byte[1000]; wh.Reg.Commit(StateScope.Region, 99, "page", v); int sink = 0; wh.Outbox.Clear();
        M("registry lookup (region clock)", 200000, () => { if (wh.Reg.Get(StateScope.Region, 99, WorldKeys.Clock) != null) sink++; });
        M("region of a player", 200000, () => sink += RegionDirectory.RegionOf(wh.Reg, 2));
        M("region owner (every registry revision)", 100000, () => sink += RegionDirectory.OwnerOf(wh.Reg, 93));
        M("commit of an unchanged 1000-byte page", 50000, () => { if (wh.Reg.Commit(StateScope.Region, 99, "page", v) != null) sink++; });
        M("WorldHost.Tick idle", 100000, () => wh.Tick(1));
        float h = 21.4f; M("time status text (0.1.3: every frame, 0.1.4: 4 per second)", 100000, () => sink += (Fmt(h) + " region " + Fmt(h) + " in sync").Length);
        // 0.1.10
        var fl = new Flags(); var fi = typeof(Flags).GetFields(); var get = fi.Select(f => { var p = System.Linq.Expressions.Expression.Parameter(typeof(object), "o"); return System.Linq.Expressions.Expression.Lambda<Func<object, bool>>(System.Linq.Expressions.Expression.Field(System.Linq.Expressions.Expression.Convert(p, typeof(Flags)), f), p).Compile(); }).ToArray();
        M("six state bools of a player snapshot: FieldInfo.GetValue (0.1.9)", 100000, () => { for (int i = 0; i < 6; i++) if ((bool)fi[i].GetValue(fl)) sink++; });
        M("six state bools of a player snapshot: compiled getters (0.1.10)", 100000, () => { for (int i = 0; i < 6; i++) if (get[i](fl)) sink++; });
        var nw = new NetDataWriter(); var ps = new PlayerSnapshot { Slot = 1, Seq = 1, Flags = MoveFlags.Present }; var vs = new VehicleSnapshot { Id = 1, Seq = 1, Region = 97, Rot = new Quat(0, 0, 0, 1), Flags = VehicleStateFlags.EngineOn, Gen = 1 };
        M("encode one player snapshot", 100000, () => { nw.Reset(); PlayerStateCodec.Write(nw, ps); }); int pb = nw.Length; M("encode one car snapshot", 100000, () => { nw.Reset(); vs.Write(nw); });
        Console.WriteLine("payload: player " + pb + " B, car " + nw.Length + " B");
        var kinds = new Type[30]; kinds[0] = typeof(Flags); kinds[29] = typeof(World2); var pass = new CensusPass(kinds); var script = new object(); M("census: sort 11000 scripts of one scene into 30 kinds (without Unity's traversal)", 200, () => { pass.Clear(); for (int i = 0; i < 11000; i++) pass.Add((i & 3) == 0 ? fl : script); });
        w = new World2(); ushort at = 1; M("host: whole Jail reset incl. both ready reports", 2000, () => { w.Reset(ref at); });
        Console.WriteLine(sink == int.MinValue ? "" : "done");
    }
}
