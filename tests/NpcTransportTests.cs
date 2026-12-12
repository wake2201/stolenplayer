// W10.1.2 transport integration test (0.37.2): the NPC stream over REAL LiteNetLib between two local SessionNodes
// (host bound on 0.0.0.0, client joined over 127.0.0.1 with a join code), using the production serializer
// (NpcStateCodec / NpcBehaviourCodec), the production send path (SnapshotStream.Send -> SessionNode.TrySend, limit =
// NetPeer.GetMaxSinglePacketSize(Unreliable) of the live connection) and the production receive path
// (SnapshotStream.ReceiveStates / ReceiveBehaviour -> NpcAuthorityRules.Accept -> SnapshotModel), exactly as NpcSync uses them.
// Negative control (old 0.37.1 code, same scenario): tests/npc-transport-negative.ps1 + tests/NpcTransportLegacy0371.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;

static class NpcTransportTests
{
    static int _passed, _failed, _port = 38410;
    static string _logDir;
    const string Game = "1.27c";
    const int Region = 99;   // MadisonSt (as in the 0.37.1 logs)

    static int Main()
    {
        _logDir = Path.Combine(Path.GetTempPath(), "ts2mp-npcnet-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_logDir);
        Run("01 planner on real bytes: every part <= limit, all entries once, order kept, 1 entry too big / > 255 parts refused, larger MTU = fewer parts", Planner);
        Run("02 the exact 0.37.1 datagrams (13 + 48 x 24 = 1165 B MsgType 25, 13 + 64 x 16 = 1037 B MsgType 29) over a real connection: refused + logged with type / size / limit, no exception", OversizeGuard);
        foreach (int n in new[] { 1, 32, 100, 200, 500 })
        {
            int k = n;
            Run("03 real transport host -> client, " + k + " NPC(s), maximal state + behaviour values: every id sent, received, applied", () => Volume(k, true));
            Run("04 real transport client -> host, " + k + " NPC(s), maximal values (authority on the client)", () => Volume(k, false));
        }
        Run("05 packet loss + wrong order: 100 NPCs, 20 ticks, captured real datagrams replayed 35 % dropped + shuffled: no NPC ever regresses, next heartbeat heals all; old sequence filter loses parts", LossAndReorder);
        Run("06 lossy UDP relay inside the live connection (30 % loss both ways, 5..150 ms random delay = reordering): no NPC regresses, heartbeats converge all 100", SimulatedNetwork);
        Run("07 authority change host -> client -> host (generations 1..3): model resets per period, late packets of an old generation refused, all ids on both sides", AuthoritySwitch);
        Run("08 recovery after a deliberate send exception: RecoveryGate backoff, observer model dropped, NpcResync (reliable, MsgType 30) answered with a full snapshot, every id applied again; 5 failures / 60 s disable", Recovery);
        Run("09 observer starvation rules + resync codec", ObserverRulesTest);
        Console.WriteLine(_failed == 0 ? "NPC TRANSPORT TESTS PASSED (" + _passed + ")" : "NPC TRANSPORT TESTS FAILED: " + _failed + " of " + (_passed + _failed));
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

    // ------------------------------------------------------------------ data
    static List<NpcState> States(int n, int tick, bool max)
    {
        var l = new List<NpcState>(n);
        for (int i = 0; i < n; i++)
            l.Add(new NpcState
            {
                Hash = 0xA0000000u + (uint)i * 7919u + 1u,
                X = max ? (i % 2 == 0 ? 99999f : -99999f) : i * 1.5f + tick * 0.25f, Y = max ? -99999f : 46.5f, Z = max ? 99999f : -i - tick * 0.5f,
                Yaw = max ? (ushort)0xFFFF : NpcStateRules.Yaw(i * 7 + tick), Clip = max ? 0xFFFFFFFFu : NpcStateRules.ClipHash("walk" + (tick % 3)),
                Flags = max ? (byte)0xFF : (byte)(NpcState.Active | (tick % 2 == 0 ? NpcState.Sitting : 0)), Peace = max ? (byte)255 : (byte)(tick % 200)
            });
        return l;
    }
    static List<NpcBehaviour> Behaviours(int n, bool max)
    {
        var l = new List<NpcBehaviour>(n);
        for (int i = 0; i < n; i++)
            l.Add(new NpcBehaviour { Hash = 0xA0000000u + (uint)i * 7919u + 1u, Hour = max ? (short)48 : (short)(i % 24), Bits = max ? (ushort)0x0FFF : (ushort)NpcBehaviour.Sleeping, SleepTimer = max ? 100000f : i, Peace = max ? float.MaxValue : 1f });
        return l;
    }
    static bool Same(NpcState a, NpcState b) { return a.Hash == b.Hash && a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.Yaw == b.Yaw && a.Clip == b.Clip && a.Flags == b.Flags && a.Peace == b.Peace; }

    // ------------------------------------------------------------------ real session pair
    sealed class Side
    {
        public SessionNode Node; public byte Slot;
        public NpcAuthorityRecord Rec; public bool HasRec;
        public readonly SnapshotModel<NpcState> Model = new SnapshotModel<NpcState>(s => s.Hash);
        public readonly SnapshotModel<NpcBehaviour> BehModel = new SnapshotModel<NpcBehaviour>(b => b.Hash);
        public readonly Dictionary<uint, NpcState> Applied = new Dictionary<uint, NpcState>();   // what the plugin writes into the NPC objects (the fresh list)
        public readonly Dictionary<uint, NpcBehaviour> BehApplied = new Dictionary<uint, NpcBehaviour>();
        readonly List<NpcState> _rx = new List<NpcState>(), _fresh = new List<NpcState>();
        readonly List<NpcBehaviour> _brx = new List<NpcBehaviour>(), _bfresh = new List<NpcBehaviour>();
        public long Received, Fresh, Stale, Malformed, NotAuthority, BytesIn, Resyncs; public int LargestIn;
        public List<byte[]> Capture;   // non-null: raw datagrams are recorded (type byte first) instead of applied
        public Action<int, ushort, byte, byte> OnResync;
        public readonly NetDataWriter W = new NetDataWriter(), Scratch = new NetDataWriter(); public readonly List<int> Ends = new List<int>(); public readonly List<int> Sizes = new List<int>();
        public uint Snap;

        public bool Authority(SnapshotHeader h) { return h.Region == Region && NpcAuthorityRules.Accept(Rec, HasRec, h.Sender, h.Generation); }   // = NpcAuthoritySync.Accept

        public void Hook()
        {
            Node.MessageReceived += (peer, type, r) =>
            {
                if (type != (byte)MsgType.NpcState && type != (byte)MsgType.NpcBehaviour && type != (byte)MsgType.NpcResync) return;
                int len = r.AvailableBytes + 1; BytesIn += len; if (len > LargestIn) LargestIn = len; Received++;
                if (Capture != null && type != (byte)MsgType.NpcResync) { var d = new byte[len]; d[0] = type; r.GetBytes(d, 1, len - 1); Capture.Add(d); return; }
                Feed(type, r);
            };
        }

        public void FeedRaw(byte[] d) { var r = new NetDataReader(d, 1, d.Length); Feed(d[0], r); }

        void Feed(byte type, NetDataReader r)
        {
            SnapshotHeader h;
            if (type == (byte)MsgType.NpcResync)
            {
                int region; ushort gen; byte who, why;
                if (NpcResyncCodec.TryRead(r, out region, out gen, out who, out why)) { Resyncs++; if (OnResync != null) OnResync(region, gen, who, why); } else Malformed++;
                return;
            }
            if (type == (byte)MsgType.NpcState)
            {
                var res = SnapshotStream.ReceiveStates(r, Authority, Model, _rx, _fresh, out h);
                Count(res);
                if (res != SnapshotRx.Malformed) { if (_anySnap && NpcStateRules.Newer(h.Snapshot, MaxSnap)) Inversions++; if (!_anySnap || NpcStateRules.Newer(MaxSnap, h.Snapshot)) MaxSnap = h.Snapshot; _anySnap = true; }
                foreach (var s in _fresh)
                {
                    uint prev; if (AppliedSnap.TryGetValue(s.Hash, out prev) && !NpcStateRules.Newer(prev, h.Snapshot)) Regressions++;   // never applied from an older snapshot
                    AppliedSnap[s.Hash] = h.Snapshot; Applied[s.Hash] = s;
                }
            }
            else
            {
                var res = SnapshotStream.ReceiveBehaviour(r, Authority, BehModel, _brx, _bfresh, out h);
                Count(res);
                foreach (var b in _bfresh) BehApplied[b.Hash] = b;
            }
        }
        public readonly Dictionary<uint, uint> AppliedSnap = new Dictionary<uint, uint>(); public long Regressions, Inversions; public uint MaxSnap; bool _anySnap;
        void Count(SnapshotRx res) { if (res == SnapshotRx.Fresh) Fresh++; else if (res == SnapshotRx.Stale) Stale++; else if (res == SnapshotRx.Malformed) Malformed++; else NotAuthority++; }

        // Authority: one stream tick through the production send path.
        public SnapshotStream.Result SendStates(List<NpcState> l, ushort gen, Func<NetDataWriter, bool> send = null)
        {
            var n = Node;
            return SnapshotStream.Send(n, W, Scratch, Ends, MsgType.NpcState, Region, gen, Slot, ++Snap, l, NpcStateCodec.PutEntry, send ?? (w => n.TrySend(w, DeliveryMethod.Unreliable, SessionNode.ChannelState)), Sizes);
        }
        public SnapshotStream.Result SendBehaviour(List<NpcBehaviour> l, ushort gen)
        {
            var n = Node;
            return SnapshotStream.Send(n, W, Scratch, Ends, MsgType.NpcBehaviour, Region, gen, Slot, ++Snap, l, NpcBehaviourCodec.PutEntry, w => n.TrySend(w, DeliveryMethod.Unreliable, SessionNode.ChannelState), Sizes);
        }
    }

    sealed class Pair : IDisposable
    {
        public Side Host = new Side { Slot = 1 }, Client = new Side { Slot = 2 };
        public LossyRelay Relay;
        public Pair(string tag, bool relay = false)
        {
            int port = _port++; var key = JoinAuth.DeriveKey(JoinAuth.NewCode());
            if (relay) Relay = new LossyRelay(port);
            Host.Node = new SessionNode(Role.Host, "hs" + tag, "host01", Game, port, new InstanceLog(Path.Combine(_logDir, tag + "-host.log"), "HOST", "host01", "s1"));
            Host.Node.BindAddress = "0.0.0.0"; Host.Node.JoinKey = key; Host.Node.AuthTimeoutMs = 1500; Host.Node.HostGate = () => null;
            Client.Node = new SessionNode(Role.Client, "join", "c1", Game, relay ? Relay.Port : port, new InstanceLog(Path.Combine(_logDir, tag + "-client.log"), "CLIENT", "c1", "s1"));
            Client.Node.ConnectAddress = "127.0.0.1"; Client.Node.JoinKey = key; Client.Node.ReconnectDelayMs = 200; Client.Node.DisconnectTimeoutMs = relay ? 8000 : 1500;
            Host.Hook(); Client.Hook();
            Expect(Host.Node.Start() && Client.Node.Start(), "start");
            Pump(() => Host.Node.IsConnected && Client.Node.IsConnected, 8000, "join over 127.0.0.1");
        }
        public void SetAuthority(byte owner, ushort gen)
        {
            var rec = new NpcAuthorityRecord { RegionEpoch = 1, Generation = gen, Owner = owner };
            Host.Rec = rec; Host.HasRec = true; Client.Rec = rec; Client.HasRec = true;
        }
        public void Pump(Func<bool> until, int ms, string what)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { if (Relay != null) Relay.Tick(); Host.Node.Tick(); Client.Node.Tick(); if (Relay != null) Relay.Tick(); if (until()) return; Thread.Sleep(2); }
            throw new Exception("timeout: " + what);
        }
        public void PumpFor(int ms) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { if (Relay != null) Relay.Tick(); Host.Node.Tick(); Client.Node.Tick(); if (Relay != null) Relay.Tick(); Thread.Sleep(2); } }
        public void Dispose() { Client.Node.Dispose(); Host.Node.Dispose(); if (Relay != null) Relay.Dispose(); }
    }

