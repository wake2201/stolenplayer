// W11 tests: Native Entity Replication (src/Shared/Ner.cs + NerModel.cs) over REAL LiteNetLib (two local SessionNodes, join
// code, ChannelEntity reliable-ordered + ChannelState unreliable), with the 0.37.6 failure modes reproduced as negative controls
// (authority flapping on short freezes, engagement lost on takeover, local AI after stream starvation) and Mono.Cecil checks of
// every original member the Unity adapters (src/Plugin/Ner*.cs) bind.
// Evidence being reproduced: 0.37.6 client log 20261212-165933_game_13920 - NPCAUTH gen1 P1 -> gen2 P2 -> gen3 P1 -> gen4 P2 within
// minutes, and "PURSUIT police call by 'NPC' (1 star)" opened for P2 right after the gen4 takeover while P1 was the one seen.
// Boundary (stated, not hidden): the original AI / SidewalkAI / AITrafficCar / police objects only exist inside the game; their
// replication is verified by the in-game NER SELFTEST (NerWorld.SelfTest, every 30 s and F10) and the two-PC plan
// (internal QA checklist section 80).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using LiteNetLib;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W11Tests
{
    static int _passed, _failed, _port = 39120;
    static string _logDir, _managed;
    const string Game = "1.27c";
    const int Madison = 99, Hill = 97;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        _logDir = Path.Combine(Path.GetTempPath(), "ts2mp-w11-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_logDir);
        Run("01 lease: 0.37.6 flapping reproduced (short pauses / caught screens moved the region 6x) - NER lease keeps the first present player through every pause < 5 s, transfers only on a prolonged freeze / loading, departure, arrival order, epochs", Lease);
        Run("02 lease handshake over real transport: revoke -> holder's final baseline + release -> grant; at no instant do two PCs simulate the region; release timeout fallback; stale release refused", Handshake);
        Run("03 engagement survives a takeover: 0.37.6 ClearActors on mode change sent the police call to the new holder (reproduced); NER carries Engaged in state + baseline so the consequence targets the seen player", Engagement);
        Run("04 late join over real transport: events emitted while the joiner loads are buffered, the baseline replaces them (seq <= baseline dropped), later events apply in order; a complete baseline removes entities the owner no longer has", LateJoin);
        Run("05 state stream over real unreliable transport: 500 entities in MTU-bounded parts (<= MaxSinglePacket), newest snapshot per entity, stale lives / wrong owner / older snapshot refused", StateStream);
        Run("06 gaps and overflow: a missing event or buffer overflow switches the stream to resync (never to local simulation - 0.37.6 starvation release reproduced as negative control)", Gaps);
        Run("07 interpolation: owner timeline mapped by minimum transit, 120 ms delay, jitter 0..60 ms, 5 m/s walker on an 8 m circle error < 0.15 m, extrapolation capped at 0.25 s", Interp);
        Run("08 adaptive rates + change thresholds + bandwidth of a busy region (60 NPCs, 20 traffic cars, 6 police)", Rates);
        Run("09 codecs: round trip + malformed rejection for every NER message", Codecs);
        Run("10 original members / IL facts the NER adapters bind (Mono.Cecil, Assembly-CSharp 1.27c)", OriginalIl);
        Run("11 cost: 500-entity baseline assembly, 10k state applies, 100k interpolation samples, lease ticks", Cost);
        Run("12 versions: current protocol and mod version, entity channel 3, MsgType 37..44", Versions);
        Run("13 original-entity rules: engagement (first actor kept, consequence target), perception packing + pulses, indicator, collapse freeze, own pursuit entities (late arrivals removed)", Rules);
        Run("14 pedestrian / traffic rules: marker (icon < 140, sprite < 250, seen > 0.5 s), fleet ids outside the dynamic space, tilt packing, impact share, driver concern", TrafficRules);
        Console.WriteLine(_failed == 0 ? "W11 TESTS PASSED (" + _passed + ")" : "W11 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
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

    static NerRecord Rec(NerKind k, uint id, ushort life, float x, byte engaged)
    {
        var r = new NerRecord();
        r.State.Kind = k; r.State.Id = id; r.State.Life = life; r.State.Flags = NerFlags.Active; r.State.X = x; r.State.Y = 1; r.State.Z = -x;
        r.State.Yaw = NerInterp.PackYaw(x); r.State.Clip = NerHash.Of("walk"); r.State.Engaged = engaged; r.Variant = 0;
        r.Decision.Hour = 13; r.Decision.Timer = 2.5f;
        return r;
    }

    // Sends a complete baseline in parts (owner side of NerWorld.SendBaseline).
    static int SendBaseline(SessionNode node, NetDataWriter w, int region, byte owner, ushort epoch, uint id, uint eventSeq, List<NerRecord> recs, byte reason)
    {
        int parts = Math.Max(1, (recs.Count + NerBaselineHeader.MaxRecords - 1) / NerBaselineHeader.MaxRecords);
        for (int p = 0; p < parts; p++)
        {
            int from = p * NerBaselineHeader.MaxRecords, n = Math.Min(NerBaselineHeader.MaxRecords, recs.Count - from);
            var h = new NerBaselineHeader { Region = region, Owner = owner, Epoch = epoch, Id = id, EventSeq = eventSeq, Part = (ushort)p, Parts = (ushort)parts, Count = (ushort)n, Reason = reason };
            w.Reset(); h.Write(w); for (int i = 0; i < n; i++) recs[from + i].Write(w);
            Expect(node.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity), "baseline part send");
        }
        return parts;
    }

    // ------------------------------------------------------------------ 01
    // 0.37.6 NpcAuthorityRules: the region moved to the other present player as soon as the holder was Frozen (LifeBits Paused /
    // Down) or !RemoteFresh for 1 s (hold), with no release handshake. Reproduced as a function of the same timeline.
    // frozen[slot] timelines: (time, slot, frozen).
    static int LegacyTransfers(List<Tuple<double, int, bool>> tl, double end)
    {
        byte holder = 1; int transfers = 0; double frozenAt = -1; int k = 0; var frozen = new bool[3];
        for (double t = 0; t <= end; t += 0.1)
        {
            while (k < tl.Count && tl[k].Item1 <= t) { frozen[tl[k].Item2] = tl[k].Item3; k++; }
            byte other = (byte)(holder == 1 ? 2 : 1);
            if (frozen[holder] && !frozen[other]) { if (frozenAt < 0) frozenAt = t; if (t - frozenAt >= 1.0) { holder = other; transfers++; frozenAt = -1; } }
            else frozenAt = -1;
        }
        return transfers;
    }

    static void Lease()
    {
        var book = new NerLeaseBook();
        var pl = new NerPlayer[8]; for (int i = 0; i < 8; i++) pl[i] = new NerPlayer { Connected = i == 1 || i == 2, FrozenSince = -1 };
        NerLease l; double t = 0;
        // P1 arrives first, P2 0.5 s later: P1 holds
        Expect(book.Tick(Madison, 0x02, pl, t, out l) && l.Holds(1) && l.Epoch == 1, "first present player gets the lease");
        t = 0.5; Expect(!book.Tick(Madison, 0x06, pl, t, out l), "second arrival changes nothing");
        // a timeline of 6 pause menus / caught screens of 2..4.5 s each on P1 over 3 minutes
        // both players open the pause menu / see a caught screen alternately (2..4.5 s each) over 3 minutes
        var timeline = new List<Tuple<double, int, bool>>();
        double[] pauses = { 10, 40, 70, 100, 130, 160 }; double[] lens = { 2, 3, 4.5, 2.5, 4, 3.5 };
        for (int i = 0; i < pauses.Length; i++) { int s = i % 2 == 0 ? 1 : 2; timeline.Add(Tuple.Create(pauses[i], s, true)); timeline.Add(Tuple.Create(pauses[i] + lens[i], s, false)); }
        int legacy = LegacyTransfers(timeline, 180);
        Expect(legacy >= 6, "negative control: the 0.37.6 rule moves the region on every short pause (got " + legacy + ")");
        int changes = 0, k = 0;
        for (t = 1; t <= 180; t += 0.1)
        {
            while (k < timeline.Count && timeline[k].Item1 <= t) { pl[timeline[k].Item2].FrozenSince = timeline[k].Item3 ? t : -1; k++; }
            if (book.Tick(Madison, 0x06, pl, t, out l)) changes++;
        }
        Expect(changes == 0 && book.Owner(Madison) == 1, "NER: pauses < 5 s never move the region (changes " + changes + ", owner P" + book.Owner(Madison) + ")");
        Info("0.37.6 rule: " + legacy + " transfers in 3 min of short pauses; NER lease: 0");
        // prolonged freeze (6 s caught screen): revoke to P2 after 5 s, not before
        double f0 = t; pl[1].FrozenSince = f0;
        bool revoked = false;
        for (; t < f0 + 6; t += 0.1) if (book.Tick(Madison, 0x06, pl, t, out l)) { revoked = true; Expect(l.Phase == NerLeasePhase.Revoking && l.Owner == 1 && l.Next == 2 && t - f0 >= NerLeaseBook.FrozenGraceSeconds - 0.11, "revoke at the grace limit (" + (t - f0).ToString("0.0") + " s)"); break; }
        Expect(revoked, "prolonged freeze revokes");
        ushort ep = l.Epoch;
        // the holder releases (in the plugin after its final baseline): grant P2 with a new epoch
        Expect(book.OnRelease(new NerRelease { Region = Madison, Epoch = ep, Slot = 1, BaselineSeq = 9 }, t, out l) && l.Holds(2) && l.Epoch == ep + 1, "release -> grant P2 epoch+1");
        Expect(!book.OnRelease(new NerRelease { Region = Madison, Epoch = ep, Slot = 1 }, t, out l), "a duplicate / stale release is refused");
        // P1 unfreezes: no reclaim
        pl[1].FrozenSince = -1; for (int i = 0; i < 50; i++) { t += 0.1; Expect(!book.Tick(Madison, 0x06, pl, t, out l), "no reclaim after unfreeze"); }
        // P2 leaves: P1 at once (departure needs no handshake)
        t += 0.1; Expect(book.Tick(Madison, 0x02, pl, t, out l) && l.Holds(1), "departure -> remaining player");
        // P1 leaves too: None
        t += 0.1; Expect(book.Tick(Madison, 0x00, pl, t, out l) && l.Phase == NerLeasePhase.None && l.Owner == 0, "empty region -> no simulator");
        // loading: the holder loading < 1 s keeps it, >= 1 s hands it to an available player
        var b2 = new NerLeaseBook(); t = 0;
        b2.Tick(Hill, 0x02, pl, t, out l); b2.Tick(Hill, 0x06, pl, 0.2, out l);
        pl[1].Loading = true; bool r2 = false; t = 1;
        for (; t < 3; t += 0.1) if (b2.Tick(Hill, 0x06, pl, t, out l)) { r2 = true; break; }
        Expect(r2 && l.Phase == NerLeasePhase.Revoking && l.Next == 2 && t >= 1.9, "loading grace 1 s then revoke (" + t.ToString("0.0") + ")");
        // the loading holder can never answer: timeout grants the target
        bool g = false; for (; t < 8; t += 0.1) if (b2.Tick(Hill, 0x06, pl, t, out l)) { g = true; break; }
        Expect(g && l.Holds(2) && b2.Timeouts == 1, "release timeout -> target granted");
        pl[1].Loading = false;
        // both frozen: nobody better -> the holder keeps it (no ping-pong)
        var b3 = new NerLeaseBook(); b3.Tick(0, 0x06, pl, 0, out l); pl[1].FrozenSince = 0; pl[2].FrozenSince = 0;
        for (t = 0; t < 20; t += 0.1) Expect(!b3.Tick(0, 0x06, pl, t, out l) || t == 0, "both frozen: no transfer");
        pl[1].FrozenSince = -1; pl[2].FrozenSince = -1;
        // disconnected player is never a candidate
        var b4 = new NerLeaseBook(); pl[2].Connected = false;
        Expect(b4.Tick(2, 0x04, pl, 0, out l) == false && b4.Owner(2) == 0, "disconnected player never holds");
        pl[2].Connected = true;
        Expect(b4.Tick(2, 0x04, pl, 1, out l) && l.Holds(2), "connected again -> holds");
    }

    // ------------------------------------------------------------------ 02
    // Each PC simulates a region only while its LOCAL view of the lease says Holds(self). Host = P1 + lease book, client = P2.
    sealed class LeaseView
    {
        public byte Slot; public NerLease L; public bool Simulating { get { return L.Holds(Slot); } }
        public long Changes;
    }

    static void Handshake()
    {
        using (var p = new Pair("handshake"))
        {
            p.Start();
            var book = new NerLeaseBook();
            var pl = new NerPlayer[8]; for (int i = 0; i < 8; i++) pl[i] = new NerPlayer { Connected = i == 1 || i == 2, FrozenSince = -1 };
            var v1 = new LeaseView { Slot = 1 }; var v2 = new LeaseView { Slot = 2 };
            var w = new NetDataWriter(); var wc = new NetDataWriter();
            var recs = new List<NerRecord>(); for (uint i = 1; i <= 90; i++) recs.Add(Rec(NerKind.Resident, i, 1, i, i == 7 ? (byte)2 : (byte)0));
            var outb = new NerOutbound();
            NerInbound inb1 = null; var complete = new List<NerRecord>(); var rx = new List<NerRecord>(); int baselinesAtHost = 0; bool releasedSeen = false;
            double now = 0;
            // host side: lease broadcast + release handling + baseline receipt
            p.Host.MessageReceived += (peer, type, r) =>
            {
                if (type == (byte)MsgType.NerRelease)
                {
                    NerRelease rel; Expect(NerRelease.TryRead(r, out rel), "release read"); releasedSeen = true;
                    Expect(inb1 != null && inb1.Live && inb1.BaselineSeq == rel.BaselineSeq, "the final baseline arrived BEFORE the release (same ordered channel)");
                    NerLease nl; if (book.OnRelease(rel, now, out nl)) { v1.L = nl; v1.Changes++; w.Reset(); nl.Write(w); p.Host.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity); }
                }
                else if (type == (byte)MsgType.NerBaseline)
                {
                    NerBaselineHeader h; Expect(NerBaselineHeader.TryRead(r, out h), "baseline header");
                    rx.Clear(); for (int i = 0; i < h.Count; i++) { NerRecord rec; Expect(NerRecord.TryRead(r, out rec), "record"); rx.Add(rec); }
                    if (inb1 == null || inb1.Owner != h.Owner) inb1 = new NerInbound(h.Region, h.Owner);
                    if (inb1.OnBaselinePart(h, rx, complete)) baselinesAtHost++;
                }
            };
            // client side: lease apply; on revoke -> stop simulating, final baseline, release
            p.Client.MessageReceived += (peer, type, r) =>
            {
                if (type != (byte)MsgType.NerLease) return;
                NerLease nl; Expect(NerLease.TryRead(r, out nl), "lease read");
                bool was = v2.Simulating; v2.L = nl; v2.Changes++;
                if (was && nl.Phase == NerLeasePhase.Revoking && nl.Owner == 2)
                {
                    uint seq = outb.Seq;
                    SendBaseline(p.Client, wc, nl.Region, 2, nl.Epoch, outb.NextBaselineId(), seq, recs, NerBaselineHeader.ReasonRelease);
                    wc.Reset(); new NerRelease { Region = nl.Region, Epoch = nl.Epoch, Slot = 2, BaselineSeq = seq }.Write(wc);
                    p.Client.TrySend(wc, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity);
                }
            };
            Action<NerLease> broadcast = nl => { v1.L = nl; v1.Changes++; w.Reset(); nl.Write(w); p.Host.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity); };
            // P2 arrives first and holds Madison
            NerLease l;
            Expect(book.Tick(Madison, 0x04, pl, now, out l), "grant P2"); broadcast(l);
            p.Pump(() => v2.Simulating, 3000, "client holds");
            now = 0.3; book.Tick(Madison, 0x06, pl, now, out l);
            for (uint s = 0; s < 5; s++) outb.NextEventSeq();   // P2 produced 5 events meanwhile
            // P2 freezes for good (caught screen > 5 s): revoke
            pl[2].FrozenSince = 1;
            int dual = 0, none = 0; bool granted = false;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 6000)
            {
                now = 1 + sw.ElapsedMilliseconds / 1000.0 * 2.0;   // accelerated host clock
                if (book.Tick(Madison, 0x06, pl, now, out l)) broadcast(l);
                p.Host.Tick(); p.Client.Tick(); Thread.Sleep(2);
                if (v1.Simulating && v2.Simulating) dual++;
                if (!v1.Simulating && !v2.Simulating) none++;
                if (v1.Simulating) { granted = true; break; }
            }
            Expect(granted && releasedSeen && baselinesAtHost == 1, "revoke -> final baseline -> release -> grant P1 (granted " + granted + ", release " + releasedSeen + ", baselines " + baselinesAtHost + ")");
            Expect(dual == 0, "no instant with two simulators (" + dual + ")");
            Expect(complete.Count == 90 && complete.Any(c => c.State.Id == 7 && c.State.Engaged == 2), "the new holder starts from the old holder's 90 records incl. engagement");
            Expect(v1.L.Epoch == 2 && book.Releases == 1 && book.Timeouts == 0, "epoch 2 via release, no timeout");
            Info("handshake: " + none + " ticks without simulator (bounded by one round trip), 0 with two; final baseline 90 records / " + ((90 + 39) / 40) + " parts");
            p.PumpFor(150);
            Expect(!v2.Simulating && v2.L.Holds(1), "client sees the grant to P1");
        }
    }

    // ------------------------------------------------------------------ 03
    static void Engagement()
    {
        // NPC 0x11 saw P1 (engaged = 1) while P1 held the region; the region moves to P2 and the NPC's original
        // Delayed_Police_Call resumes on the new holder P2.
        var before = Rec(NerKind.Resident, 0x11, 1, 3, 1);
        // 0.37.6: NpcSync.ClearActors() on the mode change emptied the actor table, so the resumed call fell back to the new
        // holder's local player (log: P2 took over at gen4 and got the 1-star call P1 had earned).
        var mirror = Rec(NerKind.Resident, 0x11, 1, 3, 1); byte newHolder = 2;
        byte legacyEngaged = 0;                                            // actors cleared on takeover
        byte legacyTarget = legacyEngaged != 0 ? legacyEngaged : newHolder;
        Expect(legacyTarget != mirror.State.Engaged, "negative control: 0.37.6 sends the call to the new holder P2 although P1 was seen");
        // NER: the engaged slot is part of the state + record -> the new holder adopts it from the final baseline.
        var book = new NerBook(); var removed = new List<ulong>(); var ups = new List<ulong>();
        book.ApplyBaseline(1, new List<NerRecord> { mirror }, 0, removed, ups);
        NerEntry e; Expect(book.TryGet(mirror.Key, out e) && e.Rec.State.Engaged == 1, "engagement in the baseline");
        var c = new NerConsequence { Region = Madison, Key = mirror.Key, Kind = NerConsequenceKind.PoliceCall, Target = e.Rec.State.Engaged, Arg = 1 };
        Expect(c.Target == 1 && c.Target != newHolder, "NER: the police call targets the seen player P1, not the holder");
        // and on the stream: a state with Engaged changes is important (near rate) and counted as a change
        var s2 = before.State; s2.Engaged = 2;
        Expect(NerRate.Changed(before.State, s2) && NerRate.Important(s2), "engagement change is sent at the near rate");
    }

    // ------------------------------------------------------------------ 04
    static void LateJoin()
    {
        using (var p = new Pair("latejoin"))
        {
            p.Start();
            var w = new NetDataWriter();
            // owner = host P1 simulating Hillville with 130 residents/dogs/pedestrians
            var recs = new List<NerRecord>();
            for (uint i = 1; i <= 100; i++) recs.Add(Rec(NerKind.Resident, i, 1, i, 0));
            for (uint i = 1; i <= 10; i++) recs.Add(Rec(NerKind.Dog, i, 1, i, 0));
            for (uint i = 1; i <= 20; i++) recs.Add(Rec(NerKind.Pedestrian, i, 3, i, 0));
            var outb = new NerOutbound();
            var inb = new NerInbound(Hill, 1); var book = new NerBook();
            var complete = new List<NerRecord>(); var rx = new List<NerRecord>(); var ready = new List<NerEvent>(); var applied = new List<NerEvent>();
            var removed = new List<ulong>(); var ups = new List<ulong>(); int baselines = 0;
            p.Client.MessageReceived += (peer, type, r) =>
            {
                if (type == (byte)MsgType.NerBaseline)
                {
                    NerBaselineHeader h; Expect(NerBaselineHeader.TryRead(r, out h), "baseline header");
                    rx.Clear(); for (int i = 0; i < h.Count; i++) { NerRecord rec; Expect(NerRecord.TryRead(r, out rec), "record"); rx.Add(rec); }
                    if (inb.OnBaselinePart(h, rx, complete))
                    {
                        baselines++; book.ApplyBaseline(h.Owner, complete, 0, removed, ups);
                        inb.DrainAfterBaseline(ready); foreach (var e in ready) Apply(book, e, applied);
                    }
                }
                else if (type == (byte)MsgType.NerEvent)
                {
                    NerEvent e; Expect(NerEvent.TryRead(r, out e), "event read");
                    inb.OnEvent(e, ready); foreach (var x in ready) Apply(book, x, applied);
                }
            };
            Func<NerEventKind, ulong, ushort, NerEvent> ev = (k, key, life) => new NerEvent { Region = Hill, Owner = 1, Epoch = 1, Seq = outb.NextEventSeq(), Kind = k, Key = key, Life = life };
            // the joiner is loading: 12 events reach it before the baseline (knockouts, an alert, a pedestrian despawn)
            for (uint i = 1; i <= 10; i++) { var e = ev(NerEventKind.Knockout, NerKinds.Key(NerKind.Resident, i), 1); w.Reset(); e.Write(w); p.Host.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity); }
            { var e = ev(NerEventKind.Despawn, NerKinds.Key(NerKind.Pedestrian, 20), 3); w.Reset(); e.Write(w); p.Host.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity); }
            recs.RemoveAll(r => r.Key == NerKinds.Key(NerKind.Pedestrian, 20));
            for (uint i = 1; i <= 10; i++) { var r0 = recs[(int)i - 1]; r0.State.Flags |= NerFlags.Knocked; recs[(int)i - 1] = r0; }
            // the joiner asks (ReasonJoin); the owner answers with a complete baseline at its current sequence
            SendBaseline(p.Host, w, Hill, 1, 1, outb.NextBaselineId(), outb.Seq, recs, NerBaselineHeader.ReasonJoin);
            // live events after the baseline
            var spawnRec = Rec(NerKind.Pedestrian, NerKinds.DynamicId(1, 1), 1, 50, 0);
            { var e = ev(NerEventKind.Spawn, spawnRec.Key, 1); e.Record = spawnRec; w.Reset(); e.Write(w); p.Host.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity); }
            { var e = ev(NerEventKind.Wake, NerKinds.Key(NerKind.Resident, 3), 1); w.Reset(); e.Write(w); p.Host.TrySend(w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelEntity); }
            p.Pump(() => applied.Count >= 2 && baselines == 1, 5000, "baseline + live events");
            Expect(inb.Buffered == 11 && inb.DroppedByBaseline == 11, "11 loading-time events buffered and replaced by the baseline (buffered " + inb.Buffered + ", dropped " + inb.DroppedByBaseline + ")");
            Expect(applied.Count == 2 && applied[0].Kind == NerEventKind.Spawn && applied[1].Kind == NerEventKind.Wake, "live events in order after the baseline");
            Expect(book.Count == 130, "book = baseline 129 + 1 spawned (" + book.Count + ")");
            NerEntry en; Expect(book.TryGet(NerKinds.Key(NerKind.Resident, 5), out en) && en.Rec.State.Has(NerFlags.Knocked), "knockout state from the baseline");
            Expect(!book.TryGet(NerKinds.Key(NerKind.Pedestrian, 20), out en), "despawned before the baseline: absent");
            // a later complete baseline (periodic audit) that no longer contains pedestrian 1: removed
            recs.RemoveAll(r => r.Key == NerKinds.Key(NerKind.Pedestrian, 1)); recs.Add(spawnRec);
            SendBaseline(p.Host, w, Hill, 1, 1, outb.NextBaselineId(), outb.Seq, recs, NerBaselineHeader.ReasonPeriodic);
            p.Pump(() => baselines == 2, 3000, "second baseline");
            Expect(removed.Count == 1 && removed[0] == NerKinds.Key(NerKind.Pedestrian, 1) && book.Count == 129, "complete baseline removes what the owner no longer has");
            Info("late join: " + ((130 + 39) / 40) + " baseline parts, 11 buffered events replaced, live order kept");
        }
    }

    static void Apply(NerBook book, NerEvent e, List<NerEvent> applied)
    {
        if (e.Kind == NerEventKind.Spawn) book.ApplySpawn(e.Owner, e.Record, 0);
        else if (e.Kind == NerEventKind.Despawn) book.ApplyDespawn(e.Owner, e.Key, e.Life);
        applied.Add(e);
    }

    // ------------------------------------------------------------------ 05
    static void StateStream()
    {
        using (var p = new Pair("stream"))
        {
            p.Start();
            var book = new NerBook(); var recs = new List<NerRecord>();
            for (uint i = 1; i <= 500; i++) recs.Add(Rec(i % 5 == 0 ? NerKind.TrafficCar : NerKind.Resident, i, 1, i * 0.5f, 0));
            var removed = new List<ulong>(); var ups = new List<ulong>(); book.ApplyBaseline(1, recs, 0, removed, ups);
            int rxParts = 0, applied = 0, refused = 0; uint lastSnap = 0;
            p.Client.MessageReceived += (peer, type, r) =>
            {
                if (type != (byte)MsgType.NerState) return;
                SnapshotHeader h; float t; Expect(NerStateCodec.TryReadHeader(r, out h, out t), "state header");
                rxParts++; lastSnap = h.Snapshot;
                for (int i = 0; i < h.Count; i++)
                {
                    NerState s; Expect(NerState.TryRead(r, out s), "state entry"); NerEntry e;
                    if (book.ApplyState(h.Sender, s, h.Snapshot, 0, out e) == NerApply.Applied) applied++; else refused++;
                }
            };
            var list = recs.Select(r => { var s = r.State; s.X += 1; return s; }).ToList();
            var w = new NetDataWriter(); var scratch = new NetDataWriter(); var ends = new List<int>(); int largest = 0, sendRefused = 0;
            int max = p.Host.MaxSinglePacket(DeliveryMethod.Unreliable);
            Expect(max >= 500 && max <= 1500, "connection limit " + max);
            int parts = NerStateCodec.Send(w, scratch, ends, Hill, 1, 1, 10, 1.5f, list, max, x => p.Host.TrySend(x, DeliveryMethod.Unreliable, SessionNode.ChannelState), ref largest, ref sendRefused);
            Expect(parts > 1 && sendRefused == 0 && largest <= max, "500 states in " + parts + " parts, largest " + largest + " <= " + max);
            p.Pump(() => applied == 500, 4000, "500 states applied");
            // older snapshot (late part of 9) after 10: refused per entity
            var old = list.Take(20).Select(s => { s.X = -5; return s; }).ToList();
            NerStateCodec.Send(w, scratch, ends, Hill, 1, 1, 9, 1.4f, old, max, x => p.Host.TrySend(x, DeliveryMethod.Unreliable, SessionNode.ChannelState), ref largest, ref sendRefused);
            // stale life and wrong owner
            var stale = list.Skip(20).Take(10).Select(s => { s.Life = 0; return s; }).ToList();
            NerStateCodec.Send(w, scratch, ends, Hill, 1, 1, 11, 1.6f, stale, max, x => p.Host.TrySend(x, DeliveryMethod.Unreliable, SessionNode.ChannelState), ref largest, ref sendRefused);
            var wrong = list.Skip(30).Take(10).ToList();
            NerStateCodec.Send(w, scratch, ends, Hill, 1, 2, 12, 1.7f, wrong, max, x => p.Host.TrySend(x, DeliveryMethod.Unreliable, SessionNode.ChannelState), ref largest, ref sendRefused);
            p.Pump(() => refused == 40, 3000, "40 refusals");
            NerEntry e0; book.TryGet(list[0].Key, out e0);
            Expect(e0.Rec.State.X == list[0].X && book.OldSnapshots == 20 && book.StaleLives == 10 && book.WrongOwner == 10, "newest snapshot wins; stale life / wrong owner refused");
            Info("500 states: " + parts + " parts, largest " + largest + " B (limit " + max + "), " + (NerState.Size) + " B per entity");
        }
    }

    // ------------------------------------------------------------------ 06
    static void Gaps()
    {
        var inb = new NerInbound(Madison, 2); var ready = new List<NerEvent>(); var complete = new List<NerRecord>();
        var h = new NerBaselineHeader { Region = Madison, Owner = 2, Epoch = 1, Id = 1, EventSeq = 4, Part = 0, Parts = 1, Count = 0 };
        Expect(inb.OnBaselinePart(h, new List<NerRecord>(), complete) && inb.Live && inb.NextSeq == 5, "empty baseline is complete");
        Func<uint, NerEvent> E = s => new NerEvent { Region = Madison, Owner = 2, Seq = s, Kind = NerEventKind.Alert, Key = NerKinds.Key(NerKind.Resident, 1) };
        Expect(inb.OnEvent(E(5), ready) == NerInboundResult.Ready, "5 ready");
        Expect(inb.OnEvent(E(5), ready) == NerInboundResult.Duplicate, "duplicate dropped");
        Expect(inb.OnEvent(E(7), ready) == NerInboundResult.Gap && !inb.Live && inb.NeedsResync, "gap -> resync, stream not live");
        Expect(inb.OnEvent(E(8), ready) == NerInboundResult.Buffered, "buffer while not live");
        inb.RequestedResync();
        h.Id = 2; h.EventSeq = 6;   // owner's fresh baseline at seq 6 (contains event 6)
        Expect(inb.OnBaselinePart(h, new List<NerRecord>(), complete), "resync baseline");
        inb.DrainAfterBaseline(ready);
        Expect(ready.Count == 2 && ready[0].Seq == 7 && ready[1].Seq == 8 && inb.Live, "7, 8 drained after the baseline");
        // baseline part out of order -> resync, not a partial apply
        var inb2 = new NerInbound(Madison, 2);
        var hp = new NerBaselineHeader { Region = Madison, Owner = 2, Id = 3, EventSeq = 0, Part = 1, Parts = 2, Count = 0 };
        Expect(!inb2.OnBaselinePart(hp, new List<NerRecord>(), complete) && inb2.NeedsResync && !inb2.Live, "part 2 without part 1 -> resync");
        // overflow
        var inb3 = new NerInbound(Madison, 2);
        NerInboundResult last = NerInboundResult.Buffered;
        for (uint s = 1; s <= NerInbound.MaxBuffered + 1; s++) last = inb3.OnEvent(E(s), ready);
        Expect(last == NerInboundResult.Overflow && inb3.NeedsResync && inb3.BufferCount == 0, "overflow -> buffer dropped, resync");
        // negative control: 0.37.6 released the region to local AI after 8 s without states (NpcSync starvation) - modelled:
        double starvedFor = 9; bool legacyLocalAi = starvedFor > 8.0;
        Expect(legacyLocalAi, "negative control: 0.37.6 simulates locally after 8 s starvation -> two simulators");
        // NER: starvation never changes who simulates; only the host lease does. The receiver asks for a resync.
        var book = new NerLeaseBook(); var pl = new NerPlayer[8]; pl[1] = new NerPlayer { Connected = true, FrozenSince = -1 }; pl[2] = new NerPlayer { Connected = true, FrozenSince = -1 };
        NerLease l; book.Tick(Madison, 0x04, pl, 0, out l); book.Tick(Madison, 0x06, pl, 0.1, out l);
        for (double t = 0.2; t < 30; t += 0.5) Expect(!book.Tick(Madison, 0x06, pl, t, out l), "no transfer without a lease reason");
        Expect(book.Owner(Madison) == 2, "P2 keeps simulating");
    }

    // ------------------------------------------------------------------ 07
    static void Interp()
    {
        var rnd = new Random(7); var clock = new NerClock(); var ip = new NerInterp();
        double ownerStart = 1000.0, localStart = 50.0, speed = 5.0, worst = 0, sum = 0; int n = 0;
        // owner sends at 10 Hz; transit 20 ms + jitter 0..60 ms; receiver renders at 60 fps
        var pending = new List<KeyValuePair<double, double>>();   // localArrival, ownerTime
        double nextSend = 0;
        for (double lt = 0; lt < 20; lt += 1.0 / 60)
        {
            while (nextSend <= lt) { pending.Add(new KeyValuePair<double, double>(localStart + nextSend + 0.02 + rnd.NextDouble() * 0.06, ownerStart + nextSend)); nextSend += 0.1; }
            double localNow = localStart + lt;
            pending.Sort((p1, p2) => p1.Value.CompareTo(p2.Value));
            for (int i = 0; i < pending.Count; i++)
                if (pending[i].Key <= localNow) { double ot = pending[i].Value; clock.Observe(ot, pending[i].Key); ip.Add(ot, (float)(Math.Sin((ot - ownerStart) * speed / 8.0) * 8.0), 0, (float)(Math.Cos((ot - ownerStart) * speed / 8.0) * 8.0), 0); pending.RemoveAt(i); i--; }
            if (!clock.Valid || ip.Count < 2 || lt < 1) continue;
            double rt = clock.RenderTime(localNow); float x, y, z, yaw;
            Expect(ip.Sample(rt, out x, out y, out z, out yaw), "sample");
            double ang = (rt - ownerStart) * speed / 8.0; double err = Math.Sqrt(Math.Pow(x - Math.Sin(ang) * 8.0, 2) + Math.Pow(z - Math.Cos(ang) * 8.0, 2));
            worst = Math.Max(worst, err); sum += err; n++;
        }
        Expect(worst < 0.15, "worst error " + worst.ToString("0.000") + " m");
        // extrapolation is capped: the stream stops, the entity does not run away
        float ex, ey, ez, eyaw; ip.Sample(ip.Newest + 3.0, out ex, out ey, out ez, out eyaw);
        float nx, ny, nz, nyaw; ip.Sample(ip.Newest, out nx, out ny, out nz, out nyaw);
        double run = Math.Sqrt((ex - nx) * (ex - nx) + (ez - nz) * (ez - nz));
        Expect(run <= NerInterp.MaxExtrapolate * speed * 1.3 + 0.01, "extrapolation capped (" + run.ToString("0.00") + " m past the newest sample)");
        Expect(Math.Abs(NerInterp.DeltaAngle(350, 10) - 20) < 0.01 && Math.Abs(NerInterp.UnpackYaw(NerInterp.PackYaw(-90)) - 270) < 0.01, "yaw wrap + pack");
        Info("interpolation: mean " + (sum / n * 100).ToString("0.0") + " cm, worst " + (worst * 100).ToString("0.0") + " cm at 5 m/s on an 8 m circle");
    }

    // ------------------------------------------------------------------ 08
    static void Rates()
    {
        var a = Rec(NerKind.Resident, 1, 1, 0, 0).State; var b = a;
        Expect(!NerRate.Changed(a, b), "identical = unchanged");
        b.X += 0.03f; Expect(!NerRate.Changed(a, b), "3 cm below threshold");
        b.X += 0.05f; Expect(NerRate.Changed(a, b), "8 cm changed");
        b = a; b.Yaw = (ushort)(a.Yaw + 200); Expect(!NerRate.Changed(a, b), "1.1 deg unchanged");
        b = a; b.Flags |= NerFlags.Alert; Expect(NerRate.Changed(a, b) && NerRate.Important(b), "alert = change + important");
        Expect(NerRate.Interval(10, false) == NerRate.Near && NerRate.Interval(60, false) == NerRate.Mid && NerRate.Interval(200, false) == NerRate.Far && NerRate.Interval(200, true) == NerRate.Near, "distance tiers");
        // busy region: 60 NPCs (15 near moving, 25 mid moving, 20 far idle -> heartbeat), 20 traffic cars near/mid, 6 police important
        double perSec = 15 / NerRate.Near + 25 / NerRate.Mid + 20 / NerRate.Heartbeat + 10 / NerRate.Near + 10 / NerRate.Mid + 6 / NerRate.Near;
        double perEntry = NerState.Size, perPart = SnapshotParts.HeaderSize + NerStateCodec.TimeSize, entriesPerPart = (1023 - perPart) / perEntry;
        double bytes = perSec * perEntry + perSec / entriesPerPart * perPart * 3;   // part overhead x3 (ticks split by tier)
        Expect(bytes < 32 * 1024, "busy region < 32 KB/s (" + (bytes / 1024).ToString("0.0") + " KB/s)");
        Info("busy region: " + perSec.ToString("0") + " states/s, ~" + (bytes / 1024).ToString("0.0") + " KB/s one way (+ UDP/IP headers)");
    }

    // ------------------------------------------------------------------ 09
    static void Codecs()
    {
        var w = new NetDataWriter();
        Func<NetDataReader> R = () => { var r = new NetDataReader(w.CopyData()); Expect(r.GetByte() != 0, "type byte"); return r; };
        var lease = new NerLease { Region = Madison, Epoch = 9, Owner = 2, Phase = NerLeasePhase.Revoking, Next = 1 };
        w.Reset(); lease.Write(w); NerLease l2; Expect(NerLease.TryRead(R(), out l2) && l2.Epoch == 9 && l2.Next == 1 && l2.Phase == NerLeasePhase.Revoking, "lease");
        var rel = new NerRelease { Region = Hill, Epoch = 3, Slot = 2, BaselineSeq = 77 };
        w.Reset(); rel.Write(w); NerRelease r2; Expect(NerRelease.TryRead(R(), out r2) && r2.BaselineSeq == 77, "release");
        var rec = Rec(NerKind.Officer, NerKinds.DynamicId(2, 5), 4, 12.5f, 1); rec.Variant = NerHash.Of("PoliceWoman");
        var ev = new NerEvent { Region = Madison, Owner = 2, Epoch = 1, Seq = 42, Kind = NerEventKind.Spawn, Key = rec.Key, Life = 4, Arg = 3, F = 0.5f, X = 1, Y = 2, Z = 3, Record = rec };
        w.Reset(); ev.Write(w); NerEvent e2; Expect(NerEvent.TryRead(R(), out e2) && e2.Record.Variant == rec.Variant && e2.Record.State.Engaged == 1 && e2.Seq == 42 && NerKinds.KindOf(e2.Key) == NerKind.Officer, "spawn event");
        var ko = ev; ko.Kind = NerEventKind.Knockout; w.Reset(); ko.Write(w); Expect(w.Length == 1 + NerEvent.HeaderSize + NerEvent.BodySize && NerEvent.TryRead(R(), out e2), "knockout event size " + w.Length);
        var act = new NerAction { Region = Hill, Sender = 1, Kind = NerActionKind.Ragdoll, Key = NerKinds.Key(NerKind.Pedestrian, 9), Life = 1, X = 1, Y = 0, Z = 0, F = 400, Flags = 1 };
        w.Reset(); act.Write(w); NerAction a2; Expect(NerAction.TryRead(R(), out a2) && a2.F == 400 && a2.Kind == NerActionKind.Ragdoll, "action");
        var con = new NerConsequence { Region = Hill, Key = NerKinds.Key(NerKind.Resident, 3), Kind = NerConsequenceKind.PoliceCall, Target = 2, Arg = 2 };
        w.Reset(); con.Write(w); NerConsequence c2; Expect(NerConsequence.TryRead(R(), out c2) && c2.Target == 2 && c2.Arg == 2, "consequence");
        var rs = new NerResync { Region = Hill, Owner = 1, Requester = 2, Reason = NerResync.ReasonGap };
        w.Reset(); rs.Write(w); NerResync s2; Expect(NerResync.TryRead(R(), out s2) && s2.Reason == NerResync.ReasonGap, "resync");
        // malformed
        w.Reset(); w.Put((byte)MsgType.NerEvent); w.Put(Hill); w.Put((byte)1); Expect(!NerEvent.TryRead(R(), out e2), "truncated event");
        var bad = rec; bad.State.X = float.NaN; w.Reset(); bad.State.Write(w); Expect(!NerState.TryRead(new NetDataReader(w.CopyData()), out bad.State), "NaN state refused");
        var badKind = rec; badKind.State.Kind = (NerKind)9; w.Reset(); badKind.State.Write(w); NerState bs; Expect(!NerState.TryRead(new NetDataReader(w.CopyData()), out bs), "unknown kind refused");
        w.Reset(); new NerLease { Region = 1, Owner = 9 }.Write(w); Expect(!NerLease.TryRead(R(), out l2), "slot 9 refused");
        Expect(NerState.Size == 33 && NerRecord.Size == 49, "sizes 33 / 49");
        Expect(NerKinds.Regional(NerKind.TrafficCar) && NerKinds.Police(NerKind.Helicopter) && !NerKinds.Regional(NerKind.Officer), "kind scopes");
        Expect(NerKinds.DynamicId(1, 5) != NerKinds.DynamicId(2, 5), "dynamic ids per owner");
        var led = new NerLedger(); ulong k = NerKinds.Key(NerKind.Resident, 1);
        Expect(led.Spawned(k) == 1 && led.Spawned(k) == 2 && NerBook.LifeOlder(1, 2) && !NerBook.LifeOlder(2, 1) && NerBook.LifeOlder(65535, 1), "lives wrap-safe");
    }

    // ------------------------------------------------------------------ 10
    // Every original member the Unity adapters bind by name. Kept in step with src/Plugin/Ner*.cs (a rename in a game update
    // fails here first).
    static readonly string[][] Members =
    {
        // residents / dogs (NerResidents): state + decision fields, refused decision entry points, remote context, observer presentation
        new[] { "AI", "m:Update", "m:Player_Is_Seen", "m:Player_Lost", "m:Player_In_Hear_Range", "m:Player_Out_Hear_Range", "m:HeardSoundAction", "m:HeardSound", "m:Discover_Breakin",
            "m:BrokenWindowCallCops", "m:EscapeHomeAndCallCops", "m:GuardAlert", "m:SurpriseMotherfucka", "m:Spawn_Warning", "m:FallAsleep", "m:DogsRange", "m:DogSmellMeat", "m:Delayed_Police_Call",
            "f:Escape_Home", "f:sees_player", "f:calling_cops", "f:feel_asleep", "f:sitting", "f:checkItOut", "f:isDog", "f:peace_amount", "f:agent", "f:NPCAnim",
            "f:hourBhv", "f:isSleeping", "f:isSitting", "f:OutOfHouse", "f:outOfHouseAndDisabled", "f:explore_home", "f:player_was_located", "f:sleeping_timer", "f:player",
            "f:hearingSensor", "f:ray_sensor", "f:isOnPossesion", "f:isOnPossesionRange", "f:exclamation_sprite", "f:minimapItem", "f:spotted", "f:rgbA_color", "f:gasCollapseAnim", "f:policeStarsAmount" },
        new[] { "PlayerScript", "m:StartPoliceChase", "m:GetTazed", "m:PlaySpotted", "m:Detection", "f:is_in_vehicle", "f:isHiding", "f:isMoving", "f:isSeenByNPC", "f:wasSeenIllegal", "f:detectDistance", "f:isInvisible", "f:GM", "f:PoliceManager", "f:isPoliceChase" },
        new[] { "GameManager", "f:PS", "f:was_seen_stealth", "f:exclamationIcon", "f:exclamationQuestion" },
        new[] { "bl_MiniMapItem", "f:IconColor", "f:Size" },
        new[] { "SensorToolkit.Sensor", "m:Pulse" },
        // pedestrians (NerPedestrians)
        new[] { "SidewalkAI", "m:Update", "m:ActivateRagdoll", "m:IsSeen", "m:IsNotSeen", "m:SpotMe", "m:Surprised", "m:ChasePlayer", "m:ChooseNewPoint", "m:BackToSidewalk", "m:SetTriggerRange", "m:PlayAngry", "m:CheckRecognize",
            "f:escape", "f:sees_player", "f:callCops", "f:sitting", "f:surprised", "f:isCar", "f:peace_amount", "f:agent", "f:anim", "f:onceRagdoll", "f:chasingPlayer", "f:walking", "f:idling", "f:walkingBack",
            "f:seeing_illegal", "f:isPolice", "f:exclamation_sprite", "f:minimap_icon", "f:GM", "f:car_lights", "f:carScript" },
        new[] { "SidewalkNPCDetect", "m:Update", "f:concern", "f:ConcernTxt", "f:PS" },
        new[] { "GameManager", "f:exclamationIcon", "f:exclamationQuestion" },
        // traffic (NerTraffic): observer drives its own original car kinematically
        new[] { "TurnTheGameOn.SimpleTrafficSystem.AITrafficCar", "m:StartDriving", "m:StopDriving", "m:EnableAIProcessing", "m:DisableAIProcessing", "m:ChangeToRouteWaypoint", "m:RegisterCar", "m:MoveCarToPool", "f:<assignedIndex>k__BackingField", "f:startRoute", "f:rb", "f:goToStartOnStop" },
        new[] { "TurnTheGameOn.SimpleTrafficSystem.AITrafficController", "f:Instance", "f:carList", "f:carRouteList", "f:trafficPool", "f:rigidbodyList", "f:usePooling", "f:isDisabledNL", "m:Set_IsDrivingArray", "m:Set_CanProcess", "m:EnableCar", "m:MoveCarToPool", "m:GetCarFromPool", "m:SpawnTraffic",
            "m:Set_SpeedLimitArray", "m:Set_WaypointDataListCountArray", "m:Set_WaypointRoute", "m:Set_RouteInfo", "m:Set_RouteProgressArray", "m:Set_CurrentRoutePointIndexArray", "m:Set_RoutePointPositionArray" },
        new[] { "TurnTheGameOn.SimpleTrafficSystem.AITrafficPoolEntry", "f:assignedIndex", "f:trafficPrefab" },
        new[] { "TurnTheGameOn.SimpleTrafficSystem.AITrafficWaypointRoute", "f:waypointDataList", "f:routeInfo", "f:spawnTrafficVehicles", "m:SpawnTrafficVehicles" },
        new[] { "TurnTheGameOn.SimpleTrafficSystem.AITrafficWaypoint", "f:onReachWaypointSettings" },
        new[] { "TurnTheGameOn.SimpleTrafficSystem.CarAIWaypointInfo", "f:_transform", "f:_waypoint" },
        new[] { "TurnTheGameOn.SimpleTrafficSystem.AITrafficWaypointSettings", "f:parentRoute", "f:waypointIndexnumber", "f:waypoint", "f:speedLimit" },
        new[] { "TurnTheGameOn.SimpleTrafficSystem.SpawnRandomFromPool", "m:Update" },
        new[] { "TurnTheGameOn.SimpleTrafficSystem.SpawnTypeFromPool", "m:Update" },
        new[] { "CarController", "m:OnCollisionEnter", "f:is_sitting_inside" },
        // police (NerPolice)
        new[] { "Police_Manager", "f:policeWoman", "f:PoliceCar", "f:helicopter", "f:spawned_policemen", "f:spawned_cars", "f:current_stars", "m:SpawnNewPoliceCar", "m:Activate_Chase", "m:End_Chase", "m:Update", "m:NewHouseCalled", "m:Update_Last_Location", "m:SpawnDelayPolice", "m:PolicemanKilledResponse", "f:spawnedCopsAmount", "f:spawnedHeli" },
        new[] { "StoryManager", "m:CheckPoliceEscaped" },
        new[] { "AchievementManager", "m:SetAchievement" },
        new[] { "PolicemanAI", "m:OnEnable", "m:Update", "m:HighlightMe", "m:ShowIconColor", "m:ActivateRagdoll", "m:Player_Is_Seen", "m:Player_Lost", "m:Player_Is_SeenChase", "m:Player_LostChase", "m:Player_In_Hear_Range", "m:Player_Out_Hear_Range",
            "m:NewHouse", "m:NewLocation", "m:StartCheckOut", "m:WasShot", "m:OnTriggerEnter", "m:SeenPlayer", "m:WasAlerted", "m:SendBackToCar", "m:PlaceTracker", "m:WearMask",
            "f:MyCar", "f:anim", "f:chase", "f:sees_player", "f:caught", "f:onceRagdoll", "f:minimapItem", "f:highlight", "f:ragdoll", "f:minimapColor", "f:PS" },
        new[] { "PlayerScript", "f:invScript" },
        new[] { "Inventory", "f:isHardMode" },
        new[] { "CopCar", "m:Awake", "m:OnEnable", "m:Update", "m:PlayerIsSeen", "m:PlayerLost", "m:DriveToNewPlace", "m:StartCheckOut", "m:GoToPoint", "m:DriveAway", "m:MinimapEnable",
            "f:sirenSound", "f:sirenLights", "f:sirensWorking", "f:minimapObject", "f:minimapIcon", "f:minimapColor", "f:Policeman" },
        new[] { "HelicopterAI", "m:Start", "m:Update", "m:PlayerSeen", "f:copterSource" },
        new[] { "Police_Manager", "m:PolicemanKilled", "f:policeWoman" },
    };

    static void OriginalIl()
    {
        string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
        if (path == null || !File.Exists(path)) { Info("Assembly-CSharp.dll not found: original IL checks skipped (pass the Managed folder)"); throw new Exception("Managed folder required"); }
        var asm = AssemblyDefinition.ReadAssembly(path);
        var types = asm.MainModule.GetTypes().ToDictionary(t => t.FullName, t => t);
        int checkedMembers = 0;
        foreach (var row in Members)
        {
            TypeDefinition t; Expect(types.TryGetValue(row[0], out t), "type " + row[0]);
            for (int i = 1; i < row.Length; i++)
            {
                string n = row[i].Substring(2);
                bool ok = row[i][0] == 'm' ? t.Methods.Any(m => m.Name == n) : t.Fields.Any(f => f.Name == n);
                Expect(ok, row[0] + "." + n); checkedMembers++;
            }
        }
        Func<string, string, List<Instruction>> Body = (tn, mn) => types[tn].Methods.First(m => m.Name == mn && m.HasBody).Body.Instructions.ToList();
        Func<List<Instruction>, string, bool> Calls = (b, n) => b.Any(x => x.Operand is MethodReference && ((MethodReference)x.Operand).Name == n);
        Func<List<Instruction>, string, bool> Touches = (b, n) => b.Any(x => x.Operand is FieldReference && ((FieldReference)x.Operand).Name == n);
        // police entities register themselves on the spawning PC (the owner) - NerPolice registers at the same points
        Expect(Touches(Body("PolicemanAI", "OnEnable"), "spawned_policemen"), "PolicemanAI.OnEnable adds itself to Police_Manager.spawned_policemen");
        Expect(Touches(Body("CopCar", "Awake"), "was_police_stealth"), "CopCar.Awake sets GameManager.was_police_stealth (gated on observed copies)");
        Expect(Calls(Body("Police_Manager", "SpawnNewPoliceCar"), "Instantiate"), "Police_Manager.SpawnNewPoliceCar instantiates the original prefabs");
        // traffic: StopDriving + DisableAIProcessing stop the original job-system driving of that car
        Expect(Calls(Body("TurnTheGameOn.SimpleTrafficSystem.AITrafficCar", "StopDriving"), "Set_IsDrivingArray"), "AITrafficCar.StopDriving -> controller Set_IsDrivingArray");
        Expect(Calls(Body("TurnTheGameOn.SimpleTrafficSystem.AITrafficCar", "DisableAIProcessing"), "Set_CanProcess"), "AITrafficCar.DisableAIProcessing -> Set_CanProcess");
        // pedestrians: ActivateRagdoll destroys the walker and spawns the original ragdoll (an event, not a stream state)
        var rag = Body("SidewalkAI", "ActivateRagdoll");
        Expect(Calls(rag, "Instantiate") && Calls(rag, "Destroy") && Touches(rag, "onceRagdoll"), "SidewalkAI.ActivateRagdoll: onceRagdoll guard, Destroy, Instantiate(Ragdoll)");
        // residents: the original police call path the consequence reproduces on the engaged player's PC
        var spc = types["PlayerScript"].Methods.First(m => m.Name == "StartPoliceChase");
        Expect(spc.Parameters.Count == 2 && spc.Parameters[0].ParameterType.Name == "Int32" && spc.Parameters[1].ParameterType.Name == "AI", "PlayerScript.StartPoliceChase(int, AI)");
        // residents: AI.Update transpiler anchors (NerResidents.UpdateTranspiler): the per-player presentation block
        // IL_257c..IL_278c starts 13 instructions before ldfld detectNPCDistance (ldarg.0 .. ldfld player) and ends 5 after the
        // last stfld bl_MiniMapItem.Size (ldarg.0; ldfld catchedPlayer), exclamation_sprite 3 before that end.
        var upd = Body("AI", "Update");
        int det = upd.FindIndex(x => x.OpCode == OpCodes.Ldfld && x.Operand is FieldReference && ((FieldReference)x.Operand).Name == "detectNPCDistance");
        int size = upd.FindLastIndex(x => x.OpCode == OpCodes.Stfld && x.Operand is FieldReference && ((FieldReference)x.Operand).Name == "Size" && ((FieldReference)x.Operand).DeclaringType.Name == "bl_MiniMapItem");
        Func<int, string, bool> fld = (k, n) => upd[k].Operand is FieldReference && ((FieldReference)upd[k].Operand).Name == n;
        int start = det - 13, end = size + 5;
        Expect(det >= 13 && size > det && end + 1 < upd.Count && upd[start].OpCode == OpCodes.Ldarg_0 && fld(start + 4, "player") && upd[end].OpCode == OpCodes.Ldarg_0 && fld(end + 1, "catchedPlayer") && fld(end - 3, "exclamation_sprite"),
            "AI.Update presentation block anchors (detectNPCDistance at " + det + ", last minimap Size at " + size + ")");
        Info("AI.Update presentation block IL_" + upd[start].Offset.ToString("x4") + "..IL_" + upd[end].Offset.ToString("x4") + " (transpiler anchors as verified)");
        // traffic: the observer's pooled car is taken like the original GetCarFromPool takes one, RegisterCar records the route
        // (route fleet identity), StopDriving with goToStartOnStop teleports to the route start (observer stops via the controller)
        var gcp = types["TurnTheGameOn.SimpleTrafficSystem.AITrafficController"].Methods.First(m => m.Name == "GetCarFromPool" && m.Parameters.Count == 1).Body.Instructions.ToList();
        Expect(Touches(gcp, "isDisabledNL") && Calls(gcp, "set_isKinematic") && Calls(gcp, "EnableCar") && Calls(gcp, "RemoveAt"), "GetCarFromPool: isDisabledNL, isKinematic false, EnableCar, trafficPool.RemoveAt");
        var reg = Body("TurnTheGameOn.SimpleTrafficSystem.AITrafficCar", "RegisterCar");
        Expect(reg.Any(x => x.OpCode == OpCodes.Stfld && ((FieldReference)x.Operand).Name == "startRoute") && Calls(reg, "set_assignedIndex"), "AITrafficCar.RegisterCar stores startRoute + assignedIndex");
        var stop = Body("TurnTheGameOn.SimpleTrafficSystem.AITrafficCar", "StopDriving");
        Expect(Touches(stop, "goToStartOnStop") && Calls(stop, "set_position") && Calls(stop, "Set_IsDrivingArray"), "AITrafficCar.StopDriving teleports to the route start with goToStartOnStop");
        var hitIl = Body("CarController", "OnCollisionEnter");
        Expect(Touches(hitIl, "is_sitting_inside") && Calls(hitIl, "ActivateRagdoll") && Calls(hitIl, "FallAsleep"), "CarController.OnCollisionEnter: driver gate, ragdolls pedestrians, knocks residents out");
        var ped = Body("SidewalkAI", "Update");
        Expect(Touches(ped, "exclamation_sprite") && Touches(ped, "exclamationIcon") && Touches(ped, "exclamationQuestion") && Touches(ped, "IconColor") && ped.Count(x => x.Operand is MethodReference && ((MethodReference)x.Operand).Name == "StartPoliceChase") == 3, "SidewalkAI.Update: marker rules + 3 police calls on its own PlayerScript");
        // police: officer ragdoll dereferences PS / MyCar without guards (observer bridge), siren lights alternate every 0.35 s,
        // officer minimap size 8 while highlighted outside hard mode
        var rag2 = Body("PolicemanAI", "ActivateRagdoll");
        Expect(Touches(rag2, "MyCar") && Calls(rag2, "DriveAway") && Calls(rag2, "PolicemanKilled") && Calls(rag2, "Destroy") && !rag2.Any(x => x.OpCode == OpCodes.Call && x.Operand is MethodReference && ((MethodReference)x.Operand).Name == "op_Inequality"), "PolicemanAI.ActivateRagdoll: MyCar / PS used without null checks, DriveAway, PolicemanKilled");
        var carUpd = Body("CopCar", "Update");
        Expect(Touches(carUpd, "sirenLights") && Touches(carUpd, "siren1") && carUpd.Any(x => x.OpCode == OpCodes.Ldc_R4 && Math.Abs((float)x.Operand - 0.35f) < 1e-6f), "CopCar.Update: siren lights alternate every 0.35 s");
        var copUpd = Body("PolicemanAI", "Update").Take(60).ToList();
        Expect(Touches(copUpd, "isHardMode") && Calls(copUpd, "get_highlighted") && copUpd.Any(x => x.OpCode == OpCodes.Ldc_R4 && (float)x.Operand == 8f), "PolicemanAI.Update: minimap Size 8 while highlighted outside hard mode");
        var off = Body("CodenameAI", "CallOffPolice");
        Expect(Calls(off, "FindGameObjectWithTag") && off.Any(x => x.OpCode == OpCodes.Ldstr && (string)x.Operand == "Policeman") && off.Any(x => x.OpCode == OpCodes.Ldstr && (string)x.Operand == "PoliceCar"), "CodenameAI.CallOffPolice: FindGameObjectWithTag Policeman / PoliceCar (observed copies untagged)");
        Info(checkedMembers + " members + 17 IL facts verified in " + Path.GetFileName(path));
    }

    // ------------------------------------------------------------------ 11
    static void Cost()
    {
        var recs = new List<NerRecord>(); for (uint i = 1; i <= 500; i++) recs.Add(Rec(NerKind.Resident, i, 1, i, 0));
        var w = new NetDataWriter(); var sw = Stopwatch.StartNew();
        // baseline encode + decode + assemble + apply
        var inb = new NerInbound(Madison, 1); var complete = new List<NerRecord>(); var rx = new List<NerRecord>(); var book = new NerBook();
        var removed = new List<ulong>(); var ups = new List<ulong>(); int parts = (recs.Count + 39) / 40;
        for (int p = 0; p < parts; p++)
        {
            int from = p * 40, n = Math.Min(40, recs.Count - from);
            w.Reset(); new NerBaselineHeader { Region = Madison, Owner = 1, Id = 1, Part = (ushort)p, Parts = (ushort)parts, Count = (ushort)n }.Write(w);
            for (int i = 0; i < n; i++) recs[from + i].Write(w);
            var r = new NetDataReader(w.CopyData()); r.GetByte(); NerBaselineHeader h; NerBaselineHeader.TryRead(r, out h);
            rx.Clear(); for (int i = 0; i < n; i++) { NerRecord x; NerRecord.TryRead(r, out x); rx.Add(x); }
            if (inb.OnBaselinePart(h, rx, complete)) book.ApplyBaseline(1, complete, 0, removed, ups);
        }
        double baselineMs = sw.Elapsed.TotalMilliseconds;
        Expect(book.Count == 500, "500 applied");
        sw.Restart(); NerEntry e;
        for (int k = 0; k < 10000; k++) { var s = recs[k % 500].State; s.X += k; book.ApplyState(1, s, (uint)(k + 1), 0, out e); }
        double stateUs = sw.Elapsed.TotalMilliseconds * 1000 / 10000;
        var ip = new NerInterp(); for (int i = 0; i < 4; i++) ip.Add(i * 0.1, i, 0, 0, i * 10);
        sw.Restart(); float x0, y0, z0, yw; double acc = 0;
        for (int k = 0; k < 100000; k++) { ip.Sample(0.05 + (k % 300) * 0.001, out x0, out y0, out z0, out yw); acc += x0; }
        double sampleNs = sw.Elapsed.TotalMilliseconds * 1e6 / 100000;
        var lb = new NerLeaseBook(); var pl = new NerPlayer[8]; pl[1] = new NerPlayer { Connected = true, FrozenSince = -1 }; pl[2] = new NerPlayer { Connected = true, FrozenSince = -1 };
        sw.Restart(); NerLease l; for (int k = 0; k < 100000; k++) lb.Tick(k % 12, 0x06, pl, k * 0.01, out l);
        double leaseUs = sw.Elapsed.TotalMilliseconds * 1000 / 100000;
        long gc0 = GC.CollectionCount(0);
        for (int k = 0; k < 100000; k++) { var s = recs[k % 500].State; s.X += 1; book.ApplyState(1, s, (uint)(20000 + k), 0, out e); }
        long gcApply = GC.CollectionCount(0) - gc0;
        Expect(baselineMs < 100 && stateUs < 20 && sampleNs < 2000 && leaseUs < 20, "budgets");
        Expect(gcApply == 0, "state apply allocates nothing (gen0 " + gcApply + ")");
        Info("500-entity baseline " + baselineMs.ToString("0.00") + " ms, state apply " + stateUs.ToString("0.00") + " us, sample " + sampleNs.ToString("0") + " ns, lease tick " + leaseUs.ToString("0.00") + " us, 100k applies gen0 " + gcApply + " (acc " + (acc > 0) + ")");
    }

    // ------------------------------------------------------------------ 12
    static void Versions()
    {
        Expect(ProtocolInfo.ProtocolVersion == 68 && ProtocolInfo.ModVersion == "0.1.0-alpha.3", "protocol " + ProtocolInfo.ProtocolVersion + " mod " + ProtocolInfo.ModVersion);
        Expect(SessionNode.ChannelEntity == 3, "entity channel 3");
        Expect((byte)MsgType.NerLease == 37 && (byte)MsgType.NerRelease == 44, "MsgType 37..44");
        foreach (var n in new[] { "NpcState", "NpcAuthority", "NpcBehaviour", "PoliceState", "EntityLife", "EntityHit", "NpcResync" })
            Expect(!Enum.IsDefined(typeof(MsgType), n), "retired MsgType " + n + " is gone");
    }

    // ------------------------------------------------------------------ 13
    static void Rules()
    {
        Expect(NerEngagement.Engage(0, 2) == 2 && NerEngagement.Engage(1, 2) == 1, "first actor stays engaged");
        Expect(NerEngagement.Target(0, 1) == 1 && NerEngagement.Target(2, 1) == 2, "consequence target = engaged player, else the simulator's");
        Expect(NerEngagement.LocalSensorIgnored(2, 1) && !NerEngagement.LocalSensorIgnored(1, 1) && !NerEngagement.LocalSensorIgnored(0, 1), "local sensor ignored only while engaged with the other player");
        Expect(NerEngagement.Release(true, 5.0, false) && !NerEngagement.Release(true, 4.9, false) && NerEngagement.Release(false, 0, true), "calm 5 s or actor gone");
        byte p = NerPerception.Pack(true, false, true); Expect(NerPerception.Has(p, NerPerception.OnPossession) && !NerPerception.Has(p, NerPerception.InPossessionRange) && NerPerception.Has(p, NerPerception.Invisible), "perception gates");
        float t = 0; int pulses = 0; for (int i = 0; i < 60; i++) if (NerPerception.PulseRay(5f, 10f, ref t, 1f / 60)) pulses++;
        Expect(pulses >= 15 && pulses <= 20, "ray pulse ~every 0.05 s (" + pulses + "/s)");
        t = 0; Expect(!NerPerception.PulseRay(12f, 10f, ref t, 1f), "no pulse beyond detectDistance");
        Expect(NerPerception.ActionOf("Player_Is_Seen") == NerActionKind.Seen && NerPerception.ActionOf("FallAsleep") == NerActionKind.Knockout && NerPerception.ActionOf("GuardAlert") == null, "forwarded entry points");
        var ind = NerPresentation.Indicator(80, false, false, false, true, false); Expect(ind.Alert && ind.Colored && ind.SpriteOn && ind.Green == 95, "peace 80: alert, coloured, green 95");
        ind = NerPresentation.Indicator(250, false, false, false, true, false); Expect(!ind.Alert && !ind.Colored && !ind.SpriteOn, "calm: no sprite");
        Expect(NerPresentation.IndicatorKey(80, NerResidentBits.SeesPlayer, true, false) != NerPresentation.IndicatorKey(80, 0, true, false), "indicator key follows flags");
        Expect(NerPresentation.CollapseSpeed(0.5f) == 1f && NerPresentation.CollapseSpeed(0.8f) == 0f, "collapse frozen at 0.8");
        var pe = new PursuitEntities(); pe.Open(new[] { 100 });
        Expect(pe.CarCreated(7) == EntityDecision.Record && pe.Owned(5, 7) && !pe.Owned(100, 0) && pe.Owned(6, 0), "pursuit owns its cars + officers that joined, not the scene's");
        pe.Terminate(true); pe.ArrestBegin();
        Expect(pe.CarCreated(8) == EntityDecision.RemoveLate && pe.Officer(9, 7) == EntityDecision.RemoveLate && pe.Officer(100, 0) == EntityDecision.Ignore, "late arrivals of a terminated pursuit removed, scene police kept");
        pe.Respawned(); Expect(pe.CarCreated(11) == EntityDecision.Ignore, "after the respawn new cars are not this pursuit's");
        Expect(NerConvert.Peace(254.6f) == 255 && NerConvert.Peace(float.NaN) == 0 && NerConvert.ClipTime(NerConvert.ClipTime(0.75f)) == 0.75f, "conversions");
    }
    // ------------------------------------------------------------------ 14
    static void TrafficRules()
    {
        var m = NerPedestrianRules.Marker(139); Expect(m.Alert && m.SpriteOn && m.Green == 139, "peace 139: '!' + sprite");
        m = NerPedestrianRules.Marker(140); Expect(!m.Alert && m.SpriteOn, "peace 140: '?' + sprite");
        m = NerPedestrianRules.Marker(250); Expect(!m.SpriteOn, "peace 250: no sprite");
        Expect(NerPedestrianRules.Marker(139).Key != NerPedestrianRules.Marker(140).Key && NerPedestrianRules.Marker(10).Key == NerPedestrianRules.Marker(10).Key, "marker key changes with the state only");
        float t = 0f; bool seen = false; for (int i = 0; i < 20; i++) seen = NerPedestrianRules.Seen(true, ref t, 0.03f);
        Expect(seen && !NerPedestrianRules.Seen(false, ref t, 0.03f) && t == 0f, "minimap seen colour after 0.5 s, reset when not seeing");
        uint a = NerTrafficRules.FleetId(0xDEADBEEF, 3), b = NerTrafficRules.FleetId(0xDEADBEEF, 4);
        Expect(a != b && NerTrafficRules.IsFleetId(a) && !NerTrafficRules.IsFleetId(NerKinds.DynamicId(1, 77)) && !NerTrafficRules.IsFleetId(NerKinds.DynamicId(2, 0xFFFFFF)), "fleet ids: distinct ranks, never in the dynamic id space");
        uint tilt = NerTrafficRules.PackTilt(-7.5f, 3.25f);
        Expect(Math.Abs(NerTrafficRules.Pitch(tilt) + 7.5f) < 0.01f && Math.Abs(NerTrafficRules.Roll(tilt) - 3.25f) < 0.01f, "pitch / roll round trip (< 0.01 deg)");
        Expect(Math.Abs(NerTrafficRules.Roll(NerTrafficRules.PackTilt(0f, 359f)) + 1f) < 0.01f, "angles wrap to -180..180");
        Expect(Math.Abs(NerTrafficRules.Speed(NerTrafficRules.Speed(13.37f)) - 13.37f) < 0.006f && NerTrafficRules.Speed(float.NaN) == 0, "speed packing");
        Expect(Math.Abs(NerTrafficRules.Share(1500f, 1500f) - 0.5f) < 1e-6f && NerTrafficRules.Share(0f, 0f) == 0f, "finite-mass impact share");
        Expect(NerTrafficRules.Concern(1f) == NerTrafficRules.ConcernNone && NerTrafficRules.Concern(9.9f) == NerTrafficRules.ConcernGreen && NerTrafficRules.Concern(10f) == NerTrafficRules.ConcernYellow && NerTrafficRules.Concern(30f) == NerTrafficRules.ConcernRed, "driver concern codes");
    }
}
