// W10.3 tests: regional world + NPC synchronization over REAL LiteNetLib (two local SessionNodes, join code), the
// production wire / rules of src/Shared (EntityLifeCodec, EntityLedger, EntityBook, EntityDigests, DigestWatch,
// SnapshotStream / NpcStateCodec, NpcAuthorityRules, NpcResyncCodec) used exactly as TrafficSync / NpcSync / EntityDiag
// use them, plus a Mono.Cecil check of every original member the Unity side looks up (SidewalkAI, AITrafficController,
// SpawnRandomFromPool, SpawnTypeFromPool).
// Boundary (stated, not hidden): the Unity side (original SidewalkAI / AITrafficController objects, Harmony prefixes, the
// copies, the minimap) cannot run outside the game; it is covered by the two-PC plan (docs/TESTING.md section 76).
// Negative controls (0.37.2 rules + 0.37.2 NPC capture): tests/w103-negative.ps1 + tests/W103Legacy0372.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using LiteNetLib;
using LiteNetLib.Utils;
using Mono.Cecil;
using TS2MP.Shared;

static class W103Tests
{
    static int _passed, _failed, _port = 38620;
    static string _logDir, _managed;
    const string Game = "1.27c";
    const int Madison = 99, Hillville = 97;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        _logDir = Path.Combine(Path.GetTempPath(), "ts2mp-w103-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_logDir);
        Run("01 lifecycle rules: spawn / despawn / pool reuse = new id, duplicate spawn ignored, unknown despawn counted, full set removes extras, stale sequence ignored, generation change resets", LifecycleRules);
        Run("02 authority rule (first active player): client on Madison first + host later -> client stays; host on Hillville first + client later -> host stays; different maps; tie; frozen owner; no reclaim; leave / reconnect", AuthorityRule);
        Run("03 real transport, mixed world: 100 residents + 10 pedestrians + 30 traffic cars with pool churn for 60 ticks: every id of every category registered, applied, digests equal, no duplicate, no ghost", MixedWorld);
        Run("04 real transport + lossy relay (30 % loss both ways, 5..150 ms delay): despawns / spawns during loss, reliable lifecycle converges, no ghost copy, states converge", LifecycleUnderLoss);
        Run("05 late join: observer starts after 40 ticks of churn, asks (NpcResync Join), gets a full set while spawns / despawns continue between its parts: exact set, nothing older written over newer", LateJoin);
        Run("06 authority leaves the region: host -> client (gen 2), the former authority's late gen-1 lifecycle / states refused, new authority's full set replaces the old set, host back = no reclaim", AuthorityLeaves);
        Run("07 two regions at once (Madison + Hillville): each its own authority, messages of the other region refused", TwoRegions);
        Run("08 digest mismatch: categories named, two in a row -> resync, full set -> match", DigestResync);
        Run("09 network limits: lifecycle <= 894 B, traffic pose parts <= GetMaxSinglePacketSize(Unreliable), digest size; 500 census NPCs + 200 cars per tick cost", LimitsAndCost);
        Run("10 original members looked up by the Unity side exist (Mono.Cecil, Assembly-CSharp 1.27c)", OriginalMembers);
        Run("11 versions: protocol 57 / mod 0.37.6, message types 31..33 unique", Versions);
        Console.WriteLine(_failed == 0 ? "W10.3 TESTS PASSED (" + _passed + ")" : "W10.3 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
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

    // ------------------------------------------------------------------ simulated authority world (what the Unity side feeds in)
    sealed class World
    {
        public readonly List<uint> Residents = new List<uint>(), Dogs = new List<uint>(), Pedestrians = new List<uint>();
        public readonly EntityLedger Ledger = new EntityLedger();
        public readonly Dictionary<uint, float[]> CarPose = new Dictionary<uint, float[]>();
        public readonly List<int> Pooled = new List<int>(); public readonly Dictionary<int, uint> Active = new Dictionary<int, uint>();   // car object index -> entity id
        readonly Random _rnd;
        public World(int residents, int peds, int cars, int seed)
        {
            _rnd = new Random(seed);
            for (int i = 0; i < residents; i++) { uint h = 0xA0000000u + (uint)i * 7919u + 1u; if (i % 25 == 24) Dogs.Add(h); else Residents.Add(h); }
            for (int i = 0; i < peds; i++) Pedestrians.Add(0xB0000000u + (uint)i * 104729u + 3u);
            for (int i = 0; i < cars; i++) Enable(i);
        }
        public void Enable(int car)   // = AITrafficController.EnableCar postfix: a new activation, a new id
        {
            Pooled.Remove(car);
            float x = _rnd.Next(-500, 500), z = _rnd.Next(-500, 500);
            uint id = Ledger.Spawn(EntityKind.TrafficCar, (ushort)(car % 7), x, 45f, z, NpcStateRules.Yaw(_rnd.Next(360)), car);
            Active[car] = id; CarPose[id] = new[] { x, 45f, z };
        }
        public void Pool(int car)     // = MoveCarToPool prefix
        {
            uint id; if (!Active.TryGetValue(car, out id)) return;
            Active.Remove(car); CarPose.Remove(id); Ledger.Despawn(id); Pooled.Add(car);
        }
        public void Churn(int k)      // k cars culled + k other cars re-enabled from the pool (pool reuse)
        {
            var act = Active.Keys.ToList();
            for (int i = 0; i < k && act.Count > 0; i++) { int c = act[_rnd.Next(act.Count)]; act.Remove(c); Pool(c); }
            for (int i = 0; i < k && Pooled.Count > 0; i++) Enable(Pooled[_rnd.Next(Pooled.Count)]);
            foreach (var kv in CarPose) { kv.Value[0] += 1.5f; kv.Value[2] -= 0.75f; }
        }
        public List<NpcState> NpcStates(int tick)
        {
            var l = new List<NpcState>();
            foreach (var h in Residents.Concat(Dogs).Concat(Pedestrians))
                l.Add(new NpcState { Hash = h, X = (h % 1000) + tick * 0.1f, Y = 46f, Z = (h % 777) - tick * 0.2f, Yaw = NpcStateRules.Yaw(tick), Clip = NpcStateRules.ClipHash("walk"), Flags = NpcState.Active, Peace = 10 });
            return l;
        }
        public List<NpcState> CarStates()
        {
            var l = new List<NpcState>();
            foreach (var kv in CarPose) l.Add(new NpcState { Hash = kv.Key, X = kv.Value[0], Y = kv.Value[1], Z = kv.Value[2], Yaw = 0, Flags = NpcState.Active });
            return l;
        }
        public List<KindDigest> Digest()
        {
            return new List<KindDigest> { EntityDigests.Of(EntityKind.Resident, Residents), EntityDigests.Of(EntityKind.Dog, Dogs), EntityDigests.Of(EntityKind.Pedestrian, Pedestrians), EntityDigests.Of(EntityKind.TrafficCar, Ledger.Active.Select(kv => kv.Key)) };
        }
    }

    // ------------------------------------------------------------------ one PC (authority or observer) on a real SessionNode
    sealed class Pc
    {
        public SessionNode Node; public byte Slot; public int Region = Madison;
        public NpcAuthorityRecord Rec; public bool HasRec;
        // observer side (what TrafficSync / NpcSync hold)
        public readonly EntityBook Book = new EntityBook();
        public readonly Dictionary<uint, string> Copies = new Dictionary<uint, string>();   // id -> "copy object" (ghost check)
        public readonly SnapshotModel<NpcState> NpcModel = new SnapshotModel<NpcState>(s => s.Hash), CarModel = new SnapshotModel<NpcState>(s => s.Hash);
        public readonly Dictionary<uint, NpcState> NpcApplied = new Dictionary<uint, NpcState>(), CarApplied = new Dictionary<uint, NpcState>();
        public HashSet<uint> CensusNpcs = new HashSet<uint>();   // the scene NPCs this PC has (census)
        public long LifeRecv, LifeRefused, CopyGhosts, Unmapped, Resyncs, DigestsIn, DigestBad; public byte LastResyncReason;
        public readonly List<KindDigest> LastDigest = new List<KindDigest>();
        readonly List<EntityLife> _rx = new List<EntityLife>(), _sp = new List<EntityLife>(), _dp = new List<EntityLife>();
        readonly List<NpcState> _srx = new List<NpcState>(), _sfresh = new List<NpcState>();
        // authority side
        public readonly NetDataWriter W = new NetDataWriter(), Scratch = new NetDataWriter(); public readonly List<int> Ends = new List<int>(), Sizes = new List<int>();
        public uint LifeSeq, Snap; public int LargestLife;
        public Action<byte> OnResync;

        bool Accept(int region, byte sender, ushort gen) { return region == Region && NpcAuthorityRules.Accept(Rec, HasRec, sender, gen); }   // = NpcAuthoritySync.Accept

        public void Hook()
        {
            Node.MessageReceived += (peer, type, r) =>
            {
                if (type == (byte)MsgType.EntityLife)
                {
                    LifeRecv++; EntityLifeHeader h;
                    if (!EntityLifeCodec.TryRead(r, out h, _rx)) throw new Exception("malformed lifecycle");
                    if (!Accept(h.Region, h.Sender, h.Generation)) { LifeRefused++; return; }
                    _sp.Clear(); _dp.Clear(); Book.Apply(h, _rx, _sp, _dp);
                    foreach (var e in _dp) Copies.Remove(e.Id);                                   // TrafficSync.RemoveCopy
                    foreach (var e in _sp) { if (Copies.ContainsKey(e.Id)) CopyGhosts++; Copies[e.Id] = "copy v" + e.Variant; }   // MakeCopy
                }
                else if (type == (byte)MsgType.NpcState || type == (byte)MsgType.TrafficState)
                {
                    SnapshotHeader h; bool car = type == (byte)MsgType.TrafficState;
                    var res = SnapshotStream.ReceiveStates(r, x => Accept(x.Region, x.Sender, x.Generation), car ? CarModel : NpcModel, _srx, _sfresh, out h);
                    if (res != SnapshotRx.Fresh) return;
                    foreach (var s in _sfresh)
                    {
                        if (car) { if (!Copies.ContainsKey(s.Hash)) { Unmapped++; continue; } CarApplied[s.Hash] = s; }
                        else { if (!CensusNpcs.Contains(s.Hash)) { Unmapped++; continue; } NpcApplied[s.Hash] = s; }
                    }
                }
                else if (type == (byte)MsgType.NpcResync)
                {
                    int region; ushort gen; byte who, why;
                    if (NpcResyncCodec.TryRead(r, out region, out gen, out who, out why) && region == Region && HasRec && gen == Rec.Generation) { Resyncs++; LastResyncReason = why; if (OnResync != null) OnResync(why); }
                }
                else if (type == (byte)MsgType.EntityDigest)
                {
                    int region; ushort gen; byte sender;
                    if (EntityDigests.TryRead(r, out region, out gen, out sender, LastDigest) && Accept(region, sender, gen)) DigestsIn++;
                }
            };
        }

        // authority: TrafficSync.SendLife (reliable ordered, <= 40 entries per message, full set flags)
        public void SendLife(List<EntityLife> list, bool full, ushort gen)
        {
            int n = list.Count, from = 0;
            if (n == 0 && !full) return;
            do
            {
                int k = Math.Min(EntityLifeCodec.MaxPerMessage, n - from); byte flags = 0;
                if (full && from == 0) flags |= EntityLifeHeader.FullBegin;
                if (full && from + k >= n) flags |= EntityLifeHeader.FullEnd;
                W.Reset(); EntityLifeCodec.Write(W, Region, gen, Slot, ++LifeSeq, flags, list, from, k);
                if (W.Length > LargestLife) LargestLife = W.Length;
                Expect(Node.TrySend(W, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable), "lifecycle send");
                from += k;
            } while (from < n);
        }
        public void FlushQueue(World w, ushort gen) { SendLife(w.Ledger.Queue, false, gen); w.Ledger.Queue.Clear(); }
        public void SendFull(World w, ushort gen)
        {
            w.Ledger.Queue.Clear(); var full = new List<EntityLife>();
            w.Ledger.FullSet(full, (id, l) => { var p = w.CarPose[id]; return new EntityLife { X = p[0], Y = p[1], Z = p[2] }; });
            SendLife(full, true, gen);
        }
        public void SendStates(MsgType type, List<NpcState> l, ushort gen)
        {
            var n = Node;
            SnapshotStream.Send(n, W, Scratch, Ends, type, Region, gen, Slot, ++Snap, l, NpcStateCodec.PutEntry, x => n.TrySend(x, DeliveryMethod.Unreliable, SessionNode.ChannelState), Sizes);
        }
        public void AskResync(ushort gen, byte reason) { W.Reset(); NpcResyncCodec.Write(W, Region, gen, Slot, reason); Node.TrySend(W, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable); }
        public void SendDigest(World w, ushort gen) { W.Reset(); EntityDigests.Write(W, Region, gen, Slot, w.Digest()); Node.TrySend(W, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable); }

        // what the observer's registry digest is built from (EntityDiag.Collect: NpcSync census NPCs + TrafficSync book)
        public List<KindDigest> LocalDigest(World w)
        {
            return new List<KindDigest> {
                EntityDigests.Of(EntityKind.Resident, w.Residents.Where(CensusNpcs.Contains)), EntityDigests.Of(EntityKind.Dog, w.Dogs.Where(CensusNpcs.Contains)),
                EntityDigests.Of(EntityKind.Pedestrian, w.Pedestrians.Where(CensusNpcs.Contains)), EntityDigests.Of(EntityKind.TrafficCar, Book.All.Select(kv => kv.Key)) };
        }
    }

    sealed class Pair : IDisposable
    {
        public Pc Host = new Pc { Slot = 1 }, Client = new Pc { Slot = 2 };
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
        public void SetAuthority(byte owner, ushort gen, int region = Madison)
        {
            var rec = new NpcAuthorityRecord { RegionEpoch = 1, Generation = gen, Owner = owner };
            Host.Rec = rec; Host.HasRec = true; Client.Rec = rec; Client.HasRec = true; Host.Region = region; Client.Region = region;
        }
        public void Pump(Func<bool> until, int ms, string what)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { Tick(); if (until()) return; Thread.Sleep(2); }
            throw new Exception("timeout: " + what);
        }
        public void PumpFor(int ms) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { Tick(); Thread.Sleep(2); } }
        void Tick() { if (Relay != null) Relay.Tick(); Host.Node.Tick(); Client.Node.Tick(); if (Relay != null) Relay.Tick(); }
        public void Dispose() { Client.Node.Dispose(); Host.Node.Dispose(); if (Relay != null) Relay.Dispose(); }
    }