    // ------------------------------------------------------------------ 01 planner
    static void Planner()
    {
        var scratch = new NetDataWriter(); var ends = new List<int>();
        int min = SessionNode.MinSinglePacket(DeliveryMethod.Unreliable);
        Expect(min == 1023, "LiteNetLib 1.3.1 Unreliable minimum = InitialMtu 1024 - 1 = 1023 B (" + min + ")");
        foreach (int n in new[] { 1, 32, 41, 42, 100, 200, 500, 1000 })
        {
            var l = States(n, 0, true);
            Expect(SnapshotParts.Plan(scratch, l, NpcStateCodec.PutEntry, min, ends), "plan " + n);
            int prev = 0; var w = new NetDataWriter(); int r = 0, total = 0, largest = 0, refusedCount = 0;
            SnapshotParts.Send(w, MsgType.NpcState, Region, 1, 1, 7, l, NpcStateCodec.PutEntry, ends, x =>
            {
                Expect(x.Length <= min, "part " + r + " " + x.Length + " B <= " + min);
                var rd = new NetDataReader(x.CopyData()); rd.GetByte(); SnapshotHeader h; var got = new List<NpcState>();
                Expect(NpcStateCodec.TryRead(rd, out h, got) && h.Part == r && h.Parts == ends.Count && h.Snapshot == 7, "part header " + h);
                for (int i = 0; i < got.Count; i++) Expect(Same(got[i], l[prev + i]), "entry order");
                prev += got.Count; total += got.Count; r++; return true;
            }, ref largest, ref refusedCount, null);
            Expect(total == n, n + " entries planned once (" + total + ")");
            if (n == 1000) Info("1000 NPC states at 1023 B: " + ends.Count + " parts, largest " + largest + " B (15 B header + 42 x 24 B = 1023 B)");
        }
        // behaviour
        var bl = Behaviours(500, true);
        Expect(SnapshotParts.Plan(scratch, bl, NpcBehaviourCodec.PutEntry, min, ends) && ends.Count == 8 && ends[0] == 63, "500 behaviour entries = 8 parts of <= 63 (15 + 63 x 16 = 1023 B): " + ends.Count + " / first " + (ends.Count > 0 ? ends[0] : 0));
        Expect(!SnapshotParts.Plan(scratch, States(3, 0, true), NpcStateCodec.PutEntry, SnapshotParts.HeaderSize + NpcState.WireSize - 1, ends) && ends.Count == 0, "one entry + header above the limit: refused");
        Expect(!SnapshotParts.Plan(scratch, States(256 * 2, 0, true), NpcStateCodec.PutEntry, SnapshotParts.HeaderSize + NpcState.WireSize, ends), "more than 255 parts refused");
        Expect(SnapshotParts.Plan(scratch, States(500, 0, true), NpcStateCodec.PutEntry, 1431, ends) && ends.Count == 9, "MTU 1432 (discovered): 500 NPCs in 9 parts (" + ends.Count + ")");
        Expect(SnapshotParts.Plan(scratch, States(0, 0, true), NpcStateCodec.PutEntry, min, ends) && ends.Count == 0, "empty list: no part");
    }

