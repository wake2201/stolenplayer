// 0.1.11 C / D / E: stars on arrival, arrival position, residents after an arrest.
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class V0111Tests
{
    static partial void RegisterStars()
    {
        Run("C1 disturbance memory belongs to the player who caused it", DisturbOwner);
        Run("C2 original: HeardSoundAction calls the police from maxTimesDisturb / peaceBelow70SecondsTime of the resident", DisturbIl);
        Run("C3 wiring: turned before the original hearing code and at every target change; call source in the log", StarWiring);
        Run("B8 observer alarms (laser, gas detector) reach the simulating PC once", AlarmForward);
    }
    static partial void RegisterArrival()
    {
        Run("D1 arrival order: car, original point, teammate last", ArrivalOrderRule);
        Run("D2 arrival wiring: pose readiness, bounded wait, no property, own start angle, death respawn untouched", ArrivalWiring);
    }
    static partial void RegisterNpc()
    {
        Run("E1 a capture ends with the caught player's life, else after a bounded time", CaptureEnd);
        Run("E2 original: an armed resident never leaves its capture by itself", CaptureIl);
        Run("E3 a contact with the other player survives; only the captor is released", CaptureOther);
        Run("E4 takeover: an agent left off by the other PC restarts through the original LOD exit", Handover);
    }

    static void DisturbOwner()
    {
        var b = new DisturbBook(); float t; int d;
        t = 0; d = 4; Expect(!b.Turn(7, 1, 1, 4, ref t, ref d), "first player keeps the native history");
        t = 9f; d = -1;   // P1 alarmed it for 9 s and disturbed it five times
        Expect(b.Turn(7, 2, 1, 4, ref t, ref d) && t == 0f && d == 4, "P2's first noise finds a calm memory (log 26.12.: call after 1 s)");
        d = 2; t = 1f; Expect(b.Turn(7, 1, 1, 4, ref t, ref d) && t == 9f && d == -1, "P1's own history is kept: the next noise of P1 still calls");
        Expect(b.Turn(7, 2, 1, 4, ref t, ref d) && t == 1f && d == 2, "P2's own history is kept as well (a legitimate later call stays)");
        t = 8f; d = -1; Expect(!b.Turn(7, 2, 1, 4, ref t, ref d) && t == 8f && d == -1, "same player: the original rule alone decides");
        Expect(b.Turn(7, 2, 2, 3, ref t, ref d) && t == 0f && d == 3, "a new life starts from the scene value");
        t = 8f; d = -1; Expect(!b.Turn(8, 2, 2, 4, ref t, ref d), "residents are independent");
        Expect(!b.Turn(7, 0, 1, 4, ref t, ref d) && !b.Turn(7, 1, 0, 4, ref t, ref d), "nobody: untouched"); b.Clear(); Expect(b.Count == 0, "region left");
    }

    static void DisturbIl()
    {
        var m = Types()["AI"].Methods.Single(x => x.Name == "HeardSoundAction"); Func<string, bool> uses = n => m.Body.Instructions.Any(i => i.Operand is MemberReference && ((MemberReference)i.Operand).Name == n);
        Expect(uses("maxTimesDisturb") && uses("peaceBelow70SecondsTime") && uses("Delayed_Police_Call"), "disturbance branch"); Expect(m.Parameters.Count == 3 && m.Parameters[1].ParameterType.Name == "Boolean", "infoShow argument");
    }

    static void StarWiring()
    {
        var r = Src("Plugin/NerResidents.cs"); var pre = Member(r, "static bool DecisionPrefix(");
        Expect(pre.IndexOf("IsObserved") < pre.IndexOf("DisturbTurn") && pre.IndexOf("DisturbTurn") < pre.IndexOf("SimulatorAllows"), "simulator only, before the original");
        var sw = Member(r, "void Switched("); Expect(sw.IndexOf("DisturbTurn(o, sel)") > 0 && sw.IndexOf("DisturbTurn(o, sel)") < sw.IndexOf("Retrigger(g, sel)"), "before the new target's contact is re-applied");
        Expect(Src("Plugin/PursuitGuard.cs").Contains("NerContext.Depth > 0 ? \"\" : Origin()"), "source of a non-NPC call logged");
    }

    static void AlarmForward()
    {
        Expect(NerPerception.ActionOf("EscapeHomeAndCallCops") == NerActionKind.Escape && !NerAction.Perception(NerActionKind.Escape), "forwarded, not rate-limited as a sensor");
        var w = new LiteNetLib.Utils.NetDataWriter(); new NerAction { Region = 91, Sender = 2, Kind = NerActionKind.Escape, Key = NerKinds.Key(NerKind.Resident, 5) }.Write(w);
        var rd = new LiteNetLib.Utils.NetDataReader(w.CopyData()); rd.GetByte(); NerAction a; Expect(NerAction.TryRead(rd, out a) && a.Kind == NerActionKind.Escape && a.Region == 91, "wire");
        var r = Src("Plugin/NerResidents.cs"); Expect(r.Contains("if (_esc(o) || _escapeM == null) return;") && r.Contains("k.Value == NerActionKind.Escape) return true;"), "once; the simulator's own alarm runs the original");
        Expect(Types()["PlayerScript"].Methods.Single(m => m.Name == "TriggerEscapeForAIsGuardsNot").Body.Instructions.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "EscapeHomeAndCallCops"), "original laser alarm");
    }

    static void ArrivalOrderRule()
    {
        var o = new List<ArrivalAnchor>(); Func<string> s = () => string.Join(",", o);
        ArrivalOrder.Fill(o, false, true, true, true); Expect(s() == "RegionCar,LeavePoint,Teammate", "car first: " + s());
        ArrivalOrder.Fill(o, false, false, true, true); Expect(s() == "LeavePoint,Teammate", "no usable car: the original point: " + s());
        ArrivalOrder.Fill(o, false, false, false, true); Expect(s() == "Teammate", "last resort");
        ArrivalOrder.Fill(o, true, true, false, true); Expect(s() == "OriginalSpawn,RegionCar,Teammate", "hideout / Auto Shop: " + s());
        Expect(ArrivalOrder.CarUsable(true, false, 0) && ArrivalOrder.CarUsable(true, true, 0.2f) && !ArrivalOrder.CarUsable(true, true, 8f) && !ArrivalOrder.CarUsable(false, false, 0), "never beside a moving or unplaced car");
        var a = new List<Vec3>(); var b = new List<Vec3>(); SpawnPlanner.Ring(new Vec3(0, 0, 0), ArrivalOrder.StartAngle(1), a); SpawnPlanner.Ring(new Vec3(0, 0, 0), ArrivalOrder.StartAngle(2), b);
        Expect(Vec3.HorizontalDistance(a[0], b[0]) > 3.9f, "arriving together: opposite sides");
    }

    static void ArrivalWiring()
    {
        var v = Src("Plugin/VehicleSync.cs"); var t = Member(v, "void TryPlace(");
        Expect(t.Contains("now - _regionAt < 3.0 && (obs == null || obs.FollowRecv <= 0)") && t.IndexOf("FollowRecv <= 0") < t.IndexOf("_placed = true;\r\n            _ctx = null".Replace("\r\n", v.Contains("\r\n") ? "\r\n" : "\n")), "bounded wait before the placement");
        Expect(t.Contains("ArrivalOrder.Fill(") && t.Contains("(!fixedSpawn && OnProperty(feet))") && t.Contains("ArrivalOrder.StartAngle("), "order, property, angle");
        Expect(!Member(v, "internal bool RespawnSpot(").Contains("OnProperty") && !Src("Plugin/DeathSync.cs").Contains("ArrivalOrder"), "death respawn is separate");
        Expect(Types()["OnPossesion"].Methods.Single(m => m.Name == "Start").Body.Instructions.Any(i => (i.Operand as string) == "PossesionTrigger"), "original tag");
    }

    static void CaptureEnd()
    {
        var b = new CaptureBook(); ushort life1 = 1; Func<byte, ushort> life = p => p == 1 ? life1 : (ushort)1;
        b.Record(7, 1, 1, 10); Expect(b.Due(11, life).Count == 0, "caught, screen not shown yet"); life1 = 2;
        Expect(b.Due(11.1, life).Single() == 7 && b.Take(7) == 1 && b.Take(7) == 0 && b.Count == 0, "released once, right at the end of that life");
        b.Record(8, 2, 1, 20); Expect(b.Due(34.9, life).Count == 0 && b.Due(35, life).Count == 1, "arrest refused / player left: bounded");
    }

    static void CaptureIl()
    {
        var ai = Types()["AI"]; var set = ai.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions.Select((i, k) => new { m, i, k })).Where(x => x.i.OpCode == OpCodes.Stfld && ((FieldReference)x.i.Operand).Name == "catchedPlayer").ToList();
        Expect(set.Where(x => x.m.Body.Instructions[x.k - 1].OpCode == OpCodes.Ldc_I4_0).All(x => x.m.Name == "AllBoolsFalse"), "only AllBoolsFalse clears it");
        foreach (var n in new[] { "playedCaughtSound", "playedSpottedSound", "catchedPlayer" }) Expect(ai.Fields.Any(f => f.Name == n), n);
        foreach (var n in new[] { "catch_player", "surprised", "idling" }) Expect(Types()["SidewalkAI"].Fields.Any(f => f.Name == n), n);
        Expect(ai.Methods.Any(m => m.Name == "ChangeBehaviour" && m.Parameters.Count == 0), "ChangeBehaviour");
    }

    static void CaptureOther()
    {
        Expect(ResidentResume.KeepsOther(2, 1, true) && !ResidentResume.KeepsOther(1, 1, true) && !ResidentResume.KeepsOther(2, 1, false) && !ResidentResume.KeepsOther(0, 1, false), "other player's contact");
        var c = Src("Plugin/NerCaptures.cs"); var e = Member(c, "internal static bool EndCapture(");
        Expect(e.Contains("if (s == null || !s._captureOk || !s._catched(ai)) return false;"), "a resident already moving again is left alone"); Expect(e.IndexOf("Retrigger(g, actor); return true;") < e.IndexOf("_setPeace"), "the other player's alarm is not calmed");
        Expect(Member(c, "static void TazePrefix(").Contains("NerWorld.ApplyingConsequence) return;") && Member(c, "static void TazePrefix(").Contains("IsObserved"), "simulating PC only"); Expect(!c.Contains("FindObject"), "no scene search");
        Expect(Member(c, "internal static void Poll(").Contains("if (Book.Count == 0"), "idle cost: one comparison");
    }

    static void Handover()
    {
        Expect(ResidentResume.HandToLod(false, false, false, false, false, false), "stood still on the new PC (self-test failures 26.12.)");
        Expect(!ResidentResume.HandToLod(true, false, false, false, false, false) && !ResidentResume.HandToLod(false, true, false, false, false, false), "walking / already in the LOD path");
        Expect(!ResidentResume.HandToLod(false, false, true, false, false, false) && !ResidentResume.HandToLod(false, false, false, true, false, false) && !ResidentResume.HandToLod(false, false, false, false, true, false) && !ResidentResume.HandToLod(false, false, false, false, false, true), "asleep, seated, away, knocked out");
        var r = Member(Src("Plugin/NerResidents.cs"), "public override void SetObserved("); Expect(r.IndexOf("NerTransfer.Restore") < r.IndexOf("ResidentResume.HandToLod") && r.Contains("_setLodOff(e.Native, true)"), "after the restore");
    }
}
