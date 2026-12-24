// 0.1.10 item 5: 20 Hz means 20 Hz on average at every frame rate, and a stall is never followed by a burst.
using System;
using System.Collections.Generic;
using System.Linq;
using TS2MP.Shared;

static partial class V0110Tests
{
    static partial void RegisterRate()
    {
        Run("R.01 player snapshots: 20 Hz at 30 / 60 / 110 / 144 fps and with uneven frames (0.1.9: 15.0 to 18.5 Hz)", RatePlayer);
        Run("R.02 car snapshots: same schedule; region, heartbeat, change and audio rules unchanged", RateVehicle);
        Run("R.03 stalls of 60 ms to 5 s: one send, no catch-up, never closer than a quarter of the interval, never above 20 Hz", RateStall);
        Run("R.04 parked car: heartbeat only; the first movement goes out at once", RateIdle);
        Run("R.05 wiring: player and car snapshots only; heavy, thrown and dropped objects and NPC states keep their schedule", RateWiring);
    }

    // frame times: fixed fps, optional jitter and stalls
    static List<double> FrameTimes(double fps, double seconds, double jitter, params double[] stalls)
    {
        var l = new List<double>(); var rnd = new Random(5); double t = 0; int s = 0;
        while (t < seconds) { l.Add(t); t += 1 / fps * (1 + (rnd.NextDouble() - 0.5) * 2 * jitter); if (s < stalls.Length && t > (s + 1) * 2.0) t += stalls[s++]; }
        return l;
    }
    static List<double> Player(List<double> frames, bool old) { var r = new List<double>(); double next = 0; foreach (var now in frames) if (now >= next) { next = old ? now + 0.05 : SendSchedule.Next(next, now, 0.05); r.Add(now); } return r; }
    static List<double> Car(List<double> frames, bool old)
    {
        var p = new VehicleSendPolicy { Accumulate = !old }; var r = new List<double>();
        foreach (var now in frames) if (p.ShouldSend(now, new Vec3((float)now * 10, 0, 0), new Quat(0, 0, 0, 1), VehicleStateFlags.EngineOn, 97)) r.Add(now);
        return r;
    }
    static double Hz(List<double> sends) { return (sends.Count - 1) / (sends[sends.Count - 1] - sends[0]); }
    static double MinGap(List<double> s) { double m = 9; for (int i = 1; i < s.Count; i++) m = Math.Min(m, s[i] - s[i - 1]); return m; }

    static void RatePlayer() { Rates("player", Player); }
    static void Rates(string what, Func<List<double>, bool, List<double>> run)
    {
        foreach (double fps in new[] { 30.0, 60, 72, 110, 144 }) foreach (double jitter in new[] { 0, 0.3 })
        {
            var f = FrameTimes(fps, 60, jitter); double before = Hz(run(f, true)), after = Hz(run(f, false)); var s = run(f, false);
            Console.WriteLine("      " + what + " " + fps + " fps" + (jitter > 0 ? " uneven" : "") + ": " + before.ToString("0.0") + " -> " + after.ToString("0.0") + " Hz, shortest gap " + (MinGap(s) * 1000).ToString("0") + " ms");
            Expect(after > 19.7 && after < 20.05 && before < 19.7 | what == "car", what + " " + fps + ": " + before + " -> " + after); Expect(MinGap(s) >= 0.0124, "gap " + MinGap(s));
        }
    }
    static void RateVehicle()
    {
        Rates("car", Car);
        var p = new VehicleSendPolicy { Accumulate = true }; var q = new Quat(0, 0, 0, 1); var o = new Vec3(5, 0, 0); var f = VehicleStateFlags.None;
        Expect(p.ShouldSend(0, o, q, f, 97) && !p.ShouldSend(0.03, new Vec3(9, 0, 0), q, f, 97), "rate cap"); Expect(p.ShouldSend(0.05, o, q, f, 99), "region"); Expect(p.ShouldSend(0.10, o, q, VehicleStateFlags.EngineOn, 99), "flags");
        Expect(!p.ShouldSend(0.15, o, q, VehicleStateFlags.EngineOn, 99) && !p.ShouldSend(2.0, o, q, VehicleStateFlags.EngineOn, 99) && p.ShouldSend(2.1, o, q, VehicleStateFlags.EngineOn, 99), "2 s heartbeat counts from the last send");
        p.HeartbeatSeconds = 0.1; Expect(p.ShouldSend(2.2, o, q, VehicleStateFlags.EngineOn, 99), "exit stream"); p.Reset(); Expect(p.ShouldSend(2.201, o, q, VehicleStateFlags.EngineOn, 99), "reset sends at once");
    }
    static void RateStall()
    {
        foreach (var run in new Func<List<double>, bool, List<double>>[] { Player, Car }) foreach (double fps in new[] { 30.0, 60, 110, 144 })
        {
            var s = run(FrameTimes(fps, 20, 0.2, 0.06, 0.12, 0.3, 1, 5), false); Expect(MinGap(s) >= 0.0124, fps + " fps gap " + MinGap(s));
            for (int i = 0; i < s.Count; i++) { int n = s.Skip(i).TakeWhile(x => x < s[i] + 1.0).Count(); Expect(n <= 21, fps + " fps: " + n + " sends in one second"); }
        }
        Expect(Math.Abs(SendSchedule.Next(1.0, 6.0, 0.05) - 6.05) < 1e-9 && Math.Abs(SendSchedule.Next(1.0, 1.01, 0.05) - 1.05) < 1e-9 && Math.Abs(SendSchedule.Next(1.0, 1.049, 0.05) - 1.0615) < 1e-9, "re-anchor, slot, late slot");
        var slow = Player(FrameTimes(12, 20, 0), false); Expect(Hz(slow) > 11.9, "below 20 fps: once per frame");
    }
    static void RateIdle()
    {
        var p = new VehicleSendPolicy { Accumulate = true }; var q = new Quat(0, 0, 0, 1); int n = 0; double first = -1;
        foreach (var t in FrameTimes(60, 10, 0)) if (p.ShouldSend(t, new Vec3(1, 0, 0), q, VehicleStateFlags.None, 97)) n++; Expect(n == 5, "heartbeats " + n);
        foreach (var t in FrameTimes(60, 1, 0)) if (p.ShouldSend(10.3 + t, new Vec3(1 + 0.05f * (float)(1 + t * 60), 0, 0), q, VehicleStateFlags.None, 97) && first < 0) first = t; Expect(first == 0, "first movement after " + first + " s");
    }
    static void RateWiring()
    {
        Expect(Src(@"Plugin\PlayerSync.cs").Contains("_nextSend = SendSchedule.Next(_nextSend, now, interval);"), "player");
        Expect(Src(@"Plugin\VehicleSync.cs").Contains("Policy = new VehicleSendPolicy { Accumulate = true };"), "car");
        foreach (var f in new[] { @"Plugin\HeavySync.cs", @"Plugin\ThrowSync.cs", @"Plugin\WorldItemSync.cs", @"Shared\WorldItems.cs", @"Plugin\NerWorld.cs" }) Expect(!Src(f).Contains("Accumulate") && !Src(f).Contains("SendSchedule"), f);
    }
}