    sealed class LossyRelay : IDisposable
    {
        readonly Socket _s; readonly IPEndPoint _host; EndPoint _client; readonly Random _rnd = new Random(4321);
        struct Q { public DateTime Due; public byte[] D; public bool ToHost; }
        readonly List<Q> _q = new List<Q>(); readonly byte[] _buf = new byte[4096];
        public readonly int Port; public bool Lossy; public int LossPct = 30, MinDelay = 5, MaxDelay = 150;
        public long In, Dropped;
        public LossyRelay(int hostPort)
        {
            _s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); _s.Bind(new IPEndPoint(IPAddress.Loopback, 0)); _s.Blocking = false;
            try { _s.IOControl(-1744830452, new byte[] { 0 }, null); } catch { }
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
                try { _s.SendTo(q.D, to); } catch (SocketException) { }
            }
        }
        public void Dispose() { _s.Close(); }
    }

    static bool SameSet(EntityBook b, EntityLedger l)
    {
        if (b.Count != l.Count) return false;
        foreach (var kv in l.Active) { EntityBook.Rec r; if (!b.TryGet(kv.Key, out r) || r.Kind != kv.Value.Kind || r.Variant != kv.Value.Variant) return false; }
        return true;
    }
    static bool AllDigestsMatch(Pc obs, World w) { return EntityDigests.Compare(w.Digest(), obs.LocalDigest(w), null) == 0; }

    // ------------------------------------------------------------------ 01
    static void LifecycleRules()
    {
        var ledger = new EntityLedger(); var book = new EntityBook(); var sp = new List<EntityLife>(); var dp = new List<EntityLife>();
        var h = new EntityLifeHeader { Region = Madison, Generation = 1, Sender = 1, Seq = 1 };
        uint a = ledger.Spawn(EntityKind.TrafficCar, 2, 1, 2, 3, 0, null), b = ledger.Spawn(EntityKind.TrafficCar, 3, 4, 5, 6, 0, null);
        book.Apply(h, ledger.Queue, sp, dp); ledger.Queue.Clear();
        Expect(sp.Count == 2 && dp.Count == 0 && book.Count == 2, "two spawns");
        // pool reuse: the same car object leaves (despawn a) and comes back with a NEW id
        ledger.Despawn(a); uint a2 = ledger.Spawn(EntityKind.TrafficCar, 2, 9, 9, 9, 0, null);
        Expect(a2 != a, "pool reuse = new id");
        sp.Clear(); dp.Clear(); h.Seq = 2; book.Apply(h, ledger.Queue, sp, dp); ledger.Queue.Clear();
        Expect(dp.Count == 1 && dp[0].Id == a && sp.Count == 1 && sp[0].Id == a2 && !book.Contains(a) && book.Contains(a2), "despawn old life + spawn new life");
        // duplicate spawn (same id, same variant) -> pose update, no second copy
        sp.Clear(); dp.Clear(); h.Seq = 3; book.Apply(h, new List<EntityLife> { new EntityLife { Op = EntityLife.Spawn, Kind = EntityKind.TrafficCar, Id = b, Variant = 3, X = 7 } }, sp, dp);
        Expect(sp.Count == 0 && book.DuplicateSpawns == 1, "duplicate spawn ignored");
        // unknown despawn
        sp.Clear(); dp.Clear(); h.Seq = 4; book.Apply(h, new List<EntityLife> { new EntityLife { Op = EntityLife.Despawn, Kind = EntityKind.TrafficCar, Id = 999 } }, sp, dp);
        Expect(dp.Count == 0 && book.UnknownDespawns == 1, "unknown despawn counted, nothing removed");
        // stale sequence
        sp.Clear(); dp.Clear(); h.Seq = 3; book.Apply(h, new List<EntityLife> { new EntityLife { Op = EntityLife.Despawn, Kind = EntityKind.TrafficCar, Id = b } }, sp, dp);
        Expect(book.Contains(b) && book.Stale == 1, "older sequence ignored");
        // full set without b -> b removed
        sp.Clear(); dp.Clear(); h.Seq = 5; h.Flags = EntityLifeHeader.FullBegin | EntityLifeHeader.FullEnd;
        book.Apply(h, new List<EntityLife> { new EntityLife { Op = EntityLife.Spawn, Kind = EntityKind.TrafficCar, Id = a2, Variant = 2 } }, sp, dp);
        Expect(book.Count == 1 && book.Contains(a2) && dp.Count == 1 && dp[0].Id == b && book.FullSets == 1, "full set replaces the set");
        // generation change -> reset (everything despawned) before applying
        sp.Clear(); dp.Clear(); var h2 = new EntityLifeHeader { Region = Madison, Generation = 2, Sender = 2, Seq = 1 };
        book.Apply(h2, new List<EntityLife>(), sp, dp);
        Expect(book.Count == 0 && dp.Count == 1, "new authority period: old set despawned");
        // codec round trip + malformed refusal
        var w = new NetDataWriter(); var list = new List<EntityLife> { new EntityLife { Op = EntityLife.Spawn, Kind = EntityKind.TrafficCar, Id = 5, Variant = 65535, X = -99999, Y = 99999, Z = 1, Yaw = 65535 } };
        EntityLifeCodec.Write(w, Madison, 7, 2, 9, 3, list, 0, 1);
        var r = new NetDataReader(w.CopyData()); r.GetByte(); EntityLifeHeader rh; var got = new List<EntityLife>();
        Expect(EntityLifeCodec.TryRead(r, out rh, got) && rh.Generation == 7 && rh.Sender == 2 && rh.Seq == 9 && rh.Begin && rh.End && got.Count == 1 && got[0].Variant == 65535 && got[0].X == -99999, "codec round trip " + w.Length + " B");
        var bad = w.CopyData(); bad[bad.Length - 22] = 9;   // invalid op
        r = new NetDataReader(bad); r.GetByte(); Expect(!EntityLifeCodec.TryRead(r, out rh, got), "invalid op refused");
    }

    // ------------------------------------------------------------------ 02
    static byte Bit(params int[] s) { int b = 0; foreach (var x in s) b |= 1 << x; return (byte)b; }

    // Host bookkeeping exactly as NpcAuthoritySync.HostDecide: TrackArrivals -> Choose -> TransferNow -> Next.
    sealed class HostAuth
    {
        public readonly double[] Since = NpcAuthorityRules.NewArrivals(); public NpcAuthorityRecord Cur; public bool Has; byte _cand; double _candSince;
        public byte Decide(byte present, byte frozen, double now, ushort epoch = 1)
        {
            NpcAuthorityRules.TrackArrivals(present, Since, now);
            byte cand = NpcAuthorityRules.Choose(present, frozen, Has ? Cur.Owner : (byte)0, Since);
            if (cand != _cand) { _cand = cand; _candSince = now; }
            bool curPresent = Has && Cur.Owner != 0 && (present & (1 << Cur.Owner)) != 0;
            byte owner = (Has && Cur.RegionEpoch == epoch && !NpcAuthorityRules.TransferNow(Cur.Owner, cand, curPresent, _candSince, now)) ? Cur.Owner : cand;
            NpcAuthorityRecord next; if (NpcAuthorityRules.Next(Cur, Has, epoch, owner, out next)) { Cur = next; Has = true; }
            return Cur.Owner;
        }
    }

    static void AuthorityRule()
    {
        // Madison: the client (P2) is there first, the host (P1) arrives later -> P2 stays, P1 follows
        var m = new HostAuth(); double t = 0;
        Expect(m.Decide(Bit(2), 0, t) == 2, "P2 alone on Madison simulates");
        for (t = 0.25; t < 10; t += 0.25) Expect(m.Decide(Bit(1, 2), t < 3 ? Bit(1) : (byte)0, t) == 2, "P1 arrives (loading = frozen, then running): P2 stays authority at t=" + t);
        ushort g = m.Cur.Generation;
        // P2 pauses / is caught -> P1 takes over after the hold; P2 runs again -> P1 stays (no reclaim)
        for (; t < 11.5; t += 0.25) m.Decide(Bit(1, 2), Bit(2), t);
        Expect(m.Cur.Owner == 1 && m.Cur.Generation == g + 1, "frozen owner P2 -> P1 after the hold (gen + 1)");
        for (; t < 20; t += 0.25) Expect(m.Decide(Bit(1, 2), 0, t) == 1, "P2 back: P1 stays (no reclaim)");
        // P1 leaves -> P2 at once; P1 reconnects -> P2 stays
        Expect(m.Decide(Bit(2), 0, t) == 2, "authority leaves: the remaining player at once");
        for (t += 0.25; t < 25; t += 0.25) Expect(m.Decide(Bit(1, 2), 0, t) == 2, "reconnect / return of the former authority (= host): no reclaim");
        // Hillville: the host is there first, the client later -> host stays
        var h = new HostAuth(); t = 0;
        Expect(h.Decide(Bit(1), 0, t) == 1, "host alone on Hillville");
        for (t = 0.25; t < 5; t += 0.25) Expect(h.Decide(Bit(1, 2), 0, t) == 1, "client arrives: host stays");
        // both enter in the same host poll -> deterministic lower slot (the only exact tie)
        var tie = new HostAuth(); Expect(tie.Decide(Bit(1, 2), 0, 0) == 1, "same poll: lower slot");
        var tie2 = new HostAuth(); Expect(tie2.Decide(Bit(1, 2), Bit(1), 0) == 2, "same poll, P1 still loading: P2");
        // different maps at the same time: each region its own record + owner (P1 Madison, P2 Hillville)
        var ma = new HostAuth(); var hi = new HostAuth();
        Expect(ma.Decide(Bit(1), 0, 0) == 1 && hi.Decide(Bit(2), 0, 0) == 2, "different regions: each player owns its own");
        Info("Madison sequence: P2 first -> P1 joins (P2 stays) -> P2 paused (P1, gen " + (g + 1) + ") -> P2 back (P1 stays) -> P1 leaves (P2) -> P1 back (P2 stays); final gen " + m.Cur.Generation);
    }

    // ------------------------------------------------------------------ 03
    static void MixedWorld()
    {
        using (var p = new Pair("mixed"))
        {
            p.SetAuthority(1, 1);
            var w = new World(100, 10, 30, 7); var a = p.Host; var o = p.Client;
            o.CensusNpcs = new HashSet<uint>(w.Residents.Concat(w.Dogs).Concat(w.Pedestrians));   // the observer's census of the same scenes
            a.SendFull(w, 1);
            long spawns = 0, despawns = 0;
            for (int tick = 0; tick < 60; tick++)
            {
                if (tick % 3 == 0) { long s0 = w.Ledger.Spawns, d0 = w.Ledger.Despawns; w.Churn(2); spawns += w.Ledger.Spawns - s0; despawns += w.Ledger.Despawns - d0; }
                a.FlushQueue(w, 1);
                a.SendStates(MsgType.NpcState, w.NpcStates(tick), 1);
                a.SendStates(MsgType.TrafficState, w.CarStates(), 1);
                if (tick % 20 == 19) a.SendDigest(w, 1);
                p.PumpFor(15);
            }
            p.Pump(() => SameSet(o.Book, w.Ledger) && o.CarApplied.Keys.Where(o.Copies.ContainsKey).Count() == w.Ledger.Count && o.NpcApplied.Count == 110 && o.DigestsIn == 3, 3000, "observer complete + 3 digests");
            var ddiff = new List<string>(); EntityDigests.Compare(o.LastDigest, o.LocalDigest(w), ddiff); if (ddiff.Count > 0) Info("digest diff: " + string.Join("; ", ddiff.ToArray()));
            Expect(o.Copies.Count == w.Ledger.Count && o.Copies.Keys.All(w.Ledger.IsLive), "copies == authority cars (no ghost, no missing)");
            Expect(o.CopyGhosts == 0 && o.Book.DuplicateSpawns == 0, "no duplicate spawn");
            Expect(AllDigestsMatch(o, w), "registry digests equal in every category");
            Expect(o.DigestsIn >= 1 && EntityDigests.Compare(o.LastDigest, o.LocalDigest(w), null) == 0, "the authority's last digest (MsgType 33) matches the observer registry");
            int res = w.Residents.Count(o.NpcApplied.ContainsKey), dogs = w.Dogs.Count(o.NpcApplied.ContainsKey), peds = w.Pedestrians.Count(o.NpcApplied.ContainsKey);
            Info("categories (sent / applied / missing): Resident " + w.Residents.Count + "/" + res + "/" + (w.Residents.Count - res) + ", Dog " + w.Dogs.Count + "/" + dogs + "/" + (w.Dogs.Count - dogs)
                + ", Pedestrian " + w.Pedestrians.Count + "/" + peds + "/" + (w.Pedestrians.Count - peds) + ", TrafficCar " + w.Ledger.Count + "/" + o.Copies.Count + "/" + (w.Ledger.Count - o.Copies.Count)
                + "; lifecycle " + spawns + " spawns + " + despawns + " despawns during the run, " + o.LifeRecv + " lifecycle messages (largest " + a.LargestLife + " B), unmapped poses " + o.Unmapped);
            Expect(res == w.Residents.Count && dogs == w.Dogs.Count && peds == w.Pedestrians.Count, "every census NPC applied");
        }
    }

    // ------------------------------------------------------------------ 04
    static void LifecycleUnderLoss()
    {
        using (var p = new Pair("loss", true))
        {
            p.SetAuthority(1, 1);
            var w = new World(100, 10, 30, 11); var a = p.Host; var o = p.Client;
            o.CensusNpcs = new HashSet<uint>(w.Residents.Concat(w.Dogs).Concat(w.Pedestrians));
            a.SendFull(w, 1); p.PumpFor(200);
            p.Relay.Lossy = true;
            for (int tick = 0; tick < 60; tick++)
            {
                w.Churn(3);   // despawns + spawns while 30 % of all datagrams are dropped
                a.FlushQueue(w, 1);
                a.SendStates(MsgType.TrafficState, w.CarStates(), 1);
                if (tick % 10 == 0) a.SendStates(MsgType.NpcState, w.NpcStates(tick), 1);
                p.PumpFor(40);
            }
            p.Relay.Lossy = false;
            p.Pump(() => SameSet(o.Book, w.Ledger), 12000, "reliable lifecycle converges after loss");
            for (int i = 0; i < 3; i++) { a.SendStates(MsgType.TrafficState, w.CarStates(), 1); a.SendStates(MsgType.NpcState, w.NpcStates(100 + i), 1); p.PumpFor(60); }
            p.Pump(() => w.Ledger.Active.All(kv => o.CarApplied.ContainsKey(kv.Key)) && o.NpcApplied.Count == 110, 3000, "states converge");
            Expect(o.Copies.Count == w.Ledger.Count && o.Copies.Keys.All(w.Ledger.IsLive) && o.CopyGhosts == 0, "no ghost copy after despawns during loss");
            Info("relay dropped " + p.Relay.Dropped + " of " + p.Relay.In + " UDP datagrams; " + w.Ledger.Spawns + " spawns / " + w.Ledger.Despawns + " despawns; observer set " + o.Book.Count + " == authority " + w.Ledger.Count + ", ghosts 0, unknown despawns " + o.Book.UnknownDespawns);
        }
    }

    // ------------------------------------------------------------------ 05
    static void LateJoin()
    {
        using (var p = new Pair("late"))
        {
            p.SetAuthority(1, 1);
            var w = new World(100, 10, 30, 21); var a = p.Host; var o = p.Client;
            o.CensusNpcs = new HashSet<uint>(w.Residents.Concat(w.Dogs).Concat(w.Pedestrians));
            for (int tick = 0; tick < 40; tick++) { w.Churn(2); w.Ledger.Queue.Clear(); }   // the observer is not in the region yet: nothing sent
            a.OnResync = why =>
            {
                // the full set in parts with live churn BETWEEN them (TrafficSync sends queued changes after the full set, same channel)
                var full = new List<EntityLife>(); w.Ledger.Queue.Clear();
                w.Ledger.FullSet(full, (id, l) => { var q = w.CarPose[id]; return new EntityLife { X = q[0], Y = q[1], Z = q[2] }; });
                a.SendLife(full.Take(15).ToList(), false, 1);   // not a full set yet: these are plain spawns
                w.Churn(4); a.FlushQueue(w, 1);
                full.Clear(); w.Ledger.FullSet(full, (id, l) => { var q = w.CarPose[id]; return new EntityLife { X = q[0], Y = q[1], Z = q[2] }; });
                a.SendLife(full, true, 1);
                w.Churn(4); a.FlushQueue(w, 1);
                a.SendStates(MsgType.NpcState, w.NpcStates(41), 1); a.SendStates(MsgType.TrafficState, w.CarStates(), 1);
            };
            o.AskResync(1, NpcResyncCodec.ReasonJoin);   // NpcSync.SetMode(Observer) / TrafficSync.SetMode(Observer)
            p.Pump(() => a.Resyncs == 1 && SameSet(o.Book, w.Ledger) && o.NpcApplied.Count == 110, 4000, "late joiner has the exact existing world");
            p.Pump(() => w.Ledger.Active.All(kv => o.CarApplied.ContainsKey(kv.Key)), 2000, "poses of every car");
            Expect(a.LastResyncReason == NpcResyncCodec.ReasonJoin && o.Copies.Count == w.Ledger.Count && o.CopyGhosts == 0, "join reason, exact copies");
            // a late part of an older snapshot never writes over a newer one (per-entity model)
            var older = w.NpcStates(5); var nowStates = o.NpcApplied.ToDictionary(kv => kv.Key, kv => kv.Value);
            a.Snap -= 10; a.SendStates(MsgType.NpcState, older, 1); a.Snap += 20; p.PumpFor(150);
            Expect(nowStates.All(kv => o.NpcApplied[kv.Key].X == kv.Value.X), "older snapshot did not overwrite newer states");
            Info("late join after 40 ticks: " + w.Ledger.Count + " cars (" + w.Ledger.Spawns + " activations so far), observer book " + o.Book.Count + ", full sets " + o.Book.FullSets + ", stale snapshot entries skipped " + o.NpcModel.Stale);
        }
    }

    // ------------------------------------------------------------------ 06
    static void AuthorityLeaves()
    {
        using (var p = new Pair("leave"))
        {
            p.SetAuthority(1, 1);
            var hostWorld = new World(100, 10, 20, 31); var a = p.Host; var o = p.Client;
            o.CensusNpcs = new HashSet<uint>(hostWorld.Residents.Concat(hostWorld.Dogs).Concat(hostWorld.Pedestrians));
            a.CensusNpcs = new HashSet<uint>(o.CensusNpcs);
            a.SendFull(hostWorld, 1); a.SendStates(MsgType.NpcState, hostWorld.NpcStates(0), 1);
            p.Pump(() => SameSet(o.Book, hostWorld.Ledger), 2000, "gen 1 set");
            // host leaves -> client authority gen 2 (its own original traffic starts: its own ledger)
            p.SetAuthority(2, 2);
            var clientWorld = new World(100, 10, 12, 41);
            long refusedBefore = o.LifeRefused;
            hostWorld.Churn(3); a.FlushQueue(hostWorld, 1); a.SendStates(MsgType.TrafficState, hostWorld.CarStates(), 1);   // late messages of the former authority
            p.PumpFor(150);
            Expect(o.LifeRefused >= 1, "late gen-1 lifecycle of the former authority refused on the new authority");
            // the host (now observer) gets the client's full set
            o.SendFull(clientWorld, 2); o.SendStates(MsgType.NpcState, clientWorld.NpcStates(1), 2);
            p.Pump(() => SameSet(a.Book, clientWorld.Ledger), 2000, "gen 2 full set on the former authority");
            // late gen-1 traffic from the host reaching the client is refused (client is authority now: it does not apply)
            Expect(a.Copies.Keys.All(clientWorld.Ledger.IsLive), "host shows only the new authority's cars");
            // a gen-1 lifecycle message arriving at the host (as observer) after the switch: refused
            var stale = new NetDataWriter(); EntityLifeCodec.Write(stale, Madison, 1, 1, 999, 0, new List<EntityLife> { new EntityLife { Op = EntityLife.Spawn, Kind = EntityKind.TrafficCar, Id = 77777, Variant = 1 } }, 0, 1);
            o.Node.TrySend(stale, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable); p.PumpFor(150);
            Expect(!a.Book.Contains(77777) && a.LifeRefused >= 1, "late lifecycle of the old generation refused");
            Info("host -> client authority: former set replaced by " + a.Book.Count + " cars of gen 2, late gen-1 lifecycle refused " + a.LifeRefused + ", host return without reclaim (test 02)");
        }
    }

    // ------------------------------------------------------------------ 07
    static void TwoRegions()
    {
        using (var p = new Pair("regions"))
        {
            // host on Madison (owner P1 there), client on Hillville (owner P2 there): the records differ per region
            p.Host.Region = Madison; p.Host.Rec = new NpcAuthorityRecord { RegionEpoch = 1, Generation = 1, Owner = 1 }; p.Host.HasRec = true;
            p.Client.Region = Hillville; p.Client.Rec = new NpcAuthorityRecord { RegionEpoch = 1, Generation = 1, Owner = 2 }; p.Client.HasRec = true;
            var wm = new World(100, 6, 10, 51); var wh = new World(0, 4, 8, 52);
            p.Client.CensusNpcs = new HashSet<uint>(wh.Pedestrians); p.Host.CensusNpcs = new HashSet<uint>(wm.Residents.Concat(wm.Pedestrians));
            p.Host.SendFull(wm, 1); p.Host.SendStates(MsgType.NpcState, wm.NpcStates(0), 1);
            p.Client.SendFull(wh, 1); p.Client.SendStates(MsgType.NpcState, wh.NpcStates(0), 1);
            p.PumpFor(300);
            Expect(p.Client.Book.Count == 0 && p.Host.Book.Count == 0 && p.Client.NpcApplied.Count == 0 && p.Host.NpcApplied.Count == 0, "nothing of the other region applied");
            Expect(p.Client.LifeRefused >= 1 && p.Host.LifeRefused >= 1, "other region's lifecycle refused on both PCs");
            Info("Madison (P1) and Hillville (P2) simulated at the same time; cross-region lifecycle refused " + p.Client.LifeRefused + " / " + p.Host.LifeRefused);
        }
    }

    // ------------------------------------------------------------------ 08
    static void DigestResync()
    {
        var w = new World(100, 10, 20, 61);
        var obs = new Pc(); obs.CensusNpcs = new HashSet<uint>(w.Residents.Concat(w.Dogs));   // a PC whose census lacks the pedestrians (0.37.2 situation)
        var diff = new List<string>();
        int bad = EntityDigests.Compare(w.Digest(), obs.LocalDigest(w), diff);
        Expect(bad == 2 && diff.Any(d => d.StartsWith("Pedestrian 10/0")) && diff.Any(d => d.StartsWith("TrafficCar 20/0")), "mismatching categories named: " + string.Join("; ", diff.ToArray()));
        var watch = new DigestWatch();
        Expect(!watch.OnCompare(bad) && watch.OnCompare(bad) && watch.ResyncsAsked == 1, "two mismatches in a row -> resync");
        // full set + complete census -> match
        obs.CensusNpcs.UnionWith(w.Pedestrians);
        var sp = new List<EntityLife>(); var dp = new List<EntityLife>(); var full = new List<EntityLife>();
        w.Ledger.FullSet(full, (id, l) => new EntityLife());
        obs.Book.Apply(new EntityLifeHeader { Region = Madison, Generation = 1, Sender = 1, Seq = 1, Flags = 3 }, full, sp, dp);
        Expect(EntityDigests.Compare(w.Digest(), obs.LocalDigest(w), diff) == 0 && !watch.OnCompare(0), "after resync: match");
        // same count, other ids -> still a mismatch (XOR / SUM)
        var other = new List<KindDigest> { EntityDigests.Of(EntityKind.Resident, w.Residents.Select(x => x + 1)) };
        Expect(EntityDigests.Compare(new List<KindDigest> { EntityDigests.Of(EntityKind.Resident, w.Residents) }, other, diff) == 1 && diff[0].Contains("same count"), "same count, other ids detected");
    }

    // ------------------------------------------------------------------ 09
    static void LimitsAndCost()
    {
        using (var p = new Pair("limits"))
        {
            p.SetAuthority(1, 1);
            var w = new World(500, 0, 200, 71); var a = p.Host;
            a.Sizes.Clear(); a.SendStates(MsgType.TrafficState, w.CarStates(), 1);
            int limit = a.Node.MaxSinglePacket(DeliveryMethod.Unreliable);
            Expect(a.Sizes.Count > 0 && a.Sizes.All(s => s <= limit), "traffic pose parts <= " + limit + " B (largest " + a.Sizes.Max() + ")");
            a.SendFull(w, 1);
            Expect(a.LargestLife <= EntityLifeCodec.HeaderSize + EntityLifeCodec.MaxPerMessage * EntityLife.WireSize && a.LargestLife <= 894, "lifecycle message <= 894 B (" + a.LargestLife + ")");
            var dw = new NetDataWriter(); EntityDigests.Write(dw, Madison, 1, 1, w.Digest());
            Expect(dw.Length == 9 + 4 * KindDigest.WireSize, "digest 53 B for 4 categories (" + dw.Length + ")");
            p.Pump(() => p.Client.Book.Count == 200, 3000, "200 cars on the observer");
            // cost per authority tick: 500 census NPC states + 200 car states planned / serialized + ledger churn + digest
            var sw = Stopwatch.StartNew(); int gc0 = GC.CollectionCount(0);
            const int Ticks = 200;
            for (int t = 0; t < Ticks; t++)
            {
                w.Churn(1); w.Ledger.Queue.Clear();
                var npc = w.NpcStates(t); var cars = w.CarStates();
                SnapshotParts.Plan(a.Scratch, npc, NpcStateCodec.PutEntry, limit, a.Ends);
                SnapshotParts.Plan(a.Scratch, cars, NpcStateCodec.PutEntry, limit, a.Ends);
                if (t % 50 == 0) w.Digest();
            }
            sw.Stop();
            double ms = sw.Elapsed.TotalMilliseconds / Ticks;
            Info("700 entities: " + ms.ToString("0.000") + " ms per authority tick (test harness incl. list building), gen0 GCs " + (GC.CollectionCount(0) - gc0) + " over " + Ticks + " ticks; traffic parts " + a.Sizes.Count + " (largest " + a.Sizes.Max() + " B of " + limit + "), lifecycle largest " + a.LargestLife + " B, digest " + dw.Length + " B");
            Expect(ms < 5.0, "per-tick cost bounded (< 5 ms at 700 entities)");
        }
    }

    // ------------------------------------------------------------------ 10
    static void OriginalMembers()
    {
        Expect(_managed != null && File.Exists(Path.Combine(_managed, "Assembly-CSharp.dll")), "game Managed folder given (" + _managed + ")");
        var res = new DefaultAssemblyResolver(); res.AddSearchDirectory(_managed);
        var asm = AssemblyDefinition.ReadAssembly(Path.Combine(_managed, "Assembly-CSharp.dll"), new ReaderParameters { AssemblyResolver = res });
        var types = asm.MainModule.GetTypes().ToDictionary(t => t.FullName, t => t);
        Func<string, TypeDefinition> T = n => { TypeDefinition t; Expect(types.TryGetValue(n, out t), "type " + n); return t; };
        var sw = T("SidewalkAI");
        foreach (var f in new[] { "escape", "sees_player", "callCops", "sitting", "surprised", "isCar", "peace_amount", "agent", "anim" }) Expect(sw.Fields.Any(x => x.Name == f), "SidewalkAI." + f);
        Expect(sw.Fields.First(x => x.Name == "peace_amount").FieldType.Name == "Single" && sw.Fields.First(x => x.Name == "anim").FieldType.Name == "Animation", "SidewalkAI field types");
        foreach (var m in new[] { "Update", "IsSeen", "IsNotSeen", "SpotMe", "Surprised", "ChasePlayer", "ChooseNewPoint", "BackToSidewalk", "SetTriggerRange", "PlayAngry", "ActivateRagdoll", "CheckRecognize" })
            Expect(sw.Methods.Any(x => x.Name == m && x.ReturnType.Name == "Void"), "SidewalkAI." + m + " (void)");
        var ctrl = T("TurnTheGameOn.SimpleTrafficSystem.AITrafficController");
        Expect(ctrl.Fields.Any(x => x.Name == "Instance" && x.IsStatic) && ctrl.Fields.Any(x => x.Name == "carList") && ctrl.Fields.Any(x => x.Name == "trafficPrefabs"), "AITrafficController.Instance / carList / trafficPrefabs");
        Expect(ctrl.Methods.Any(x => x.Name == "EnableCar" && x.Parameters.Count == 2 && x.Parameters[0].ParameterType.Name == "Int32"), "EnableCar(int, route)");
        Expect(ctrl.Methods.Any(x => x.Name == "MoveCarToPool" && x.Parameters.Count == 1 && x.Parameters[0].ParameterType.Name == "Int32"), "MoveCarToPool(int)");
        Expect(ctrl.Methods.Any(x => x.Name == "MoveAllCarsToPool" && x.Parameters.Count == 0) && ctrl.Methods.Any(x => x.Name == "SpawnTraffic" && x.Parameters.Count == 0 && x.ReturnType.Name == "Void"), "MoveAllCarsToPool() / SpawnTraffic()");
        foreach (var n in new[] { "TurnTheGameOn.SimpleTrafficSystem.SpawnRandomFromPool", "TurnTheGameOn.SimpleTrafficSystem.SpawnTypeFromPool" })
            Expect(T(n).Methods.Any(x => x.Name == "Update" && x.Parameters.Count == 0 && x.ReturnType.Name == "Void"), n + ".Update()");
        // the only callers of GetCarFromPool are the three suppressed spawn paths
        var callers = new HashSet<string>();
        foreach (var t in asm.MainModule.GetTypes()) foreach (var m in t.Methods.Where(x => x.HasBody)) foreach (var i in m.Body.Instructions)
            { var mr = i.Operand as MethodReference; if (mr != null && mr.Name == "GetCarFromPool" && mr.DeclaringType.Name == "AITrafficController") callers.Add(t.Name + "." + m.Name); }
        Expect(callers.SetEquals(new[] { "AITrafficController.SpawnTraffic", "SpawnRandomFromPool.Update", "SpawnTypeFromPool.Update" }), "GetCarFromPool callers = the 3 suppressed paths (" + string.Join(", ", callers.ToArray()) + ")");
        // pedestrians are placed, never instantiated (SidewalkSpawner coroutine has no Instantiate)
        var spawner = types.Values.First(t => t.FullName == "SidewalkSpawner/<Start>d__3");
        Expect(!spawner.Methods.Where(x => x.HasBody).SelectMany(x => x.Body.Instructions).Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "Instantiate"), "SidewalkSpawner places scene pedestrians (no Instantiate)");
        Info("SidewalkAI: 9 fields + 12 methods; traffic: Instance / carList / trafficPrefabs, EnableCar / MoveCarToPool / MoveAllCarsToPool / SpawnTraffic; GetCarFromPool callers: " + string.Join(", ", callers.ToArray()));
    }

    // ------------------------------------------------------------------ 11
    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 57 && ProtocolInfo.ModVersion == "0.37.6", "protocol 57 / mod 0.37.6");
        Expect((byte)MsgType.EntityLife == 31 && (byte)MsgType.TrafficState == 32 && (byte)MsgType.EntityDigest == 33, "31..33");
        var vals = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(vals.Distinct().Count() == vals.Count, "message types unique");
    }
}
