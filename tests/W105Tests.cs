// W10.5 tests: the 0.37.4 two-PC failures reproduced with the 0.37.4 rules (negative controls - each must FAIL there) and fixed
// with the production rules of src/Shared (TrafficVariants / TrafficCatalog / TrafficFleetRules / ReplicaAudit / WantedHudRules /
// PursuitTracker.Display) over REAL LiteNetLib (two local SessionNodes, join code), plus Mono.Cecil checks of every original
// member / IL fact the Unity side relies on.
// Evidence being reproduced (logs 20261211-211347_game_9588 host, 20261211-211403_game_6272 client, MadisonSt, 0.37.4):
//   owners "missedEnable 4 variantUnknown 4", viewers "copyFailed 4 replicated 0", client "unmapped 7514", digest "match";
//   client "gatePooled 4 activeOriginals 0" (own fleet parked for good); P2 "merged ... this PC suppresses its own" and no stars.
// Boundary (stated, not hidden): Instantiate / Strip / renderers of real traffic prefabs, the original HUD objects and the
// AITrafficController job system only exist inside the game. Those run in the in-game SELFTEST (NpcWorld.SelfTest, every 30 s
// and F10) and the two-PC plan (docs/TESTING.md section 78).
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

static class W105Tests
{
    static int _passed, _failed, _port = 38920;
    static string _logDir, _managed;
    const string Game = "1.27c";
    const int Madison = 99;
    // Names as the original produces them: route prefab instances ("(Clone)") vs the controller's trafficPrefabs. The real prefab
    // names are scene data (not in IL); the rule under test is independent of the actual strings.
    static readonly string[] ControllerPrefabs = { "Sedan_Blue", "Van_White" };
    static readonly string[] RouteCars = { "Taxi_Route(Clone)", "Hatch_Route(Clone)", "Taxi_Route(Clone)", "Pickup_Route(Clone)" };

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        _logDir = Path.Combine(Path.GetTempPath(), "ts2mp-w105-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_logDir);
        Run("01 0.37.4 variantUnknown reproduced (index in trafficPrefabs -> 0xFFFF for every route car) and fixed (name hash + catalog of controller + route + runtime prefabs; ambiguous never resolved)", Variants);
        Run("02 0.37.4 copyFailed / replicated 0 / digest 'match' reproduced over real transport and detected: physical audit sees 4 missing replicas although the books agree; with name-hash variants every car becomes a copy", PhysicalReplicas);
        Run("03 fixed fleet: 0.37.4 distance gate runs two fleets apart (reproduced); one fleet per region, park while the authority is here, resume + takeover pairing by prefab", FleetGate);
        Run("04 fleet takeover over real transport: authority leaves -> the other PC resumes its fleet at the copies' poses, announces it, the returning PC sees exactly that fleet; no double fleet at any step", FleetTakeover);
        Run("05 replica audit: bounded retry (3 attempts / 2 s), claimed ids skipped, despawned ids forgotten, recovery counts healthy", Audit);
        Run("06 passenger wanted HUD: 0.37.4 passenger displays nothing (reproduced); Display = holder's vehicle level, HUD plan show / update / hide / release, separation", WantedHud);
        Run("07 original members / IL facts used by the Unity side (Mono.Cecil, Assembly-CSharp 1.27c)", OriginalIl);
        Run("08 cost: hash + catalog of 500 names, audit of 200 copies, takeover pairing of 64 cars", Cost);
        Run("09 versions: protocol 56 / mod 0.37.5", Versions);
        Console.WriteLine(_failed == 0 ? "W10.5 TESTS PASSED (" + _passed + ")" : "W10.5 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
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

    sealed class Pair : IDisposable
    {
        public SessionNode Host, Client;
        public Pair(string tag)
        {
            int port = _port++; var key = JoinAuth.DeriveKey(JoinAuth.NewCode());
            Host = new SessionNode(Role.Host, "hs" + tag, "host01", Game, port, new InstanceLog(Path.Combine(_logDir, tag + "-host.log"), "HOST", "host01", "s1"));
            Host.BindAddress = "0.0.0.0"; Host.JoinKey = key; Host.AuthTimeoutMs = 1500; Host.HostGate = () => null;
            Client = new SessionNode(Role.Client, "join", "c1", Game, port, new InstanceLog(Path.Combine(_logDir, tag + "-client.log"), "CLIENT", "c1", "s1"));
            Client.ConnectAddress = "127.0.0.1"; Client.JoinKey = key; Client.ReconnectDelayMs = 200; Client.DisconnectTimeoutMs = 1500;
        }
        public void Start() { Expect(Host.Start() && Client.Start(), "start"); Pump(() => Host.IsConnected && Client.IsConnected, 8000, "join over 127.0.0.1"); }
        public void Pump(Func<bool> until, int ms, string what)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { Host.Tick(); Client.Tick(); if (until()) return; Thread.Sleep(2); }
            throw new Exception("timeout: " + what);
        }
        public void PumpFor(int ms) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { Host.Tick(); Client.Tick(); Thread.Sleep(2); } }
        public void Dispose() { Client.Dispose(); Host.Dispose(); }
    }

