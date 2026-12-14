// W11.4 phase 6 tests: source-aware taser validation, stable NPC identity for the alarm owner / escalation memory and its handover
// to the next simulating PC (MsgType 46 NpcAlarm). 0.38.3 run: client plugin.log "consequence Tazed(6) of Resident:748B6F3C for P2
// rejected: NotPursued" x2 (a resident's taser on an innocent player was dropped on the target PC).
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;
using TS2MP.Shared;

static partial class W114Tests
{
    static void Phase6()
    {
        Run("P6.01 taser source: resident / dog / pedestrian taser bound to the LIFE only (accepted without a pursuit, stale life / caught screen still rejected); remote police taser always refused; 0.38.3 replay (Resident Tazed, P2 innocent) rejected NotPursued (negative control)", TaserSource);
        Run("P6.02 NpcAlarm codec (46): round trip, bounded size, malformed (truncated / police kind / owner without life / stars out of range / too many entries) rejected", AlarmCodec);
        Run("P6.03 handover: simulator A's owner + per player-life escalation memory exported, B imports it under the SAME stable id (never lowered), calm clears; instance-id keyed 0.38.3 memory restarted at 1 star on B (negative control)", AlarmHandover);
        Run("P6.04 production: NerWorld validates with the consequence source, routes NpcAlarm, flushes WantedGate each frame; WantedGate keys owner + stars by NerResidents.KeyOf, observers never calm a simulated NPC themselves; protocol MsgType 46", WantedProductionScan);
    }

    static EncounterState Enc(ushort life, ushort pursuit, bool active) { return new EncounterState { Slot = 2, Life = life, Pursuit = pursuit, Active = active }; }

    static void TaserSource()
    {
        var innocent = Enc(5, 3, false); var pursued = Enc(5, 3, true);
        Expect(EncounterRules.Accept(NerConsequenceKind.Tazed, 5, 3, innocent, false) == ConsequenceVerdict.NotPursued, "NEGATIVE CONTROL 0.38.3 call (no source): the resident's taser on the innocent P2 was rejected NotPursued");
        Expect(EncounterRules.Accept(NerKind.Resident, NerConsequenceKind.Tazed, 5, 3, innocent, false) == ConsequenceVerdict.Accept, "resident taser on an innocent player of the current life accepted");
        Expect(EncounterRules.Accept(NerKind.Dog, NerConsequenceKind.Tazed, 5, 0, innocent, false) == ConsequenceVerdict.Accept, "dog / guard: pursuit stamp irrelevant");
        Expect(EncounterRules.Accept(NerKind.Pedestrian, NerConsequenceKind.Tazed, 5, 9, pursued, false) == ConsequenceVerdict.Accept, "pedestrian taser during a pursuit not bound to its generation");
        Expect(EncounterRules.Accept(NerKind.Resident, NerConsequenceKind.Tazed, 4, 3, innocent, false) == ConsequenceVerdict.StaleLife, "resident taser decided before the arrest rejected after the respawn");
        Expect(EncounterRules.Accept(NerKind.Resident, NerConsequenceKind.Tazed, 5, 3, innocent, true) == ConsequenceVerdict.Down, "nothing during the caught screen");
        Expect(EncounterRules.Accept(NerKind.Resident, NerConsequenceKind.Tazed, 0, 0, innocent, false) == ConsequenceVerdict.NoStamp, "unstamped rejected");
        foreach (var k in new[] { NerKind.Officer, NerKind.PoliceCar, NerKind.Helicopter })
        {
            Expect(EncounterRules.Accept(k, NerConsequenceKind.Tazed, 5, 3, innocent, false) == ConsequenceVerdict.RemotePolice, k + ": innocent never tased");
            Expect(EncounterRules.Accept(k, NerConsequenceKind.Tazed, 5, 2, pursued, false) == ConsequenceVerdict.RemotePolice, k + ": earlier pursuit rejected");
            Expect(EncounterRules.Accept(k, NerConsequenceKind.Tazed, 5, 3, pursued, false) == ConsequenceVerdict.RemotePolice, k + ": simultaneous pursuit cannot authorize remote attacks");
        }
        Expect(EncounterRules.Accept(NerKind.Resident, NerConsequenceKind.PoliceCall, 5, 0, innocent, false) == ConsequenceVerdict.Accept
            && EncounterRules.Accept(NerKind.Resident, NerConsequenceKind.Sprayed, 4, 0, innocent, false) == ConsequenceVerdict.StaleLife, "other kinds unchanged");
    }

