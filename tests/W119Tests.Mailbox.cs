// 0.1.9 C: mailbox microcameras. The original counters of the logged session (client 50, host 90 hours) are the negative control.
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W119Tests
{
    sealed class Keys : IKeyStore { public Dictionary<string, int> D = new Dictionary<string, int>(); public int Get(string k) { int v; return D.TryGetValue(k, out v) ? v : 0; } public void Set(string k, int v) { D[k] = v; } }

    static partial void RegisterMailbox()
    {
        Run("C.01 IL: the due hour is the local hour counter + 24, only mailbox / clock / save code uses that counter", MailIl);
        Run("C.02 the reported failure: a raw due hour of another counter is wrong in both directions, the published remaining hours are not", MailFrames);
        Run("C.03 both directions through the real WorldHost: place, wait, take by the other player, one camera, no second taker", MailBothWays);
        Run("C.04 24 hours lived by either player are enough for both; nobody waits longer than alone", MailMature);
        Run("C.05 late join, region change and reconnect restore the camera; a camera taken meanwhile disappears; stale own keys are cleaned", MailRestore);
        Run("C.06 refused: other region, other epoch, invalid residence, host hours unknown; malformed record", MailRefused);
        Run("C.07 source: reservation before the original methods, original retrieval only for the acting player, no camera state from pages", MailSource);
    }

    const int Region = 97; const uint Box = 0xB0C5;
    sealed class World
    {
        public WorldHost H = new WorldHost(7) { FallbackHours = 12f }; public Keys HostKeys = new Keys(), ClientKeys = new Keys(); public MailClient C; public ushort Epoch;
        public World(int hostHours, int clientHours, int p1, int p2)
        {
            H.InteractionCatalog = (k, n, h) => true; H.Mail = new MailHost(HostKeys); H.Mail.Discover(); H.Mail.Hours = hostHours;
            C = new MailClient(ClientKeys); C.Tick(clientHours); Regions(p1, p2, 1);
        }
        public void Regions(int p1, int p2, ushort epoch)
        {
            Epoch = epoch; _p1 = p1; _p2 = p2; H.SetPlayerRegion(1, p1, 0); H.SetPlayerRegion(2, p2, 0);
            byte members = (byte)((p1 == Region ? 2 : 0) | (p2 == Region ? 4 : 0));
            H.Reg.Commit(StateScope.Region, Region, ObjectStateRules.RegionKey, Record(epoch, members));
        }
        int _p1, _p2;
        public ProposalCode Do(byte who, InteractOp op, byte state, int number = 201, byte aux = 0, int epoch = -1)
        {
            string why; Why = null;
            var c = H.Interact(who, new InteractRequest { Ns = Region, Epoch = epoch < 0 ? Epoch : (ushort)epoch, Kind = ObjectKind.MailBox, Hash = Box, Op = op, State = state, Aux = aux, Due = number }, 1, out why); Why = why; return c;
        }
        public string Why;
        public void Sync() { H.CommitMail(); var e = H.Reg.Get(StateScope.Session, 0, MailRules.Key); var l = new List<MailEntry>(); Expect(e != null && MailRules.TryRead(e.Value, l), "record"); C.Apply(l); }
        public void Place(byte who) { Expect(Do(who, InteractOp.Reserve, 1) == ProposalCode.Accepted, "place reserve: " + Why); Expect(Do(who, InteractOp.Set, 1, 201, 24) == ProposalCode.Accepted, "place: " + Why); Sync(); }
        public void Take(byte who) { Expect(Do(who, InteractOp.Reserve, 0) == ProposalCode.Accepted, "take reserve: " + Why); Expect(Do(who, InteractOp.Set, 0) == ProposalCode.Accepted, "take: " + Why); Sync(); }
        public bool HostReady { get { int d = HostKeys.Get("Mailbox_201"); return d > 0 && H.Mail.Hours >= d; } }
    }
    static byte[] Record(ushort epoch, byte members) { return new RegionObjectRecord { Epoch = epoch, Active = true, Initialized = true, Members = members, InitBy = (byte)((members & 2) != 0 ? 1 : 2) }.ToBytes(); }

    static void MailIl()
    {
        var place = M("MailBox", "PlaceCamera"); Expect(Count(place, "totalHoursPassed") == 1 && place.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldc_I4_S && (sbyte)i.Operand == 24), "+ 24");
        var users = AllMethods().Where(m => Count(m, "totalHoursPassed") > 0).Select(m => m.DeclaringType.Name).Distinct().OrderBy(x => x).ToArray();
        Expect(users.Contains("MailBox") && users.Contains("DayNightTime") && users.Length <= 4, "users: " + string.Join(",", users));
        Expect(HasText(M("MailBox", "Start"), "Mailbox_") && Count(M("MailBox", "RetrieveCamera"), "AddItem") == 1 && Count(M("MailBox", "RetrieveCamera"), "DiscoverAllHabits") == 1, "key and retrieval");
    }
    static void MailFrames()
    {
        Expect(90 + 24 > 50 + 24 && 50 + 24 <= 90, "raw hours: the host's camera takes the client 64 hours, the client's camera is ready for the host at once");
        var w = new World(90, 50, Region, Region); w.Place(1);
        Expect(w.HostKeys.Get("Mailbox_201") == 114 && w.ClientKeys.Get("Mailbox_201") == 74, "own frames: " + w.HostKeys.Get("Mailbox_201") + " / " + w.ClientKeys.Get("Mailbox_201"));
    }
    static void MailBothWays()
    {
        foreach (byte who in new byte[] { 1, 2 })
        {
            byte other = (byte)(3 - who); var w = new World(90, 50, Region, Region);
            w.Place(who); Expect(!w.HostReady && w.C.Due(201) == 74, "not ready at once");
            Expect(w.Do(other, InteractOp.Reserve, 1) == ProposalCode.Busy, "no second camera in the same box");
            for (int h = 1; h <= 24; h++) { w.H.Mail.Hours = 90 + h; w.C.Tick(50 + h); w.Sync(); if (h < 24) Expect(!w.HostReady && 50 + h < w.C.Due(201), "hour " + h); }
            Expect(w.HostReady && 74 >= w.C.Due(201), "ready for both after 24 hours");
            Expect(w.Do(other, InteractOp.Reserve, 0) == ProposalCode.Accepted && w.Do(who, InteractOp.Reserve, 0) == ProposalCode.Busy, "one taker at a time");
            Expect(w.Do(who, InteractOp.Set, 0) == ProposalCode.NotAuthorized, "no result without the reservation");
            Expect(w.Do(other, InteractOp.Set, 0) == ProposalCode.Accepted && w.Do(other, InteractOp.Set, 0) != ProposalCode.Accepted, "taken once");
            w.Sync(); Expect(w.HostKeys.Get("Mailbox_201") == 0 && w.ClientKeys.Get("Mailbox_201") == 0 && w.C.Count == 0, "gone on both");
            Expect(w.Do(who, InteractOp.Reserve, 0) == ProposalCode.Busy, "nothing left to take");
            w.Place(other); Expect(w.C.Due(201) == 98, "placed again: a full 24 hours");
        }
    }
    static void MailMature()
    {
        var w = new World(90, 50, 99, Region); w.Place(2);
        w.C.Tick(74); w.Sync(); Expect(w.C.Report(201) && !w.HostReady, "the client slept 24 hours elsewhere");
        Expect(w.Do(2, InteractOp.Progress, 1) == ProposalCode.Accepted && w.HostReady, "host informed"); w.Sync(); Expect(!w.C.Report(201), "reported once");
        w = new World(90, 50, Region, Region); w.Place(2); w.H.Mail.Hours = 114; w.C.Tick(52); w.Sync(); Expect(w.C.Due(201) <= 52, "host's 24 hours count for the client");
        var rnd = new Random(3);
        for (int t = 0; t < 300; t++)
        {
            int a = rnd.Next(1, 200), b = rnd.Next(1, 200), da = 0, db = 0; w = new World(a, b, Region, Region); w.Place((byte)rnd.Next(1, 3));
            while (da < 24 && db < 24)
            {
                Expect(!w.HostReady && b + db < w.C.Due(201), "too early after " + da + "/" + db);
                if (rnd.Next(2) == 0) da++; else db++;
                w.H.Mail.Hours = a + da; w.C.Tick(b + db); w.Sync(); if (w.C.Report(201)) { w.Do(2, InteractOp.Progress, 1); w.Sync(); }
            }
            Expect(w.HostReady && b + db >= w.C.Due(201), "too late after " + da + "/" + db);
        }
    }
    static void MailRestore()
    {
        var w = new World(90, 50, Region, 99); w.HostKeys.Set("Mailbox_203", 100); w.H.Mail.Discover(); w.Place(1);
        w.ClientKeys.Set("Mailbox_207", 60); w.ClientKeys.Set("Mailbox_201", 12);
        var late = new MailClient(w.ClientKeys); late.Tick(50); w.C = late; w.Sync();
        Expect(late.Due(201) == 74 && late.Due(203) == 60 && w.ClientKeys.Get("Mailbox_207") == 0, "joiner: running and saved cameras, own stale keys gone");
        w.Regions(99, Region, 2); w.H.Mail.Hours = 114; w.C.Tick(55); w.Sync();   // region reloaded, the host is elsewhere
        Expect(w.C.Due(201) <= 55, "ready"); w.Take(2);
        Expect(w.HostKeys.Get("Mailbox_201") == 0 && w.HostKeys.Get("Mailbox_203") == 100, "taken in a new region epoch without the host; the other camera stays");
        w.C.Tick(40); Expect(w.C.Due(203) == Math.Max(1, w.ClientKeys.Get("Mailbox_203")) && w.C.Due(203) <= 60 - 15, "restored older hour counter moves the camera along");
        w.C.Reset(); w.C.Tick(5); w.Sync(); Expect(w.C.Due(203) == 5, "reconnect");
    }
    static void MailRefused()
    {
        var w = new World(90, 50, Region, Region);
        Expect(w.Do(2, InteractOp.Reserve, 1, 5000) == ProposalCode.Invalid, "number"); Expect(w.Do(2, InteractOp.Reserve, 1, 201, 0, 9) == ProposalCode.Stale, "epoch");
        w.Regions(Region, 99, 1); Expect(w.Do(2, InteractOp.Reserve, 1) == ProposalCode.NotAuthorized, "region");
        w.Regions(Region, Region, 1); w.H.Mail.Hours = -1; Expect(w.Do(2, InteractOp.Reserve, 1) == ProposalCode.Busy, "hours");
        var l = new List<MailEntry>(); Expect(!MailRules.TryRead(new byte[] { 1, 2, 0, 0, 0 }, l) && !MailRules.TryRead(new byte[] { 2, 0 }, l) && !MailRules.TryRead(null, l) && MailRules.TryRead(new byte[] { 1, 0 }, l), "record");
        for (int i = 0; i < 100; i++) l.Add(new MailEntry { Number = i, Remaining = 24 }); Expect(MailRules.Write(l).Length <= StateEntry.MaxValueBytes, "fits one entry");
    }
    static void MailSource()
    {
        var src = Source("src/Plugin/InteractSync.cs"); var mail = Source("src/Plugin/InteractSync.Mail.cs");
        Expect(Body(src, "static bool MailPre(").Contains("InteractOp.Reserve") && Body(src, "void MailGranted(").Contains("(place ? _place : _retrieve).Invoke(c, null)"), "reservation, then the original");
        Expect(!mail.Contains("_retrieve") && !mail.Contains("AddItem") && Body(mail, "void MailShow()").Contains("_checkMail.Invoke"), "the other PC only shows the state");
        Expect(Body(src, "void OnDisconnected(").Contains("MailReset()"), "reconnect starts from the record");
    }
}
