// 0.1.10 item 6: small allocations removed; the diagnostics keep their content.
using System;
using System.Collections.Generic;
using System.Linq;
using LiteNetLib.Utils;
using TS2MP.Shared;

static partial class V0110Tests
{
    static partial void RegisterAlloc()
    {
        Run("A.01 IL: the seven fields read for every player snapshot are instance fields of the expected type (compiled getters bind)", AllocFields);
        Run("A.02 encoding a player and a car snapshot into the reused writer allocates nothing", AllocEncode);
        Run("A.03 source: overlay text only for the overlay; WORLD_STATS keeps a time text at most 0.25 s old and its format", AllocStatus);
        Run("A.04 traffic: ranks are computed from the full car list before the first unregistered car is looked up; the assignment is repeatable", AllocRanks);
    }
    static void AllocFields()
    {
        foreach (var f in new[] { "PlayerScript.is_in_vehicle", "PlayerScript.isHiding", "PlayerMotorBehavior.isGrounded", "PlayerMotorBehavior.isMoving", "PlayerMotorBehavior.isRunning", "PlayerMotorBehavior.isCrouching", "PlayerScript.MainCam" })
        {
            var p = f.Split('.'); var d = Types()[p[0]].Fields.FirstOrDefault(x => x.Name == p[1]); Expect(d != null && !d.IsStatic && d.FieldType.FullName == (p[1] == "MainCam" ? "UnityEngine.Camera" : "System.Boolean"), f + " " + (d != null ? d.FieldType.FullName : "missing"));
        }
        var s = Src(@"Plugin\PlayerSync.cs"); var send = Member(s, "void SendSnapshot()"); Expect(!send.Contains(".GetValue(") && s.Contains("static bool ReadBool(Func<object, bool> f, object o)"), "no reflection per snapshot");
    }
    static void AllocEncode()
    {
        AppDomain.MonitoringIsEnabled = true; var w = new NetDataWriter(); var ps = new PlayerSnapshot { Slot = 1, Seq = 1, Flags = MoveFlags.Present | MoveFlags.Grounded, Pos = new Vec3(1, 2, 3) }; var vs = new VehicleSnapshot { Id = 1, Seq = 1, Region = 97, Rot = new Quat(0, 0, 0, 1), Flags = VehicleStateFlags.EngineOn, Gen = 1 };
        PlayerStateCodec.Write(w, ps); w.Reset(); vs.Write(w); w.Reset(); GC.Collect(); long b = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
        for (int i = 0; i < 20000; i++) { w.Reset(); PlayerStateCodec.Write(w, ps); w.Reset(); vs.Write(w); }
        GC.Collect(); double per = (AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - b) / 20000.0; Expect(per < 2, per + " B per pair");
    }
    static void AllocStatus()
    {
        var w = Src(@"Plugin\WorldSync.cs");
        Expect(w.Contains("_textDue = now >= _nextStatus && (StatusText || now >= _nextStats - 0.5);") && w.Contains("if (now >= _nextStatus) { _nextStatus = now + 0.25; if (StatusText) BuildStatus(); }"), "world text");
        Expect(Member(w, "void LogStats()").Contains("\" time=\" + _timeStatus + \" | msgs out/in=\""), "WORLD_STATS format"); Expect(Src(@"Plugin\Plugin.cs").Contains("{ StatusText = ShowDebugOverlay }"), "overlay switch");
        // the gate over 2 minutes at uneven frames: age of the text when each WORLD_STATS line is written, and texts built
        int before = 0, after = 0; double oldest = 0, nextStatus = 0, nextStats = 0, built = -1; foreach (var now in FrameTimes(75, 120, 0.4)) { if (now >= nextStatus) before++; if (now >= nextStatus && now >= nextStats - 0.5) { built = now; after++; } if (now >= nextStatus) nextStatus = now + 0.25; if (now >= nextStats) { nextStats = now + 30; oldest = Math.Max(oldest, now - built); } }
        Console.WriteLine("      time texts in 120 s: " + before + " -> " + after + ", oldest text in a WORLD_STATS line " + (oldest * 1000).ToString("0") + " ms"); Expect(oldest <= 0.27 && after < 20, "age " + oldest + " built " + after);
        var v = Src(@"Plugin\VehicleSync.cs"); Expect(v.Split(new[] { "BuildStatus();" }, StringSplitOptions.None).Length == 2 && v.Contains("public string StatusLine { get { double now = Now; if (now >= _nextStatus)"), "vehicle text on read");
    }
    static void AllocRanks()
    {
        var s = Member(Src(@"Plugin\NerTraffic.cs"), "public override void Scan(int region, double now)"); int skip = s.IndexOf("e.Alive) continue;"), rank = s.IndexOf("if (!ranked) { Ranks(list); ranked = true; }"), use = s.IndexOf("_rank.TryGetValue(car");
        Expect(skip > 0 && rank > skip && use > rank, "order: registered cars skipped, ranks, lookup"); Expect(Member(Src(@"Plugin\NerTraffic.cs"), "void Ranks(IList list)").Contains("_rank.Clear();"), "always from scratch");
        var h = new List<uint> { 7, 9, 7, 7, 9 }; var a = new List<int> { 4, 1, 2, 9, 0 }; var x = new uint[5]; var y = new uint[5]; NerTrafficRules.Assign(h, a, x); NerTrafficRules.Assign(h, a, y); Expect(x.SequenceEqual(y) && x.Distinct().Count() == 5, "same ids, unique");
    }
}