    static byte[] AlarmBytes(NpcAlarm a) { var w = new NetDataWriter(); a.Write(w); return w.CopyData(); }
    static bool ReadAlarm(byte[] b, out NpcAlarm a, List<NpcAlarmStars> st) { var r = new NetDataReader(b); a = default(NpcAlarm); if (r.GetByte() != (byte)MsgType.NpcAlarm) return false; return NpcAlarm.TryRead(r, out a, st); }

    static void AlarmCodec()
    {
        Expect((byte)MsgType.NpcAlarm == 46, "MsgType 46");
        var stars = new List<NpcAlarmStars> { new NpcAlarmStars { Player = 1, Life = 3, Stars = 3 }, new NpcAlarmStars { Player = 2, Life = 7, Stars = 2 } };
        var a = new NpcAlarm { Kind = NerKind.Resident, Id = 0x748B6F3C, Owner = 2, Life = 7, Stars = stars };
        var b = AlarmBytes(a); var st = new List<NpcAlarmStars>(); NpcAlarm r;
        Expect(b.Length == 1 + NpcAlarm.Header + 2 * NpcAlarm.Entry && b.Length <= NpcAlarm.MaxSize, "size " + b.Length + " B");
        Expect(ReadAlarm(b, out r, st) && r.Kind == NerKind.Resident && r.Id == 0x748B6F3C && r.Owner == 2 && r.Life == 7 && r.Stars.Count == 2 && r.Stars[0].Stars == 3 && r.Stars[1].Life == 7, "round trip");
        Expect(r.Key == NerKinds.Key(NerKind.Resident, 0x748B6F3C), "key");
        var calm = AlarmBytes(new NpcAlarm { Kind = NerKind.Dog, Id = 5 });
        Expect(ReadAlarm(calm, out r, st) && r.Owner == 0 && r.Stars.Count == 0, "calm alarm (owner 0, no stars)");
        var tr = new byte[b.Length - 1]; Array.Copy(b, tr, tr.Length);
        Expect(!ReadAlarm(tr, out r, st), "truncated rejected");
        Expect(!ReadAlarm(AlarmBytes(new NpcAlarm { Kind = NerKind.Officer, Id = 1, Owner = 1, Life = 1 }), out r, st), "police kind rejected (police are pursuit units, not alarm owners)");
        Expect(!ReadAlarm(AlarmBytes(new NpcAlarm { Kind = NerKind.Resident, Id = 1, Owner = 1, Life = 0 }), out r, st), "owner without life rejected");
        Expect(!ReadAlarm(AlarmBytes(new NpcAlarm { Kind = NerKind.Resident, Id = 1, Stars = new List<NpcAlarmStars> { new NpcAlarmStars { Player = 1, Life = 1, Stars = 9 } } }), out r, st), "stars above 3 rejected");
        var bad = AlarmBytes(a); bad[1 + 1 + 4 + 1 + 2] = 9;   // count byte
        Expect(!ReadAlarm(bad, out r, st), "more entries than MaxStars rejected");
    }

