// W10.1.2 NEGATIVE CONTROL: the NPC transport scenario of tests/NpcTransportTests.cs (two local SessionNodes over real
// LiteNetLib, 1 / 32 / 100 / 200 / 500 NPCs) driven through the UNCHANGED 0.37.1 send path - NpcSync.Stream /
// StreamBehaviour copied verbatim (fixed NpcStateCodec.MaxEntries / NpcBehaviourCodec.MaxEntries chunks, SessionNode.Send)
// and the 0.37.1 receiver (NpcStateCodec.TryRead + NpcStreamFilter). Compiled ONLY against the 0.37.1 sources of src/Shared
// (git 8f3df8f) by tests/npc-transport-negative.ps1; it does not build against 0.37.2 (MaxEntries no longer exists).
// Expected: FAIL from 100 NPCs on (TooBigPacketException, 0 NPCs applied) - the defect of the 0.37.1 two-PC logs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;

static class NpcTransportLegacy0371
{
    static int Main()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ts2mp-npcnet-legacy-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); Directory.CreateDirectory(dir);
        Console.WriteLine("0.37.1 code under test: ProtocolVersion " + ProtocolInfo.ProtocolVersion + ", ModVersion " + ProtocolInfo.ModVersion + ", NpcStateCodec.MaxEntries " + NpcStateCodec.MaxEntries + ", NpcBehaviourCodec.MaxEntries " + NpcBehaviourCodec.MaxEntries);
        int failed = 0, port = 38710;
        foreach (int n in new[] { 1, 32, 100, 200, 500 })
        {
            var key = JoinAuth.DeriveKey(JoinAuth.NewCode()); int p = port++;
            using (var h = new SessionNode(Role.Host, "hs" + n, "host01", "1.27c", p, new InstanceLog(Path.Combine(dir, n + "-host.log"), "HOST", "host01", "s1")))
            using (var c = new SessionNode(Role.Client, "join", "c1", "1.27c", p, new InstanceLog(Path.Combine(dir, n + "-client.log"), "CLIENT", "c1", "s1")))
            {
                h.BindAddress = "0.0.0.0"; h.JoinKey = key; h.HostGate = () => null; c.ConnectAddress = "127.0.0.1"; c.JoinKey = key;
                var applied = new HashSet<uint>(); var filter = new NpcStreamFilter(); var rx = new List<NpcState>(); long recv = 0;
                c.MessageReceived += (peer, type, r) =>
                {
                    if (type != (byte)MsgType.NpcState) return; recv++;
                    int region; ushort gen; byte sender; uint seq;
                    if (!NpcStateCodec.TryRead(r, out region, out gen, out sender, out seq, rx)) return;
                    if (!filter.Accept(region, gen, sender, seq)) return;
                    foreach (var s in rx) applied.Add(s.Hash);
                };
                h.Start(); c.Start();
                var end = DateTime.UtcNow.AddSeconds(8); while (DateTime.UtcNow < end && !(h.IsConnected && c.IsConnected)) { h.Tick(); c.Tick(); Thread.Sleep(2); }
                var list = new List<NpcState>(); for (int i = 0; i < n; i++) list.Add(new NpcState { Hash = 0xA0000000u + (uint)i * 7919u + 1u, X = 99999f, Y = -99999f, Z = 99999f, Yaw = 0xFFFF, Clip = 0xFFFFFFFF, Flags = 0xFF, Peace = 255 });
                var beh = new List<NpcBehaviour>(); for (int i = 0; i < n; i++) beh.Add(new NpcBehaviour { Hash = list[i].Hash, Hour = 48, Bits = 0x0FFF, SleepTimer = 100000f, Peace = float.MaxValue });
                string error = null; int maxSize = 0; uint seqS = 0, seqB = 0; var w = new NetDataWriter();
                try
                {
                    // ---- verbatim 0.37.1 NpcSync.Stream loop ----
                    for (int i = 0; i < list.Count; i += NpcStateCodec.MaxEntries)
                    {
                        int k = Math.Min(NpcStateCodec.MaxEntries, list.Count - i);
                        w.Reset(); NpcStateCodec.Write(w, 99, 1, 1, ++seqS, list, i, k); maxSize = Math.Max(maxSize, w.Length);
                        h.Send(w, DeliveryMethod.Unreliable, SessionNode.ChannelState);
                    }
                    // ---- verbatim 0.37.1 NpcSync.StreamBehaviour loop ----
                    for (int i = 0; i < beh.Count; i += NpcBehaviourCodec.MaxEntries)
                    {
                        int k = Math.Min(NpcBehaviourCodec.MaxEntries, beh.Count - i);
                        w.Reset(); NpcBehaviourCodec.Write(w, 99, 1, 1, ++seqB, beh, i, k); maxSize = Math.Max(maxSize, w.Length);
                        h.Send(w, DeliveryMethod.Unreliable, SessionNode.ChannelState);
                    }
                }
                catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message + " (datagram " + w.Length + " B, MsgType " + w.Data[0] + ")"; }
                end = DateTime.UtcNow.AddMilliseconds(800); while (DateTime.UtcNow < end) { h.Tick(); c.Tick(); Thread.Sleep(2); }
                int missing = n - applied.Count;
                bool ok = error == null && missing == 0;
                if (!ok) failed++;
                Console.WriteLine((ok ? "PASS  " : "FAIL  ") + n + " NPC(s): largest datagram " + maxSize + " B, limit " + (c.IsConnected ? "1023" : "?") + " B, received " + recv + ", applied " + applied.Count + ", missing " + missing + (error != null ? " | " + error : ""));
            }
        }
        Console.WriteLine(failed == 0 ? "LEGACY 0.37.1: all passed (unexpected)" : "LEGACY 0.37.1 NEGATIVE CONTROL: " + failed + " of 5 scenarios FAIL (expected: the 0.37.1 defect is reproduced)");
        return failed == 0 ? 0 : 1;
    }
}
