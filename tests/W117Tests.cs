// 0.1.4 tests: cooperative Jail attempts, penalty-free Jail deaths, version notification and update installation. The Jail cases replay
// the logged 0.1.3 two-PC run (2026-12-22) against the shared rules and the real WorldHost proposal dispatch; IL facts via Mono.Cecil.
// Boundary (stated, not hidden): the original Unity objects only exist inside the game; gameplay is verified on two PCs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W117Tests
{
    static int _passed, _failed;
    static string _managed;
    static Dictionary<string, TypeDefinition> _types;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        RegisterJail();
        RegisterUpdate();
        Run("F1.01 registry without composed strings: 4,000 random operations give the same entries, revisions and owners as a plain model", RegistryModel);
        Run("F1.02 hot paths: lookups, owner and unchanged commits allocate nothing; the time text is built at the status rate", HotPaths);
        Console.WriteLine();
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        return _failed == 0 ? 0 : 1;
    }
    static partial void RegisterUpdate();
    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ---- original IL (Mono.Cecil) ----
    static TypeDefinition T(string name)
    {
        if (_types == null)
        {
            string path = _managed != null ? Path.Combine(_managed, "Assembly-CSharp.dll") : null;
            if (path == null || !File.Exists(path)) throw new Exception("Managed folder required (Assembly-CSharp.dll)");
            _types = new Dictionary<string, TypeDefinition>();
            foreach (var t in AssemblyDefinition.ReadAssembly(path).MainModule.GetTypes()) _types[t.FullName] = t;
        }
        TypeDefinition d;
        if (!_types.TryGetValue(name, out d)) throw new Exception("original type " + name + " missing");
        return d;
    }
    static MethodDefinition M(string type, string method)
    {
        var m = T(type).Methods.FirstOrDefault(x => x.Name == method && x.HasBody);
        if (m == null) throw new Exception("original method " + type + "." + method + " missing");
        return m;
    }
    static List<Instruction> Il(string type, string method) { return M(type, method).Body.Instructions.ToList(); }
    static bool Calls(List<Instruction> il, string memberContains) { return il.Any(i => i.Operand is MemberReference && ((MemberReference)i.Operand).FullName.Contains(memberContains)); }
    static bool LoadsString(List<Instruction> il, string s) { return il.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == s); }
    static string RepoRoot()
    {
        var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "tools", "build.ps1"))) d = d.Parent;
        return d != null ? d.FullName : Directory.GetCurrentDirectory();
    }
    static string Src(params string[] p) { return File.ReadAllText(Path.Combine(RepoRoot(), Path.Combine(p))).Replace("\r\n", "\n"); }
    internal const int Hideout = 0, AutoShop = 3, Warehouse = 91, JailRegion = 93, Forestside = 94, Hillville = 97, Madison = 99;

    static void RegisterJail()
    {
        Run("P1.01 the five logged Jail penalties (52,123 + 100,000 + 190,000 + 171,000 + 153,900 = 667,023): 0.1.3 charges them all, 0.1.4 takes no money and no heart", LoggedPenalties);
        Run("P1.02 the arrest that leads to the Jail is charged exactly once, also when its report arrives after the player is already in the Jail", InitialArrest);
        Run("P1.03 outside the Jail nothing changed: 5 % with a heart, 10 % without, again right after leaving the Jail; the four logged Madison Street arrests stay charged", OutsidePenalties);
        Run("P1.04 the host's own region record decides: a report that only claims the Jail is charged; during the scene load the last region counts", RegionAuthority);
        Run("P1.05 a Jail death never changes the ledger file, a retransmission gets the same answer", LedgerUntouched);
        Run("A1.01 both players inside, either one caught: one reset for both, doors / locks / associate / interactables start over in a new epoch", BothInside);
        Run("A1.02 only one player inside: only that player is named; the other region's records are not touched", OnlyOneInside);
        Run("A1.03 twenty captures in a row, alternating players, associate freed every time: every attempt starts closed, locked and empty", Repeated);
        Run("A1.04 both caught at the same moment: exactly one reset", BothCaught);
        Run("A1.05 stale requests, ready reports, scenes, door transactions and init chunks of the ended attempt are refused", StaleRefused);
        Run("A1.06 gameplay resumes only after both new scenes are committed and reported ready", ReadyBarrier);
        Run("A1.07 a participant leaves / disconnects / never answers: the wait ends, the other one plays on", ParticipantsGone);
        Run("A1.08 nothing outside the Jail visit changes: every other registry record is byte-identical before and after a reset", NothingElse);
        Run("A1.09 NPC lease: the ended attempt's lease ends, the next grant has a new epoch; actions and consequences carry the attempt", LeaseAndStamps);
        Run("A1.10 codec: record and wire round trip, malformed input refused, attempt wrap-around never 0", Codecs);
        Run("A1.11 hardcore: items confiscated earlier that still lie in the Jail survive the reset, items taken back are not doubled", Confiscated);
        Run("A1.12 original: SelectJail reloads the scene, takes the crowbar, counts the arrest; only her cell or the phone activate the associate", OriginalFacts);
        Run("A1.13 glue: the teammate is not arrested, travelling players are left alone, no guard is moved or disabled, bounded wait", Glue);
    }

    static void RegistryModel()
    {
        var r = new Random(11); var h = StateRegistry.CreateHost(9); var c = StateRegistry.CreateClient(); c.LoadSnapshot(9, 0, new StateEntry[0]); var model = new Dictionary<string, string>(); var order = new List<string>(); uint rev = 0;
        for (int i = 0; i < 4000; i++)
        {
            var s = (StateScope)(1 + r.Next(3)); int arg = r.Next(4); string key = s == StateScope.Player ? WorldKeys.Region : "k" + r.Next(5); var v = s == StateScope.Player ? WorldKeys.Int(r.Next(3) == 0 ? Regions.None : 90 + r.Next(4)) : new[] { (byte)r.Next(3), (byte)r.Next(2) };
            string id = StateEntry.Compose(s, arg, key), hex = BitConverter.ToString(v), was; var e = h.Commit(s, arg, key, v); bool same = model.TryGetValue(id, out was) && was == hex; Expect((e == null) == same, "commit " + i); if (e != null) { rev++; Expect(e.Rev == rev && c.ApplyDelta(9, e) == DeltaResult.Applied, "delta"); if (was == null) order.Add(id); model[id] = hex; }
            if (i % 40 == 0) foreach (int reg in new[] { Regions.None, 90, 91, 92, 93, 94 }) { List<byte> l; byte o = RegionDirectory.Occupants(h).TryGetValue(reg, out l) ? l.Where(x => x != 0).DefaultIfEmpty((byte)0).First() : (byte)0; Expect(RegionDirectory.OwnerOf(h, reg) == o && RegionDirectory.OwnerOf(c, reg) == o, "owner of " + reg); }
        }
        foreach (var g in new[] { h, c }) { Expect(g.Count == model.Count && g.HeadRev == rev && g.Entries.All(e => model[e.Id] == BitConverter.ToString(e.Value)), "entries"); Expect(g.Entries.Select(e => e.Id).SequenceEqual(order), "order"); }
        Expect(h.Get(StateScope.Session, 77, "none") == null && h.Get(StateScope.Session, 0, null) == null, "absent");
    }

    static void HotPaths()
    {
        AppDomain.MonitoringIsEnabled = true; var wh = Host(Madison, JailRegion); var page = new byte[900]; wh.Reg.Commit(StateScope.Region, Madison, "page", page); int n = 0;
        Action run = () => { for (int i = 0; i < 20000; i++) { if (wh.Reg.Get(StateScope.Region, Madison, WorldKeys.Clock) != null) n++; n += RegionDirectory.OwnerOf(wh.Reg, JailRegion); if (wh.Reg.Commit(StateScope.Region, Madison, "page", page) != null) n++; } };
        run(); GC.Collect(); long b = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize; run(); GC.Collect(); b = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - b; Expect(b < 200000, b + " bytes in 60,000 operations (0.1.3: about 22,000,000)");
        var s = Src("src", "Plugin", "WorldSync.cs"); Expect(Regex.Matches(s, @"(?<!if \(_textDue\) )_timeStatus = [^""]").Count == 0, "ungated status text");
    }

    // ---------------- penalties ----------------
    struct Logged { public byte Slot, Hearts; public int Cash, Penalty; }
    static readonly Logged[] JailLog = {
        new Logged { Slot = 1, Hearts = 1, Cash = 1042468, Penalty = 52123 }, new Logged { Slot = 2, Hearts = 1, Cash = 2000000, Penalty = 100000 }, new Logged { Slot = 1, Hearts = 0, Cash = 1900000, Penalty = 190000 },
        new Logged { Slot = 1, Hearts = 0, Cash = 1710000, Penalty = 171000 }, new Logged { Slot = 2, Hearts = 0, Cash = 1539000, Penalty = 153900 } };

    // LifeSync.HostDeath: the decision, then the ledger
    static DeathOutcome Die(LifeLedger l, WorldHost wh, byte slot, ulong ev, int region, int cash) { DeathOutcome o; if (l.Known(slot, ev, out o)) return o; return JailRules.PenaltyExempt(region, wh.LastRegionOf(slot)) ? l.ExemptDeath(slot, ev, cash, 0) : l.Death(slot, ev, cash, 0); }
    static WorldHost Host(int p1, int p2) { var wh = new WorldHost(7) { FallbackHours = 9f }; wh.SetPlayerRegion(1, p1, 0); wh.SetPlayerRegion(2, p2, 0); return wh; }

    static void LoggedPenalties()
    {
        long before = 0, after = 0; ulong ev = 100; var wh = Host(JailRegion, JailRegion);
        var old = LifeLedger.Fresh(1); old.P1.Hearts = 1; old.P2.Hearts = 1; var now = LifeLedger.Fresh(1); now.P1.Hearts = 1; now.P2.Hearts = 1;
        foreach (var x in JailLog)
        {
            ev++; Expect(old.Rec(x.Slot).Hearts == x.Hearts, "logged hearts P" + x.Slot);
            var a = old.Death(x.Slot, ev, x.Cash, 0); Expect(a.Penalty == x.Penalty, "0.1.3 reproduces " + x.Penalty + ", got " + a.Penalty); before += a.Penalty;
            var b = Die(now, wh, x.Slot, ev, JailRegion, x.Cash); after += b.Penalty; Expect(b.CashAfter == x.Cash && b.HeartsAfter == b.HeartsBefore && b.Pct == 0 && b.Seq == 0, "free: " + b);
        }
        Expect(before == 667023, "logged total " + before); Expect(after == 0 && now.P1.Hearts == 1 && now.P2.Hearts == 1 && now.Bank.Count == 0, "0.1.4 total " + after);
    }

    static void InitialArrest()
    {
        var wh = Host(Madison, Madison); var l = LifeLedger.Fresh(1);
        var o = Die(l, wh, 1, 5, Madison, 1000000); Expect(o.Penalty == 50000 && o.HeartsAfter == 1, "arrest");
        wh.SetPlayerRegion(1, Regions.None, 1); wh.SetPlayerRegion(1, JailRegion, 2);
        o = Die(l, wh, 1, 5, Madison, 950000); Expect(o.Replayed && l.P1.Hearts == 1 && l.Bank.Count == 1, "same event again");
        wh.SetPlayerRegion(2, Regions.None, 3); wh.SetPlayerRegion(2, JailRegion, 4);
        o = Die(l, wh, 2, 6, Madison, 950000); Expect(o.Penalty == 47500 && l.P2.Hearts == 1, "late report of the arrest in Madison Street, player already in the Jail: normal penalty");
    }

    static void OutsidePenalties()
    {
        var wh = Host(JailRegion, JailRegion); var l = LifeLedger.Fresh(1);
        Expect(Die(l, wh, 1, 1, JailRegion, 1000).Penalty == 0, "inside"); wh.SetPlayerRegion(1, Regions.None, 1); wh.SetPlayerRegion(1, Hideout, 2);
        Expect(Die(l, wh, 1, 2, Hideout, 1000).Penalty == 50 && l.P1.Hearts == 1, "after the escape"); wh.SetPlayerRegion(1, Madison, 3);
        Expect(Die(l, wh, 1, 3, Madison, 1000).Penalty == 50 && l.P1.Hearts == 0, "second heart"); Expect(Die(l, wh, 1, 4, Madison, 1000).Penalty == 100 && l.P1.Hearts == 0, "10 %");
        var m = LifeLedger.Fresh(1); wh = Host(Madison, Madison); ulong ev = 50;
        int[] cash = { 1999860, 1899860, 1155080, 1097320 }, pen = { 99993, 94993, 57754, 54866 };
        for (int i = 0; i < 4; i++) Expect(Die(m, wh, (byte)(1 + i % 2), ++ev, Madison, cash[i]).Penalty == pen[i], "Madison Street arrest " + pen[i]);
    }

    static void RegionAuthority()
    {
        Expect(!JailRules.PenaltyExempt(JailRegion, Madison), "claimed only"); Expect(!JailRules.PenaltyExempt(Madison, JailRegion), "initial arrest"); Expect(JailRules.PenaltyExempt(JailRegion, JailRegion), "inside");
        var wh = Host(Madison, JailRegion); wh.SetPlayerRegion(2, Regions.None, 1); Expect(wh.RegionOf(2) == Regions.None && wh.LastRegionOf(2) == JailRegion && JailRules.PenaltyExempt(JailRegion, wh.LastRegionOf(2)), "scene load");
        wh.SetPlayerRegion(2, Hideout, 2); Expect(!JailRules.PenaltyExempt(JailRegion, wh.LastRegionOf(2)), "left");
        var s = Src("src", "Plugin", "LifeSync.cs"); int a = s.IndexOf("if (!CashBound) return ProposalCode.Busy;"), b = s.IndexOf("JailRules.PenaltyExempt(d.Region, seen)"), c = s.IndexOf("o = _led.Death(slot");
        Expect(a > 0 && b > a && c > b && s.Contains("_world.Host.LastRegionOf(slot)"), "the host decides before the only charging call"); Expect(Regex.Matches(s, @"_led\.Death\(").Count == 1, "one charging call");
    }

    static void LedgerUntouched()
    {
        var wh = Host(JailRegion, JailRegion); var l = LifeLedger.Fresh(3); l.Death(1, 9, 1000, 0); var file = l.Encode(); int left = l.P1.RegenLeftMs;
        for (ulong e = 20; e < 120; e++) Die(l, wh, 1, e, JailRegion, 5000);
        Expect(l.Encode().SequenceEqual(file) && l.P1.RegenLeftMs == left, "file bytes"); var o = Die(l, wh, 1, 119, JailRegion, 5000); Expect(o.Replayed && o.Penalty == 0, "retransmission");
        LifeLedger d; string why; Expect(LifeLedger.TryDecode(l.Encode(), 3, out d, out why), "0.1.3 file format: " + why);
    }

    // ---------------- attempts ----------------
    const uint CellDoor = 0xF2BD6778, CellLock = 0xF3BD690B, AssocDoor = 0x89846925, AssocLock = 0x88846792;
    sealed class World
    {
        public readonly WorldHost Wh = new WorldHost(5) { FallbackHours = 8f }; public double Now = 10; int _serial = 50; uint _pid, _txn; public readonly int[] Scene = new int[3];
        public World(params byte[] inside) { foreach (var s in inside) Enter(s); if (inside.Length > 0) Init(inside[0]); }
        public ProposalCode Send(byte slot, StateScope scope, int arg, string key, byte[] v) { uint rev; int sr; float sh; return Wh.HandleProposal("i" + slot, slot, ++_pid, new StateEntry { Scope = scope, ScopeArg = arg, Key = key, Value = v }, Now, out rev, out sr, out sh); }
        public ProposalCode Report(byte slot, int serial) { return Send(slot, StateScope.Player, slot, WorldKeys.ObjectScene, new ObjectSceneReport { Ns = JailRegion, Serial = serial, Digest = 0x182F0D29 }.ToBytes()); }
        public void Unload(byte slot) { Now += 1; Wh.SetPlayerRegion(slot, Regions.None, Now); }
        public void Enter(byte slot) { Now += 1; Wh.SetPlayerRegion(slot, JailRegion, Now); Scene[slot] = ++_serial; var c = Report(slot, _serial); Expect(c == ProposalCode.Accepted, "scene P" + slot + " " + c); }
        public ushort Epoch { get { return Wh.Objects.EpochOf(JailRegion); } }
        public void Init(byte slot) { string why; var c = Wh.ObjectInit(slot, new ObjectInitChunk { Ns = JailRegion, Epoch = Epoch, Index = 0, Count = 1 }, Now, out why); Expect(c == ProposalCode.Accepted, "init: " + why); }
        public ProposalCode Set(byte slot, ObjectKind k, uint h, byte state, ushort epoch) { ObjectState s; Wh.Objects.TryGet(k, JailRegion, h, out s); string why; Now += 0.2; return Wh.ObjectTransaction(slot, new ObjectTxnRequest { Txn = ++_txn, Op = ObjectOp.Set, Kind = (byte)k, Ns = JailRegion, Hash = h, State = state, BaseVer = s.Ver, Epoch = epoch }, Now, out why); }
        public byte State(ObjectKind k, uint h) { ObjectState s; return Wh.Objects.TryGet(k, JailRegion, h, out s) ? s.State : (byte)0; }
        public JailAttemptRecord Rec { get { return Wh.JailAttemptNow; } }
        public ProposalCode Caught(byte slot, ushort attempt) { return Send(slot, StateScope.Session, 0, WorldKeys.JailCaught, JailAttemptRules.Wire(attempt)); }
        public ProposalCode Ready(byte slot, ushort attempt) { return Send(slot, StateScope.Session, 0, WorldKeys.JailReady, JailAttemptRules.Wire(attempt)); }
        public void Escape(byte opener)
        {
            foreach (var x in new[] { new[] { CellLock, CellDoor }, new[] { AssocLock, AssocDoor } })
                Expect(Set(opener, ObjectKind.Lockpick, x[0], 1, Epoch) == ProposalCode.Accepted && Set(opener, ObjectKind.Door, x[1], 5, Epoch) == ProposalCode.Accepted, "break-out by P" + opener);
            Wh.AssociateOpener = () => opener; var c = Send(opener, StateScope.Session, 0, WorldKeys.AssociateClaim, new AssociateRequest { Op = AssociateOp.Freed, Region = JailRegion }.ToBytes());
            Expect(c == ProposalCode.Accepted && Wh.AssociateOf(JailRegion).Owner == opener, "associate " + c);
        }
        public void Pristine(string m)
        {
            foreach (var h in new[] { CellDoor, AssocDoor }) Expect(State(ObjectKind.Door, h) == 0, m + ": door " + h.ToString("X8")); foreach (var h in new[] { CellLock, AssocLock }) Expect(State(ObjectKind.Lockpick, h) == 0, m + ": lock " + h.ToString("X8"));
            Expect(Wh.AssociateOf(JailRegion).Owner == 0, m + ": associate"); Expect(Wh.Loot.StateOf(JailRegion, 0xD4DD4173) == LootState.Available, m + ": crowbar");
        }
        public void Reload(params byte[] who) { foreach (var s in who) Unload(s); foreach (var s in who) Enter(s); RegionObjectRecord o; Wh.Objects.TryRecord(JailRegion, out o); Init(o.InitBy); foreach (var s in who) Expect(Ready(s, Rec.Attempt) == ProposalCode.Accepted, "ready P" + s); }
    }

    static void BothInside()
    {
        foreach (byte caught in new byte[] { 1, 2 }) foreach (byte owner in new byte[] { 1, 2 })
        {
            var w = new World(owner, (byte)(3 - owner)); w.Escape((byte)(3 - caught)); ushort e = w.Epoch; w.Wh.Loot.Commit(JailRegion, 0xD4DD4173, w.Wh.Reg, w.Wh.Outbox);
            Expect(w.Caught(caught, 1) == ProposalCode.Accepted, "accepted"); var r = w.Rec; Expect(r.Attempt == 2 && r.Phase == JailPhase.Resetting && r.Players == 6 && r.By == caught, r.ToString()); w.Pristine("cleared");
            w.Reload(1, 2); Expect(w.Rec.Phase == JailPhase.Active && w.Rec.Attempt == 2 && w.Epoch != e, "new epoch " + e + " -> " + w.Epoch); w.Pristine("attempt 2"); w.Escape(caught);
        }
    }

    static void OnlyOneInside()
    {
        foreach (byte inside in new byte[] { 1, 2 })
        {
            byte other = (byte)(3 - inside); var w = new World(inside); w.Wh.SetPlayerRegion(other, Madison, w.Now); var at = w.Wh.Reg.Get(StateScope.Player, other, WorldKeys.Region).Rev;
            Expect(w.Caught(other, 1) == ProposalCode.NotAuthorized && w.Rec.Attempt == 1, "a player outside cannot end an attempt"); w.Escape(inside);
            Expect(w.Caught(inside, 1) == ProposalCode.Accepted && w.Rec.Players == (1 << inside) && !JailAttemptRules.MustReload(w.Rec, 1, other), "P" + other + " is not named");
            w.Reload(inside); w.Pristine("alone"); Expect(w.Rec.Phase == JailPhase.Active && w.Wh.RegionOf(other) == Madison && w.Wh.Reg.Get(StateScope.Player, other, WorldKeys.Region).Rev == at, "P" + other + " untouched");
        }
    }

    static void Repeated()
    {
        var w = new World(1, 2); var seen = new HashSet<ushort>(); seen.Add(w.Epoch);
        for (int i = 0; i < 20; i++) { byte c = (byte)(1 + i % 2); w.Escape((byte)(1 + (i / 2) % 2)); Expect(w.Caught(c, (ushort)(1 + i)) == ProposalCode.Accepted, "capture " + i); if (i % 3 == 0) w.Reload(2, 1); else w.Reload(1, 2); w.Pristine("attempt " + (i + 2)); Expect(seen.Add(w.Epoch), "epoch reused"); }
        Expect(w.Rec.Attempt == 21 && w.Wh.JailResets == 20 && w.Wh.JailTimeouts == 0, "20 resets");
    }

    static void BothCaught()
    {
        var w = new World(1, 2); Expect(w.Caught(1, 1) == ProposalCode.Accepted && w.Caught(2, 1) == ProposalCode.Unchanged && w.Caught(1, 1) == ProposalCode.Unchanged, "second capture"); Expect(w.Wh.JailResets == 1 && w.Rec.Attempt == 2, "one reset");
    }

    static void StaleRefused()
    {
        var w = new World(1, 2); ushort e = w.Epoch; int s1 = w.Scene[1], s2 = w.Scene[2]; w.Caught(1, 1);
        Expect(w.Report(1, s1) == ProposalCode.Stale && w.Report(2, s2) == ProposalCode.Stale && w.Epoch == 0, "a scene of the ended attempt cannot open the next epoch");
        Expect(w.Wh.InEndedJailScene(2), "pickups of the old scene"); Expect(w.Set(2, ObjectKind.Door, CellDoor, 1, e) != ProposalCode.Accepted, "door without an epoch");
        w.Unload(1); w.Unload(2); w.Enter(1); w.Init(1); Expect(w.Set(1, ObjectKind.Door, CellDoor, 1, e) == ProposalCode.Stale, "door of epoch " + e);
        string why; Expect(w.Wh.ObjectInit(1, new ObjectInitChunk { Ns = JailRegion, Epoch = e, Index = 0, Count = 1 }, w.Now, out why) == ProposalCode.Stale, "init chunk");
        Expect(w.Ready(1, 1) == ProposalCode.Stale && w.Caught(1, 1) != ProposalCode.Accepted, "attempt 1"); w.Enter(2); w.Ready(1, 2); w.Ready(2, 2); Expect(w.Rec.Phase == JailPhase.Active && !w.Wh.InEndedJailScene(2), "running");
        Expect(w.Caught(2, 1) == ProposalCode.Stale && w.Rec.Attempt == 2, "a capture of attempt 1 does not end attempt 2"); Expect(w.Ready(2, 2) == ProposalCode.Unchanged, "late ready");
    }

    static void ReadyBarrier()
    {
        var w = new World(1, 2); w.Caught(2, 1); Expect(w.Ready(1, 2) == ProposalCode.Busy, "old scene"); w.Unload(1); w.Unload(2); w.Enter(1); Expect(w.Ready(1, 2) == ProposalCode.Busy, "not initialized"); w.Init(1);
        Expect(w.Ready(1, 2) == ProposalCode.Accepted && w.Rec.Phase == JailPhase.Resetting && JailAttemptRules.Hold(w.Rec, 1, 3) && !JailAttemptRules.Hold(w.Rec, 1, JailAttemptRules.HoldMax), "P1 waits, bounded");
        Expect(!JailAttemptRules.Hold(w.Rec, 2, 0), "P2 still loads"); w.Enter(2); Expect(w.Ready(2, 2) == ProposalCode.Accepted && w.Rec.Phase == JailPhase.Active && !JailAttemptRules.Hold(w.Rec, 1, 3), "both run");
    }

    static void ParticipantsGone()
    {
        var w = new World(1, 2); w.Caught(1, 1); w.Unload(2); w.Wh.SetPlayerRegion(2, Hideout, w.Now); Expect(w.Rec.Players == 2, "P2 was already leaving"); w.Unload(1); w.Enter(1); w.Init(1); w.Ready(1, 2); Expect(w.Rec.Phase == JailPhase.Active, "P1 plays on");
        w = new World(1, 2); w.Caught(1, 1); w.Unload(1); w.Enter(1); w.Init(1); w.Ready(1, 2); w.Wh.PlayerDisconnected(2, w.Now); Expect(w.Rec.Phase == JailPhase.Active, "P2 disconnected");
        w = new World(1, 2); w.Caught(1, 1); w.Wh.Tick(w.Now + 59); Expect(w.Rec.Phase == JailPhase.Resetting, "still waiting"); w.Wh.Tick(w.Now + 61); Expect(w.Rec.Phase == JailPhase.Active && w.Wh.JailTimeouts == 1, "time limit");
        Expect(w.Report(2, w.Scene[2]) == ProposalCode.Accepted, "after the limit a PC that never reloaded may share its scene again"); Expect(w.Caught(1, 2) == ProposalCode.Accepted, "next attempt");
    }

    static void NothingElse()
    {
        var w = new World(1, 2); var reg = w.Wh.Reg; reg.Commit(StateScope.Session, 0, WorldKeys.Story, new byte[] { 27, 1 }); reg.Commit(StateScope.Session, 0, WorldKeys.Parcels, new byte[] { 3 }); reg.Commit(StateScope.Region, Madison, WorldKeys.Associate, new byte[] { 0, 1, 0 });
        w.Wh.Loot.Commit(Madison, 77, reg, w.Wh.Outbox); w.Escape(1);
        Func<Dictionary<string, string>> snap = () => reg.Entries.Where(e => !(e.Scope == StateScope.Region && e.ScopeArg == JailRegion)).ToDictionary(e => e.Scope + "/" + e.ScopeArg + "/" + e.Key, e => e.Rev + ":" + BitConverter.ToString(e.Value ?? new byte[0]));
        var a = snap(); Expect(w.Caught(2, 1) == ProposalCode.Accepted, "reset"); var b = snap(); Expect(a.Count == b.Count && a.All(x => b[x.Key] == x.Value), "changed: " + string.Join(", ", a.Where(x => !b.ContainsKey(x.Key) || b[x.Key] != x.Value).Select(x => x.Key).ToArray()));
        Expect(w.Wh.Loot.StateOf(Madison, 77) != LootState.Available, "other loot");
    }

    static void LeaseAndStamps()
    {
        var w = new World(1, 2); var book = new NerLeaseBook(); var pl = new NerPlayer[8]; for (int i = 0; i < 8; i++) pl[i] = new NerPlayer { Connected = i == 1 || i == 2, FrozenSince = -1 }; NerLease l;
        Func<byte> present = () => { RegionObjectRecord r; return w.Wh.Objects.TryRecord(JailRegion, out r) && r.Active ? (byte)(r.Members & ~r.Away) : (byte)0; };
        Expect(book.TickConnected(JailRegion, present(), pl, 1, out l) && l.Phase == NerLeasePhase.Granted, "granted"); ushort e = l.Epoch;
        w.Caught(1, 1); Expect(book.TickConnected(JailRegion, present(), pl, 1.1, out l) && l.Phase == NerLeasePhase.None, "ended at once, no handover of the old guards"); w.Unload(1); w.Unload(2); w.Enter(2);
        Expect(book.TickConnected(JailRegion, present(), pl, 5, out l) && l.Owner == 2 && l.Epoch != e, "new lease epoch " + l.Epoch); Expect(!NerTransfer.Matches(l, e, 1, true), "old epoch");
        Expect(!JailAttemptRules.SameAttempt(1, 2) && JailAttemptRules.SameAttempt(2, 2) && JailAttemptRules.SameAttempt(0, 0) && JailAttemptRules.SameAttempt(0, 2), "stamps");
        var o = new NetDataWriter(); new NerAction { Region = JailRegion, Sender = 2, Kind = NerActionKind.Seen, Key = NerKinds.Key(NerKind.Resident, 3), Life = 1, Attempt = 513 }.Write(o); var rd = new NetDataReader(o.Data, 0, o.Length); rd.GetByte(); NerAction a; Expect(NerAction.TryRead(rd, out a) && a.Attempt == 513 && o.Length == NerAction.Size + 1, "action");
        o = new NetDataWriter(); new NerConsequence { Region = JailRegion, Kind = NerConsequenceKind.Spotted, Key = NerKinds.Key(NerKind.Resident, 3), Target = 1, Pursuit = 4, Attempt = 513 }.Write(o); rd = new NetDataReader(o.Data, 0, o.Length); rd.GetByte(); NerConsequence c; Expect(NerConsequence.TryRead(rd, out c) && c.Attempt == 513 && c.Pursuit == 4, "consequence");
        var s = Src("src", "Plugin", "NerWorld.cs"); Expect(Regex.Matches(s, @"JailAttemptRules\.SameAttempt\(").Count == 2 && Regex.Matches(s, @"Attempt = JailSync\.Stamp\(_region\)").Count == 2, "both directions, both messages");
    }

    static void Codecs()
    {
        var r = new JailAttemptRecord { Attempt = 65000, Phase = JailPhase.Resetting, Players = 6, Ready = 2, By = 2 }; JailAttemptRecord q; Expect(JailAttemptRecord.TryParse(r.ToBytes(), out q) && q.ToString() == r.ToString() && q.IsReady(1) && !q.IsReady(2) && !q.AllReady, "record");
        foreach (var bad in new[] { null, new byte[5], new byte[6], new byte[] { 1, 0, 2, 0, 0, 0 }, new byte[] { 1, 0, 0, 0, 0, 9 } }) Expect(!JailAttemptRecord.TryParse(bad, out q), "malformed");
        ushort a; Expect(JailAttemptRules.TryWire(JailAttemptRules.Wire(300), out a) && a == 300 && !JailAttemptRules.TryWire(new byte[2], out a) && !JailAttemptRules.TryWire(new byte[3], out a) && JailAttemptRules.Next(65535) == 1, "wire");
        var w = new World(1); Expect(w.Send(1, StateScope.Session, 0, WorldKeys.JailCaught, new byte[] { 1 }) == ProposalCode.Invalid && w.Send(1, StateScope.Region, JailRegion, WorldKeys.JailAttempt, r.ToBytes()) == ProposalCode.NotAuthorized, "only the host writes the record");
    }

    static void Confiscated()
    {
        var lying = new Dictionary<int, int> { { 5, 1 }, { 9, 2 } };
        Expect(string.Join(",", JailAttemptRules.MergeConfiscated(new[] { 5, 7, 9 }, lying, new[] { 7, 12 }, 30).Select(x => x.ToString()).ToArray()) == "7,12,5,9", "5 and 9 still lie there, 7 was taken back and confiscated again");
        Expect(JailAttemptRules.MergeConfiscated(new[] { 5, 5, 5 }, lying, new int[0], 30).Count == 1, "never more than lie there"); Expect(JailAttemptRules.MergeConfiscated(new[] { 5, 9 }, lying, Enumerable.Range(1, 30).ToArray(), 30).Count == 30, "30 keys"); Expect(lying[5] == 1, "input kept");
    }

    static void OriginalFacts()
    {
        var j = Il("GameManager", "SelectJail"); Expect(Calls(j, "GameManager::LoadWait") && Calls(j, "ItemID::item_amount") && Calls(j, "Inventory::timesCaught") && LoadsString(j, "ItemJail") && !Calls(j, "moneyAm"), "SelectJail");
        Func<string, string, bool> on = (t, m) => { var il = Il(t, m); for (int i = 2; i < il.Count; i++) if (il[i].Operand is MemberReference && ((MemberReference)il[i].Operand).FullName.Contains("GameObject::SetActive") && il[i - 1].OpCode == OpCodes.Ldc_I4_1 && il[i - 2].Operand is MemberReference && il.Skip(Math.Max(0, i - 6)).Take(6).Any(x => x.Operand is FieldReference && ((FieldReference)x.Operand).Name == "codenameAI")) return true; return false; };
        Expect(on("ActivateAssociateJail", "Update") && on("PlayerScript", "InviteThief"), "activations"); T("GameManager");   // every other user only reads her
        foreach (var t in _types.Values) foreach (var m in t.Methods) if (m.HasBody && t.Name != "ActivateAssociateJail" && m.Name != "InviteThief" && m.Body.Instructions.Any(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "codenameAI")) Expect(!on(t.FullName, m.Name), t.Name + "." + m.Name + " activates her");
        Expect(LoadsString(Il("ActivateAssociateJail", ".ctor"), "story23"), "her cell opens only in story23");
    }

    static void Glue()
    {
        var d = Src("src", "Plugin", "DeathSync.cs"); var j = Src("src", "Plugin", "JailSync.cs");
        Expect(d.Contains("_setTimesCaught(inv, times - 1)") && d.Contains("if (hard) _setHardcore(gm, false);") && d.Contains("finally { _jailReturn = false; if (hard) _setHardcore(gm, true); }"), "teammate: no arrest count, no confiscation, flag restored");
        Expect(d.Contains("this player is already travelling") && d.Contains("!_psInJail(ps)") && d.Contains("JailSync.Caught(_epLoc)"), "guards"); Expect(j.Contains("\"SelectJail\"") == false && !Regex.IsMatch(j, @"FindObject|AI\b.*enabled|SetDestination|Warp"), "no NPC manipulation, no scene search");
        Expect(d.Contains("if (JailSync.Pending)"), "Home waits"); Expect(j.Contains("if (_rec.Phase == JailPhase.Active) { Finish(\"the host stopped waiting\"); return; }") && Src("src", "Plugin", "LifeSync.cs").Contains("!JailSync.Holding"), "bounded; the wait is not a pause that moves the NPC lease");
        foreach (var f in new[] { "JailSync.cs", "DeathSync.cs" }) Expect(!Src("src", "Plugin", f).Contains("invulner"), f);
    }
}