    static void AlarmHandover()
    {
        ulong key = NerKinds.Key(NerKind.Resident, 0x748B6F3C); long sid = NpcIds.Stable(key);
        Expect(NpcIds.IsStable(sid) && NpcIds.NerKey(sid) == key && !NpcIds.IsStable(NpcIds.Local(-12345)) && NpcIds.Local(-12345) != sid, "stable vs local ids");
        // PC A simulates: P2 life 7 offence -> two calls escalate 1 -> 2 -> 3
        var a = new NpcStarMemory(); var encA = new NpcEncounter(); encA.Offence(2, 7);
        a.Store(sid, 2, 7, NpcStarMemory.Escalate(a.Get(sid, 2, 7))); a.Store(sid, 2, 7, NpcStarMemory.Escalate(a.Get(sid, 2, 7)));
        Expect(a.Get(sid, 2, 7) == 3, "A escalated to 3");
        var exp = new List<NpcAlarmStars>(); a.Export(sid, exp);
        var msg = AlarmBytes(new NpcAlarm { Kind = NerKind.Resident, Id = 0x748B6F3C, Owner = encA.Owner, Life = encA.Life, Stars = exp });
        // lease handover: PC B becomes the simulator, imports what A sent
        var b = new NpcStarMemory(); var encB = new NpcEncounter(); var st = new List<NpcAlarmStars>(); NpcAlarm r;
        Expect(ReadAlarm(msg, out r, st), "alarm read");
        foreach (var s in r.Stars) b.Import(NpcIds.Stable(r.Key), s); encB.Offence(r.Owner, r.Life);
        Expect(b.Get(sid, 2, 7) == 3 && encB.Owner == 2 && encB.Life == 7, "B continues: owner P2 life 7, next call 3 stars");
        Expect(b.Get(sid, 1, 7) == NpcStarMemory.Initial && b.Get(sid, 2, 8) == NpcStarMemory.Initial, "other player / next life start fresh");
        b.Import(sid, new NpcAlarmStars { Player = 2, Life = 7, Stars = 1 });
        Expect(b.Get(sid, 2, 7) == 3, "import never lowers");
        encB.Calm(); Expect(!encB.Open, "calm clears the owner");
        // 0.38.3: memory keyed by the instance id of each PC's own object
        var old = new NpcStarMemory(); old.Store(NpcIds.Local(1111), 2, 7, 3);
        Expect(old.Get(NpcIds.Local(2222), 2, 7) == NpcStarMemory.Initial, "NEGATIVE CONTROL 0.38.3: B's object has another instance id -> escalation restarted at 1 star");
    }

    static void WantedProductionScan()
    {
        var world = Src("Plugin", "NerWorld.cs");
        Expect(world.Contains("EncounterRules.Accept(NerKinds.KindOf(c.Key), c.Kind, c.Life, c.Pursuit, Enc.Own, DeathSync.LocalDown)"), "consequence validated with its source kind");
        Expect(world.Contains("type > (byte)MsgType.NpcAlarm) return;") && world.Contains("NpcAlarm.TryRead(r, out a, _alarmStars)") && world.Contains("WantedGate.OnAlarm(this, a)"), "NpcAlarm routed");
        Expect(world.Contains("WantedGate.Flush(this)"), "alarms flushed every frame");
        var wg = Src("Plugin", "WantedGate.cs");
        Expect(wg.Contains("ulong k = NerResidents.KeyOf(ai); return k != 0 ? NpcIds.Stable(k) : NpcIds.Local(u.GetInstanceID());"), "stable id");
        Expect(wg.Contains("return Stars.Get(Sid(ai), o, l);") && wg.Contains("Stars.Store(id, o, l, v); if (v != had) Dirty(id);"), "escalation memory by stable id, change exported");
        Expect(!wg.Contains("_enc.TryGetValue(Iid("), "no instance-id keyed alarm lookups left");
        Expect(wg.Contains("NerWorld.IsObserved(o)) continue;"), "observer does not calm the other PC's NPC");
        Expect(wg.Contains("Stars.Import(id, s)") && wg.Contains("x.E.Offence(a.Owner, a.Life)"), "import");
        var res = Src("Plugin", "NerResidents.cs");
        Expect(res.Contains("internal static ulong KeyOf(object ai)"), "NerResidents.KeyOf");
    }
}
