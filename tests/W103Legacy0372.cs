// W10.3 negative control: built by tests/w103-negative.ps1 against the 0.37.2 sources of src/Shared (git bc87cde) - does
// not build against 0.37.3 (Choose takes the arrival times now). Runs the W10.3 scenarios with the OLD rules and expects
// them to fail: exit code 1 = the 0.37.2 defects are reproduced, 0 = the control proves nothing.
//   A  authority: the client (P2) is on Madison first, the host (P1) arrives later -> 0.37.2 hands the region to P1
//      ("Player 1 first"), and after P1 was caught + released P1 takes it back (reclaim).
//   B  capture: the 0.37.2 NPC registry selection (census AI components only: residents / dogs / jail guards; SidewalkAI =
//      census kind Unsupported; street traffic not registered at all) against a region with 100 residents + 10 pedestrians
//      + 30 traffic cars -> categories missing on the observer.
using System;
using System.Collections.Generic;
using System.Linq;
using TS2MP.Shared;

static class W103Legacy0372
{
    static int _repro;
    static void Defect(bool reproduced, string what) { Console.WriteLine((reproduced ? "REPRODUCED  " : "not seen    ") + what); if (reproduced) _repro++; }
    static byte Bit(params int[] s) { int b = 0; foreach (var x in s) b |= 1 << x; return (byte)b; }

    sealed class HostAuth   // NpcAuthoritySync.HostDecide of 0.37.2
    {
        public NpcAuthorityRecord Cur; public bool Has; byte _cand; double _candSince;
        public byte Decide(byte present, byte frozen, double now)
        {
            byte cand = NpcAuthorityRules.Choose(present, frozen, Has ? Cur.Owner : (byte)0);
            if (cand != _cand) { _cand = cand; _candSince = now; }
            bool curPresent = Has && Cur.Owner != 0 && (present & (1 << Cur.Owner)) != 0;
            byte owner = Has && !NpcAuthorityRules.TransferNow(Cur.Owner, cand, curPresent, _candSince, now) ? Cur.Owner : cand;
            NpcAuthorityRecord next; if (NpcAuthorityRules.Next(Cur, Has, 1, owner, out next)) { Cur = next; Has = true; }
            return Cur.Owner;
        }
    }

    static int Main()
    {
        Console.WriteLine("W10.3 negative control on 0.37.2 (protocol " + ProtocolInfo.ProtocolVersion + ", mod " + ProtocolInfo.ModVersion + ")");
        var m = new HostAuth(); double t = 0; m.Decide(Bit(2), 0, t);
        for (t = 0.25; t < 10; t += 0.25) m.Decide(Bit(1, 2), 0, t);
        Defect(m.Cur.Owner == 1, "A1 P2 first on Madison, P1 arrives: owner after 10 s = P" + m.Cur.Owner + " (W10.3 expects P2)");
        var r = new HostAuth(); t = 0; r.Decide(Bit(1, 2), 0, t);
        for (t = 0.25; t < 5; t += 0.25) r.Decide(Bit(1, 2), Bit(1), t);   // P1 caught / paused -> P2
        byte during = r.Cur.Owner;
        for (; t < 15; t += 0.25) r.Decide(Bit(1, 2), 0, t);                // P1 released
        Defect(during == 2 && r.Cur.Owner == 1, "A2 P1 frozen -> P" + during + ", P1 back -> P" + r.Cur.Owner + " (reclaim; W10.3 expects P2 to stay)");

        // B: what the 0.37.2 observer registers vs what the region contains
        int residents = 96, dogs = 4, peds = 10, cars = 30;
        var registered = new Dictionary<string, int> { { "Resident", residents }, { "Dog", dogs }, { "Pedestrian", 0 /* census Unsupported */ }, { "TrafficCar", 0 /* no traffic sync */ } };
        var present = new Dictionary<string, int> { { "Resident", residents }, { "Dog", dogs }, { "Pedestrian", peds }, { "TrafficCar", cars } };
        var missing = present.Where(kv => registered[kv.Key] < kv.Value).Select(kv => kv.Key + " " + registered[kv.Key] + "/" + kv.Value).ToArray();
        Defect(missing.Length > 0, "B  0.37.2 registry vs region: missing " + string.Join(", ", missing) + " - while 'residents " + (residents + dogs) + "/" + (residents + dogs) + "' looks complete");
        Console.WriteLine(_repro > 0 ? "LEGACY: " + _repro + " defect(s) reproduced" : "LEGACY: nothing reproduced");
        return _repro > 0 ? 1 : 0;
    }
}
