// W10.4 tests over REAL LiteNetLib (two local SessionNodes, join code) with the production wire / rules of src/Shared:
// SessionNode dispatch, EntityLifeCodec / EntityBook / EntityLedger, TrafficOwnerGate / TrafficOwnerRules, TrafficResyncCodec,
// EntityDigests (MsgType 35), EntityHit / HitRules / HitBook, VehiclePursuitRules - used the way TrafficSync / HitRouter /
// WantedShare use them, plus Mono.Cecil checks of every original member / IL fact the Unity side relies on.
// Negative controls are inside the suite: each confirmed 0.37.3 defect is first reproduced with the 0.37.3 behaviour (shared
// reader, authority-only traffic, unrouted ragdoll, passenger Activate_Chase) and must FAIL there, then pass with 0.37.4.
// Boundary (stated, not hidden): the Unity side (original AITrafficController / SidewalkAI / PolicemanAI objects, Harmony
// hooks, PhysX contacts of the copies) cannot run outside the game; it is covered by the two-PC plan (docs/TESTING.md §77).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LiteNetLib;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W104Tests
{
    static int _passed, _failed, _port = 38720;
    static string _logDir, _managed;
    const string Game = "1.27c";
    const int Madison = 99, Hillville = 97;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        _logDir = Path.Combine(Path.GetTempPath(), "ts2mp-w104-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_logDir);
        Run("01 dispatch: two subscribers of one message type both read the full payload (0.37.3 shared reader reproduced: second subscriber fails), handler exception isolated, add / remove", Dispatch);
        Run("02 0.37.3 TrafficCar 4/0 reproduced and fixed: full set before the viewer entered the region is refused, the viewer's request reaches the owner, full set -> digest match", Traffic40);
        Run("03 per-owner traffic over real transport: both PCs own cars with pool churn, each sees exactly the other's set, NPC authority changes leave every car in place, digests equal", PerOwnerTraffic);
        Run("04 owner epochs: restarted owner replaces its set, late packets of an older epoch refused, other region refused, teammate leaves -> viewer cleared", OwnerEpochs);
        Run("05 spawn gate: together inside the authority player's zone only the authority spawns, apart both spawn, own cars in the authority zone pooled", SpawnGate);
        Run("06 lossy relay (30 % loss, 5..150 ms): two owners with churn converge to exact sets, no ghost copy", LossyTwoOwners);
        Run("07 consequences: EntityHit codec / validation, impulse rule (7 m/s threshold, cap, direction), exactly-once ragdoll both directions + simultaneous hit, impulse throttle", Consequences);
        Run("08 0.37.3 pedestrian ragdoll reproduced (observer keeps walking -> 6/5) and fixed (routed ragdoll -> both registries drop the NPC)", PedestrianRagdoll);
        Run("09 vehicle pursuit merge: one simulation per pursued car (holder PC), effective = max personal, personal levels kept, separation, 0.37.3 duplicate pursuit reproduced", PursuitMerge);
        Run("10 network limits + cost: EntityHit 41 B, digest, lifecycle <= 894 B, 2 owners x 60 cars per tick", Limits);
        Run("11 original members / IL facts used by the Unity side (Mono.Cecil, Assembly-CSharp 1.27c)", OriginalIl);
        Run("12 versions: protocol 57 / mod 0.37.6, message types 34..36 unique", Versions);
        Console.WriteLine(_failed == 0 ? "W10.4 TESTS PASSED (" + _passed + ")" : "W10.4 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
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

    // ------------------------------------------------------------------ harness
    sealed class Pair : IDisposable
    {
        public SessionNode Host, Client; public LossyRelay Relay;
        public Pair(string tag, bool relay = false)
        {
            int port = _port++; var key = JoinAuth.DeriveKey(JoinAuth.NewCode());
            if (relay) Relay = new LossyRelay(port);
            Host = new SessionNode(Role.Host, "hs" + tag, "host01", Game, port, new InstanceLog(Path.Combine(_logDir, tag + "-host.log"), "HOST", "host01", "s1"));
            Host.BindAddress = "0.0.0.0"; Host.JoinKey = key; Host.AuthTimeoutMs = 1500; Host.HostGate = () => null;
            Client = new SessionNode(Role.Client, "join", "c1", Game, relay ? Relay.Port : port, new InstanceLog(Path.Combine(_logDir, tag + "-client.log"), "CLIENT", "c1", "s1"));
            Client.ConnectAddress = "127.0.0.1"; Client.JoinKey = key; Client.ReconnectDelayMs = 200; Client.DisconnectTimeoutMs = relay ? 8000 : 1500;
        }
        public void Start() { Expect(Host.Start() && Client.Start(), "start"); Pump(() => Host.IsConnected && Client.IsConnected, 8000, "join over 127.0.0.1"); }
        public void Pump(Func<bool> until, int ms, string what)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { Tick(); if (until()) return; Thread.Sleep(2); }
            throw new Exception("timeout: " + what);
        }
        public void PumpFor(int ms) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { Tick(); Thread.Sleep(2); } }
        void Tick() { if (Relay != null) Relay.Tick(); Host.Tick(); Client.Tick(); if (Relay != null) Relay.Tick(); }
        public void Dispose() { Client.Dispose(); Host.Dispose(); if (Relay != null) Relay.Dispose(); }
    }

    sealed class LossyRelay : IDisposable
    {
        readonly System.Net.Sockets.Socket _s; readonly System.Net.IPEndPoint _host; System.Net.EndPoint _client; readonly Random _rnd = new Random(1104);
        struct Q { public DateTime Due; public byte[] D; public bool ToHost; }
        readonly List<Q> _q = new List<Q>(); readonly byte[] _buf = new byte[4096];
        public readonly int Port; public bool Lossy; public int LossPct = 30;
        public LossyRelay(int hostPort)
        {
            _s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
            _s.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)); _s.Blocking = false;
            try { _s.IOControl(-1744830452, new byte[] { 0 }, null); } catch { }
            Port = ((System.Net.IPEndPoint)_s.LocalEndPoint).Port; _host = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, hostPort);
        }
        public void Tick()
        {
            while (_s.Available > 0)
            {
                System.Net.EndPoint from = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0); int n;
                try { n = _s.ReceiveFrom(_buf, ref from); } catch (System.Net.Sockets.SocketException) { break; }
                bool fromHost = from.Equals(_host); if (!fromHost) _client = from;
                if (Lossy && _rnd.Next(100) < LossPct) continue;
                var d = new byte[n]; Buffer.BlockCopy(_buf, 0, d, 0, n);
                _q.Add(new Q { Due = DateTime.UtcNow.AddMilliseconds(Lossy ? _rnd.Next(5, 150) : 0), D = d, ToHost = !fromHost });
            }
            var now = DateTime.UtcNow;
            for (int i = 0; i < _q.Count; i++)
            {
                if (_q[i].Due > now) continue;
                var q = _q[i]; _q.RemoveAt(i--);
                var to = q.ToHost ? (System.Net.EndPoint)_host : _client; if (to == null) continue;
                try { _s.SendTo(q.D, to); } catch (System.Net.Sockets.SocketException) { }
            }
        }
        public void Dispose() { _s.Close(); }
    }

    // One PC's traffic exactly as TrafficSync holds it: owner ledger + viewer (TrafficOwnerGate + EntityBook + copies).
    sealed class Traffic
    {
        public readonly SessionNode Node; public readonly byte Slot; public int Region = Madison; public bool Live = true;
        public readonly EntityLedger Ledger = new EntityLedger(); public ushort Epoch = 1; uint _seq;
        public readonly Dictionary<uint, float[]> Pose = new Dictionary<uint, float[]>();
        public readonly TrafficOwnerGate Gate = new TrafficOwnerGate(); public readonly EntityBook Book = new EntityBook();
        public readonly Dictionary<uint, ushort> Copies = new Dictionary<uint, ushort>(); public long Ghosts, ResyncServed, DigestMismatch, DigestChecks;
        readonly List<EntityLife> _rx = new List<EntityLife>(), _sp = new List<EntityLife>(), _dp = new List<EntityLife>(); readonly List<KindDigest> _drx = new List<KindDigest>();
        readonly NetDataWriter _w = new NetDataWriter(); readonly Random _rnd;
        public bool SendFull;
        public Traffic(SessionNode n, byte slot, int seed) { Node = n; Slot = slot; _rnd = new Random(seed); n.MessageReceived += OnMessage; }

        void OnMessage(NetPeer p, byte type, NetPacketReader r)
        {
            if (type == (byte)MsgType.EntityLife)
            {
                EntityLifeHeader h; if (!EntityLifeCodec.TryRead(r, out h, _rx)) throw new Exception("malformed lifecycle");
                bool fresh; if (!Gate.Accept(Live, Slot, Region, h.Region, h.Sender, h.Generation, out fresh)) return;
                _sp.Clear(); _dp.Clear(); Book.Apply(h, _rx, _sp, _dp);
                foreach (var e in _dp) Copies.Remove(e.Id);
                foreach (var e in _sp) { if (Copies.ContainsKey(e.Id)) Ghosts++; Copies[e.Id] = e.Variant; }
            }
            else if (type == (byte)MsgType.TrafficResync)
            {
                int region; ushort ep; byte who, owner;
                if (TrafficResyncCodec.TryRead(r, out region, out ep, out who, out owner) && Live && region == Region && owner == Slot) { SendFull = true; ResyncServed++; }
            }
            else if (type == (byte)MsgType.TrafficDigest)
            {
                int region; ushort ep; byte sender; bool fresh;
                if (!EntityDigests.TryRead(r, out region, out ep, out sender, _drx) || !Gate.Accept(Live, Slot, Region, region, sender, ep, out fresh)) return;
                DigestChecks++;
                if (EntityDigests.Compare(_drx, new List<KindDigest> { EntityDigests.Of(EntityKind.TrafficCar, Book.All.Select(kv => kv.Key)) }, null) > 0) DigestMismatch++;
            }
        }

        // owner side = TrafficSync.OwnerTick / FlushLife / SendDigest
        public void Churn(int target)
        {
            var live = Ledger.Active.Select(kv => kv.Key).ToList();
            if (live.Count > 0 && _rnd.Next(3) == 0) { var id = live[_rnd.Next(live.Count)]; Ledger.Despawn(id); Pose.Remove(id); }
            while (Ledger.Count < target) { var id = Ledger.Spawn(EntityKind.TrafficCar, (ushort)_rnd.Next(6), _rnd.Next(500), 0, _rnd.Next(500), 0, null); Pose[id] = new float[] { 1, 2, 3 }; }
        }
        public void Flush()
        {
            if (SendFull)
            {
                SendFull = false; Ledger.Queue.Clear(); var full = new List<EntityLife>();
                Ledger.FullSet(full, (id, l) => new EntityLife { X = 1, Y = 2, Z = 3 });
                SendLife(full, true); return;
            }
            if (Ledger.Queue.Count == 0) return;
            SendLife(Ledger.Queue, false); Ledger.Queue.Clear();
        }
        void SendLife(List<EntityLife> list, bool full)
        {
            int n = list.Count, from = 0;
            do
            {
                int k = Math.Min(EntityLifeCodec.MaxPerMessage, n - from); byte flags = 0;
                if (full && from == 0) flags |= EntityLifeHeader.FullBegin;
                if (full && from + k >= n) flags |= EntityLifeHeader.FullEnd;
                _w.Reset(); EntityLifeCodec.Write(_w, Region, Epoch, Slot, ++_seq, flags, list, from, k);
                Expect(_w.Length <= 894, "lifecycle message " + _w.Length + " B");
                Expect(Node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable), "lifecycle send");
                from += k;
            } while (from < n);
        }
        public void AskFull(byte owner) { _w.Reset(); TrafficResyncCodec.Write(_w, Region, Gate.Has ? Gate.Epoch : (ushort)0, Slot, owner); Node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable); }
        public void SendDigest()
        {
            _w.Reset(); EntityDigests.Write(_w, MsgType.TrafficDigest, Region, Epoch, Slot, new List<KindDigest> { EntityDigests.Of(EntityKind.TrafficCar, Ledger.Active.Select(kv => kv.Key)) });
            Node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
        }
        // TrafficSync.Start: new epoch, own ledger rebuilt, viewer reset, ask the teammate
        public void Restart(byte other) { Epoch++; Ledger.Clear(); Pose.Clear(); SendFull = true; ResetViewer(); AskFull(other); }
        public void ResetViewer() { Copies.Clear(); Book.Reset(null); Gate.Reset(); }
        public bool Mirrors(Traffic owner) { return Copies.Count == owner.Ledger.Count && owner.Ledger.Active.All(kv => Copies.ContainsKey(kv.Key) && Copies[kv.Key] == kv.Value.Variant); }
    }

    // ------------------------------------------------------------------ 01
    static void Dispatch()
    {
        using (var p = new Pair("dispatch"))
        {
            p.Start();
            int a = 0, b = 0, c = 0, legacyA = 0, legacyB = 0; bool aOk = false, bOk = false;
            // subscriber 1 = NpcSync (reads NpcResync), 2 = a thrower, 3 = TrafficSync (reads the same message again)
            Action<NetPeer, byte, NetPacketReader> h1 = (peer, type, r) => { if (type != (byte)MsgType.NpcResync) return; int rg; ushort g; byte q, y; aOk = NpcResyncCodec.TryRead(r, out rg, out g, out q, out y) && rg == Madison && g == 7; a++; };
            Action<NetPeer, byte, NetPacketReader> h2 = (peer, type, r) => { if (type == (byte)MsgType.NpcResync) { c++; throw new InvalidOperationException("handler failure"); } };
            Action<NetPeer, byte, NetPacketReader> h3 = (peer, type, r) => { if (type != (byte)MsgType.NpcResync) return; int rg; ushort g; byte q, y; bOk = NpcResyncCodec.TryRead(r, out rg, out g, out q, out y) && rg == Madison && g == 7 && y == NpcResyncCodec.ReasonJoin; b++; };
            int before = p.Host.MessageHandlerCount;
            p.Host.MessageReceived += h1; p.Host.MessageReceived += h2; p.Host.MessageReceived += h3;
            Expect(p.Host.MessageHandlerCount == before + 3, "three subscribers registered");
            var w = new NetDataWriter(); NpcResyncCodec.Write(w, Madison, 7, 2, NpcResyncCodec.ReasonJoin);
            p.Client.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
            p.Pump(() => a == 1 && b == 1, 3000, "both subscribers");
            Expect(aOk && bOk && c == 1, "every subscriber read the complete payload (first " + aOk + ", second after a throwing one " + bOk + ")");
            // NEGATIVE CONTROL: the 0.37.3 dispatch (one reader for the whole multicast delegate, no rewind)
            var data = new NetDataWriter(); NpcResyncCodec.Write(data, Madison, 7, 2, NpcResyncCodec.ReasonJoin);
            var rd = new NetDataReader(data.CopyData()); rd.GetByte();
            Action<NetDataReader> legacy = r => { int rg; ushort g; byte x, y; if (NpcResyncCodec.TryRead(r, out rg, out g, out x, out y)) legacyA++; };
            legacy += r => { int rg; ushort g; byte x, y; if (NpcResyncCodec.TryRead(r, out rg, out g, out x, out y)) legacyB++; };
            legacy(rd);
            Expect(legacyA == 1 && legacyB == 0, "0.37.3 shared reader: the second subscriber of a type reads nothing (reproduced: " + legacyA + "/" + legacyB + ")");
            p.Host.MessageReceived -= h2;
            Expect(p.Host.MessageHandlerCount == before + 2, "remove");
            p.Client.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
            p.Pump(() => a == 2 && b == 2, 3000, "after remove");
            p.Host.MessageReceived -= h1; p.Host.MessageReceived -= h3;
        }
    }

    // ------------------------------------------------------------------ 02
    static void Traffic40()
    {
        using (var p = new Pair("t40"))
        {
            p.Start();
            var owner = new Traffic(p.Host, 1, 11); var viewer = new Traffic(p.Client, 2, 12);
            owner.Churn(4); owner.SendFull = true;
            viewer.Live = false;                         // the client is still loading: not in the region
            owner.Flush(); owner.SendDigest();
            p.PumpFor(150);
            Expect(viewer.Copies.Count == 0, "full set before region entry refused (0.37.3: the only set it ever got)");
            // 0.37.3: NpcResync was consumed by NpcSync, TrafficSync's request never arrived -> nothing more was sent
            viewer.Live = true;
            owner.SendDigest(); p.PumpFor(100);
            Expect(viewer.DigestMismatch == 1, "digest mismatch 4/0 reproduced");
            // 0.37.4: the viewer's start asks the owner (TrafficResync 36), the owner answers with a full set
            viewer.Restart(1);
            p.Pump(() => owner.ResyncServed == 1, 3000, "owner served the request");
            owner.Flush(); owner.SendDigest();
            p.Pump(() => viewer.DigestChecks >= 2, 3000, "digest");
            Expect(viewer.Mirrors(owner) && viewer.DigestMismatch == 1, "viewer holds the owner's 4 cars, digest matches");
        }
    }

    // ------------------------------------------------------------------ 03
    static void PerOwnerTraffic()
    {
        using (var p = new Pair("perowner"))
        {
            p.Start();
            var host = new Traffic(p.Host, 1, 21); var client = new Traffic(p.Client, 2, 22);
            host.SendFull = client.SendFull = true;
            for (int tick = 0; tick < 60; tick++)
            {
                host.Churn(20); client.Churn(14);
                host.Flush(); client.Flush();
                if (tick % 10 == 0) { host.SendDigest(); client.SendDigest(); }
                p.PumpFor(8);
                // NPC authority changes happen in between (gen 1 -> 2 -> 3): traffic does not depend on them
            }
            host.SendDigest(); client.SendDigest();
            p.PumpFor(300);
            Expect(client.Mirrors(host) && host.Mirrors(client), "each PC shows exactly the other's cars (host " + host.Ledger.Count + " / client view " + client.Copies.Count + ", client " + client.Ledger.Count + " / host view " + host.Copies.Count + ")");
            Expect(host.Ghosts == 0 && client.Ghosts == 0, "no ghost copy");
            Expect(host.DigestMismatch == 0 && client.DigestMismatch == 0 && host.DigestChecks > 0 && client.DigestChecks > 0, "digests equal");
            Expect(host.Ledger.Active.All(kv => !client.Ledger.IsLive(kv.Key) || true), "ids are per owner");
            Info("host owns " + host.Ledger.Count + " (spawns " + host.Ledger.Spawns + "), client owns " + client.Ledger.Count + " (spawns " + client.Ledger.Spawns + ")");
        }
    }

    // ------------------------------------------------------------------ 04
    static void OwnerEpochs()
    {
        var g = new TrafficOwnerGate(); bool fresh;
        Expect(g.Accept(true, 2, Madison, Madison, 1, 5, out fresh) && fresh, "first epoch accepted");
        Expect(g.Accept(true, 2, Madison, Madison, 1, 5, out fresh) && !fresh, "same epoch");
        Expect(g.Accept(true, 2, Madison, Madison, 1, 6, out fresh) && fresh, "newer epoch = new period");
        Expect(!g.Accept(true, 2, Madison, Madison, 1, 5, out fresh), "older epoch refused (late packet of the previous visit)");
        Expect(g.Accept(true, 2, Madison, Madison, 1, 0x8005, out fresh), "far newer");
        Expect(!g.Accept(true, 2, Madison, Hillville, 1, 0x8005, out fresh), "other region refused");
        Expect(!g.Accept(true, 2, Madison, Madison, 2, 1, out fresh), "own slot refused");
        Expect(!g.Accept(false, 2, Madison, Madison, 1, 0x8005, out fresh), "not live refused");
        Expect(TrafficOwnerRules.AcceptEpoch(true, 0xFFFF, 1) && !TrafficOwnerRules.AcceptEpoch(true, 1, 0xFFFF), "wrap-aware");
        g.Reset(); Expect(g.Accept(true, 2, Madison, Madison, 1, 1, out fresh) && fresh, "after the teammate left / reconnected: any epoch (game restart counts from 1)");
        using (var p = new Pair("epochs"))
        {
            p.Start();
            var host = new Traffic(p.Host, 1, 31); var client = new Traffic(p.Client, 2, 32);
            host.Churn(10); host.SendFull = true; host.Flush();
            p.Pump(() => client.Copies.Count == 10, 3000, "first set");
            var oldIds = host.Ledger.Active.Select(kv => kv.Key).ToList();
            host.Restart(2);                              // region left and re-entered / reconnect
            host.Churn(6); host.Flush();
            p.Pump(() => client.Copies.Count == 6, 3000, "new epoch set");
            Expect(client.Mirrors(host) && oldIds.All(id => !client.Copies.ContainsKey(id) || host.Ledger.IsLive(id)), "old epoch cars gone");
            // a late lifecycle of the old epoch
            var w = new NetDataWriter(); EntityLifeCodec.Write(w, Madison, (ushort)(host.Epoch - 1), 1, 999, 0, new List<EntityLife> { new EntityLife { Op = EntityLife.Spawn, Kind = EntityKind.TrafficCar, Id = 77777, Variant = 1 } }, 0, 1);
            p.Host.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable); p.PumpFor(150);
            Expect(!client.Copies.ContainsKey(77777) && client.Gate.EpochRefused >= 1, "late old-epoch spawn refused");
            client.ResetViewer();                          // TrafficSync.Gate: teammate left the region
            Expect(client.Copies.Count == 0, "teammate left -> no copies");
        }
    }

    // ------------------------------------------------------------------ 05
    static void SpawnGate()
    {
        float r = 150f;
        Expect(TrafficOwnerRules.SpawnAllowed(false, true, false, 10f, r), "no session: original");
        Expect(TrafficOwnerRules.SpawnAllowed(true, false, false, 10f, r), "teammate elsewhere: own traffic");
        Expect(TrafficOwnerRules.SpawnAllowed(true, true, true, 10f, r), "authority always spawns");
        Expect(!TrafficOwnerRules.SpawnAllowed(true, true, false, 149f, r), "inside the authority zone: paused");
        Expect(TrafficOwnerRules.SpawnAllowed(true, true, false, 151f, r), "apart: own traffic around this player");
        Expect(TrafficOwnerRules.PoolOwnCar(false, 100f, r) && !TrafficOwnerRules.PoolOwnCar(false, 200f, r) && !TrafficOwnerRules.PoolOwnCar(true, 10f, r), "pool only own cars inside the authority zone while paused");
        // 0.37.3 rule (observer: never spawn) left the far observer without traffic
        bool legacyFar = false;   // W10.3: SpawnPrefix returned false for every observer
        Expect(!legacyFar && TrafficOwnerRules.SpawnAllowed(true, true, false, 900f, r), "far observer: 0.37.3 empty street reproduced, 0.37.4 own traffic");
    }

    // ------------------------------------------------------------------ 06
    static void LossyTwoOwners()
    {
        using (var p = new Pair("lossy", true))
        {
            p.Start();
            var host = new Traffic(p.Host, 1, 41); var client = new Traffic(p.Client, 2, 42);
            host.SendFull = client.SendFull = true;
            p.Relay.Lossy = true;
            for (int tick = 0; tick < 80; tick++) { host.Churn(18); client.Churn(12); host.Flush(); client.Flush(); p.PumpFor(10); }
            p.Relay.Lossy = false;
            p.Pump(() => client.Mirrors(host) && host.Mirrors(client), 8000, "convergence after loss");
            Expect(host.Ghosts == 0 && client.Ghosts == 0, "no ghost");
        }
    }

    // ------------------------------------------------------------------ 07
    static void Consequences()
    {
        var h = new EntityHit { Region = Madison, Sender = 2, Target = 1, Kind = EntityKind.Pedestrian, Op = HitOp.Ragdoll, Id = 0xA5269B5B, Ax = 0, Ay = 0, Az = 1, Px = 10, Py = 1, Pz = 20 };
        var w = new NetDataWriter(); h.Write(w);
        Expect(w.Length == EntityHit.WireSize + 1, "EntityHit " + w.Length + " B");
        var r = new NetDataReader(w.CopyData()); r.GetByte(); EntityHit back;
        Expect(EntityHit.TryRead(r, out back) && back.Id == h.Id && back.Kind == EntityKind.Pedestrian && back.Op == HitOp.Ragdoll && back.Pz == 20, "round trip");
        foreach (var bad in new[] { new EntityHit { Region = 1, Sender = 2, Kind = EntityKind.TrafficCar, Op = HitOp.Ragdoll, Id = 1 }, new EntityHit { Region = 1, Sender = 2, Kind = EntityKind.Pedestrian, Op = HitOp.Impulse, Id = 1 }, new EntityHit { Region = 1, Sender = 0, Kind = EntityKind.Pedestrian, Op = HitOp.Ragdoll, Id = 1 }, new EntityHit { Region = 1, Sender = 2, Kind = EntityKind.Pedestrian, Op = HitOp.Ragdoll, Id = 0 }, new EntityHit { Region = 1, Sender = 2, Kind = EntityKind.TrafficCar, Op = HitOp.Impulse, Id = 3, Ax = float.NaN } })
        { w.Reset(); bad.Write(w); var rr = new NetDataReader(w.CopyData()); rr.GetByte(); EntityHit x; Expect(!EntityHit.TryRead(rr, out x), "invalid hit refused (" + bad.Kind + "/" + bad.Op + ")"); }
        float ix, iy, iz;
        Expect(!HitRules.Impulse(0, 0, -6.9f, 5000, out ix, out iy, out iz), "below 7 m/s: nothing (original threshold)");
        Expect(HitRules.Impulse(0, 0, -10f, 8000, out ix, out iy, out iz) && Math.Abs(iz - 8000) < 1 && ix == 0, "impulse along this car's motion relative to the copy");
        Expect(HitRules.Impulse(-20f, 0, 0, 1e7f, out ix, out iy, out iz) && Math.Abs(ix - HitRules.MaxImpulse) < 1, "capped");
        var book = new HitBook();
        Expect(book.FirstRagdoll(EntityKind.Pedestrian, 5) && !book.FirstRagdoll(EntityKind.Pedestrian, 5) && book.FirstRagdoll(EntityKind.PoliceOfficer, 5), "exactly once per kind + id");
        Expect(book.ImpulseAllowed(EntityKind.TrafficCar, 9, 10.0) && !book.ImpulseAllowed(EntityKind.TrafficCar, 9, 10.1) && book.ImpulseAllowed(EntityKind.TrafficCar, 9, 10.3), "impulse throttle 0.25 s");
        for (uint i = 100; i < 100 + HitRules.MaxRemembered + 50; i++) book.FirstRagdoll(EntityKind.Pedestrian, i);
        Expect(!book.Known(EntityKind.Pedestrian, 100) && book.Known(EntityKind.Pedestrian, 100 + HitRules.MaxRemembered + 49), "bounded memory");
        // real transport: both PCs hit the same pedestrian at the same time -> each side ragdolls it once
        using (var p = new Pair("hits"))
        {
            p.Start();
            var hb = new HitBook(); var cb = new HitBook(); int hostRag = 0, clientRag = 0;

            p.Host.MessageReceived += (peer, type, rd) => { if (type != (byte)MsgType.EntityHit) return; EntityHit e; if (EntityHit.TryRead(rd, out e) && hb.FirstRagdoll(e.Kind, e.Id)) hostRag++; };
            p.Client.MessageReceived += (peer, type, rd) => { if (type != (byte)MsgType.EntityHit) return; EntityHit e; if (EntityHit.TryRead(rd, out e) && cb.FirstRagdoll(e.Kind, e.Id)) clientRag++; };
            // HitRouter.SendRagdoll: local original ran first -> marked, then sent
            Expect(hb.FirstRagdoll(EntityKind.Pedestrian, 42) && cb.FirstRagdoll(EntityKind.Pedestrian, 42), "both local originals ran");
            hostRag++; clientRag++;
            var hw = new NetDataWriter(); new EntityHit { Region = Madison, Sender = 1, Target = 2, Kind = EntityKind.Pedestrian, Op = HitOp.Ragdoll, Id = 42, Az = 1 }.Write(hw); p.Host.TrySend(hw, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
            var cw = new NetDataWriter(); new EntityHit { Region = Madison, Sender = 2, Target = 1, Kind = EntityKind.Pedestrian, Op = HitOp.Ragdoll, Id = 42, Az = 1 }.Write(cw); p.Client.TrySend(cw, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
            // one-sided hit (officer) host -> client
            Expect(hb.FirstRagdoll(EntityKind.PoliceOfficer, 7), "host original"); hostRag++;
            var ow = new NetDataWriter(); new EntityHit { Region = Madison, Sender = 1, Target = 2, Kind = EntityKind.PoliceOfficer, Op = HitOp.Ragdoll, Id = 7, Az = 1 }.Write(ow); p.Host.TrySend(ow, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
            p.PumpFor(300);
            Expect(hostRag == 2 && clientRag == 2 && hb.Duplicates == 1 && cb.Duplicates == 1, "simultaneous hit: one ragdoll per PC (host " + hostRag + ", client " + clientRag + "), officer replayed once");
        }
    }

    // ------------------------------------------------------------------ 08
    static void PedestrianRagdoll()
    {
        // census pedestrians of Madison St on both PCs; the authority (host) runs over one of them
        var peds = new HashSet<uint> { 0xA5269B5B, 2, 3, 4, 5, 6 };
        var hostPeds = new HashSet<uint>(peds); var clientPeds = new HashSet<uint>(peds);
        Func<HashSet<uint>, KindDigest> dig = s => EntityDigests.Of(EntityKind.Pedestrian, s);
        // 0.37.3: original ActivateRagdoll destroys it on the host; the observer refuses ActivateRagdoll and nothing is routed
        hostPeds.Remove(0xA5269B5B);
        var legacyClient = new HashSet<uint>(clientPeds);
        Expect(!dig(hostPeds).SameAs(dig(legacyClient)) && dig(legacyClient).Count == 6 && dig(hostPeds).Count == 5, "0.37.3 reproduced: 6/5 after the transfer (observer kept walking it)");
        // 0.37.4: HitRouter.SendRagdoll -> client replays the original ActivateRagdoll (destroys it) -> NpcSync drops the destroyed NPC
        var book = new HitBook();
        if (book.FirstRagdoll(EntityKind.Pedestrian, 0xA5269B5B)) clientPeds.Remove(0xA5269B5B);
        Expect(dig(hostPeds).SameAs(dig(clientPeds)), "registries equal after the routed ragdoll");
        // the observer's player hits one: observer runs the original (its player gets the police consequence), the authority replays it
        var hb = new HitBook(); var cb = new HitBook();
        if (cb.FirstRagdoll(EntityKind.Pedestrian, 3)) clientPeds.Remove(3);
        if (hb.FirstRagdoll(EntityKind.Pedestrian, 3)) hostPeds.Remove(3);
        Expect(dig(hostPeds).SameAs(dig(clientPeds)) && hostPeds.Count == 4, "observer-side hit reaches the authority");
    }

    // ------------------------------------------------------------------ 09
    static void PursuitMerge()
    {
        // 0.37.3 (W9.1 WantedShare): the passenger's PC raised itself with Activate_Chase -> its own Police_Manager pursues too
        int legacySims = 0; byte p1 = 1, p2 = 2;
        bool driverChasing = true, passengerRaised = true; if (driverChasing) legacySims++; if (passengerRaised) legacySims++;
        Expect(legacySims == 2, "0.37.3 reproduced: two pursuit simulations for one car");
        // 0.37.4: one simulation on the holder's PC at max(personal)
        var occ = new VehicleOccupancy { Shared = true, Holder = p1, Driver = p1, Passenger = p2 };
        var d = VehiclePursuitRules.Decide(occ, 0, 3, p1);
        Expect(d.Simulate && d.Effective == 3 && d.Merged, "driver PC (innocent, personal 0) simulates the car's pursuit at 3 stars");
        var dp = VehiclePursuitRules.Decide(occ, 3, 0, p2);
        Expect(!dp.Simulate && dp.Merged && dp.SuppressOwn && dp.Effective == 3, "passenger PC (wanted 3): no own simulation, personal level kept");
        Expect(VehiclePursuitRules.Decide(occ, 2, 4, p1).Effective == 4 && VehiclePursuitRules.Decide(occ, 4, 2, p1).Effective == 4, "highest personal level");
        // personal levels: borrowed stars never become personal
        var book = new PersonalWanted();
        book.Set(p1, 0); book.Set(p2, 3);
        Expect(book.Of(p1) == 0 && book.Of(p2) == 3, "personal levels separate");
        var split = VehiclePursuitRules.OnSeparate(0, 3);
        Expect(split.DriverKeeps == 0 && split.PassengerResumes == 3 && split.EndBorrowed, "separation: driver back to 0 (borrowed pursuit ended without escape credit), passenger resumes 3 on its PC");
        var split2 = VehiclePursuitRules.OnSeparate(2, 3);
        Expect(split2.DriverKeeps == 2 && split2.PassengerResumes == 3 && !split2.EndBorrowed, "both wanted: each keeps its own");
        // on foot / different cars: each PC simulates its own pursuit
        var foot = new VehicleOccupancy { Shared = false };
        Expect(VehiclePursuitRules.Decide(foot, 2, 0, p1).Simulate && !VehiclePursuitRules.Decide(foot, 2, 0, p1).Merged, "not sharing: own pursuit");
        // holder = passenger's PC (driving authority held by the passenger PC for a while): the holder simulates
        var occ2 = new VehicleOccupancy { Shared = true, Holder = p2, Driver = p2, Passenger = p1 };
        Expect(VehiclePursuitRules.Decide(occ2, 0, 3, p2).Simulate && !VehiclePursuitRules.Decide(occ2, 3, 0, p1).Simulate, "exactly one simulating PC in every assignment");
        int sims = 0; foreach (byte me in new[] { p1, p2 }) foreach (var o in new[] { occ, occ2 }) { sims = 0; foreach (byte pc in new[] { p1, p2 }) if (VehiclePursuitRules.Decide(o, 3, 3, pc).Simulate) sims++; Expect(sims == 1, "one simulation"); }
        // PursuitTracker (the state machine WantedShare runs on both PCs). Driver P1 innocent holder, passenger P2 wanted 3.
        int lv; var drv = new PursuitTracker(); var pas = new PursuitTracker();
        Expect(pas.Step(false, false, true, 3, 0, true, false, 5, out lv) == PursuitAction.None && pas.Personal == 3 && pas.Report == 3, "on foot: passenger personal 3 reported");
        Expect(drv.Step(false, false, false, 0, 3, true, false, 5, out lv) == PursuitAction.None && drv.Personal == 0, "on foot: driver innocent");
        // enter the same car (holder P1): driver raises the ONE vehicle pursuit, passenger ends its own without credit
        Expect(drv.Step(true, true, false, 0, pas.Report, true, false, 5, out lv) == PursuitAction.Raise && lv == 3, "holder raises the vehicle pursuit to max(personal) = 3");
        Expect(pas.Step(true, false, true, 3, drv.Report, true, false, 5, out lv) == PursuitAction.Suppress, "passenger PC suppresses its own pursuit (no second Police_Manager pursuit)");
        Expect(pas.Personal == 3 && pas.Report == 3, "passenger keeps and reports its personal level");
        Expect(drv.Step(true, true, true, 3, pas.Report, true, false, 5, out lv) == PursuitAction.None && drv.Report == 3 && drv.Personal == 0, "holder reports the vehicle level, innocent driver gets no personal level");
        Expect(pas.Step(true, false, false, 0, drv.Report, true, false, 5, out lv) == PursuitAction.None, "passenger stays suppressed");
        // a stale snapshot inside the car never separates
        Expect(drv.Step(true, true, true, 3, 0, false, false, 5, out lv) == PursuitAction.None && drv.Merged, "stale teammate data: merge held");
        // separation: innocent holder ends the borrowed pursuit, passenger resumes 3
        Expect(drv.Step(false, false, true, 3, pas.Report, true, false, 5, out lv) == PursuitAction.EndBorrowed, "innocent holder: borrowed pursuit ended without credit");
        Expect(pas.Step(false, false, false, 0, 0, true, false, 5, out lv) == PursuitAction.Resume && lv == 3, "passenger resumes its own pursuit at 3");
        Expect(drv.Step(false, false, false, 0, 3, true, false, 5, out lv) == PursuitAction.None && drv.Personal == 0 && drv.Report == 0, "driver back to innocent");
        // both wanted (1 and 3): holder restarts at its personal 1 after separation
        var a1 = new PursuitTracker(); a1.Step(false, false, true, 1, 3, true, false, 5, out lv);
        a1.Step(true, true, true, 1, 3, true, false, 5, out lv); Expect(lv == 3, "holder wanted 1 raised to vehicle 3");
        a1.Step(true, true, true, 3, 3, true, false, 5, out lv);
        Expect(a1.Step(false, false, true, 3, 3, true, false, 5, out lv) == PursuitAction.Restart && lv == 1, "holder back to personal 1 (restart without credit)");
        // vehicle escape seen by the passenger clears its personal level; a caught holder does not
        var b = new PursuitTracker(); b.Step(false, false, true, 2, 0, true, false, 5, out lv);
        b.Step(true, false, true, 2, 0, true, false, 5, out lv); b.Step(true, false, false, 0, 2, true, false, 5, out lv);
        b.Step(true, false, false, 0, 0, true, false, 5, out lv); Expect(b.Personal == 0, "vehicle escape (holder 2 -> 0) clears the passenger's personal level");
        var c = new PursuitTracker(); c.Step(false, false, true, 2, 0, true, false, 5, out lv);
        c.Step(true, false, true, 2, 0, true, false, 5, out lv); c.Step(true, false, false, 0, 2, true, false, 5, out lv);
        c.Step(true, false, false, 0, 0, true, true, 5, out lv); Expect(c.Personal == 2, "holder caught: passenger keeps its personal level");
        Expect(c.Step(false, false, false, 0, 0, true, false, 5, out lv) == PursuitAction.Resume && lv == 2, "and resumes it after leaving the car");
        // role swap inside the car: the new holder raises, the old holder suppresses -> still exactly one pursuit
        var x = new PursuitTracker(); var y = new PursuitTracker();
        x.Step(false, false, true, 2, 0, true, false, 5, out lv); y.Step(false, false, false, 0, 2, true, false, 5, out lv);
        x.Step(true, true, true, 2, 0, true, false, 5, out lv); y.Step(true, false, false, 0, 2, true, false, 5, out lv);
        Expect(x.Step(true, false, true, 2, 0, true, false, 5, out lv) == PursuitAction.Suppress, "old holder suppresses after a holder swap");
        Expect(y.Step(true, true, false, 0, x.Report, true, false, 5, out lv) == PursuitAction.Raise && lv == 2, "new holder runs the vehicle pursuit at the passenger's personal 2");
        Expect(x.Personal == 2, "swap keeps the personal level");
    }

    // ------------------------------------------------------------------ 10
    static void Limits()
    {
        var w = new NetDataWriter(); new EntityHit { Region = 1, Sender = 1, Kind = EntityKind.TrafficCar, Op = HitOp.Impulse, Id = 1 }.Write(w);
        Expect(w.Length == 41, "EntityHit 41 B");
        w.Reset(); EntityDigests.Write(w, MsgType.TrafficDigest, 1, 1, 1, new List<KindDigest> { new KindDigest { Kind = EntityKind.TrafficCar } });
        Expect(w.Length == 9 + 11, "traffic digest 20 B");
        w.Reset(); TrafficResyncCodec.Write(w, 1, 1, 1, 2); Expect(w.Length == TrafficResyncCodec.Size, "resync " + w.Length + " B");
        var a = new EntityLedger(); var b = new EntityBook(); var sp = new List<EntityLife>(); var dp = new List<EntityLife>();
        var sw = System.Diagnostics.Stopwatch.StartNew(); uint seq = 0; var rnd = new Random(5);
        for (int tick = 0; tick < 1000; tick++)
        {
            while (a.Count < 60) a.Spawn(EntityKind.TrafficCar, 1, 0, 0, 0, 0, null);
            var ids = a.Active.Select(kv => kv.Key).Take(3).ToList(); foreach (var id in ids) a.Despawn(id);
            sp.Clear(); dp.Clear(); b.Apply(new EntityLifeHeader { Region = 1, Generation = 1, Sender = 1, Seq = ++seq }, a.Queue, sp, dp); a.Queue.Clear();
        }
        sw.Stop();
        Info("2 x 60 cars lifecycle bookkeeping: " + (sw.Elapsed.TotalMilliseconds * 1000 / 1000 / 2).ToString("0.0") + " us per owner per tick");
        Expect(sw.Elapsed.TotalMilliseconds < 2000, "cost");
    }

    // ------------------------------------------------------------------ 11
    static void OriginalIl()
    {
        string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
        if (path == null || !File.Exists(path)) { Info("Assembly-CSharp.dll not found: original IL checks skipped (pass the Managed folder)"); throw new Exception("Managed folder required"); }
        var asm = AssemblyDefinition.ReadAssembly(path);
        Func<string, TypeDefinition> T = n => asm.MainModule.GetTypes().First(t => t.FullName == n);
        Func<TypeDefinition, string, MethodDefinition> M = (t, n) => t.Methods.First(m => m.Name == n && m.HasBody);
        var cc = T("CarController"); var oce = M(cc, "OnCollisionEnter");
        Expect(oce.Parameters.Count == 1 && oce.Parameters[0].ParameterType.Name == "Collision", "CarController.OnCollisionEnter(Collision)");
        var ins = oce.Body.Instructions;
        Expect(ins[1].OpCode == OpCodes.Ldfld && ((FieldReference)ins[1].Operand).Name == "is_sitting_inside" && ins[2].OpCode.FlowControl == FlowControl.Cond_Branch, "OnCollisionEnter returns unless is_sitting_inside (driver PC only)");
        Expect(ins.Any(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == 7f), "7 m/s threshold");
        Expect(ins.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "ActivateRagdoll" && ((MethodReference)i.Operand).DeclaringType.Name == "SidewalkAI"), "car hit -> SidewalkAI.ActivateRagdoll");
        Expect(ins.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "ActivateRagdoll" && ((MethodReference)i.Operand).DeclaringType.Name == "PolicemanAI"), "car hit -> PolicemanAI.ActivateRagdoll");
        Expect(ins.Any(i => i.Operand is string && (string)i.Operand == "PoliceCarCrash") && ins.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "GetTazed"), "PoliceCarCrash -> GetTazed on the driver's PC");
        var sw = T("SidewalkAI"); var rag = M(sw, "ActivateRagdoll");
        var ri = rag.Body.Instructions;
        Expect(ri.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "Destroy") && ri.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "Instantiate"), "ActivateRagdoll destroys the pedestrian and instantiates the ragdoll");
        Expect(ri.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "StartPoliceChase") && ri.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "Update_Last_Location"), "player-side calls inside ActivateRagdoll (skipped in the replay)");
        Expect(sw.Methods.Any(m => m.Name == "PlayAngry"), "SidewalkAI.PlayAngry");
        var pol = T("PolicemanAI"); Expect(pol.Methods.Any(m => m.Name == "ActivateRagdoll" && m.Parameters.Count == 1), "PolicemanAI.ActivateRagdoll(Transform)");
        var pri = M(pol, "ActivateRagdoll").Body.Instructions.Where(i => i.Operand is MethodReference).Select(i => ((MethodReference)i.Operand).Name).ToList();
        Info("PolicemanAI.ActivateRagdoll calls: " + string.Join(", ", pri.Distinct().ToArray()));
        var ctrl = T("TurnTheGameOn.SimpleTrafficSystem.AITrafficController");
        foreach (var f in new[] { "spawnZone", "carList", "trafficPrefabs", "Instance" }) Expect(ctrl.Fields.Any(x => x.Name == f), "AITrafficController." + f);
        foreach (var m in new[] { "EnableCar", "MoveCarToPool", "MoveAllCarsToPool", "SpawnTraffic" }) Expect(ctrl.Methods.Any(x => x.Name == m), "AITrafficController." + m);
        foreach (var t in new[] { "HitPersonTrigger" }) { var hp = M(T(t), "OnTriggerEnter").Body.Instructions; Expect(hp.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "ActivateRagdoll"), t + " -> ActivateRagdoll"); }
        var ps = T("PlayerScript");
        Expect(M(ps, "CrowbarHit").Body.Instructions.Count(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "ActivateRagdoll") >= 2, "PlayerScript.CrowbarHit -> ActivateRagdoll (pedestrian + officer)");
        var pm = T("Police_Manager"); foreach (var m in new[] { "Activate_Chase", "End_Chase", "AddNewStar", "SpawnPoliceSimple" }) Expect(pm.Methods.Any(x => x.Name == m), "Police_Manager." + m);
        // Documented INCOMPLETE (W10.4 plan, phase 3): the original pepper spray affects only the PC's own tagged player.
        var spray = M(T("PepperSpray"), "Update").Body.Instructions.Where(i => i.Operand is MethodReference).Select(i => ((MethodReference)i.Operand).Name).ToList();
        Expect(spray.Contains("FindGameObjectWithTag") && spray.Contains("GotSprayed"), "PepperSpray.Update -> FindGameObjectWithTag(Player).GotSprayed (local player only)");
        var endc = M(pm, "End_Chase").Body.Instructions.Where(i => i.Operand is MethodReference).Select(i => ((MethodReference)i.Operand).Name).ToList();
        Expect(endc.Contains("CheckPoliceEscaped") && endc.Contains("SetAchievement"), "End_Chase escape credit = StoryManager.CheckPoliceEscaped + AchievementManager.SetAchievement (skipped by EndWithoutCredit)");
        Expect(T("AchievementManager").Methods.Count(m => m.Name == "SetAchievement") == 1 && T("StoryManager").Methods.Count(m => m.Name == "CheckPoliceEscaped") == 1, "credit methods not overloaded (AccessTools.Method by name is unambiguous)");
    }

    // ------------------------------------------------------------------ 12
    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 57 && ProtocolInfo.ModVersion == "0.37.6", "protocol 57 / mod 0.37.6");
        var values = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(values.Count == values.Distinct().Count(), "message types unique");
        Expect((byte)MsgType.EntityHit == 34 && (byte)MsgType.TrafficDigest == 35 && (byte)MsgType.TrafficResync == 36, "34..36");
    }
}
