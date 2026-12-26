// 0.1.11 B: cooperative heists.
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class V0111Tests
{
    static partial void RegisterHeists()
    {
        Run("B1 every heist of HeistManager.StartHeist is a shared region with a scene and an NPC lease", HeistSet);
        Run("B2 every heist, either player first: one epoch, shared state, lease handover, retry from a clean region", HeistLife);
        Run("B3 heist story step: once per stage, for either player", HeistStory);
        Run("B4 creatures: target choice, capture end, mannequins, muffling", CreatureDecisions);
        Run("B5 creature state and reports survive the wire, regional scope", CreatureWire);
        Run("B6 original creature code: one PlayerScript, one sensor read, capture never cleared", CreatureIl);
        Run("B7 creature adapter wiring", CreatureWiring);
    }

    static void HeistSet()
    {
        var start = Types()["HeistManager"].Methods.Single(m => m.Name == "StartHeist"); var ids = new List<int>(); var ins = start.Body.Instructions;
        for (int i = 1; i < ins.Count; i++)
        {
            var f = ins[i - 1].Operand as FieldReference; if (f == null || f.Name != "locationNumber") continue;
            if (ins[i].Operand is sbyte) ids.Add((sbyte)ins[i].Operand); else if (ins[i].Operand is int) ids.Add((int)ins[i].Operand);
        }
        Expect(ids.OrderBy(x => x).SequenceEqual(HeistRegions.All.OrderBy(x => x)), "original heist destinations: " + string.Join(",", ids));
        foreach (int r in HeistRegions.All)
        {
            Expect(HeistRegions.Is(r) && ObjectStateRules.SupportedNamespace(r), Regions.Name(r) + " shared"); Expect(NerRegions.Known.Contains(r), Regions.Name(r) + " has a lease");
            Expect(LootRules.SupportedNamespace(r) && !string.IsNullOrEmpty(Regions.ExpectedScene(r)) && IdentityNamespace.ForScene(Regions.ExpectedScene(r)) == r, Regions.Name(r) + " scene identity");
            Expect(TravelRules.IsFleetRegion(r) == TravelRules.HeistCarRegion(r) && !SpawnRegions.IsFreeRoam(r), Regions.Name(r) + ": getaway car only where the original has one; never a free-roam rejoin");
        }
        foreach (int r in new[] { -1, 1, 2, 3 }) Expect(!HeistRegions.Is(r), "not a heist: " + r);
    }

    static uint _hp = 1;
    static ProposalCode HScene(WorldHost wh, byte slot, int ns, int serial, double now)
    {
        var r = new ObjectSceneReport { Ns = ns, Serial = serial, Digest = 0xABCD, Count = 300 }; string why;
        return slot == 1 ? wh.ObjectScene(1, r, now, out why) : HSend(wh, StateScope.Player, 2, WorldKeys.ObjectScene, r.ToBytes(), now);
    }
    static ProposalCode HSend(WorldHost wh, StateScope sc, int arg, string key, byte[] v, double now)
    { uint rev; int sr; float sh; return wh.HandleProposal("c2", 2, _hp++, new StateEntry { Scope = sc, ScopeArg = arg, Key = key, Value = v }, now, out rev, out sr, out sh); }
    static ProposalCode HInit(WorldHost wh, byte slot, int ns, double now)
    {
        string why; var c = ObjectInitChunk.Split(ns, wh.Objects.EpochOf(ns), new List<ObjectInitEntry>())[0];
        return slot == 1 ? wh.ObjectInit(1, c, now, out why) : HSend(wh, StateScope.Session, 0, WorldKeys.ObjectInit, c.ToBytes(), now);
    }
    static ProposalCode HSet(WorldHost wh, byte slot, int ns, ObjectKind k, uint hash, byte state, ushort epoch, double now)
    {
        ObjectState cur; wh.Objects.TryGet(k, ns, hash, out cur); string why;
        var t = new ObjectTxnRequest { Txn = _hp, Op = ObjectOp.Set, Kind = (byte)k, Ns = ns, Hash = hash, State = state, BaseVer = cur.Ver, Epoch = epoch };
        return slot == 1 ? wh.ObjectTransaction(1, t, now, out why) : HSend(wh, StateScope.Session, 0, WorldKeys.ObjectTxn, t.ToBytes(), now);
    }

    static void HeistLife()
    {
        foreach (int r in HeistRegions.All) foreach (byte first in new byte[] { 1, 2 })
        {
            byte second = (byte)(3 - first); string n = Regions.Name(r) + " P" + first + " first: "; double t = 10;
            var wh = new WorldHost(77); wh.SetPlayerRegion(1, TravelRules.Hideout, 0); wh.SetPlayerRegion(2, TravelRules.Hideout, 0);
            wh.SetPlayerRegion(first, r, t);
            Expect(HScene(wh, first, r, 5, t) == ProposalCode.Accepted && HInit(wh, first, r, t) == ProposalCode.Accepted, n + "epoch started");
            ushort ep = wh.Objects.EpochOf(r);
            Expect(HSet(wh, first, r, ObjectKind.Door, 7, ObjectStateRules.DoorOpen, ep, t += 1) == ProposalCode.Accepted, n + "door");
            Expect(HScene(wh, second, r, 9, t) == ProposalCode.NotAuthorized, n + "a player who is elsewhere is no member");
            wh.SetPlayerRegion(second, r, t);
            Expect(HScene(wh, second, r, 9, t += 1) == ProposalCode.Accepted && wh.Objects.EpochOf(r) == ep, n + "joins the same instance");
            ObjectState s; Expect(wh.Objects.TryGet(ObjectKind.Door, r, 7, out s) && s.State == ObjectStateRules.DoorOpen, n + "late joiner sees the open door");
            Expect(HSet(wh, second, r, ObjectKind.SecurityCamera, 8, ObjectStateRules.CamDisabled, ep, t += 1) == ProposalCode.Accepted, n + "camera by the other player");
            // lease: first present player, handed over when that player leaves
            RegionObjectRecord rec; wh.Objects.TryRecord(r, out rec); var book = new NerLeaseBook(); NerLease l; var pl = new NerPlayer[8]; for (int i = 0; i < 8; i++) pl[i] = new NerPlayer { Connected = i == 1 || i == 2, FrozenSince = -1 };
            Expect(book.TickConnected(r, (byte)(1 << first), pl, t, out l) && l.Holds(first), n + "lease");
            Expect(!book.TickConnected(r, (byte)(rec.Members & ~rec.Away), pl, t + 1, out l) && book.Owner(r) == first, n + "the joiner observes");
            wh.SetPlayerRegion(first, TravelRules.Hideout, t += 1); wh.Tick(t += ObjectStateRules.MemberGraceSeconds + 1); wh.Objects.TryRecord(r, out rec);
            Expect(rec.Active && rec.Epoch == ep && rec.Members == 1 << second, n + "instance lives on with the other player");
            for (int i = 0; i < 4 && book.Owner(r) != second; i++) book.TickConnected(r, (byte)(1 << second), pl, t + i, out l);
            Expect(book.Owner(r) == second, n + "lease handed over");
            // retry: both gone, the next visit is a new instance
            wh.SetPlayerRegion(second, TravelRules.Hideout, t += 1); wh.Tick(t += ObjectStateRules.MemberGraceSeconds + 1);
            Expect(wh.Objects.EpochOf(r) == 0 && !wh.Objects.TryGet(ObjectKind.Door, r, 7, out s), n + "left by both: closed");
            wh.SetPlayerRegion(second, r, t += 1); Expect(HScene(wh, second, r, 11, t) == ProposalCode.Accepted && wh.Objects.EpochOf(r) != ep && HInit(wh, second, r, t) == ProposalCode.Accepted, n + "retry is a new instance");
            Expect(HSet(wh, second, r, ObjectKind.Door, 7, ObjectStateRules.DoorOpen, ep, t += 1) == ProposalCode.Stale, n + "a late change of the failed attempt is refused");
        }
    }

    static void HeistStory()
    {
        foreach (var kv in new Dictionary<string, int> { { "story30b", 94 }, { "story33", 91 }, { "story66", 92 } })
        {
            var t = StoryTriggers.Find(kv.Key, StoryTriggerKind.Heist, "HeistManager.StartHeist");
            Expect(t != null && t.Regions.Contains(TravelRules.Hideout) && t.Regions.Contains(kv.Value), kv.Key + " proposed from the hideout and from the heist");
            Expect(StoryTriggers.Find(kv.Key + "x", StoryTriggerKind.Heist, "HeistManager.StartHeist") == null, "only the stage itself");
        }
        var pre = Member(Src("Plugin/StoryCampaignSync.cs"), "static void HeistPre(");
        Expect(pre.Contains("_setHeistAdvance(heist, false)") && pre.Contains("i._host"), "Player 2's own story++ is off for that call, the host's index is the campaign");
        Expect(Member(Src("Plugin/StoryCampaignSync.cs"), "static Exception HeistFin(").Contains("_setHeistAdvance(__state, true)"), "original flag restored");
    }

    static void CreatureDecisions()
    {
        Expect(CreatureRules.Target(0, false, 1, true, 10, 2, false, 0) == 1, "alone");
        Expect(CreatureRules.Target(1, false, 1, true, 10, 2, true, 5) == 2 && CreatureRules.Target(1, false, 1, true, 10, 2, true, 8) == 1, "clearly nearer player, no flicker");
        Expect(CreatureRules.Target(2, false, 1, true, 10, 2, true, 11) == 2 && CreatureRules.Target(2, false, 1, true, 10, 2, true, 14) == 1, "back only when clearly nearer");
        Expect(CreatureRules.Target(2, true, 1, true, 1, 2, true, 40) == 2 && CreatureRules.Target(1, true, 1, true, 40, 2, true, 1) == 1, "a chase keeps its player");
        Expect(CreatureRules.Target(1, true, 1, false, 1, 2, true, 40) == 2 && CreatureRules.Target(2, true, 1, true, 9, 2, false, 1) == 1, "a player who is down or gone is no target");
        Expect(!CreatureRules.CaptureOver(3, 3, 5) && CreatureRules.CaptureOver(3, 4, 0) && CreatureRules.CaptureOver(3, 3, CreatureRules.CaptureSeconds), "capture ends with the caught player's life, bounded");
        Expect(CreatureRules.MannequinHeld(10, false, 0, 45) && !CreatureRules.MannequinHeld(90, false, 0, 45) && CreatureRules.MannequinHeld(90, true, 20, 45) && !CreatureRules.MannequinHeld(90, true, 90, 45), "either player's look holds a mannequin");
        Expect(CreatureRules.Muffled(4, true, true) && CreatureRules.Muffled(-4, true, true) && !CreatureRules.Muffled(0, true, true) && !CreatureRules.Muffled(0, false, false) && CreatureRules.Muffled(0, true, false) && CreatureRules.Muffled(0, false, true), "original floor / wall table");
    }

    static void CreatureWire()
    {
        Expect(NerKinds.Regional(NerKind.Creature) && !NerKinds.Police(NerKind.Creature) && NerKinds.Valid((byte)NerKind.Creature) && !NerKinds.Valid(9) && NerKinds.Count == 9, "kind");
        var w = new LiteNetLib.Utils.NetDataWriter();
        new NerState { Kind = NerKind.Creature, Id = 77, Life = 1, Flags = NerFlags.Active | CreatureBits.Rage, X = 1, Y = 2, Z = 3, Peace = 90, Engaged = 2 }.Write(w);
        NerState s; Expect(NerState.TryRead(new LiteNetLib.Utils.NetDataReader(w.CopyData()), out s) && s.Kind == NerKind.Creature && s.Has(CreatureBits.Rage) && s.Engaged == 2 && s.Peace == 90, "state");
        ushort own = CreatureBits.Chasing | CreatureBits.Rage | CreatureBits.Caught | CreatureBits.SeesPlayer;
        Expect((own & (NerTransfer.AgentKnown | NerTransfer.AgentEnabled | 0x3F)) == 0, "no overlap with the common bits");
        var cur = new EncounterState { Life = 4 };
        Expect(EncounterRules.Accept(NerKind.Creature, NerConsequenceKind.Tazed, 4, 0, cur, false) == ConsequenceVerdict.Accept && EncounterRules.Accept(NerKind.Creature, NerConsequenceKind.Tazed, 3, 0, cur, false) == ConsequenceVerdict.StaleLife, "a capture is bound to the life it was made in");
    }

    static void CreatureIl()
    {
        var p = Types()["PriestAI"]; var upd = p.Methods.Single(m => m.Name == "Update");
        Expect(upd.Body.Instructions.Count(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "get_Count") == 1, "one list count in Update = the player sensor");
        var writes = p.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions.Select((i, k) => new { m, i, k })).Where(x => x.i.OpCode == OpCodes.Stfld && ((FieldReference)x.i.Operand).Name == "caught").ToList();
        Expect(writes.Count == 1 && writes[0].m.Name == "PlayerCaught" && writes[0].m.Body.Instructions[writes[0].k - 1].OpCode == OpCodes.Ldc_I4_1, "caught is set by the capture and never cleared");
        Expect(Types()["MannequinAI"].Fields.Any(f => f.Name == "player" && f.FieldType.Name == "Transform"), "mannequin measures its `player` transform");
        Expect(Types()["PriestSpawn"].Methods.Single(m => m.Name == "Start").Body.Instructions.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).DeclaringType.Name == "Random"), "random priest spawn per PC");
        foreach (var f in new[] { "animToPlay", "activateIfHas" }) Expect(Types()["CheckForMasks"].Fields.Any(x => x.Name == f), f);
    }

    static void CreatureWiring()
    {
        var c = Src("Plugin/NerCreatures.cs");
        Expect(Src("Plugin/NerWorld.cs").Contains("Add(\"creatures\", () => new NerCreatures());"), "installed");
        Expect(Member(c, "static bool UpdatePrefix(").Contains("NerWorld.IsObserved(__instance)"), "observer runs no decision code");
        var fin = Member(c, "static void UpdateFinalizer("); Expect(fin.Contains("NerContext.Exit(s.W)") && fin.IndexOf("_setMPlayer(e.Native, s._mannPlayer)") < fin.IndexOf("NerContext.Exit"), "every swapped input restored, also after an exception");
        Expect(Member(c, "public override void Scan(").Contains("if (region != HeistRegions.Mansion) return;") && c.Contains("scene.handle == _scene) return;"), "one search per mansion scene, none elsewhere");
        Expect(Member(c, "void Before(").Contains("CreatureRules.CaptureOver") && Member(c, "void Release(").Contains("_explore(e.Native)"), "explores again after the capture");
    }
}