    // ------------------------------------------------------------------ 02 oversize guard
    static void OversizeGuard()
    {
        using (var p = new Pair("oversize"))
        {
            var n = p.Host.Node;
            int limit = n.MaxSinglePacket(DeliveryMethod.Unreliable);
            Info("live connection: mtu " + n.Peer.Mtu + ", GetMaxSinglePacketSize Unreliable " + limit + " B, Sequenced " + n.MaxSinglePacket(DeliveryMethod.Sequenced) + " B, ReliableSequenced " + n.MaxSinglePacket(DeliveryMethod.ReliableSequenced) + " B, ReliableOrdered " + n.MaxSinglePacket(DeliveryMethod.ReliableOrdered) + " B (fragmented)");
            // the 0.37.1 MsgType 25 datagram, byte for byte: type, region, gen, sender, seq, count(48), 48 x 24 B
            var w = new NetDataWriter(); w.Put((byte)MsgType.NpcState); w.Put(Region); w.Put((ushort)1); w.Put((byte)1); w.Put(1u); w.Put((byte)48);
            foreach (var s in States(48, 0, true)) NpcStateCodec.PutEntry(w, s);
            Expect(w.Length == 1165, "0.37.1 MsgType 25 = 1165 B");
            bool threw = false; bool ok = true;
            try { ok = n.TrySend(w, DeliveryMethod.Unreliable, SessionNode.ChannelState); } catch { threw = true; }
            Expect(!threw && !ok && n.OversizeRefused == 1, "refused without exception");
            threw = false; try { n.Send(w, DeliveryMethod.Unreliable, SessionNode.ChannelState); } catch { threw = true; }   // the old call shape of every sender
            Expect(!threw && n.OversizeRefused == 2, "Send(...) no longer throws into the caller");
            var b = new NetDataWriter(); b.Put((byte)MsgType.NpcBehaviour); b.Put(Region); b.Put((ushort)1); b.Put((byte)1); b.Put(1u); b.Put((byte)64);
            foreach (var e in Behaviours(64, true)) e.Write(b);
            Expect(b.Length == 1037 && !n.TrySend(b, DeliveryMethod.Unreliable, SessionNode.ChannelState) && n.OversizeRefused == 3, "0.37.1 MsgType 29 = 1037 B refused");
            // and that is exactly what LiteNetLib does with them (the 0.37.1 crash)
            threw = false; string msg = null;
            try { n.Peer.Send(w, SessionNode.ChannelState, DeliveryMethod.Unreliable); } catch (TooBigPacketException ex) { threw = true; msg = ex.Message; }
            Expect(threw, "raw LiteNetLib Send of the 1165 B datagram throws TooBigPacketException");
            Info("LiteNetLib: " + msg);
            p.PumpFor(50);
            string log; using (var fs = new FileStream(Path.Combine(_logDir, "oversize-host.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) using (var sr = new StreamReader(fs)) log = sr.ReadToEnd();
            Expect(log.Contains("NET_OVERSIZE MsgType 25 (NpcState) 1165 B > " + limit + " B allowed for Unreliable") && log.Contains("NET_OVERSIZE MsgType 29 (NpcBehaviour) 1037 B"), "log names type + size + limit + method");
            // a reliable (fragmented) message of the same size still goes through
            Expect(n.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable), "ReliableOrdered fragments (not refused)");
        }
    }

    // ------------------------------------------------------------------ 03 / 04 volume
    static void Volume(int count, bool hostAuthority)
    {
        using (var p = new Pair("vol" + count + (hostAuthority ? "h" : "c")))
        {
            var auth = hostAuthority ? p.Host : p.Client; var obs = hostAuthority ? p.Client : p.Host;
            p.SetAuthority(auth.Slot, 1);
            var st = States(count, 0, true); var bh = Behaviours(count, true);
            int ticks = 0; SnapshotStream.Result r = default(SnapshotStream.Result), rb = default(SnapshotStream.Result);
            // heartbeat semantics of NpcSync: a full snapshot every tick until the observer holds every NPC (loopback normally 1 tick)
            while (ticks < 10 && (obs.Model.Count < count || obs.BehModel.Count < count))
            {
                auth.Sizes.Clear();
                r = auth.SendStates(st, 1); rb = auth.SendBehaviour(bh, 1); ticks++;
                Expect(r.Planned && rb.Planned && r.Refused == 0 && rb.Refused == 0, "planned, nothing refused by the transport");
                Expect(auth.Sizes.All(x => x <= r.Limit), "every datagram <= " + r.Limit + " B");
                try { p.Pump(() => obs.Model.Count == count && obs.BehModel.Count == count, 1500, "observer model"); } catch { }
            }
            int missing = st.Count(s => !obs.Applied.ContainsKey(s.Hash)), wrong = st.Count(s => { NpcState a; return obs.Applied.TryGetValue(s.Hash, out a) && !Same(a, s); });
            int bMissing = bh.Count(b => !obs.BehApplied.ContainsKey(b.Hash));
            Info(count + " NPCs " + (hostAuthority ? "host->client" : "client->host") + ": states " + r.Parts + " part(s) largest " + r.Largest + " B, behaviour " + rb.Parts + " part(s) largest " + rb.Largest + " B, limit " + r.Limit + " B (Unreliable, channel " + SessionNode.ChannelState + "); sent " + count + " ids, received "
                + obs.Received + " datagrams / " + obs.BytesIn + " B, model " + obs.Model.Count + " / behaviour " + obs.BehModel.Count + ", applied " + obs.Applied.Count + ", missing " + missing + " / " + bMissing + ", wrong " + wrong + ", ticks " + ticks);
            Expect(missing == 0 && bMissing == 0 && wrong == 0 && obs.Model.Count == count && obs.BehModel.Count == count, "every NPC id applied with its exact state");
            Expect(obs.Malformed == 0 && obs.NotAuthority == 0, "nothing malformed / refused");
            Expect(obs.BehApplied.Values.All(b => b.Hour == 48 && b.Bits == 0x0FFF && b.SleepTimer == 100000f && b.Peace == float.MaxValue), "maximal behaviour values intact");
            Expect(p.Host.Node.OversizeRefused == 0 && p.Client.Node.OversizeRefused == 0, "no oversize refusal");
        }
    }

    // ------------------------------------------------------------------ 05 loss / reorder
    static void LossAndReorder()
    {
        using (var p = new Pair("loss"))
        {
            p.SetAuthority(1, 1);
            var obs = p.Client; obs.Capture = new List<byte[]>();
            var truthBySnap = new Dictionary<uint, Dictionary<uint, NpcState>>();   // what each snapshot carried
            const int N = 100, T = 20;
            NpcState[] last = new NpcState[N]; bool[] sent = new bool[N];
            for (int t = 0; t < T; t++)
            {
                var all = States(N, t, false); var delta = new List<NpcState>();
                bool beat = t % 10 == 0;
                for (int i = 0; i < N; i++) if (beat || !sent[i] || (i + t) % 3 == 0) { delta.Add(all[i]); last[i] = all[i]; sent[i] = true; }
                var res = p.Host.SendStates(delta, 1);
                Expect(res.Planned && res.Refused == 0, "tick " + t);
                truthBySnap[p.Host.Snap] = delta.ToDictionary(s => s.Hash);
                p.PumpFor(15);
            }
            p.PumpFor(200);
            var cap = obs.Capture; obs.Capture = null;
            Info("captured " + cap.Count + " real datagrams (" + cap.Sum(d => d.Length) + " B, largest " + cap.Max(d => d.Length) + " B)");
            // replay: 35 % dropped, the rest shuffled (seeded)
            var rnd = new Random(4711);
            var kept = cap.Where(d => rnd.NextDouble() >= 0.35).OrderBy(d => rnd.Next()).ToList();
            var newestSnapOf = new Dictionary<uint, uint>();
            foreach (var d in kept)
            {
                var rd = new NetDataReader(d, 1, d.Length); SnapshotHeader h; var l = new List<NpcState>();
                Expect(NpcStateCodec.TryRead(rd, out h, l), "captured datagram parses");
                foreach (var s in l) { uint prev; if (!newestSnapOf.TryGetValue(s.Hash, out prev) || NpcStateRules.Newer(prev, h.Snapshot)) newestSnapOf[s.Hash] = h.Snapshot; }
                obs.FeedRaw(d);
            }
            int regress = 0;
            foreach (var kv in newestSnapOf) { NpcState a; if (!obs.Applied.TryGetValue(kv.Key, out a) || !Same(a, truthBySnap[kv.Value][kv.Key])) regress++; }
            Expect(regress == 0, "every NPC shows the state of the NEWEST delivered snapshot that carried it (" + regress + " regressed)");
            Info("replay: " + kept.Count + " of " + cap.Count + " datagrams delivered in random order; observer holds " + obs.Model.Count + " NPCs, stale entries skipped " + obs.Model.Stale + ", regressions 0");
            // the 0.37.1 receiver (one sequence per packet) on the same delivery: parts of one snapshot / late parts are thrown away
            var old = new NpcStreamFilter(); int oldDropped = 0;
            foreach (var d in kept) { var rd = new NetDataReader(d, 1, d.Length); SnapshotHeader h; var l = new List<NpcState>(); NpcStateCodec.TryRead(rd, out h, l); if (!old.Accept(h.Region, h.Generation, h.Sender, h.Snapshot)) oldDropped++; }
            Info("old 0.37.1 sequence filter on the same delivery would drop " + oldDropped + " of " + kept.Count + " datagrams (incl. sibling parts of the same snapshot)");
            Expect(oldDropped > 0, "old filter demonstrably loses parts");
            // the next heartbeat (full snapshot) through the real transport heals every NPC
            var full = States(N, T, false); p.Host.SendStates(full, 1);
            p.Pump(() => full.All(s => { NpcState a; return obs.Applied.TryGetValue(s.Hash, out a) && Same(a, s); }), 2000, "heartbeat heals");
            Info("after one heartbeat: " + full.Count(s => obs.Applied.ContainsKey(s.Hash)) + " / " + N + " NPCs at the newest state, missing 0");
        }
    }

    // ------------------------------------------------------------------ 06 lossy UDP relay on the live connection
    // LiteNetLib 1.3.1 (release DLL) ignores NetManager.SimulatePacketLoss / SimulateLatency, so the client connects through a
    // UDP relay that drops 30 % of ALL datagrams in both directions and delays each by 5..150 ms (reordering). LiteNetLib's
    // own reliable traffic (handshake, acks, MsgType 30) survives by retransmission; the NPC stream is unreliable.
    sealed class LossyRelay : IDisposable
    {
        readonly Socket _s; readonly IPEndPoint _host; EndPoint _client; readonly Random _rnd = new Random(1234);
        struct Q { public DateTime Due; public byte[] D; public bool ToHost; }
        readonly List<Q> _q = new List<Q>(); readonly byte[] _buf = new byte[4096];
        public readonly int Port; public bool Lossy; public int LossPct = 30, MinDelay = 5, MaxDelay = 150;
        public long In, Dropped, Forwarded;
        public LossyRelay(int hostPort)
        {
            _s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); _s.Bind(new IPEndPoint(IPAddress.Loopback, 0)); _s.Blocking = false;
            try { _s.IOControl(-1744830452, new byte[] { 0 }, null); } catch { }   // SIO_UDP_CONNRESET off (ICMP resets)
            Port = ((IPEndPoint)_s.LocalEndPoint).Port; _host = new IPEndPoint(IPAddress.Loopback, hostPort);
        }
        public void Tick()
        {
            while (_s.Available > 0)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0); int n;
                try { n = _s.ReceiveFrom(_buf, ref from); } catch (SocketException) { break; }
                bool fromHost = from.Equals(_host); if (!fromHost) _client = from;
                In++;
                if (Lossy && _rnd.Next(100) < LossPct) { Dropped++; continue; }
                var d = new byte[n]; Buffer.BlockCopy(_buf, 0, d, 0, n);
                _q.Add(new Q { Due = DateTime.UtcNow.AddMilliseconds(Lossy ? _rnd.Next(MinDelay, MaxDelay) : 0), D = d, ToHost = !fromHost });
            }
            var now = DateTime.UtcNow;
            for (int i = 0; i < _q.Count; i++)
            {
                if (_q[i].Due > now) continue;
                var q = _q[i]; _q.RemoveAt(i--);
                var to = q.ToHost ? (EndPoint)_host : _client; if (to == null) continue;
                try { _s.SendTo(q.D, to); Forwarded++; } catch (SocketException) { }
            }
        }
        public void Dispose() { _s.Close(); }
    }

    static void SimulatedNetwork()
    {
        using (var p = new Pair("lossy", true))
        {
            p.SetAuthority(1, 1);
            const int N = 100, T = 60;
            var truth = new Dictionary<uint, Dictionary<uint, NpcState>>(); long dg = 0;
            p.Relay.Lossy = true;
            bool[] sent = new bool[N];
            for (int t = 0; t < T; t++)
            {
                var all = States(N, t, false); bool beat = t % 10 == 0;
                var delta = new List<NpcState>(); for (int i = 0; i < N; i++) if (beat || !sent[i] || (i + t) % 4 == 0) { delta.Add(all[i]); sent[i] = true; }
                var r = p.Host.SendStates(delta, 1); dg += r.Sent;
                truth[p.Host.Snap] = delta.ToDictionary(s => s.Hash);
                p.PumpFor(50);   // NpcStateRules.SendSeconds 0.1 s, compressed
            }
            p.PumpFor(400);
            var c = p.Client; int wrong = 0;
            foreach (var kv in c.AppliedSnap) { if (!Same(c.Applied[kv.Key], truth[kv.Value][kv.Key])) wrong++; }
            Info("lossy relay (30 % loss both ways, 5..150 ms delay): " + dg + " NPC datagrams sent, " + c.Received + " delivered (" + (100 - c.Received * 100 / Math.Max(1, dg)) + " % lost; relay dropped " + p.Relay.Dropped + " of " + p.Relay.In + " UDP datagrams incl. LiteNetLib acks / pings), "
                + c.Inversions + " arrived out of order, stale entries skipped " + c.Model.Stale + ", model " + c.Model.Count + "/" + N + ", applied-from-older-snapshot " + c.Regressions + ", state != its snapshot " + wrong);
            Expect(c.Received < dg, "the relay really lost NPC datagrams");
            Expect(c.Regressions == 0 && wrong == 0, "no NPC ever shows an older snapshot than one it already showed");
            Expect(p.Host.Node.IsConnected && p.Client.Node.IsConnected, "connection survived");
            // the next heartbeats heal every NPC (still lossy: send full snapshots until all match, as NpcSync does every 1 s)
            var fin = States(N, 999, false); int beats = 0;
            while (beats < 20 && !fin.All(s => { NpcState a; return c.Applied.TryGetValue(s.Hash, out a) && Same(a, s); })) { p.Host.SendStates(fin, 1); beats++; p.PumpFor(250); }
            int missing = fin.Count(s => { NpcState a; return !c.Applied.TryGetValue(s.Hash, out a) || !Same(a, s); });
            Info("converged to the newest full snapshot after " + beats + " heartbeat(s) under the same loss: missing " + missing + " of " + N);
            Expect(missing == 0 && c.Malformed == 0, "all " + N + " NPCs at the newest state");
        }
    }

    // ------------------------------------------------------------------ 07 authority switch
    static void AuthoritySwitch()
    {
        using (var p = new Pair("auth"))
        {
            const int N = 100;
            // gen 1: host simulates
            p.SetAuthority(1, 1);
            var s1 = States(N, 1, false); p.Host.SendStates(s1, 1); p.Host.SendBehaviour(Behaviours(N, false), 1);
            p.Pump(() => p.Client.Model.Count == N && p.Client.BehModel.Count == N, 2000, "gen 1 at the client");
            // capture a late gen-1 datagram of the host (sent but delivered after the switch)
            p.Client.Capture = new List<byte[]>(); p.Host.SendStates(States(N, 2, false), 1); p.PumpFor(100);
            var lateGen1 = p.Client.Capture.ToList(); p.Client.Capture = null;
            // gen 2: the client takes over (host paused / dead / arrested: NpcAuthorityRules.Frozen) - its own NPC states stream to the host
            NpcAuthorityRecord next; Expect(NpcAuthorityRules.Next(p.Host.Rec, true, 1, 2, out next) && next.Generation == 2 && next.Owner == 2, "next record gen 2 owner P2");
            p.SetAuthority(2, 2);
            var s2 = States(N, 3, false); p.Client.SendStates(s2, 2); p.Client.SendBehaviour(Behaviours(N, false), 2);
            p.Pump(() => p.Host.Model.Count == N && s2.All(s => p.Host.Applied.ContainsKey(s.Hash) && Same(p.Host.Applied[s.Hash], s)), 2000, "gen 2 at the host");
            long before = p.Client.NotAuthority; foreach (var d in lateGen1) p.Client.FeedRaw(d);   // client is authority now: refuses
            Expect(p.Client.NotAuthority == before + lateGen1.Count, "late gen-1 datagrams refused after the switch");
            // gen 3: back to the host; a late gen-2 datagram of the client is refused at the host
            p.Host.Capture = new List<byte[]>(); p.Client.SendStates(States(N, 4, false), 2); p.PumpFor(100);
            var lateGen2 = p.Host.Capture.ToList(); p.Host.Capture = null;
            p.SetAuthority(1, 3);
            var s3 = States(N, 5, false); p.Host.SendStates(s3, 3);
            p.Pump(() => s3.All(s => { NpcState a; return p.Client.Applied.TryGetValue(s.Hash, out a) && Same(a, s); }), 2000, "gen 3 at the client");
            before = p.Host.NotAuthority; foreach (var d in lateGen2) p.Host.FeedRaw(d);
            Expect(p.Host.NotAuthority == before + lateGen2.Count, "late gen-2 datagrams refused after switching back");
            long beforeC = p.Client.NotAuthority; foreach (var d in lateGen1) p.Client.FeedRaw(d);
            Expect(p.Client.NotAuthority == beforeC + lateGen1.Count && s3.All(s => Same(p.Client.Applied[s.Hash], s)), "late gen-1 datagrams never override gen 3");
            Expect(p.Client.Model.PeriodResets >= 2 && p.Host.Model.PeriodResets >= 1, "model reset per authority period (client " + p.Client.Model.PeriodResets + ", host " + p.Host.Model.PeriodResets + ")");
            Info("gen 1 host->client " + N + "/" + N + ", gen 2 client->host " + N + "/" + N + ", gen 3 host->client " + N + "/" + N + "; late datagrams refused: " + lateGen1.Count + " gen-1, " + lateGen2.Count + " gen-2");
        }
    }

    // ------------------------------------------------------------------ 08 recovery
    static void Recovery()
    {
        using (var p = new Pair("recover"))
        {
            const int N = 200;
            p.SetAuthority(1, 1);
            var gate = new RecoveryGate(); double now = 100;
            // authority answers a resync request exactly like NpcSync.OnResync: the next tick is a full snapshot
            bool forceFull = false;
            p.Host.OnResync = (region, gen, who, why) => { if (region == Region && gen == p.Host.Rec.Generation) forceFull = true; };
            var s0 = States(N, 0, false); p.Host.SendStates(s0, 1);
            p.Pump(() => p.Client.Model.Count == N, 2000, "initial full snapshot");
            // tick with a deliberate exception from the transport on the 2nd part (NpcWorld catches it)
            int calls = 0; bool threw = false;
            try { p.Host.SendStates(States(N, 1, false), 1, w => { if (++calls == 2) throw new InvalidOperationException("injected send failure"); return p.Host.Node.TrySend(w, DeliveryMethod.Unreliable, SessionNode.ChannelState); }); }
            catch (InvalidOperationException) { threw = true; }
            Expect(threw, "exception reached the subsystem guard");
            Expect(gate.OnFailure(now) && !gate.CanRun(now + 1) && gate.CanRun(now + RecoveryGate.BackoffSeconds), "one failure: retry after the backoff, not disabled");
            // NpcSync.Recover on the observer: state dropped; after the backoff it asks for a full snapshot (MsgType 30, reliable)
            p.Client.Model.Reset(); p.Client.Applied.Clear();
            var w2 = new NetDataWriter(); NpcResyncCodec.Write(w2, Region, 1, 2, NpcResyncCodec.ReasonRecovered);
            Expect(p.Client.Node.TrySend(w2, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable), "resync request sent");
            p.Pump(() => forceFull, 2000, "resync request reaches the authority");
            var full = States(N, 2, false); var r = p.Host.SendStates(full, 1);   // forced full tick
            p.Pump(() => full.All(s => { NpcState a; return p.Client.Applied.TryGetValue(s.Hash, out a) && Same(a, s); }), 2000, "every NPC applied again");
            Expect(gate.OnSuccess() && gate.Recoveries == 1 && !gate.Disabled, "recovered (gate)");
            Info("after the injected exception: resync answered, full snapshot " + r.Parts + " parts, " + N + "/" + N + " NPCs applied again, missing 0");
            // repeated failures: disabled only after 5 within 60 s
            var g2 = new RecoveryGate(); bool alive = true;
            for (int i = 0; i < 4; i++) alive &= g2.OnFailure(10 + i * 3);
            Expect(alive && !g2.Disabled, "4 failures in 12 s: still recovering");
            Expect(!g2.OnFailure(25) && g2.Disabled, "5th failure within 60 s: disabled");
            var g3 = new RecoveryGate(); for (int i = 0; i < 10; i++) Expect(g3.OnFailure(i * 20.0), "failures 20 s apart never disable");
        }
    }

    // ------------------------------------------------------------------ 09 rules
    static void ObserverRulesTest()
    {
        Expect(!ObserverRules.AskResync(1.0, 100, 10) && ObserverRules.AskResync(2.5, 1, 10) && !ObserverRules.AskResync(5, 0, 10) && !ObserverRules.AskResync(5, 3, 1), "ask after 2 s observing, only when NPCs miss states, at most every 2 s");
        Expect(!ObserverRules.Release(3, 10) && ObserverRules.Release(9, 9) && !ObserverRules.Release(9, 5), "release to the original AI after 8 s without any state");
        var w = new NetDataWriter(); NpcResyncCodec.Write(w, 99, 3, 2, NpcResyncCodec.ReasonStale);
        var r = new NetDataReader(w.CopyData()); Expect(r.GetByte() == 30, "MsgType 30");
        int region; ushort gen; byte who, why;
        Expect(NpcResyncCodec.TryRead(r, out region, out gen, out who, out why) && region == 99 && gen == 3 && who == 2 && why == NpcResyncCodec.ReasonStale, "round trip");
        Expect(ProtocolInfo.ProtocolVersion == 57 && ProtocolInfo.ModVersion == "0.37.6", "protocol 57 / mod 0.37.6 (W10.5; 55 = 0.37.4, 53 = incompatible wire change of MsgType 25 / 28 / 29)");
    }
}