    // One PC's traffic the way TrafficSync holds it: owner ledger of its ORIGINAL cars (names), viewer book + copies built from
    // the catalog (the "copy exists" bit stands for MakeCopy's Instantiate succeeding), ReplicaAudit, digest both ways.
    sealed class Pc
    {
        public readonly SessionNode Node; public readonly byte Slot; public bool Legacy;   // Legacy = 0.37.4 variant rule
        public readonly EntityLedger Ledger = new EntityLedger(); public ushort Epoch = 1; uint _seq;
        public readonly List<string> Originals = new List<string>();       // own original cars (GameObject names)
        public readonly HashSet<int> Active = new HashSet<int>();          // indices of own originals driving
        public readonly Dictionary<int, uint> IdOf = new Dictionary<int, uint>();
        public readonly Dictionary<int, ushort> Parked = new Dictionary<int, ushort>();
        public readonly TrafficCatalog<string> Catalog = new TrafficCatalog<string>();
        public readonly TrafficOwnerGate Gate = new TrafficOwnerGate(); public readonly EntityBook Book = new EntityBook();
        public readonly Dictionary<uint, ushort> Copies = new Dictionary<uint, ushort>(); public readonly HashSet<uint> Claimed = new HashSet<uint>();
        public readonly ReplicaAudit Audit = new ReplicaAudit();
        public long CopyFailed, DigestChecks, BookMismatch, PhysicalMismatch;
        readonly List<EntityLife> _rx = new List<EntityLife>(), _sp = new List<EntityLife>(), _dp = new List<EntityLife>(); readonly List<KindDigest> _drx = new List<KindDigest>();
        readonly NetDataWriter _w = new NetDataWriter();
        public Pc(SessionNode n, byte slot, IEnumerable<string> controller, IEnumerable<string> routePrefabs)
        {
            Node = n; Slot = slot; n.MessageReceived += OnMessage;
            foreach (var c in controller) Catalog.Add(c, "ctrl:" + c);
            foreach (var r in routePrefabs) Catalog.Add(r, "route:" + r);
        }
        ushort VariantOf(string go) { return Legacy ? TrafficVariants.LegacyIndexOf(ControllerPrefabs, go) : TrafficVariants.Hash(TrafficVariants.BaseName(go)); }
        public void Spawn(int i) { Active.Add(i); IdOf[i] = Ledger.Spawn(EntityKind.TrafficCar, VariantOf(Originals[i]), i * 10, 0, 0, 0, null); }
        public void Park(int i) { Active.Remove(i); uint id; if (IdOf.TryGetValue(i, out id)) { Ledger.Despawn(id); IdOf.Remove(i); } Parked[i] = TrafficVariants.Hash(TrafficVariants.BaseName(Originals[i])); }
        bool Make(EntityLife e)
        {
            string prefab;
            if (Legacy) { if (e.Variant >= ControllerPrefabs.Length) { CopyFailed++; return false; } }   // 0.37.4 MakeCopy: trafficPrefabs[variant]
            else if (!Catalog.TryGet(e.Variant, out prefab)) { CopyFailed++; return false; }
            Copies[e.Id] = e.Variant; return true;
        }
        void OnMessage(NetPeer p, byte type, NetPacketReader r)
        {
            if (type == (byte)MsgType.EntityLife)
            {
                EntityLifeHeader h; if (!EntityLifeCodec.TryRead(r, out h, _rx)) throw new Exception("malformed lifecycle");
                bool fresh; if (!Gate.Accept(true, Slot, Madison, h.Region, h.Sender, h.Generation, out fresh)) return;
                if (fresh) { Claimed.Clear(); Audit.Reset(); }
                _sp.Clear(); _dp.Clear(); Book.Apply(h, _rx, _sp, _dp);
                foreach (var e in _dp) { Copies.Remove(e.Id); Claimed.Remove(e.Id); Audit.Forget(e.Id); }
                foreach (var e in _sp) Make(e);
            }
            else if (type == (byte)MsgType.TrafficDigest)
            {
                int region; ushort ep; byte sender; bool fresh;
                if (!EntityDigests.TryRead(r, out region, out ep, out sender, _drx) || !Gate.Accept(true, Slot, Madison, region, sender, ep, out fresh)) return;
                DigestChecks++;
                if (EntityDigests.Compare(_drx, new List<KindDigest> { EntityDigests.Of(EntityKind.TrafficCar, Book.All.Select(kv => kv.Key)) }, null) > 0) BookMismatch++;
                else if (EntityDigests.Compare(_drx, new List<KindDigest> { EntityDigests.Of(EntityKind.TrafficCar, Book.All.Select(kv => kv.Key).Where(id => Copies.ContainsKey(id) || Claimed.Contains(id))) }, null) > 0) PhysicalMismatch++;
            }
        }
        public void Flush(bool full)
        {
            var list = new List<EntityLife>();
            if (full) { Ledger.Queue.Clear(); Ledger.FullSet(list, (id, l) => new EntityLife { X = 1, Y = 2, Z = 3 }); }
            else { list.AddRange(Ledger.Queue); Ledger.Queue.Clear(); if (list.Count == 0) return; }
            byte flags = full ? (byte)(EntityLifeHeader.FullBegin | EntityLifeHeader.FullEnd) : (byte)0;
            _w.Reset(); EntityLifeCodec.Write(_w, Madison, Epoch, Slot, ++_seq, flags, list, 0, list.Count);
            Expect(Node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable), "lifecycle send");
        }
        public void SendDigest()
        {
            _w.Reset(); EntityDigests.Write(_w, MsgType.TrafficDigest, Madison, Epoch, Slot, new List<KindDigest> { EntityDigests.Of(EntityKind.TrafficCar, Ledger.Active.Select(kv => kv.Key)) });
            Node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
        }
        public List<uint> RunAudit(double now) { var rep = new List<uint>(); Audit.Evaluate(Book.All.Select(kv => kv.Key).ToList(), id => Copies.ContainsKey(id), id => Claimed.Contains(id), now, rep); return rep; }
        public void ResetViewer() { Copies.Clear(); Book.Reset(null); Gate.Reset(); Audit.Reset(); Claimed.Clear(); }
    }

    static IEnumerable<string> RoutePrefabNames() { return RouteCars.Select(TrafficVariants.BaseName).Distinct(); }

    // ------------------------------------------------------------------ 01
    static void Variants()
    {
        // negative control: the 0.37.4 rule
        int unknown = RouteCars.Count(n => TrafficVariants.LegacyIndexOf(ControllerPrefabs, n) == TrafficVariants.Unknown);
        Expect(unknown == 4, "0.37.4 rule must fail for every route car (got " + unknown + " unknown) - negative control");
        Info("0.37.4 rule: variantUnknown " + unknown + " of " + RouteCars.Length + " route cars (as logged by both owners)");
        Expect(TrafficVariants.LegacyIndexOf(ControllerPrefabs, "Van_White(Clone)") == 1, "0.37.4 rule worked only for trafficPrefabs");
        // fixed rule
        var cat = new TrafficCatalog<string>();
        foreach (var c in ControllerPrefabs) Expect(cat.Add(c, c), "add controller prefab");
        foreach (var r in RoutePrefabNames()) Expect(cat.Add(r, r), "add route prefab");
        Expect(cat.Count == 5, "catalog 5 distinct prefabs, got " + cat.Count);
        foreach (var n in RouteCars) { string p; Expect(cat.TryGet(TrafficVariants.Hash(TrafficVariants.BaseName(n)), out p) && p == TrafficVariants.BaseName(n), "route car resolves: " + n); }
        Expect(TrafficVariants.BaseName("Taxi_Route(Clone)") == "Taxi_Route" && TrafficVariants.BaseName("  Taxi_Route (Clone)") == "Taxi_Route" && TrafficVariants.BaseName(null) == "", "base name");
        Expect(TrafficVariants.Hash("Taxi_Route") == TrafficVariants.Hash("Taxi_Route") && TrafficVariants.Hash("Taxi_Route") != TrafficVariants.Hash("Taxi_Route2"), "hash stable / distinct");
        Expect(TrafficVariants.Hash("") == TrafficVariants.Unknown && !cat.Contains(TrafficVariants.Unknown), "unknown reserved");
        Expect(cat.Add("Taxi_Route", "again"), "re-adding the same name is fine");
        // collision search: find two names with the same 16-bit hash, the catalog must refuse to resolve either
        var seen = new Dictionary<ushort, string>(); string a = null, b = null;
        for (int i = 0; i < 200000 && a == null; i++) { var n = "car" + i; ushort h = TrafficVariants.Hash(n); string o; if (seen.TryGetValue(h, out o)) { a = o; b = n; } else seen[h] = n; }
        Expect(a != null, "collision pair found");
        var c2 = new TrafficCatalog<string>(); c2.Add(a, a); Expect(!c2.Add(b, b), "collision refused");
        Expect(!c2.Contains(TrafficVariants.Hash(a)) && c2.Ambiguous == 1, "ambiguous hash never resolved (no wrong model)");
        for (int i = 0; i < 70000; i++) Expect(TrafficVariants.Hash("n" + i) != TrafficVariants.Unknown, "no real name maps to 0xFFFF");
    }

    // ------------------------------------------------------------------ 02
    static void PhysicalReplicas()
    {
        foreach (bool legacy in new[] { true, false })
        {
            using (var p = new Pair(legacy ? "phys-legacy" : "phys"))
            {
                p.Start();
                var host = new Pc(p.Host, 1, ControllerPrefabs, RoutePrefabNames()) { Legacy = legacy };
                var client = new Pc(p.Client, 2, ControllerPrefabs, RoutePrefabNames()) { Legacy = legacy };
                host.Originals.AddRange(RouteCars); for (int i = 0; i < 4; i++) host.Spawn(i);
                host.Flush(true);
                p.Pump(() => client.Book.Count == 4, 3000, "book 4");
                host.SendDigest(); p.Pump(() => client.DigestChecks == 1, 3000, "digest");
                var rep = client.RunAudit(0);
                Info((legacy ? "0.37.4" : "0.37.5") + ": book " + client.Book.Count + " copies " + client.Copies.Count + " copyFailed " + client.CopyFailed + " bookMismatch " + client.BookMismatch + " physicalMismatch " + client.PhysicalMismatch + " auditMissing " + client.Audit.LastMissing + " repairs " + rep.Count);
                Expect(client.BookMismatch == 0, "the books agree in both versions (the 0.37.4 digest said 'match')");
                if (legacy)
                {
                    Expect(client.CopyFailed == 4 && client.Copies.Count == 0, "0.37.4: copyFailed 4 replicated 0 reproduced - negative control");
                    Expect(client.PhysicalMismatch == 1 && client.Audit.LastMissing == 4 && rep.Count == 4, "the physical audit / digest detect the 4 missing replicas the 0.37.4 digest hid");
                    // retries are bounded: 3 attempts, then failed (logged once), no endless loop
                    for (int k = 1; k <= 5; k++) { foreach (var id in client.RunAudit(k * ReplicaAudit.RetrySeconds)) { EntityBook.Rec r; client.Book.TryGet(id, out r); } }
                    Expect(client.Audit.GaveUp == 4 && client.Audit.LastFailed == 4, "gave up after " + ReplicaAudit.MaxAttempts + " attempts");
                }
                else
                {
                    Expect(client.CopyFailed == 0 && client.Copies.Count == 4 && client.PhysicalMismatch == 0 && client.Audit.LastMissing == 0 && rep.Count == 0, "0.37.5: every route car is a copy, digest + audit clean");
                    Expect(client.Copies.Values.Count(v => v == TrafficVariants.Hash("Taxi_Route")) == 2, "two cars of one prefab are two copies of the same model");
                }
            }
        }
    }

    // ------------------------------------------------------------------ 03
    static void FleetGate()
    {
        // negative control 1: 0.37.4 distance gate on a fixed fleet - non-authority 400 m away (> 350 m zone) runs its own fleet
        // while the authority's fleet (whole region) is also shown -> 8 cars in one region.
        bool legacyAllowed = TrafficOwnerRules.SpawnAllowed(true, true, false, 400f, 350f);
        Expect(legacyAllowed, "0.37.4 lets the far non-authority run its fleet (double fleet) - negative control");
        Expect(!TrafficFleetRules.OwnAllowed(false, true, true, false, 400f, 350f), "0.37.5 fleet: non-authority parks while the authority's player is in the region, at any distance");
        Expect(TrafficFleetRules.OwnAllowed(false, true, true, true, 0f, 350f) && TrafficFleetRules.OwnAllowed(false, true, false, false, 0f, 350f) && TrafficFleetRules.OwnAllowed(false, false, true, false, 0f, 350f), "authority / teammate absent / not live -> own fleet");
        Expect(TrafficFleetRules.OwnAllowed(true, true, true, false, 400f, 350f) == TrafficOwnerRules.SpawnAllowed(true, true, false, 400f, 350f) && TrafficFleetRules.OwnAllowed(true, true, true, false, 100f, 350f) == false, "pooled controllers keep the W10.4 rule");
        Expect(TrafficFleetRules.ParkOwnCar(false, false, 9000f, 350f) && !TrafficFleetRules.ParkOwnCar(false, true, 0f, 350f), "fleet: every own car parks while not allowed, none while allowed");
        Expect(!TrafficFleetRules.ParkOwnCar(true, false, 400f, 350f) && TrafficFleetRules.ParkOwnCar(true, false, 100f, 350f), "pooled: only inside the zone");
        // 0.37.4 never resumed a parked fleet car: proven on the original IL in test 07 (only GetCarFromPool calls EnableCar, and the
        // pooled spawner runs only with usePooling) and seen in the client log (gatePooled 4, activeOriginals 0 to the end).
        var parked = new List<KeyValuePair<int, ushort>>(); for (int i = 0; i < 4; i++) parked.Add(new KeyValuePair<int, ushort>(i, TrafficVariants.Hash(TrafficVariants.BaseName(RouteCars[i]))));
        var copies = new List<KeyValuePair<uint, ushort>> { new KeyValuePair<uint, ushort>(101, TrafficVariants.Hash("Taxi_Route")), new KeyValuePair<uint, ushort>(102, TrafficVariants.Hash("Pickup_Route")), new KeyValuePair<uint, ushort>(103, TrafficVariants.Hash("Taxi_Route")), new KeyValuePair<uint, ushort>(104, TrafficVariants.Hash("Sedan_Blue")) };
        var pairs = TrafficFleetRules.PairTakeover(parked, copies);
        Expect(pairs.Count == 3 && pairs[0] != pairs[2] && new[] { pairs[0], pairs[2] }.All(c => c == 101 || c == 103) && pairs[3] == 102 && !pairs.ContainsKey(1), "pairing by prefab, each copy once, unmatched car resumes in place: " + string.Join(",", pairs.Select(kv => kv.Key + "->" + kv.Value).ToArray()));
        Expect(TrafficFleetRules.PairTakeover(null, copies).Count == 0 && TrafficFleetRules.PairTakeover(new List<KeyValuePair<int, ushort>> { new KeyValuePair<int, ushort>(5, TrafficVariants.Unknown) }, new List<KeyValuePair<uint, ushort>> { new KeyValuePair<uint, ushort>(9, TrafficVariants.Unknown) }).Count == 0, "unknown never paired");
    }

    // ------------------------------------------------------------------ 04
    static void FleetTakeover()
    {
        using (var p = new Pair("fleet"))
        {
            p.Start();
            var a = new Pc(p.Host, 1, ControllerPrefabs, RoutePrefabNames());     // region authority (first active)
            var b = new Pc(p.Client, 2, ControllerPrefabs, RoutePrefabNames());
            a.Originals.AddRange(RouteCars); b.Originals.AddRange(RouteCars);   // same scene: same route fleet on both PCs
            for (int i = 0; i < 4; i++) a.Spawn(i);
            a.Flush(true);
            // b arrives: gate closed (authority here) -> parks its own 4 BEFORE announcing any (no announce-then-despawn flash)
            bool bAllowed = TrafficFleetRules.OwnAllowed(false, true, true, false, 10f, 350f);
            Expect(!bAllowed, "b parks");
            for (int i = 0; i < 4; i++) b.Park(i);
            b.Flush(true);
            p.Pump(() => b.Copies.Count == 4 && a.Book.Count == 0, 3000, "b sees a's 4 cars, a sees none of b");
            Expect(b.Active.Count + b.Copies.Count == 4 && a.Active.Count + a.Copies.Count == 4, "4 cars visible on each PC, no double fleet");
            // a leaves the region: b resumes, every parked car taking a copy's pose (claimed), copies removed
            var parked = b.Parked.ToList(); var cps = b.Copies.Select(kv => new KeyValuePair<uint, ushort>(kv.Key, kv.Value)).ToList();
            var pairs = TrafficFleetRules.PairTakeover(parked, cps);
            Expect(pairs.Count == 4, "every parked car finds a copy of its prefab");
            foreach (var kv in pairs) { b.Copies.Remove(kv.Value); b.Claimed.Add(kv.Value); }
            foreach (var kv in parked) b.Spawn(kv.Key);
            b.Parked.Clear();
            b.ResetViewer();   // Gate: teammate left -> viewer reset after the takeover
            b.Flush(false);
            Expect(b.Active.Count == 4 && b.Copies.Count == 0, "b drives the region's fleet itself");
            // a returns, b is now the authority (first active keeps the region): a parks, sees b's 4 as copies
            a.ResetViewer(); foreach (var i in a.Active.ToList()) a.Park(i); a.Flush(true);
            b.Flush(true);
            p.Pump(() => a.Copies.Count == 4 && b.Book.Count == 0, 3000, "a sees b's fleet");
            b.SendDigest(); p.Pump(() => a.DigestChecks >= 1, 3000, "digest");
            Expect(a.BookMismatch == 0 && a.PhysicalMismatch == 0 && a.Active.Count == 0, "exact set, visible, a's own fleet parked");
        }
    }

    // ------------------------------------------------------------------ 05
    static void Audit()
    {
        var au = new ReplicaAudit(); var rep = new List<uint>();
        var book = new List<uint> { 1, 2, 3, 4 }; var healthy = new HashSet<uint> { 1 }; var claimed = new HashSet<uint> { 4 };
        au.Evaluate(book, healthy.Contains, claimed.Contains, 0, rep);
        Expect(rep.SequenceEqual(new uint[] { 2, 3 }) && au.LastHealthy == 1 && au.LastMissing == 2, "missing 2,3 repaired; claimed 4 skipped");
        rep.Clear(); au.Evaluate(book, healthy.Contains, claimed.Contains, 1.0, rep);
        Expect(rep.Count == 0, "no retry before 2 s");
        healthy.Add(2); rep.Clear(); au.Evaluate(book, healthy.Contains, claimed.Contains, 2.1, rep);
        Expect(rep.SequenceEqual(new uint[] { 3 }) && au.LastHealthy == 2, "2 recovered, 3 retried");
        rep.Clear(); au.Evaluate(book, healthy.Contains, claimed.Contains, 4.2, rep); rep.Clear(); au.Evaluate(book, healthy.Contains, claimed.Contains, 6.3, rep);
        Expect(rep.Count == 0 && au.IsFailed(3) && au.GaveUp == 1, "3 failed after 3 attempts");
        au.Forget(3); rep.Clear(); au.Evaluate(book, healthy.Contains, claimed.Contains, 6.4, rep);
        Expect(rep.SequenceEqual(new uint[] { 3 }), "a new spawn of the id starts over");
        rep.Clear(); au.Evaluate(new List<uint> { 1 }, healthy.Contains, claimed.Contains, 9, rep);
        Expect(!au.IsFailed(3) && au.LastMissing == 0, "despawned ids leave the audit");
    }

    // ------------------------------------------------------------------ 06
    static void WantedHud()
    {
        // 0.37.4 passenger: merged, holder P1 reports 2 -> passenger tracker Report = its personal 0, nothing shown (no Display)
        var pass = new PursuitTracker(); int lvl;
        pass.Step(true, false, false, 0, 1, true, false, 3, out lvl);
        var a = pass.Step(true, false, false, 0, 2, true, false, 3, out lvl);
        Expect(pass.Merged && !pass.Holder && pass.Report == 0 && a == PursuitAction.None, "passenger never raises (W10.4 kept)");
        Info("0.37.4 passenger HUD source: Report " + pass.Report + " (the only level 0.37.4 had) -> nothing shown; 0.37.5 Display " + pass.Display);
        Expect(pass.Report == 0, "negative control: the 0.37.4 passenger had only level 0 to show");
        Expect(pass.Display == 2, "Display = holder's vehicle level");
        // holder shows its own pursuit
        var hold = new PursuitTracker();
        hold.Step(true, true, true, 2, 0, true, false, 3, out lvl);
        Expect(hold.Display == 2 && hold.Report == 2, "holder display = own");
        // HUD plan
        Expect(WantedHudRules.Plan(0, 2, false) == HudAction.Show && WantedHudRules.Plan(2, 2, false) == HudAction.None && WantedHudRules.Plan(1, 2, false) == HudAction.Update, "show / none / update");
        Expect(WantedHudRules.Plan(2, 0, false) == HudAction.Hide && WantedHudRules.Plan(0, 0, false) == HudAction.None, "hide once");
        Expect(WantedHudRules.Plan(2, 2, true) == HudAction.Release && WantedHudRules.Plan(0, 2, true) == HudAction.None, "own pursuit owns the HUD (release, no hide)");
        // separation: passenger with personal 0 -> display 0 (hide); passenger with personal 1 -> Resume, own UI
        a = pass.Step(false, false, false, 0, 2, true, false, 3, out lvl);
        Expect(!pass.Merged && pass.Display == 0 && a == PursuitAction.None, "separated innocent passenger: nothing shown");
        var guilty = new PursuitTracker();
        guilty.Step(false, false, true, 1, 0, true, false, 3, out lvl);
        guilty.Step(true, false, true, 1, 2, true, false, 3, out lvl);   // -> Suppress (own pursuit ended)
        guilty.Step(true, false, false, 0, 2, true, false, 3, out lvl);
        Expect(guilty.Display == 2 && guilty.Personal == 1, "suppressed passenger shows the vehicle level, keeps personal 1");
        a = guilty.Step(false, false, false, 0, 2, true, false, 3, out lvl);
        Expect(a == PursuitAction.Resume && lvl == 1 && guilty.Display == 0, "separation resumes its own pursuit (own UI)");
        // a stale snapshot inside the shared car holds the display
        pass.Reset(); pass.Step(true, false, false, 0, 2, true, false, 3, out lvl); pass.Step(true, false, false, 0, 0, false, false, 3, out lvl);
        Expect(pass.Display == 2, "stale snapshot holds the shown level");
        // simulation: passenger HUD over a full merged pursuit (levels 1 -> 2 -> escape 0)
        int shown = 0; var seq = new List<HudAction>();
        pass.Reset();
        foreach (var t in new[] { 0, 1, 1, 2, 2, 0 })
        {
            pass.Step(true, false, false, 0, t, true, false, 3, out lvl);
            var act = WantedHudRules.Plan(shown, pass.Display, false); seq.Add(act);
            if (act == HudAction.Show || act == HudAction.Update) shown = pass.Display; else if (act == HudAction.Hide || act == HudAction.Release) shown = 0;
        }
        Expect(string.Join(",", seq.Select(x => x.ToString()).ToArray()) == "None,Show,None,Update,None,Hide", "HUD sequence " + string.Join(",", seq.Select(x => x.ToString()).ToArray()));
    }

    // ------------------------------------------------------------------ 07
    static void OriginalIl()
    {
        string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
        if (path == null || !File.Exists(path)) { Info("Assembly-CSharp.dll not found: original IL checks skipped (pass the Managed folder)"); throw new Exception("Managed folder required"); }
        var asm = AssemblyDefinition.ReadAssembly(path);
        Func<string, TypeDefinition> T = n => asm.MainModule.GetTypes().First(t => t.FullName == n);
        Func<TypeDefinition, string, MethodDefinition> M = (t, n) => t.Methods.First(m => m.Name == n && m.HasBody);
        Func<MethodDefinition, IEnumerable<string>> Calls = m => m.Body.Instructions.Where(i => i.Operand is MethodReference).Select(i => ((MethodReference)i.Operand).DeclaringType.Name + "::" + ((MethodReference)i.Operand).Name);
        const string NS = "TurnTheGameOn.SimpleTrafficSystem.";
        var route = T(NS + "AITrafficWaypointRoute");
        Expect(Calls(M(route, "Start")).Contains("AITrafficWaypointRoute::SpawnTrafficVehicles"), "route Start -> SpawnTrafficVehicles (root cause: route cars)");
        var stv = M(route, "SpawnTrafficVehicles").Body.Instructions;
        Expect(stv.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "spawnTrafficVehicles") && stv.Count(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "Instantiate") == 2
            && stv.Count(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "RegisterCar") == 2, "SpawnTrafficVehicles instantiates the route's spawnTrafficVehicles and registers them");
        Expect(stv.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "spawnFromAITrafficController"), "route prefabs only replaced by trafficPrefabs with spawnFromAITrafficController");
        foreach (var f in new[] { "spawnTrafficVehicles", "waypointDataList", "routeInfo" }) Expect(route.Fields.Any(x => x.Name == f), "AITrafficWaypointRoute." + f);
        Expect(route.Fields.First(x => x.Name == "spawnTrafficVehicles").FieldType.FullName == "UnityEngine.GameObject[]", "spawnTrafficVehicles is GameObject[]");
        Expect(T(NS + "RegisterCarRuntime").Fields.Any(x => x.Name == "aITrafficCarPrefab"), "RegisterCarRuntime.aITrafficCarPrefab");
        var ctrl = T(NS + "AITrafficController");
        foreach (var f in new[] { "usePooling", "carRouteList", "carList", "trafficPrefabs", "spawnZone", "Instance" }) Expect(ctrl.Fields.Any(x => x.Name == f), "AITrafficController." + f);
        var fu = M(ctrl, "FixedUpdate").Body.Instructions.ToList();
        int pool = fu.FindIndex(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "usePooling");
        int spawn = fu.FindIndex(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "SpawnTraffic");
        Expect(pool >= 0 && spawn > pool && fu[pool + 1].OpCode.FlowControl == FlowControl.Cond_Branch, "FixedUpdate: pooled spawner only with usePooling (IL_120d)");
        var enableCallers = asm.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody && m.Body.Instructions.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "EnableCar" && ((MethodReference)i.Operand).DeclaringType.Name == "AITrafficController")).Select(m => m.Name).Distinct().ToList();
        Expect(enableCallers.Count == 1 && enableCallers[0] == "GetCarFromPool", "only GetCarFromPool re-enables a pooled car (a parked fleet car never returns by itself): " + string.Join(",", enableCallers.ToArray()));
        var en = ctrl.Methods.First(m => m.Name == "EnableCar"); Expect(en.Parameters.Count == 2 && en.Parameters[0].ParameterType.Name == "Int32" && en.Parameters[1].ParameterType.Name == "AITrafficWaypointRoute", "EnableCar(int, route)");
        var mtp = Calls(M(ctrl, "MoveCarToPool")).ToList(); Expect(mtp.Contains("GameObject::SetActive") && mtp.Contains("AITrafficCar::StopDriving"), "MoveCarToPool parks (StopDriving, SetActive(false))");
        // ChangeToRouteWaypoint setters replayed on a resumed car
        var ctr = Calls(M(T(NS + "AITrafficCar"), "ChangeToRouteWaypoint")).ToList();
        foreach (var s in new[] { "Set_SpeedLimitArray", "Set_WaypointDataListCountArray", "Set_WaypointRoute", "Set_RouteInfo", "Set_RouteProgressArray", "Set_CurrentRoutePointIndexArray", "Set_RoutePointPositionArray" })
        { Expect(ctr.Contains("AITrafficController::" + s), "ChangeToRouteWaypoint -> " + s); Expect(ctrl.Methods.Count(m => m.Name == s) == 1, s + " not overloaded"); }
        Expect(ctr[0] == "UnityEvent::Invoke", "ChangeToRouteWaypoint starts with the waypoint UnityEvent (left out on a resume)");
        var info = T(NS + "CarAIWaypointInfo"); Expect(info.Fields.Any(f => f.Name == "_transform") && info.Fields.Any(f => f.Name == "_waypoint"), "CarAIWaypointInfo._transform / _waypoint");
        Expect(T(NS + "AITrafficWaypoint").Fields.Any(f => f.Name == "onReachWaypointSettings"), "AITrafficWaypoint.onReachWaypointSettings");
        var set = T(NS + "AITrafficWaypointSettings"); foreach (var f in new[] { "parentRoute", "waypoint", "waypointIndexnumber", "speedLimit" }) Expect(set.Fields.Any(x => x.Name == f), "AITrafficWaypointSettings." + f);
        // passenger HUD: original UI members and the presentation strings
        var pm = T("Police_Manager");
        foreach (var f in new[] { "StarsPolice", "stars_parent", "PoliceChaseUI", "copsMinimap", "current_stars" }) Expect(pm.Fields.Any(x => x.Name == f), "Police_Manager." + f);
        Func<MethodDefinition, List<string>> Strs = m => m.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldstr).Select(i => (string)i.Operand).ToList();
        var ac = Strs(M(pm, "Activate_Chase")); Expect(ac.Contains("Police_Chase_UI") && ac.Contains("minimap_cop") && ac.Contains("Policewascalled"), "Activate_Chase UI strings");
        var ec = Strs(M(pm, "End_Chase")); Expect(ec.Contains("Police_Chase_UI2") && ec.Contains("minimap_cop_off"), "End_Chase UI strings");
        var sps = M(pm, "SpawnPoliceSimple").Body.Instructions; Expect(sps.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "stars_parent") && sps.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "StarsPolice"), "SpawnPoliceSimple shows stars_parent + StarsPolice");
        var upd = M(pm, "Update").Body.Instructions;
        Expect(upd.Any(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == 7f) && upd.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "End_Chase") && upd.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "spawnedCopsAmount"),
            "Update ends a chase without officers after 7 s (why the passenger HUD never sets isPoliceChase)");
        var loc = T("GleyLocalization.Manager"); Expect(loc.Methods.Any(m => m.Name == "GetText" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "String"), "GleyLocalization.Manager.GetText(string)");
    }

    // ------------------------------------------------------------------ 08
    static void Cost()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var cat = new TrafficCatalog<string>(); for (int i = 0; i < 500; i++) cat.Add("Prefab_" + i + "(Clone)", "p" + i);
        int hits = 0; for (int r = 0; r < 100; r++) for (int i = 0; i < 500; i++) { string p; if (cat.TryGet(TrafficVariants.Hash("Prefab_" + i), out p)) hits++; }
        double catMs = sw.Elapsed.TotalMilliseconds; sw.Restart();
        var au = new ReplicaAudit(); var book = Enumerable.Range(1, 200).Select(i => (uint)i).ToList(); var rep = new List<uint>();
        for (int k = 0; k < 100; k++) { rep.Clear(); au.Evaluate(book, id => id % 7 != 0, id => false, k * 2.5, rep); }
        double auditMs = sw.Elapsed.TotalMilliseconds; sw.Restart();
        var parked = Enumerable.Range(0, 64).Select(i => new KeyValuePair<int, ushort>(i, (ushort)(i % 9))).ToList(); var copies = Enumerable.Range(0, 64).Select(i => new KeyValuePair<uint, ushort>((uint)i, (ushort)(i % 9))).ToList();
        var pairs = TrafficFleetRules.PairTakeover(parked, copies);
        double pairMs = sw.Elapsed.TotalMilliseconds;
        Info("catalog 500 + 50000 lookups " + catMs.ToString("0.0") + " ms (" + (catMs * 1000 / 50000).ToString("0.00") + " us/lookup), audit 200 copies x100 " + auditMs.ToString("0.0") + " ms (" + (auditMs * 10).ToString("0") + " us/audit), pairing 64 " + pairMs.ToString("0.00") + " ms");
        Info("16-bit collisions among 500 names: " + cat.Ambiguous + " (ambiguous names are never resolved; a real region catalogs about 2..20 prefabs)");
        Expect(hits == 100 * (500 - 2 * cat.Ambiguous) && pairs.Count == 64, "results " + hits + " pairs " + pairs.Count);
        Expect(catMs < 1000 && auditMs < 1000 && pairMs < 200, "cost bounds");
    }

    // ------------------------------------------------------------------ 09
    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 56 && ProtocolInfo.ModVersion == "0.37.5", "protocol 56 / mod 0.37.5");
        var values = Enum.GetValues(typeof(MsgType)).Cast<byte>().ToList();
        Expect(values.Count == values.Distinct().Count(), "message types unique");
    }
}
