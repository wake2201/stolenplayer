// 0.1.4 micro-measurements of shared hot paths (not a pass / fail suite; .NET Framework x64, not the game's Mono runtime: compare
// before / after, do not read the numbers as in-game cost). Usage: TS2MP.PerfBench.exe
using System;
using System.Diagnostics;
using System.Linq;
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
    sealed class World2
    {
        readonly WorldHost _wh = new WorldHost(5) { FallbackHours = 8f }; double _now = 1; int _serial = 1;
        public World2() { _wh.SetPlayerRegion(1, 93, 0); _wh.SetPlayerRegion(2, 93, 0); Enter(1); Enter(2); Init(); }
        void Enter(byte s) { string why; _wh.ObjectScene(s, new ObjectSceneReport { Ns = 93, Serial = ++_serial, Digest = 1 }, _now, out why); }
        void Init() { string why; _wh.ObjectInit(1, new ObjectInitChunk { Ns = 93, Epoch = _wh.Objects.EpochOf(93), Index = 0, Count = 1 }, _now, out why); }
        public void Reset(ref ushort at) { string why; _now += 1; if (_wh.JailCaught(1, at, _now, out why) != ProposalCode.Accepted) throw new Exception(why); at = _wh.JailAttemptNow.Attempt; Enter(1); Init(); Enter(2); _wh.JailReady(1, at, out why); _wh.JailReady(2, at, out why); if (_wh.JailAttemptNow.Phase != JailPhase.Active) throw new Exception(why); _wh.Outbox.Clear(); }
    }
    static void Main()
    {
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
        w = new World2(); ushort at = 1; M("host: whole Jail reset incl. both ready reports", 2000, () => { w.Reset(ref at); });
        Console.WriteLine(sink == int.MinValue ? "" : "done");
    }
}
