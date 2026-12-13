// W9.3.2 offline tests: one or more targeted cases per reported defect - real Shared code (rules, codecs), source glue of
// the Unity side, and original-IL facts read from the installed Assembly-CSharp with Mono.Cecil (first argument = the game's
// Managed folder). They prove rules / codecs / wiring / original facts only: gameplay is PENDING MANUAL TWO-PC QA
// (TESTING.md §68).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteNetLib.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static class W932Tests
{
    static int _passed, _failed;
    static string _managed; static AssemblyDefinition _game;

    static int Main(string[] args)
    {
        _managed = args.Length > 0 ? args[0] : null;
        Run("01 original IL: SitCar entry branch has no isPoliceChase check; isPoliceChase gates the shop branch", OriginalEntryIl);
        Run("02 entry rules: pursuit never blocks; in vehicle / caught / down block; cooldown after a post-grant cancel", EntryRulesCase);
        Run("03 entry glue: no pursuit check after the grant (passenger + driver), local pre-check before every request, seat released + cooldown on cancel", EntryGlue);
        Run("04 wanted rules: highest level of the occupants, never added, never lowered, only same car / region / scene, caught teammate ignored", WantedRulesCase);
        Run("05 wanted glue: WantedShare.Update is dispatched every frame (W9.1 regression), damage keeps its own guard, WANTED_STATS logged", WantedGlue);
        Run("06 original IL: Pickupable.<Start> spawns an unparented DiamondMarker clone (heavy only parented); only <PickingItem> and DestroyMarker destroy spawned_marker", OriginalLootMarkerIl);
        Run("07 marker glue: every mod-side Pickupable destroy runs the original DestroyMarker first; orphan audit only for destroyed items, bounded, wired + logged", MarkerGlue);
        Run("08 item motion codec: 39 B, round trip, NaN / id 0 / zero quaternion / bad kind / bad flag / wrong length refused", MotionCodec);
        Run("09 motion filter + rules: region, sequence, final, per (kind, id), bounded; owner streams only falling unreported own items; no upward snap", MotionFilterRules);
        Run("10 original IL: Drop_Item only unassigns the dropped drone; DronePickedUp assigns only when none is assigned", OriginalDroneIl);
        Run("11 motion glue: drones shareable, owner stream + final rest pose, observer kinematic + filtered, settle ends it, released", MotionGlue);
        Run("12 original IL: meat throw = Instantiate(meat_prefab) + AddForce + AddTorque after attacking; sound gate; sensor gate; DogSmellMeat can complete a mission", OriginalThrowIl);
        Run("13 throw codec + rules: 31 B event, refused malformed, rest detection, region, sound gate, bounded book, remote swing", ThrowCodecRules);
        Run("14 throw glue: local throw captured, kinematic copy of the original prefab without sensor, original sounds, Gone, wiring", ThrowGlue);
        Run("15 original IL: SecurityCamera.Update sweep fields + RotateTowards, rot1 flipped by the original, disable via DisableCamera", OriginalCameraIl);
        Run("16 camera codec + rules: 10 + 15 B per camera, capped, refused malformed, owner (record / host), change, disabled guard, sequence filter", CameraCodecRules);
        Run("17 camera glue: owner poll + heartbeat, observer writes original fields only, disables never written, wiring", CameraGlue);
        Run("18 jail rules: symmetric keep/move, candidates inside the cell, same floor, P1/P2 opposite sides, narrow cell", JailRules);
        Run("19 jail glue: no P2-only move, no A* snap, ground ray from 1 m, 0.8 m teammate clearance, reject diagnostics", JailGlue);
        Run("20 load episode timing per world loss; P2 death report carries the real region", LoadEpisodeAndDeathRegion);
        Run("21 integration: 0.36.2 / protocol 48, release packaging never overwrites a published release", VersionAndPackaging);
        Console.WriteLine("RESULT: " + _passed + " passed, " + _failed + " failed");
        if (_failed > 0) Console.WriteLine("W9.3.2 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        else Console.WriteLine("W9.3.2 TESTS PASSED (" + _passed + ")");
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    // ------------------------------------------------------------------ 1 passenger entry
    static void OriginalEntryIl()
    {
        var update = Method("PlayerScript", "Update");
        var ins = update.Body.Instructions;
        int sit = IndexOfLdstr(ins, "SitCar"); int other = IndexOfLdstr(ins, "EnterOtherCar"); int shop = IndexOfLdstr(ins, "Shop_Interact");
        Expect(sit > 0 && other > sit && shop > other, "SitCar / EnterOtherCar / Shop_Interact branches found in order");
        bool enter = false;
        for (int i = sit; i < other; i++)
        {
            var f = ins[i].Operand as FieldReference; var m = ins[i].Operand as MethodReference;
            Expect(f == null || f.Name != "isPoliceChase", "the SitCar branch reads isPoliceChase at IL_" + ins[i].Offset.ToString("x4"));
            if (m != null && m.DeclaringType.Name == "EnterCar" && m.Name == "EnterVehicle") enter = true;
        }
        Expect(enter, "the SitCar branch calls the original EnterCar.EnterVehicle");
        bool shopGate = false;
        for (int i = shop; i < shop + 8; i++) { var f = ins[i].Operand as FieldReference; if (f != null && f.Name == "isPoliceChase") shopGate = true; }
        Expect(shopGate, "isPoliceChase gates the shop interaction right after its tag compare");
        var cc = Method("CarController", "EnterVehicle");
        Expect(!cc.Body.Instructions.Any(i => { var f = i.Operand as FieldReference; return f != null && f.Name == "isPoliceChase"; }), "CarController.EnterVehicle reads no isPoliceChase");
    }

    static void EntryRulesCase()
    {
        string why;
        Expect(!EntryRules.Blocked(false, false, false, out why) && why == null, "on foot, free, alive: entry allowed (a pursuit is no parameter at all)");
        Expect(EntryRules.Blocked(true, false, false, out why) && why.Contains("vehicle"), "already in a vehicle");
        Expect(EntryRules.Blocked(false, true, false, out why) && why == "caught", "caught");
        Expect(EntryRules.Blocked(false, false, true, out why) && why.Contains("down"), "down");
        Expect(EntryRules.MayRequest(false, false, false, 10, 0, out why), "no cooldown: request");
        Expect(!EntryRules.MayRequest(false, false, false, 10, 11, out why) && why.Contains("cooldown"), "inside the cooldown: no request");
        Expect(EntryRules.MayRequest(false, false, false, 10 + EntryRules.CancelCooldown, 10 + EntryRules.CancelCooldown, out why), "cooldown over");
        Expect(!EntryRules.MayRequest(true, false, false, 100, 0, out why), "a genuine block also before the request");
    }

    static void EntryGlue()
    {
        var v = Src("Plugin", "VehicleSync.cs");
        var ride = Between(v, "void RideFrame(", "case RideStage.Seated:");
        Expect(!ride.Contains("_psChase"), "RideFrame (granted) has no pursuit check");
        Expect(ride.Contains("EntryBlocked(ps, out busy)") && ride.Contains("ReleaseSeat(t.Id)") && ride.Contains("_entryCooldownUntil = Now + EntryRules.CancelCooldown"), "post-grant block releases the seat and starts the cooldown");
        var enter = Between(v, "void EnterFrame(", "// ---- local collision");
        Expect(!enter.Contains("_psChase") && enter.Contains("EntryBlocked(ps, out busy)") && enter.Contains("_entryCooldownUntil"), "driver handoff entry: no pursuit check, genuine blocks + cooldown");
        Expect(Between(v, "void RequestRide(", "_rideRequests++").Contains("EntryAllowed(\"passenger\")"), "passenger request pre-checked locally");
        Expect(Between(v, "void RequestTake(", "_takeRequests++").Contains("EntryAllowed(\"driver\")"), "driver handoff request pre-checked locally");
        Expect(Between(v, "bool EntryBlocked(", "bool EntryAllowed(").Contains("EntryRules.Blocked(_psInVehicle(ps), _psCaught(ps), DeathSync.LocalDown"), "blocks = in vehicle, caughtUp, down");
        Expect(Between(v, "void TravelMenuKey(", "_openTravel(ps);").Contains("_psChase(ps)"), "the on-foot travel menu keeps the original pursuit refusal (PhoneButton.UseButton IL_04b5)");
    }

    // ------------------------------------------------------------------ 2 shared wanted level
    static void WantedRulesCase()
    {
        Expect(WantedRules.RaiseTo(true, true, true, false, 0, 2, 5) == 2, "P1 two stars, P2 zero: P2 raised to two");
        Expect(WantedRules.RaiseTo(true, true, true, false, 1, 3, 5) == 3, "P2 three, P1 one: P1 raised to three (not four)");
        Expect(WantedRules.RaiseTo(true, true, true, false, 3, 1, 5) == 0, "the higher occupant is never lowered");
        Expect(WantedRules.RaiseTo(true, true, true, false, 2, 2, 5) == 0, "equal levels: nothing (no recursive activation)");
        Expect(WantedRules.RaiseTo(false, true, true, false, 0, 3, 5) == 0, "different cars / on foot: no exchange");
        Expect(WantedRules.RaiseTo(true, false, true, false, 0, 3, 5) == 0 && WantedRules.RaiseTo(true, true, false, false, 0, 3, 5) == 0, "other region / scene: no exchange");
        Expect(WantedRules.RaiseTo(true, true, true, true, 0, 3, 5) == 0, "caught teammate ignored");
        Expect(WantedRules.RaiseTo(true, true, true, false, 0, 3, 2) == 2, "capped at the original StarsPolice length");
        var r = new VehicleRecord { Driver = 1, Passenger = 2, Region = 99 };
        Expect(WantedRules.SharedSeat(r, 1, 99) && WantedRules.SharedSeat(r, 2, 99), "driver + passenger of one committed record share");
        Expect(!WantedRules.SharedSeat(r, 1, 97), "other local region: no share");
        Expect(!WantedRules.SharedSeat(new VehicleRecord { Driver = 1, Passenger = 0, Region = 99 }, 1, 99), "alone in the car: no share");
        var pc = new PlayerSnapshot { Slot = 2, Stars = 3 };
        var w = new NetDataWriter(); PlayerStateCodec.Write(w, pc);
        PlayerSnapshot back; var rd = new NetDataReader(w.CopyData()); rd.GetByte();
        Expect(PlayerStateCodec.TryRead(rd, out back) && back.Stars == 3, "stars travel in the player snapshot");
    }

    static void WantedGlue()
    {
        var p = Src("Plugin", "Plugin.cs");
        int wi = p.IndexOf("if (_wanted != null && _world != null)", StringComparison.Ordinal);
        Expect(wi > 0, "wanted dispatch present");
        var block = p.Substring(wi, 260);
        Expect(block.Contains("_wanted.Update()") && !block.Contains("_damage.Update()"), "the wanted guard dispatches WantedShare.Update");
        int di = p.IndexOf("if (_damage != null && _world != null)", StringComparison.Ordinal);
        Expect(di > 0 && p.Substring(di, 200).Contains("_damage.Update()"), "damage keeps its own guard");
        Expect(p.Contains("_log.Info(\"PERF \" + _wanted.Stats)"), "WANTED_STATS in the periodic PERF lines");
        var ws = Src("Plugin", "WantedShare.cs");
        // W10.4: the W9.1 RaiseTo of the passenger PC caused the duplicate vehicle pursuit; superseded by PursuitTracker (W104 09)
        Expect(ws.Contains("_uni.Step(") && ws.Contains("_cooldown = now + 2.0"), "raise through the pure rule (W11.1 UnifiedPursuit, superseding the W10.4 PursuitTracker), 2 s cooldown");
    }

    // ------------------------------------------------------------------ 3 loot diamonds
    static void OriginalLootMarkerIl()
    {
        var pick = GameType("Pickupable"); Expect(pick != null, "Pickupable");
        var start = pick.NestedTypes.First(n => n.Name.StartsWith("<Start>")).Methods.First(m => m.Name == "MoveNext");
        var ins = start.Body.Instructions;
        int tag = IndexOfLdstr(ins, "DiamondMarker"); Expect(tag > 0, "DiamondMarker template looked up by tag");
        bool inst = false, store = false, heavyGate = false;
        for (int i = tag; i < Math.Min(ins.Count, tag + 40); i++)
        {
            var m = ins[i].Operand as MethodReference; var f = ins[i].Operand as FieldReference;
            if (m != null && m.Name == "Instantiate") inst = true;
            if (f != null && f.Name == "is_heavy_item") heavyGate = true;
            if (f != null && f.Name == "spawned_marker" && ins[i].OpCode == OpCodes.Stfld) store = true;
        }
        Expect(inst && store && heavyGate, "Instantiate -> spawned_marker, SetParent only behind is_heavy_item");
        var set = new HashSet<string>();
        foreach (var t in _game.MainModule.GetTypes()) foreach (var m in t.Methods) if (m.HasBody)
            for (int i = 0; i < m.Body.Instructions.Count; i++)
            {
                var f = m.Body.Instructions[i].Operand as FieldReference;
                if (f == null || f.Name != "spawned_marker") continue;
                for (int k = i; k < Math.Min(m.Body.Instructions.Count, i + 5); k++) { var c = m.Body.Instructions[k].Operand as MethodReference; if (c != null && c.Name == "Destroy") { set.Add(t.Name + "." + m.Name); break; } }
            }
        // the original destroys the diamond only together with its item: pickup, DestroyMarker, <Start>'s destroy_if_was_picked
        // self-destroy (IL_03d3..IL_0402) - never on its own
        Expect(set.SetEquals(new[] { "Pickupable.DestroyMarker", "<PickingItem>d__72.MoveNext", "<Start>d__68.MoveNext" }), "spawned_marker destroyed only with its item (found: " + string.Join(", ", set.ToArray()) + ")");
    }

    static void MarkerGlue()
    {
        var wi = Src("Plugin", "WorldItemSync.cs");
        var unbind = Between(wi, "void Unbind(uint id, bool destroy)", "void DropAll(");
        int dm = unbind.IndexOf("LootMarkers.DestroyLoot(", StringComparison.Ordinal), de = unbind.IndexOf("UnityEngine.Object.Destroy(b.Go)", StringComparison.Ordinal);
        Expect(dm > 0 && de > dm, "WorldItemSync.Unbind: DestroyMarker before Destroy");
        var wl = Src("Plugin", "WorldLootSync.cs");
        Expect(Between(wl, "void Remove(Component obj", "_removed++").Contains("_destroyMarker(obj)"), "WorldLoot.Remove keeps the original DestroyMarker");
        Expect(Between(wl, "object deactivated during the pickup", "UnityEngine.Object.Destroy(go)").Contains("LootMarkers.DestroyLoot("), "WorldLoot deactivated-pickup removal runs DestroyMarker");
        var mm = Src("Plugin", "LootMarkers.cs");
        var sweep = Between(mm, "void Sweep(", "void Forget(");
        int keep = sweep.IndexOf("if (p.Item != null) continue;", StringComparison.Ordinal);
        Expect(keep > 0 && keep < sweep.IndexOf("Destroy(p.Diamond.gameObject)", StringComparison.Ordinal), "a diamond whose item exists is never removed");
        Expect(mm.Contains("MaxTracked = 4096") && mm.Contains("_next = now + 1.0") && mm.Contains("MARKER orphan loot diamond of '"), "bounded, 1 s, logged");
        var p = Src("Plugin", "Plugin.cs");
        Expect(p.Contains("new LootMarkers(log)") && p.Contains("_lootMarkers.Update()") && p.Contains("Release(ref _lootMarkers, \"MARKER\")") && p.Contains("_lootMarkers.Stats"), "audit created, updated, released, MARKER_STATS");
    }


    // ------------------------------------------------------------------ 4 world-item motion + shared drone drops
    static ItemMotion Mo(uint id, uint seq, int region, bool final)
    {
        return new ItemMotion { Kind = MotionKind.WorldItem, Region = region, Id = id, Seq = seq, TimeMs = seq * 66, Pos = new Vec3(1, 95f - seq, 3), Rot = Quat16.From(0, 0.7071f, 0, 0.7071f), Final = final };
    }
    static bool RoundTrip(ItemMotion m, out ItemMotion o, Action<NetDataWriter> tamper)
    {
        var w = new NetDataWriter(); m.Write(w); if (tamper != null) tamper(w);
        var r = new NetDataReader(w.CopyData()); Expect(r.GetByte() == (byte)MsgType.ItemMotion, "type byte");
        return ItemMotion.TryRead(r, out o);
    }

    static void MotionCodec()
    {
        Expect((byte)MsgType.ItemMotion == 21 && (byte)MsgType.ThrowEvent == 22 && (byte)MsgType.CameraSweep == 23, "new message ids 21-23");
        var m = Mo(7, 3, 4, true); m.Kind = MotionKind.Projectile; ItemMotion o;
        var w = new NetDataWriter(); m.Write(w); Expect(w.Length == ItemMotion.WireSize, "wire size " + w.Length);
        Expect(RoundTrip(m, out o, null), "round trip");
        Expect(o.Kind == MotionKind.Projectile && o.Region == 4 && o.Id == 7 && o.Seq == 3 && o.TimeMs == 198 && o.Final && Math.Abs(o.Pos.Y - 92f) < 1e-4f, "fields kept");
        Expect(Math.Abs(o.RotQ.Y - 0.7071f) < 1e-3f, "rotation kept");
        Expect(!RoundTrip(Mo(0, 1, 4, false), out o, null), "id 0 refused");
        var nan = Mo(7, 1, 4, false); nan.Pos = new Vec3(float.NaN, 0, 0); Expect(!RoundTrip(nan, out o, null), "NaN refused");
        var zero = Mo(7, 1, 4, false); zero.Rot = new Quat16(); Expect(!RoundTrip(zero, out o, null), "zero quaternion refused");
        Expect(!RoundTrip(Mo(7, 1, 4, false), out o, x => x.Put((byte)0)), "trailing byte refused");
        var bad = new NetDataWriter(); Mo(7, 1, 4, false).Write(bad); var raw = bad.CopyData(); raw[1] = 9;
        var rr = new NetDataReader(raw); rr.GetByte(); Expect(!ItemMotion.TryRead(rr, out o), "unknown kind refused");
        raw = bad.CopyData(); raw[raw.Length - 1] = 2; rr = new NetDataReader(raw); rr.GetByte(); Expect(!ItemMotion.TryRead(rr, out o), "final flag 2 refused");
    }

    static void MotionFilterRules()
    {
        var f = new ItemMotionFilter();
        Expect(f.Check(Mo(5, 1, 4, false), Regions.None) == MotionVerdict.WrongRegion, "no local region: refused");
        Expect(f.Check(Mo(5, 1, 3, false), 4) == MotionVerdict.WrongRegion, "other region refused");
        Expect(f.Check(Mo(5, 2, 4, false), 4) == MotionVerdict.Follow, "first sample");
        Expect(f.Check(Mo(5, 2, 4, false), 4) == MotionVerdict.Stale && f.Check(Mo(5, 1, 4, false), 4) == MotionVerdict.Stale, "duplicate / older refused");
        Expect(f.Check(Mo(6, 1, 4, false), 4) == MotionVerdict.Follow, "second drone independent");
        var p = Mo(5, 1, 4, false); p.Kind = MotionKind.Projectile; Expect(f.Check(p, 4) == MotionVerdict.Follow, "item id and projectile id are separate keys");
        Expect(f.Check(Mo(5, 3, 4, true), 4) == MotionVerdict.Follow && f.Check(Mo(5, 9, 4, false), 4) == MotionVerdict.Ended, "nothing after the final rest pose");
        f.Forget(MotionKind.WorldItem, 5); Expect(f.Check(Mo(5, 1, 4, false), 4) == MotionVerdict.Follow, "forgotten id (unbound) starts fresh");
        for (uint i = 100; i < 100 + ItemMotionFilter.MaxTracked + 5; i++) f.Check(Mo(i, 1, 4, false), 4);
        Expect(f.Tracked <= ItemMotionFilter.MaxTracked, "bounded");
        Expect(MotionRules.OwnerStreams(true, false, false, true, false, 1), "own falling unreported item streams");
        Expect(!MotionRules.OwnerStreams(false, false, false, true, false, 1) && !MotionRules.OwnerStreams(true, true, false, true, false, 1)
            && !MotionRules.OwnerStreams(true, false, true, true, false, 1) && !MotionRules.OwnerStreams(true, false, false, false, false, 1)
            && !MotionRules.OwnerStreams(true, false, false, true, true, 1) && !MotionRules.OwnerStreams(true, false, false, true, false, MotionRules.MaxStreamSeconds),
            "never: foreign / reported / paused / body gone / kinematic / over 30 s");
        Expect(MotionRules.FollowSample(false, 46f, 95f) && !MotionRules.FollowSample(true, 46f, 95f) && MotionRules.FollowSample(true, 46f, 46.2f), "surface estimate kept until the real fall reaches it (no 95 m -> 46 m snap back up)");
        var pol = MotionRules.NewPolicy(); var q = new Quat(0, 0, 0, 1);
        Expect(pol.ShouldSend(0, new Vec3(0, 95, 0), q, VehicleStateFlags.None, 4), "first sample");
        Expect(!pol.ShouldSend(0.03, new Vec3(0, 94, 0), q, VehicleStateFlags.None, 4), "<= 15 Hz");
        Expect(pol.ShouldSend(0.07, new Vec3(0, 94, 0), q, VehicleStateFlags.None, 4), "moved after 1/15 s");
        Expect(!pol.ShouldSend(5, new Vec3(0, 94, 0), q, VehicleStateFlags.None, 4), "no heartbeat while resting (the Settle commit carries the rest pose)");
    }

    static void OriginalDroneIl()
    {
        var drop = Method("ItemID", "Drop_Item"); bool isDrone = false, unassign = false; var calls = new List<string>();
        foreach (var i in drop.Body.Instructions)
        {
            var f = i.Operand as FieldReference; var m = i.Operand as MethodReference;
            if (f != null && f.Name == "isDrone") isDrone = true;
            if (m != null && m.Name == "UnassignDrone") unassign = true;
            if (m != null && m.DeclaringType.Name == "DroneManager") calls.Add(m.Name);
        }
        Expect(isDrone && unassign, "Drop_Item: isDrone -> DroneManager.UnassignDrone");
        Expect(calls.All(c => c == "UnassignDrone"), "UnassignDrone is the only drone side effect of the original drop (" + string.Join(",", calls.ToArray()) + ")");
        var picked = Method("DroneManager", "DronePickedUp"); bool guard = false, assign = false;
        foreach (var i in picked.Body.Instructions)
        {
            var f = i.Operand as FieldReference; var m = i.Operand as MethodReference;
            if (f != null && f.Name == "assigned_drone_script") guard = true;
            if (m != null && m.Name == "AssignDrone") assign = true;
        }
        Expect(guard && assign, "DronePickedUp assigns the picked drone only when no drone is assigned");
    }

    static void MotionGlue()
    {
        var wi = Src("Plugin", "WorldItemSync.cs");
        var share = Between(wi, "bool Shareable(object item)", "// ====");
        Expect(!share.Contains("_itemDrone"), "drones are no longer excluded from shared drops");
        var settle = Between(wi, "void SettleFrame(double now, int region)", "// ======================================================================== W9.3.2 motion");
        int st = settle.IndexOf("MotionRules.OwnerStreams(", StringComparison.Ordinal), rep = settle.IndexOf("if (b.Streaming) { b.Streaming = false; if (Live) StreamPose(b, region, now, true); }", StringComparison.Ordinal);
        Expect(st > 0 && rep > settle.IndexOf("Op = ItemOp.Settle", StringComparison.Ordinal), "owner streams the original Rigidbody pose, final sample = the reported rest pose");
        Expect(settle.Contains("streams < MotionRules.MaxStreams"), "bounded streams per frame");
        var sp = Between(wi, "void StreamPose(", "void OnMessage(");
        Expect(sp.Contains("DeliveryMethod.Unreliable") && sp.Contains("b.Policy.ShouldSend(") && sp.Contains("&& !final"), "unreliable, rate-limited, final always sent");
        var om = Between(wi, "void OnMessage(", "void MotionFrame(");
        Expect(om.Contains("_mfilter.Check(m, _shownRegion)") && om.Contains("b.Own || b.Claiming || b.Go == null || b.Settled") && om.Contains("ProjectileMotion"), "observer: region + sequence filter, never own / claimed / settled items; projectiles handed on");
        Expect(Between(wi, "void Present(", "void ").Contains("if (it.Settled) EndFollow(b);"), "the Settle commit ends the stream at the exact rest pose");
        Expect(wi.Contains("if (rb != null) { rb.isKinematic = true; rb.useGravity = false; }"), "observer copy kinematic: no second physics simulation");
        Expect(Between(wi, "void Unbind(uint id, bool destroy)", "void DropAll(").Contains("_mfilter.Forget(MotionKind.WorldItem, id)"), "filter entry dropped with the item");
        Expect(wi.Contains("_node.MessageReceived += OnMessage;") && wi.Contains("_node.MessageReceived -= OnMessage;"), "subscribed and released");
    }


    // ------------------------------------------------------------------ 5 thrown Dog Meat
    static bool Calls(MethodDefinition m, string type, string name) { return m.Body.Instructions.Any(i => { var r = i.Operand as MethodReference; return r != null && r.Name == name && (type == null || r.DeclaringType.Name == type); }); }
    static bool Reads(MethodDefinition m, string field) { return m.Body.Instructions.Any(i => { var f = i.Operand as FieldReference; return f != null && f.Name == field; }); }

    static void OriginalThrowIl()
    {
        var ps = GameType("PlayerScript"); Expect(ps != null, "PlayerScript");
        var atk = ps.NestedTypes.First(n => n.Name.StartsWith("<Attack>")).Methods.First(m => m.Name == "MoveNext");
        var ins = atk.Body.Instructions;
        int anim = -1;   // the brick (102) branch uses the same animation: take the one right after "currentItem == 9"
        for (int k = 0; k < ins.Count && anim < 0; k++)
            if (ins[k].OpCode == OpCodes.Ldstr && (string)ins[k].Operand == "brick_throw_Rhand")
                for (int i = Math.Max(0, k - 6); i < k; i++) if (ins[i].OpCode == OpCodes.Ldc_I4_S && Convert.ToInt32(ins[i].Operand) == 9) anim = k;
        Expect(anim > 0, "throw animation on R_Hand in the branch of currentItem 9 (Dog Meat)");
        int inst = -1, force = -1, torque = -1, prefab = -1, attacking = -1;
        for (int i = anim; i < Math.Min(ins.Count, anim + 80); i++)
        {
            var m = ins[i].Operand as MethodReference; var f = ins[i].Operand as FieldReference;
            if (f != null && f.Name == "attacking" && attacking < 0) attacking = i;
            if (f != null && f.Name == "meat_prefab") prefab = i;
            if (m != null && m.Name == "Instantiate" && inst < 0) inst = i;
            if (m != null && m.Name == "AddForce") force = i;
            if (m != null && m.Name == "AddTorque") torque = i;
        }
        Expect(attacking > anim && prefab > attacking && inst > prefab && force > inst && torque > force, "attacking = true, then Instantiate(meat_prefab) + AddForce + AddTorque on the thrower's PC");
        var hit = Method("Dog_Meat", "OnCollisionEnter");
        Expect(Reads(hit, "canMakeSound") && Calls(hit, "Dog_Meat", "MakeSound") && hit.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldc_R4 && (float)i.Operand == 2f), "landing sound only above 2 m/s with canMakeSound");
        var upd = Method("Dog_Meat", "Update"); var ui = upd.Body.Instructions;
        Expect(ui[0].OpCode == OpCodes.Ldarg_0 && (ui[1].Operand as FieldReference).Name == "enabledSensor" && ui[2].OpCode.Code == Code.Brtrue_S, "range sensor armed only while enabledSensor is false");
        Expect(Reads(upd, "range_sensor"), "Update arms the range sensor");
        var smell = Method("AI", "DogSmellMeat");
        Expect(Calls(smell, "Mission_Item", "Mission_Complete") && Reads(smell, "got_fed_meat"), "a distracted dog can complete a mission (why the observer copy never arms its sensor)");
    }

    static void ThrowCodecRules()
    {
        var e = new ThrowEvent { Op = ThrowOp.Spawn, Kind = ThrowKind.DogMeat, Region = 4, Id = 3, Pos = new Vec3(1, 2, 3), Rot = Quat16.From(0, 0, 0, 1) };
        var w = new NetDataWriter(); e.Write(w); Expect(w.Length == ThrowEvent.WireSize, "31 B");
        var r = new NetDataReader(w.CopyData()); Expect(r.GetByte() == (byte)MsgType.ThrowEvent, "type 22"); ThrowEvent o;
        Expect(ThrowEvent.TryRead(r, out o) && o.Op == ThrowOp.Spawn && o.Kind == ThrowKind.DogMeat && o.Region == 4 && o.Id == 3 && o.Pos.Z == 3f, "round trip");
        Func<int, byte, bool> bad = (idx, val) => { var raw = w.CopyData(); raw[idx] = val; var rr = new NetDataReader(raw); rr.GetByte(); ThrowEvent x; return !ThrowEvent.TryRead(rr, out x); };
        Expect(bad(1, 0) && bad(1, 4) && bad(2, 2), "unknown op / kind refused");
        var z = e; z.Id = 0; w.Reset(); z.Write(w); r = new NetDataReader(w.CopyData()); r.GetByte(); Expect(!ThrowEvent.TryRead(r, out o), "id 0 refused");
        Expect(!ThrowRules.AtRest(0.1, true, 0f, 5), "release instant is never the rest");
        Expect(ThrowRules.AtRest(1.0, true, 3f, 0) && ThrowRules.AtRest(1.0, false, 0.05f, 0.6) && !ThrowRules.AtRest(1.0, false, 0.05f, 0.2) && !ThrowRules.AtRest(1.0, false, 4f, 0), "asleep, or slow for 0.5 s");
        Expect(ThrowRules.AtRest(ThrowRules.MaxFlightSeconds, false, 9f, 0), "bounded flight");
        Expect(ThrowRules.Show(4, 4) && !ThrowRules.Show(4, 5) && !ThrowRules.Show(Regions.None, Regions.None), "same region only");
        Expect(ThrowRules.LandingSound(2.5f, true) && !ThrowRules.LandingSound(1.9f, true) && !ThrowRules.LandingSound(5f, false), "original sound gate");
        var b = new ThrowBook<string>(2); string v;
        Expect(b.Add(1, "a") == null && b.Add(2, "b") == null && b.Add(3, "c") == "a" && b.Count == 2 && !b.TryGet(1, out v), "oldest evicted at the bound");
        Expect(b.Remove(2, out v) && v == "b" && b.Add(4, "d") == null && b.Add(5, "e") == "c", "removal keeps the order bounded");
        Expect(GearRules.SwingStarts(3, 4, 9) && !GearRules.SwingStarts(3, 4, 102) && !GearRules.SwingStarts(-1, 4, 9), "remote arm swing for the meat throw, not replayed after a rebind");
    }

    static void ThrowGlue()
    {
        var t = Src("Plugin", "ThrowSync.cs");
        var st = Between(t, "void OnStart(Component meat)", "static void HitPrefix(");
        Expect(st.Contains("_copyGo.Contains(") && st.Contains("_held(ps) != 9 || !_attacking(ps)") && st.Contains("SendEvent(ThrowOp.Spawn"), "only the local meat throw is captured (never a copy)");
        var sp = Between(t, "case ThrowOp.Spawn:", "case ThrowOp.Sound:");
        Expect(sp.Contains("_meatPrefab(ps)") && sp.Contains("rb.isKinematic = true; rb.useGravity = false;") && sp.Contains("_setEnabledSensor(meat, true)") && sp.Contains("PlayClipAtPoint(src.clip"), "observer: copy of the original prefab, kinematic, sensor never armed, original throw clip");
        Expect(Between(t, "case ThrowOp.Sound:", "case ThrowOp.Gone:").Contains("_makeSound.Invoke("), "original MakeSound on the copy");
        Expect(Between(t, "void OwnerFrame(", "void ObserverFrame(").Contains("ThrowRules.AtRest(") && t.Contains("SendEvent(ThrowOp.Gone"), "owner: stream until rest, Gone when eaten there");
        Expect(t.Contains("WorldItemSync.ProjectileMotion = OnMotion;") && t.Contains("WorldItemSync.ProjectileMotion = null;"), "projectile motion handed on by WorldItemSync");
        Expect(t.Contains("ClearCopies(region != _region ? \"region changed\""), "copies removed on a region change / when not live");
        var p = Src("Plugin", "Plugin.cs");
        Expect(p.Contains("new ThrowSync(node, log, _world)") && p.Contains("_throw.Update()") && p.Contains("Release(ref _throw, \"THROW\")") && p.Contains("_throw.Stats"), "created, updated, released, THROW_STATS");
    }


    // ------------------------------------------------------------------ 6 security-camera sweep
    static void OriginalCameraIl()
    {
        var upd = Method("SecurityCamera", "Update");
        foreach (var f in new[] { "actually_rotate", "isDisabled", "addTime", "rotateTime", "rot1", "rotatingTowards", "RotateObj", "RotateSecond", "SaveRot", "RotateSpeed" })
            Expect(Reads(upd, f), "SecurityCamera.Update uses " + f);
        Expect(Calls(upd, "Quaternion", "RotateTowards"), "sweep = RotateTowards on RotateObj.localRotation");
        bool stores = upd.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "rot1");
        Expect(stores, "Update flips rot1 itself (deterministic between batches)");
        var dis = Method("SecurityCamera", "DisableCamera");
        Expect(dis.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "isDisabled"), "disabling is DisableCamera's isDisabled (not part of the sweep)");
    }

    static void CameraCodecRules()
    {
        Expect((byte)MsgType.CameraSweep == 23, "type 23");
        var l = new List<CameraState> { new CameraState { Hash = 11, Rot = Quat16.From(0, 0.38f, 0, 0.92f), Rot1 = true, Towards = false, AddTime = 3.27f },
                                        new CameraState { Hash = 12, Rot = Quat16.From(0, 0, 0, 1), Rot1 = false, Towards = true, Disabled = true, AddTime = 0f } };
        var w = new NetDataWriter(); CameraSweepCodec.Write(w, 99, 7, l);
        Expect(w.Length == CameraSweepCodec.HeaderSize + 2 * CameraState.WireSize, "10 + 15 B per camera (" + w.Length + ")");
        var r = new NetDataReader(w.CopyData()); r.GetByte(); int reg; uint seq; var o = new List<CameraState>();
        Expect(CameraSweepCodec.TryRead(r, out reg, out seq, o) && reg == 99 && seq == 7 && o.Count == 2, "round trip");
        Expect(o[0].Hash == 11 && o[0].Rot1 && !o[0].Towards && Math.Abs(o[0].AddTime - 3.27f) < 0.011f && o[1].Towards && o[1].Disabled, "fields kept");
        var raw = w.CopyData(); raw[raw.Length - 1] ^= 0; var cut = new byte[raw.Length - 1]; Array.Copy(raw, cut, cut.Length);
        r = new NetDataReader(cut); r.GetByte(); Expect(!CameraSweepCodec.TryRead(r, out reg, out seq, o) && o.Count == 0, "truncated refused");
        raw = w.CopyData(); raw[1 + 4 + 4 + 1 + 12] = 9; r = new NetDataReader(raw); r.GetByte(); Expect(!CameraSweepCodec.TryRead(r, out reg, out seq, o), "bad flags refused");
        var many = new List<CameraState>(); for (uint i = 1; i <= 80; i++) many.Add(new CameraState { Hash = i, Rot = Quat16.From(0, 0, 0, 1) });
        w.Reset(); CameraSweepCodec.Write(w, 99, 8, many); Expect(w.Length <= 970, "capped at 64 cameras (" + w.Length + " B)");
        Expect(CameraRules.IsOwner(true, false, 0, 1) && !CameraRules.IsOwner(false, false, 0, 2), "no record: the host supplies");
        Expect(CameraRules.IsOwner(false, true, 2, 2) && !CameraRules.IsOwner(true, true, 2, 1), "region record owner supplies (authority change)");
        Expect(CameraRules.Changed(true, false, false, false) && CameraRules.Changed(true, false, true, true) && !CameraRules.Changed(true, true, true, true), "direction change detected");
        Expect(CameraRules.Apply(false, false, true, false) && !CameraRules.Apply(true, false, true, false) && !CameraRules.Apply(false, true, true, false)
            && !CameraRules.Apply(false, false, false, false) && !CameraRules.Apply(false, false, true, true), "never on the owner, a disabled or static camera, or a disabled entry");
        var f = new CameraSweepFilter();
        Expect(!f.Accept(Regions.None, 99, 1) && !f.Accept(97, 99, 1), "other region refused");
        Expect(f.Accept(99, 99, 5) && !f.Accept(99, 99, 5) && !f.Accept(99, 99, 4) && f.Accept(99, 99, 6), "newer only");
        Expect(f.Accept(97, 97, 1) && f.Accept(99, 99, 1), "region change starts fresh (new owner / reconnect)");
    }

    static void CameraGlue()
    {
        var c = Src("Plugin", "CameraSweepSync.cs");
        var rx = Between(c, "void OnMessage(", "public string Stats");
        Expect(rx.Contains("CameraRules.Apply(false, _disabled(c.C), _rotates(c.C), e.Disabled)") && rx.Contains("_filter.Accept(") && rx.Contains("|| _owner) return;"), "observer: filter, never owner, disabled guard");
        Expect(!c.Contains("_setDisabled") && !c.Contains("\"isDisabled\", ") && !c.Contains("reenable\")"), "isDisabled / reenable never written");
        var poll = Between(c, "void OwnerPoll(", "void OnMessage(");
        Expect(poll.Contains("CameraRules.Changed(") && poll.Contains("CameraRules.HeartbeatSeconds") && poll.Contains("DeliveryMethod.Unreliable"), "send on direction change + heartbeat, unreliable");
        Expect(c.Contains("wobj.TryRegionOwner(region, out owner)") && Src("Plugin", "WorldObjectSync.cs").Contains("internal bool TryRegionOwner(int region, out byte owner)"), "owner from the WOBJ region record");
        Expect(c.Contains("o.Kind != ObjectKind.SecurityCamera") && c.Contains("o.Id.Namespace != _region"), "census-identified cameras of the region only");
        var p = Src("Plugin", "Plugin.cs");
        Expect(p.Contains("new CameraSweepSync(node, log, _world)") && p.Contains("_camSweep.Update()") && p.Contains("Release(ref _camSweep, \"CAMSWEEP\")") && p.Contains("_camSweep.Stats"), "created, updated, released, CAMSWEEP_STATS");
    }


    // ------------------------------------------------------------------ 7 jail placement, load timing, death region
    static void JailRules()
    {
        var spawn = new Vec3(10, 0, 10);
        Expect(JailPlacement.KeepSpawn(false, new Vec3(10, 0, 10), spawn), "teammate not in the jail: original spawn kept");
        Expect(JailPlacement.KeepSpawn(true, new Vec3(12, 0, 10), spawn), "teammate elsewhere in the jail: original spawn kept");
        Expect(!JailPlacement.KeepSpawn(true, new Vec3(10.3f, 0, 10), spawn), "teammate on the spawn: the arriving player moves (P1 or P2)");
        var min = new Vec3(8, -1, 8); var max = new Vec3(12.5f, 3, 11.4f); var l1 = new List<Vec3>(); var l2 = new List<Vec3>();
        JailPlacement.Candidates(spawn, 1, 0, 1, true, min, max, l1); JailPlacement.Candidates(spawn, 1, 0, 2, true, min, max, l2);
        Expect(l1.Count > 40 && l1.Count <= JailPlacement.MaxCandidates, "rings + grid (" + l1.Count + ")");
        Expect(l1.All(c => JailPlacement.InsideCell(c, min, max)), "only inside the cell trigger bounds (inset 0.3 m)");
        Expect(l1.All(c => c.Y == spawn.Y), "same floor height as the spawn");
        Expect(Math.Abs(Vec3.HorizontalDistance(l1[0], spawn) - 0.5f) < 1e-3f && l1[0].X > spawn.X, "P1: nearest ring first, own right side");
        Expect(l2[0].X < spawn.X && Vec3.HorizontalDistance(l1[0], l2[0]) > 0.9f, "P2: opposite side first (simultaneous arrivals do not pick the same spot)");
        var free = new List<Vec3>(); JailPlacement.Candidates(spawn, 1, 0, 1, false, min, max, free);
        Expect(free.Count == JailPlacement.Rings.Length * JailPlacement.Directions, "no cell bounds: rings only");
        var narrow = new List<Vec3>(); JailPlacement.Candidates(spawn, 1, 0, 1, true, new Vec3(9.6f, 0, 8), new Vec3(10.4f, 0, 14), narrow);
        Expect(narrow.Count > 0 && narrow.All(c => Math.Abs(c.X - 10f) <= 0.1001f), "a narrow cell still yields spots along its length (" + narrow.Count + ")");
    }

    static void JailGlue()
    {
        var d = Src("Plugin", "DeathSync.cs");
        var ja = Between(d, "void JailArrival(UnityEngine.Object gm, object ps)", "internal static bool CellBounds(");
        Expect(!ja.Contains("LocalSlot != 2") && ja.Contains("JailPlacement.KeepSpawn(") && ja.Contains("JailPlacement.Candidates(") && ja.Contains("_vehicles.JailSpot("), "symmetric rule (no P2-only move), shared candidates, jail spot test");
        Expect(ja.Contains("Rejects()") && ja.Contains("_log.Warn(\"JAIL arrival "), "reject counts in the diagnostics");
        var v = Src("Plugin", "VehicleSync.cs");
        var js = Between(v, "internal bool JailSpot(", "// ---- W7 in-place respawn");
        Expect(!js.Contains("SnapToWalkable") && js.Contains("c + Vector3.up * 1f, Vector3.down, _hits, 2.5f") && js.Contains("> 0.6f") && js.Contains("JailPlacement.TeammateClear") && js.Contains("OverlapCapsuleNonAlloc"),
            "no A* snap, ground ray from 1 m (not through the ceiling), same floor, 0.8 m teammate clearance, free capsule");
    }

    static void LoadEpisodeAndDeathRegion()
    {
        var l = new LoadLifecycle();
        Expect(l.OnLoadBegin(10) && l.EpisodeSince == 10 && l.Episodes == 1, "a load starts an episode");
        l.OnSceneLoaded(LoadLifecycle.WorldScene); Expect(l.OnWorld(true, true), "ready");
        Expect(l.OnWorldLost(1385) && l.EpisodeSince == 1385 && l.Episodes == 2 && l.LoadingSince == 10, "world lost (jail / death transition) starts a new episode; the load start is kept for SlowLoad");
        Expect(l.OnWorld(true, true) && 1387 - l.EpisodeSince < 3, "CLIENT_WORLD_READY measures the episode (2 s), not 1377 s since the first load");
        var g = Src("Plugin", "LoadGate.cs");
        Expect(g.Contains("now - _lc.EpisodeSince") && g.Contains("_lc.OnWorldLost(now)"), "LoadGate reports per episode");
        var life = Src("Plugin", "LifeSync.cs");
        var send = Between(life, "void ClientSendDeath(", "_pendAt = Now; _pendTries++;");
        Expect(send.Contains("Region = _pendRegion") && !send.Contains("Region = 255") && life.Contains("_pendRegion = d.Region;"), "P2 death report carries the real death region");
    }


    // ------------------------------------------------------------------ 8 integration
    static void VersionAndPackaging()
    {
        Expect(ProtocolInfo.ModVersion == "0.38.4" && ProtocolInfo.ProtocolVersion == 63, "mod 0.36.2 / protocol 48 (new messages 21-23)");
        var pk = File.ReadAllText(Path.Combine(Root(), "tools", "package.ps1"));
        // QA packaging (0.38.4-QA): optional -Label for an intermediate release name; same refusal rules
        Expect(pk.Contains("param([switch]$Release, [string]$OutDir, [string]$Label)") && pk.Contains("Join-Path $BuildDir 'test-release'") && pk.Contains("RELEASE REFUSED") && pk.Contains("exit 3"), "test builds to build\test-release, -Release refuses existing artifacts");
        var b = File.ReadAllText(Path.Combine(Root(), "tools", "build.ps1"));
        int t = b.IndexOf("ALL $ran SUITES PASSED", StringComparison.Ordinal), r = b.IndexOf("package.ps1\" -Release", StringComparison.Ordinal);
        Expect(t > 0 && r > t, "-Release runs only after every suite passed");
        Expect(File.ReadAllText(Path.Combine(Root(), "tests", "package-test.ps1")).Contains(@"build\test-release\$name.zip"), "package tests read the test package");
    }

    // ------------------------------------------------------------------ helpers
    static MethodDefinition Method(string type, string name)
    {
        if (_game == null)
        {
            Expect(_managed != null && File.Exists(Path.Combine(_managed, "Assembly-CSharp.dll")), "game Managed folder required (first argument)");
            var res = new DefaultAssemblyResolver(); res.AddSearchDirectory(_managed);
            _game = AssemblyDefinition.ReadAssembly(Path.Combine(_managed, "Assembly-CSharp.dll"), new ReaderParameters { AssemblyResolver = res });
        }
        var t = _game.MainModule.GetTypes().FirstOrDefault(x => x.FullName == type);
        Expect(t != null, "original type " + type);
        var m = t.Methods.FirstOrDefault(x => x.Name == name && x.HasBody);
        Expect(m != null, "original method " + type + "." + name);
        return m;
    }
    static TypeDefinition GameType(string fullName) { Method("PlayerScript", "Update"); return _game.MainModule.GetTypes().FirstOrDefault(x => x.FullName == fullName); }
    static int IndexOfLdstr(IList<Instruction> ins, string s) { for (int i = 0; i < ins.Count; i++) if (ins[i].OpCode == OpCodes.Ldstr && (string)ins[i].Operand == s) return i; return -1; }
    static string Between(string s, string a, string b)
    {
        int i = s.IndexOf(a, StringComparison.Ordinal); if (i < 0) throw new Exception("missing: " + a);
        int j = s.IndexOf(b, i + a.Length, StringComparison.Ordinal); if (j < 0) throw new Exception("missing end: " + b);
        return s.Substring(i, j - i);
    }
    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar)); }
        throw new Exception("repository root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
}
