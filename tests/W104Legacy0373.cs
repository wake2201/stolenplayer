// W10.4 negative control: built by tests/w104-negative.ps1 against the 0.37.3 sources of src/Shared (git c96025f) and run over
// real LiteNetLib. Expected exit code 1 = the 0.37.3 defects are reproduced, 0 = the control proves nothing.
//   A  dispatch: the 0.37.3 SessionNode hands ONE reader to every subscriber of a message type; NpcSync and TrafficSync both
//      subscribe to NpcResync (30) -> the second subscriber reads nothing (root cause of the TrafficCar 4/0 resync loop).
//   B  pursuit: 0.37.3 WantedRules.RaiseTo raises the lower occupant of a shared car on its own PC -> two original pursuits
//      (two Police_Managers) chase the same car.
using System;
using System.IO;
using System.Threading;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;

static class W104Legacy0373
{
    static int _repro;
    static void Defect(bool reproduced, string what) { Console.WriteLine((reproduced ? "REPRODUCED  " : "not seen    ") + what); if (reproduced) _repro++; }

    static int Main()
    {
        Console.WriteLine("W10.4 negative control on 0.37.3 (protocol " + ProtocolInfo.ProtocolVersion + ", mod " + ProtocolInfo.ModVersion + ")");
        var dir = Path.Combine(Path.GetTempPath(), "ts2mp-w104-legacy-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); Directory.CreateDirectory(dir);
        int port = 29610; var key = JoinAuth.DeriveKey(JoinAuth.NewCode());
        var host = new SessionNode(Role.Host, "hsleg", "host01", "1.27c", port, new InstanceLog(Path.Combine(dir, "host.log"), "HOST", "host01", "s1"));
        host.BindAddress = "0.0.0.0"; host.JoinKey = key; host.AuthTimeoutMs = 1500; host.HostGate = () => null;
        var client = new SessionNode(Role.Client, "join", "c1", "1.27c", port, new InstanceLog(Path.Combine(dir, "client.log"), "CLIENT", "c1", "s1"));
        client.ConnectAddress = "127.0.0.1"; client.JoinKey = key; client.ReconnectDelayMs = 200; client.DisconnectTimeoutMs = 1500;
        try
        {
            if (!host.Start() || !client.Start()) { Console.WriteLine("start failed"); return 2; }
            var end = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < end && !(host.IsConnected && client.IsConnected)) { host.Tick(); client.Tick(); Thread.Sleep(2); }
            if (!host.IsConnected) { Console.WriteLine("no connection"); return 2; }
            int first = 0, second = 0, calls = 0;
            host.MessageReceived += (p, t, r) => { if (t != (byte)MsgType.NpcResync) return; calls++; int rg; ushort g; byte s, y; if (NpcResyncCodec.TryRead(r, out rg, out g, out s, out y) && rg == 99) first++; };   // NpcSync
            host.MessageReceived += (p, t, r) => { if (t != (byte)MsgType.NpcResync) return; calls++; int rg; ushort g; byte s, y; if (NpcResyncCodec.TryRead(r, out rg, out g, out s, out y) && rg == 99) second++; };  // TrafficSync
            var w = new NetDataWriter(); NpcResyncCodec.Write(w, 99, 7, 2, NpcResyncCodec.ReasonJoin);
            client.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
            end = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < end && calls < 2) { host.Tick(); client.Tick(); Thread.Sleep(2); }
            Defect(calls == 2 && first == 1 && second == 0, "A  NpcResync with two subscribers over real LiteNetLib: first read " + first + ", second read " + second + " (W10.4 expects 1 / 1)");
        }
        finally { client.Dispose(); host.Dispose(); }

        // B: driver P1 wanted 3 (holder), passenger P2 innocent, same car
        byte p1 = WantedRules.RaiseTo(true, true, true, false, 3, 0, 5), p2 = WantedRules.RaiseTo(true, true, true, false, 0, 3, 5);
        int pursuits = 1 + (p2 > 0 ? 1 : 0);   // P1 runs its own pursuit (p1 == 0: never raised); a raised P2 starts a second one
        Defect(pursuits == 2, "B  shared car (P1 3 stars, P2 innocent): passenger PC raised to " + p2 + " -> " + pursuits + " original pursuits of one car (W10.4 expects 1)");
        Console.WriteLine(_repro == 2 ? "0.37.3 DEFECTS REPRODUCED (2 of 2)" : "control INCONCLUSIVE (" + _repro + " of 2)");
        return _repro == 2 ? 1 : 0;
    }
}
