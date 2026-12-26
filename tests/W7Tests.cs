// W7 offline tests: cooperative in-place respawn (RespawnRules / CheckpointRing), life state + lean on the player snapshot
// (protocol 42, 36 B), respawn snap in SnapshotBuffer, jail-slot ownership (CampaignPolicy), Unity glue source scans.
// Real Shared code (src/Shared/Respawn.cs, PlayerState.cs, SnapshotBuffer.cs, Campaign.cs). In-game: TESTING.md section 60.
using System;
using System.Collections.Generic;
using System.IO;
using LiteNetLib.Utils;
using TS2MP.Shared;

static class W7Tests
{
    static int _passed, _failed;

    static int Main()
    {
        Run("01 teammate state: available / disconnected / stale / other scene / not present / down / hiding / drone / moving car", MateState);
        Run("02 anchors: Rule A teammate first, Rule B other region -> own checkpoints only, Rule C unavailable teammate, stopped car", AnchorRules);
        Run("03 candidates: bounded, within radii, two players never pick the same first point, centre last for slot 2", CandidateRules);
        Run("04 checkpoint ring: spacing, interval, capacity, newest first, reset per scene, scene start apart", Ring);
        Run("05 both players down: no teammate anchor, each uses its own checkpoints, distinct points at a shared checkpoint", BothDown);
        Run("06 snapshot codec 36 B: life + lean round trip, invalid lean -> 0, life high bits masked, drone block, short packet refused", Codec);
        Run("07 lean rules: quantize, sign (+ = left), head offset, presentation zeroed in car / hiding / drone / stale, smoothing to neutral", Lean);
        Run("08 snapshot buffer: lean interpolated, respawn (down -> alive) snaps even close by, normal steps interpolate", Buffer);
        Run("09 jail slots: ItemJail0..29 are the arrested player's own (never in the Player-2 sandbox), other keys unchanged", JailSlots);
        Run("10 Unity glue: in-place respawn before the hideout fallback, no checkpoint reload, no End_Chase, pursuit guard order, heal, drop", Glue);
        Run("11 lean / life glue + avatar: sender reads the original HeadTilt, remote spine roll visual only, neutral resets", LeanGlue);
        Run("12 performance + versions: candidate budget, 36 B at 20 Hz, current protocol and mod version", Perf);
        Run("13 story after a host scene load: save-ordering gap proven from the last original save, held longer; unexplained -> short window", StoryGap);
        Run("14 minimap markers: carrier avatar destroyed / hidden / recreated -> parked or retargeted, scene reset", Markers);
        Run("15 regional fallback: every original spawn of this region, stationary car first, no cross-region hideout, retry on failure", RegionalFallback);
        Run("16 mission integrity at runtime (source): respawn writes no authoritative state, carried object via the original DropHeavy -> tracked drop", MissionIntegrity);
        Run("17 story restore: stale index after a host load never published; committed stage restored via the original BeginStory path", StoryRestore);
        Console.WriteLine(_failed == 0 ? "W7 TESTS PASSED (" + _passed + ")" : "W7 TESTS FAILED: " + _failed + " of " + (_passed + _failed));
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action t)
    {
        try { t(); _passed++; Console.WriteLine("PASS  " + name); }
        catch (Exception ex) { _failed++; Console.WriteLine("FAIL  " + name + " :: " + ex.Message); }
    }
    static void Expect(bool c, string m) { if (!c) throw new Exception(m); }

    static TeammateView Mate(float x = 10, float z = 10)
    {
        return new TeammateView { Connected = true, HasData = true, SameScene = true, Present = true, AgeSeconds = 0.05, Feet = new Vec3(x, 0, z) };
    }

    // ---------------------------------------------------------------- 01
    static void MateState()
    {
        Expect(RespawnRules.Teammate(Mate()) == TeammateState.Available, "alive teammate in the same scene");
        var t = Mate(); t.Connected = false; Expect(RespawnRules.Teammate(t) == TeammateState.Disconnected, "disconnected");
        t = Mate(); t.HasData = false; Expect(RespawnRules.Teammate(t) == TeammateState.NoData, "no data");
        t = Mate(); t.AgeSeconds = 2.0; Expect(RespawnRules.Teammate(t) == TeammateState.NoData, "stale snapshot (loading / frozen instance)");
        t = Mate(); t.SameScene = false; Expect(RespawnRules.Teammate(t) == TeammateState.OtherScene, "other region");
        t = Mate(); t.Present = false; Expect(RespawnRules.Teammate(t) == TeammateState.NotPresent, "menu / loading");
        t = Mate(); t.Down = true; Expect(RespawnRules.Teammate(t) == TeammateState.Down, "teammate also caught");
        t = Mate(); t.Hiding = true; Expect(RespawnRules.Teammate(t) == TeammateState.Hiding, "hiding spot");
        t = Mate(); t.Drone = true; Expect(RespawnRules.Teammate(t) == TeammateState.Drone, "drone");
        t = Mate(); t.InVehicle = true; t.Speed = 12f; Expect(RespawnRules.Teammate(t) == TeammateState.MovingVehicle, "moving car");
        t = Mate(); t.InVehicle = true; t.Speed = 0.5f; Expect(RespawnRules.Teammate(t) == TeammateState.Available, "stopped car = available");
    }

    // ---------------------------------------------------------------- 02
    static void AnchorRules()
    {
        var cps = new List<Vec3> { new Vec3(50, 0, 50), new Vec3(40, 0, 40) };
        var a = new List<RespawnAnchor>();
        RespawnRules.Anchors(Mate(), cps, true, new Vec3(100, 0, 100), true, new Vec3(200, 0, 200), a);
        Expect(a.Count == 5 && a[0].Kind == AnchorKind.Teammate && a[1].Kind == AnchorKind.Checkpoint && a[1].Pos.X == 50 && a[2].Pos.X == 40
            && a[3].Kind == AnchorKind.RegionSpawn && a[4].Kind == AnchorKind.SceneStart, "Rule A: teammate -> checkpoints newest first -> region spawn -> scene start");
        Expect(!a[0].TryCenter && a[0].Radii == RespawnRules.FootRadii, "never ON the teammate (ring around it)");
        var other = Mate(); other.SameScene = false;
        RespawnRules.Anchors(other, cps, true, new Vec3(100, 0, 100), false, default(Vec3), a);
        Expect(a.Count == 3 && a[0].Kind == AnchorKind.Checkpoint, "Rule B: teammate in another region is never an anchor (no cross-region teleport)");
        foreach (var x in a) Expect(x.Kind != AnchorKind.Teammate && x.Kind != AnchorKind.TeammateVehicle, "no teammate anchor");
        var gone = Mate(); gone.Connected = false;
        RespawnRules.Anchors(gone, new List<Vec3>(), false, default(Vec3), true, new Vec3(1, 0, 1), a);
        Expect(a.Count == 1 && a[0].Kind == AnchorKind.SceneStart, "Rule C: disconnected teammate + no checkpoint -> the original placement of this scene");
        RespawnRules.Anchors(gone, null, false, default(Vec3), false, default(Vec3), a);
        Expect(a.Count == 0, "nothing in this scene -> no anchor (caller falls back to the original hideout transition)");
        var car = Mate(); car.InVehicle = true; car.Speed = 0.2f;
        RespawnRules.Anchors(car, null, false, default(Vec3), false, default(Vec3), a);
        Expect(a.Count == 1 && a[0].Kind == AnchorKind.TeammateVehicle && a[0].Radii == RespawnRules.CarRadii, "stopped car: beside the car (wider ring), never inside");
        car.Speed = 9f;
        RespawnRules.Anchors(car, cps, false, default(Vec3), false, default(Vec3), a);
        Expect(a.Count == 2 && a[0].Kind == AnchorKind.Checkpoint, "moving car: own checkpoint instead");
        RespawnRules.Anchors(true, new Vec3(7, 0, 7), Mate(), cps, null, false, default(Vec3), a);
        Expect(a.Count == 4 && a[0].Kind == AnchorKind.OwnVehicle && a[0].Pos.X == 7 && !a[0].TryCenter && a[0].Radii == RespawnRules.CarRadii
            && a[1].Kind == AnchorKind.Teammate && a[2].Kind == AnchorKind.Checkpoint, "Continue: beside the own car first (never inside), teammate only as the fallback");
        RespawnRules.Anchors(false, default(Vec3), Mate(), cps, null, false, default(Vec3), a);
        Expect(a.Count == 3 && a[0].Kind == AnchorKind.Teammate, "no own car in this scene: teammate as before");
    }

    // ---------------------------------------------------------------- 03
    static void CandidateRules()
    {
        var c1 = new List<Vec3>(); var c2 = new List<Vec3>();
        var foot = new RespawnAnchor { Kind = AnchorKind.Teammate, Pos = new Vec3(5, 2, 5), Radii = RespawnRules.FootRadii };
        RespawnRules.Candidates(foot, 1, c1); RespawnRules.Candidates(foot, 2, c2);
        Expect(c1.Count == 3 * RespawnRules.Angles && c2.Count == c1.Count, "3 rings x 8 angles");
        foreach (var p in c1) { float d = Vec3.HorizontalDistance(p, foot.Pos); Expect(d >= 1.5f && d <= 3.5f && p.Y == 2, "within the teammate ring, anchor height (ground resolved by the caller)"); }
        Expect(Vec3.HorizontalDistance(c1[0], c2[0]) > 1.0f, "the two players' first choices differ");
        var cp = new RespawnAnchor { Kind = AnchorKind.Checkpoint, Pos = new Vec3(0, 0, 0), TryCenter = true, Radii = RespawnRules.PointRadii };
        RespawnRules.Candidates(cp, 1, c1); RespawnRules.Candidates(cp, 2, c2);
        Expect(c1[0].X == 0 && c1[0].Z == 0, "slot 1 tries the exact checkpoint first");
        Expect(Vec3.HorizontalDistance(c2[0], cp.Pos) > 1f && c2[c2.Count - 1].X == 0 && c2[c2.Count - 1].Z == 0, "slot 2 tries the centre last");
        Expect(c1.Count == 1 + 2 * RespawnRules.Angles && c2.Count == c1.Count, "radius 0 ring skipped");
        int worst = 0;
        foreach (var r in new[] { RespawnRules.FootRadii, RespawnRules.CarRadii, RespawnRules.PointRadii }) worst = Math.Max(worst, 1 + r.Length * RespawnRules.Angles);
        Expect(worst <= 25 && RespawnRules.MaxCandidates == 400, "per anchor <= 25 candidates, 400 per respawn overall (teammate + 8 checkpoints + 6 regional spawns + scene start fit)");
        Expect(RespawnRules.NearAny(new Vec3(1, 0, 1), new List<Vec3> { new Vec3(2, 50, 2) }, 2f) && !RespawnRules.NearAny(new Vec3(1, 0, 1), new List<Vec3> { new Vec3(9, 0, 9) }, 2f) && !RespawnRules.NearAny(new Vec3(), null, 5f), "horizontal exclusion test");
    }

    // ---------------------------------------------------------------- 04
    static void Ring()
    {
        var r = new CheckpointRing(); var o = new List<Vec3>();
        Expect(r.Record(7, new Vec3(0, 0, 0), 10), "first");
        Expect(!r.Record(7, new Vec3(10, 0, 0), 11), "too soon (2 s interval)");
        Expect(!r.Record(7, new Vec3(1, 0, 0), 13), "too close (4 m spacing)");
        Expect(r.Record(7, new Vec3(10, 0, 0), 16), "second");
        for (int i = 2; i < 12; i++) r.Record(7, new Vec3(i * 10, 0, 0), 16 + i * 3);
        Expect(r.Count == CheckpointRing.Capacity, "capacity 8");
        r.NewestFirst(7, o); Expect(o.Count == 8 && o[0].X == 110 && o[7].X == 40, "newest first, oldest dropped");
        r.NewestFirst(8, o); Expect(o.Count == 0, "another scene never sees this scene's checkpoints");
        r.SetSceneStart(7, new Vec3(-5, 0, -5)); r.SetSceneStart(7, new Vec3(-9, 0, -9));
        Expect(r.HasSceneStart && r.SceneStart.X == -5, "scene start = the first original placement, kept once");
        r.BeginScene(9); r.NewestFirst(9, o);
        Expect(r.Count == 0 && o.Count == 0 && !r.HasSceneStart, "new scene (region change / reload): everything reset");
        r.BeginScene(9); Expect(r.Record(9, new Vec3(1, 1, 1), 0), "same scene again does not reset; new recordings allowed");
    }

    // ---------------------------------------------------------------- 05
    static void BothDown()
    {
        var mate = Mate(); mate.Down = true;
        var a = new List<RespawnAnchor>();
        var p1cps = new List<Vec3> { new Vec3(30, 0, 30) };
        RespawnRules.Anchors(mate, p1cps, false, default(Vec3), true, new Vec3(0, 0, 0), a);
        Expect(a.Count == 2 && a[0].Kind == AnchorKind.Checkpoint, "teammate down: own checkpoint, never next to the other caught player");
        var c1 = new List<Vec3>(); var c2 = new List<Vec3>();
        RespawnRules.Candidates(a[0], 1, c1); RespawnRules.Candidates(a[0], 2, c2);
        Expect(Vec3.HorizontalDistance(c1[0], c2[0]) >= RespawnRules.MinPlayerGap, "same shared checkpoint, same moment: different points");
    }

    // ---------------------------------------------------------------- 06
    static NetDataReader Bytes(PlayerSnapshot s, out int len)
    {
        var w = new NetDataWriter(); PlayerStateCodec.Write(w, s); len = w.Length;
        var r = new NetDataReader(w.CopyData()); r.GetByte(); return r;
    }

    static void Codec()
    {
        var s = new PlayerSnapshot { Slot = 2, Seq = 9, TimeMs = 450, SceneHash = 77, Pos = new Vec3(1, 2, 3), Yaw = 90, Flags = MoveFlags.Present | MoveFlags.Grounded, Held = 3, CarryItem = 12, Life = LifeFlags.Down, Lean = -73 };
        int len; PlayerSnapshot d;
        var r = Bytes(s, out len);
        Expect(len == 39 && PlayerStateCodec.WireSize == 39, "39 bytes incl. type (34 + life + lean + NPCQA2 noise block)");
        Expect(PlayerStateCodec.TryRead(r, out d) && d.Life == LifeFlags.Down && d.Lean == -73 && d.Held == 3 && d.CarryItem == 12 && d.Pos.Z == 3, "round trip");
        var w = new NetDataWriter(); PlayerStateCodec.Write(w, s); var raw = w.CopyData();
        raw[34] = 0xEF; raw[35] = unchecked((byte)(sbyte)-128);
        var rr = new NetDataReader(raw); rr.GetByte();
        Expect(PlayerStateCodec.TryRead(rr, out d) && d.Life == (LifeFlags)0x0F && d.Lean == 0, "W9: low 4 life bits (Down / Paused / Pursuit / Busy) kept, unknown high bits masked, out-of-range lean -> neutral");
        var dr = s; dr.Flags |= MoveFlags.Drone; dr.DroneItem = 400; dr.DronePos = new Vec3(5, 6, 7);
        r = Bytes(dr, out len);
        Expect(len == 39 + PlayerStateCodec.DroneBlockSize && PlayerStateCodec.TryRead(r, out d) && d.DroneItem == 400 && d.DronePos.Y == 6 && d.Lean == -73, "drone block after life + lean");
        var shortPkt = new byte[35]; Array.Copy(raw, shortPkt, 35);
        var sr = new NetDataReader(shortPkt); sr.GetByte();
        Expect(!PlayerStateCodec.TryRead(sr, out d), "34 B payload (old protocol 41 sender) refused - the version check keeps mismatched peers apart anyway");
    }

    // ---------------------------------------------------------------- 07
    static void Lean()
    {
        Expect(LeanRules.Quantize(1.7f) == 100 && LeanRules.Quantize(-2f) == -100 && LeanRules.Quantize(0.333f) == 33, "quantize clamps");
        Expect(LeanRules.Dequantize(100) == 1f && LeanRules.Dequantize(-127) == -1f && LeanRules.Dequantize(0) == 0f, "dequantize clamps");
        // HeadTilt: peaking > 0 (left) -> head local x = normal - peaking/2
        Expect(Math.Abs(LeanRules.FromHead(true, 0.1f - 0.5f, 0.1f) - 1f) < 1e-4f, "full left lean = +1");
        Expect(Math.Abs(LeanRules.FromHead(true, 0.1f + 0.25f, 0.1f) + 0.5f) < 1e-4f, "half right lean = -0.5 (original lerp measured)");
        Expect(LeanRules.FromHead(false, -0.4f, 0f) == 0f, "not leaning -> 0 even while the head lerps back");
        Expect(LeanRules.FromHead(true, -3f, 0f) == 1f, "clamped");
        var on = MoveFlags.Present | MoveFlags.Grounded;
        Expect(LeanRules.Target(0.8f, on, true) == 0.8f, "live, on foot");
        Expect(LeanRules.Target(0.8f, on | MoveFlags.InVehicle, true) == 0f && LeanRules.Target(0.8f, on | MoveFlags.Hidden, true) == 0f
            && LeanRules.Target(0.8f, on | MoveFlags.Drone, true) == 0f && LeanRules.Target(0.8f, MoveFlags.Grounded, true) == 0f && LeanRules.Target(0.8f, on, false) == 0f,
            "neutral in a vehicle, hiding, drone, not present (scene change / respawn), stale (disconnect)");
        float v = 0f; for (int i = 0; i < 30; i++) v = LeanRules.Smooth(v, 1f, 1f / 60f);
        Expect(v > 0.95f && v <= 1f, "smooth to target within 0.5 s at 60 fps");
        for (int i = 0; i < 120; i++) v = LeanRules.Smooth(v, 0f, 1f / 60f);
        Expect(v == 0f, "returns exactly to neutral");
        Expect(LeanRules.Smooth(0.5f, 0f, -1f) == 0.5f, "negative dt ignored");
        Expect(Math.Abs(LeanRules.SpineRoll(-1f) + LeanRules.MaxSpineRollDeg) < 1e-4f && LeanRules.MaxSpineRollDeg <= 30f, "roll bounded");
    }

    // ---------------------------------------------------------------- 08
    static PlayerSnapshot S(uint seq, float x, sbyte lean, LifeFlags life = LifeFlags.None)
    {
        return new PlayerSnapshot { Slot = 2, Seq = seq, TimeMs = seq * 50, SceneHash = 1, Pos = new Vec3(x, 0, 0), Flags = MoveFlags.Present | MoveFlags.Grounded, Lean = lean, Life = life };
    }

    static void Buffer()
    {
        var b = new SnapshotBuffer(); RemoteSample rs;
        b.Add(S(1, 0, 0), 1.0); b.Add(S(2, 0.1f, 100), 1.05);
        double mid = 1.05 + b.InterpolationDelay - 0.025;   // render time halfway between the two
        Expect(b.TrySample(mid, out rs) && !rs.Snapped && rs.Lean > 0.3f && rs.Lean < 0.7f, "lean interpolated (" + rs.Lean + ")");
        var c = new SnapshotBuffer();
        c.Add(S(1, 0, 0, LifeFlags.Down), 1.0); c.Add(S(2, 3f, 0), 1.05);
        Expect(c.TrySample(1.05 + c.InterpolationDelay - 0.025, out rs) && rs.Snapped && rs.Pos.X == 3f && rs.Life == LifeFlags.None, "respawn 3 m away: snapped, never walked");
        var e = new SnapshotBuffer();
        e.Add(S(1, 0, 0), 1.0); e.Add(S(2, 3f, 0), 1.05);
        Expect(e.TrySample(1.05 + e.InterpolationDelay - 0.025, out rs) && !rs.Snapped && rs.Pos.X > 0f && rs.Pos.X < 3f, "ordinary 3 m step interpolates");
        var f = new SnapshotBuffer();
        f.Add(S(1, 0, 0, LifeFlags.Down), 1.0); f.Add(S(2, 0, 0, LifeFlags.Down), 1.05);
        Expect(f.TrySample(1.05 + f.InterpolationDelay - 0.025, out rs) && rs.Life == LifeFlags.Down, "down state carried in the sample");
        PlayerSnapshot n; Expect(f.TryNewest(out n) && n.Seq == 2 && !new SnapshotBuffer().TryNewest(out n), "newest snapshot for life decisions");
    }

    // ---------------------------------------------------------------- 09
    static void JailSlots()
    {
        for (int i = 0; i < 30; i++) Expect(CampaignPolicy.Classify("ItemJail" + i) == CampaignKeyClass.PlayerOwnP1, "ItemJail" + i + " = arrested player's own");
        Expect(CampaignPolicy.Classify("ItemJail") == CampaignKeyClass.World && CampaignPolicy.Classify("ItemJailX") == CampaignKeyClass.World, "only the numbered slots");
        Expect(CampaignPolicy.Classify("Item_5") == CampaignKeyClass.PlayerOwnP1 && CampaignPolicy.Classify("Money") == CampaignKeyClass.PlayerOwnP1
            && CampaignPolicy.Classify("Story") == CampaignKeyClass.World && CampaignPolicy.Classify("CurrentLocation") == CampaignKeyClass.Position, "existing classes unchanged");
    }

    // ---------------------------------------------------------------- 10
    static void Glue()
    {
        var d = Src("Plugin", "DeathSync.cs");
        string lc = Between(d, "void Respawn(object gm)", "// ---- W7 in-place respawn ----");
        string oc = Between(d, "bool OnLoadCheckpoint(object gm)", "        void Respawn(object gm)");   // W9: the rollback section between them was removed
        Expect(lc.IndexOf("RespawnInPlace(gm, co, out why)", StringComparison.Ordinal) >= 0 && lc.IndexOf("RespawnInPlace(", StringComparison.Ordinal) < lc.IndexOf("_selectHideout.Invoke(gm, null);", StringComparison.Ordinal),
            "in-place respawn first, original hideout transition only as the fallback");
        Expect(!oc.Contains("return true") && !d.Contains("\"End_Chase\"") && !d.Contains("_loadCheckpoint.Invoke"), "never the checkpoint reload, never End_Chase (no escape credit)");
        string ep = Between(d, "string EndPersonalPursuit(object ps)", "static List<object> Snapshot");
        Expect(ep.IndexOf("_psSetChase(ps, false)", StringComparison.Ordinal) < ep.IndexOf("_copBack(c)", StringComparison.Ordinal) && ep.Contains("_carAway(c)"),
            "isPoliceChase cleared BEFORE the original call-off (End_Chase returns at its guard)");
        string rs = Between(d, "void Restore(object gm, object ps, GameObject caughtObj)", "string DropCarried");
        Expect(rs.Contains("_gmSetCaught(gm, false)") && rs.Contains("_psSetCaughtUp(ps, false)") && rs.Contains("_psHeal(ps)") && rs.Contains("pmb.enabled = true") && rs.Contains("pcb.enabled = true")
            && rs.Contains("caughtObj.SetActive(false)") && rs.Contains("DropCarried(ps)"), "restores exactly what GotCaught / GetTazed set, original heal, carried object dropped");
        string ip = Between(d, "bool RespawnInPlace(object gm, GameObject caughtObj, out string why)", "void CollectPolice");
        Expect(ip.Contains("RespawnRules.MaxCandidates") && ip.Contains("_vehicles.RespawnSpot(") && ip.Contains("_vehicles.ReleaseSeatForRespawn(") && ip.Contains("_ep.Complete()"),
            "bounded validated search, vehicle seat released through the original exit, episode closed");
        Expect(ip.Contains("_vehicles.RegionSpawnPoints(here, _spawns)") && ip.Contains("\"RESPAWN begin \""), "all original regional spawns of this scene, diagnostics");
        Expect(!d.Contains("GUI.") && !d.Contains("OnGUI") && !d.Contains("SaveGameNewSystem") && !d.Contains("timeScale = 1"), "no mod UI, no save, no global timeScale override (pre-caught value restored)");
        string tc = Between(d, "void TrackCheckpoints(", "public string Stats");
        Expect(tc.Contains("_psCanSave(ps)") && tc.Contains("isGrounded") && tc.Contains("_psInVehicle(ps)") && tc.Contains("Now < _nextCp"), "checkpoints only where the ORIGINAL allows a save, grounded on foot, 2 Hz");
        var v = Src("Plugin", "VehicleSync.cs");
        Expect(v.Contains("internal bool RespawnSpot(") && v.Contains("internal string ReleaseSeatForRespawn(") && v.Contains("\"SpawnHideoutPlayer\""), "vehicle helpers on the original spawn / exit paths");
        var pl = Src("Plugin", "Plugin.cs");
        Expect(pl.Contains("_death = new DeathSync(node, log, _world, _sync, _vehicles)"), "constructed with player + vehicle systems");
    }

    // ---------------------------------------------------------------- 11
    static void LeanGlue()
    {
        var p = Src("Plugin", "PlayerSync.cs");
        Expect(p.Contains("\"HeadTilt\"") && p.Contains("LeanRules.FromHead(") && p.Contains("s.Lean = ReadLean(flags)") && p.Contains("s.Life = (LifeFlags)(LifeSync.LocalBits | (DeathSync.LocalDown ? (byte)LifeFlags.Down : (byte)0))"), "sender: original HeadTilt state, W9 life bits (LifeSync.LocalBits incl. Down)");
        Expect(p.Contains("LeanRules.Target(sample.Lean, sample.Flags") && p.Contains("ApplyLean("), "receiver: presentation target from the interpolated sample");
        var a = Src("Plugin", "RemoteAvatar.cs");
        Expect(a.Contains("\"mixamorig:Spine\"") && a.Contains("public void ApplyLean(float target, float dt)"), "avatar: spine roll");
        string al = Between(a, "public void ApplyLean(float target, float dt)", "ResolveSpine()");
        Expect(!al.Contains("transform.position") && !al.Contains("Collider"), "visual only (no position / collider change)");
    }

    // ---------------------------------------------------------------- 12
    static void Perf()
    {
        Expect(RespawnRules.MaxCandidates <= 400 && CheckpointRing.Capacity <= 8, "bounded respawn search, bounded memory");
        Expect(PlayerStateCodec.WireSize * 20 == 780, "player state 780 B/s at 20 Hz (+40 B/s for life + lean, NPCQA2 +60 B/s noise block)");
        Expect(ProtocolInfo.ProtocolVersion == 74 && ProtocolInfo.ModVersion == "0.1.12", "protocol 74 / mod 0.1.12");
    }

    // ---------------------------------------------------------------- 13
    static void StoryGap()
    {
        // host committed 20; transition save wrote 19 (advance after the save); new scene starts at 19
        Expect(StoryLoadRule.IsSaveGap(19, 20, 19) && !StoryLoadRule.IsSaveGap(18, 20, 19) && !StoryLoadRule.IsSaveGap(19, 20, -1) && !StoryLoadRule.IsSaveGap(20, 20, 20), "gap proven only by local == saved < committed");
        Expect(StoryLoadRule.Decide(19, true, 20, 0, 10, 19) == StoryLoadDecision.Hold, "known gap: still held after 10 s (the old 5 s guess would have published the rollback)");
        Expect(StoryLoadRule.Decide(19, true, 20, 0, 31, 19) == StoryLoadDecision.Restore, "known gap, no re-advance in 30 s: RESTORE the committed stage on the host - never publish the stale index");
        Expect(StoryLoadRule.Decide(18, true, 20, 0, 6, 19) == StoryLoadDecision.Restore && StoryLoadRule.Decide(18, true, 20, 0, 4, 19) == StoryLoadDecision.Hold, "unexplained lower index: held 5 s, then restored (timeout never accepts stale progression)");
        Expect(StoryLoadRule.Decide(20, true, 20, 0, 0, 19) == StoryLoadDecision.Publish && StoryLoadRule.Decide(21, true, 20, 0, 0, 19) == StoryLoadDecision.Publish && StoryLoadRule.Decide(5, false, -1, 0, 0, 19) == StoryLoadDecision.Publish, "equal / ahead / nothing committed: publish at once (never a max() merge)");
        Expect(StoryLoadRule.Decide(19, true, 20, 0, 4) == StoryLoadDecision.Hold && StoryLoadRule.Decide(19, true, 20, 0, 6) == StoryLoadDecision.Restore && StoryLoadRule.Decide(19, true, 20, 0, 999, 19, false) == StoryLoadDecision.Publish, "short overload restores too; a later live lower index (not the first after the load) is the original's own change -> published");
        for (double t = 0; t < 120; t += 0.5) Expect(StoryLoadRule.Decide(19, true, 20, 0, t, 19) != StoryLoadDecision.Publish && StoryLoadRule.Decide(3, true, 20, 0, t, -1) != StoryLoadDecision.Publish, "no time at which a stale lower index is published");
        var ss = Src("Plugin", "StorySync.cs");
        Expect(ss.Contains("\"SaveGameNewSystem\", new[] { typeof(bool), typeof(float) }") && ss.Contains("static void SavePost()") && ss.Contains("_prefInt(\"Story\")") && ss.Contains("_savedForBind = _savedStory"), "host records the Story value of its last original save, captured at the scene bind");
    }

    // ---------------------------------------------------------------- 14
    static void Markers()
    {
        var m = Src("Plugin", "MissionMarkers.cs");
        string rv = Between(m, "public static void Revalidate(Transform avatar)", "public static void ResetScene()");
        Expect(rv.Contains("if (_follow.Count == 0 || !_ok) return;") && rv.Contains("activeInHierarchy") && rv.Contains("_setTarget(b, st.Targets[k])"),
            "avatar destroyed / hidden: icons parked off at their original targets; re-shown / recreated avatar: followed again");
        Expect(Between(m, "public static void Show(", "static void Unfollow").Contains("Unfollow(st)") && m.Contains("Unfollow(st);   // presentation decided"), "restored / no-carrier markers leave the follow list");
        var h = Src("Plugin", "HeavySync.cs");
        Expect(h.Contains("MissionMarkers.FollowingCount > 0) { _nextBlip = now + 0.25; MissionMarkers.Revalidate(RemoteGear.CurrentAvatar); }") && h.Contains("MissionMarkers.ResetScene();"),
            "4 Hz only while a marker follows the carrier; cleared with the scene");
        Expect(!m.Contains("GUI.") && !m.Contains("Instantiate"), "original marker components only (no new marker, no mod UI)");
    }

    // ---------------------------------------------------------------- 15
    static void RegionalFallback()
    {
        var spawns = new List<Vec3>(); for (int i = 0; i < 9; i++) spawns.Add(new Vec3(i * 20, 0, 0));
        var a = new List<RespawnAnchor>(); var gone = Mate(); gone.Connected = false;
        RespawnRules.Anchors(gone, new List<Vec3> { new Vec3(5, 0, 5) }, spawns, true, new Vec3(1, 0, 1), a);
        int rs = 0; foreach (var x in a) if (x.Kind == AnchorKind.RegionSpawn) rs++;
        Expect(a[0].Kind == AnchorKind.Checkpoint && rs == RespawnRules.MaxRegionSpawns && a[a.Count - 1].Kind == AnchorKind.SceneStart && a[1].Pos.X == 0, "checkpoint -> up to 6 original regional spawns (nearest first) -> scene start");
        int budget = 0; var c = new List<Vec3>(); foreach (var x in a) { RespawnRules.Candidates(x, 1, c); budget += c.Count; }
        var car = Mate(); car.InVehicle = true; car.Speed = 0.3f; RespawnRules.Anchors(car, null, spawns, false, default(Vec3), a);
        Expect(a[0].Kind == AnchorKind.TeammateVehicle && a[1].Kind == AnchorKind.RegionSpawn, "stationary teammate car first, then the regional spawns");
        car.Speed = 8f; RespawnRules.Anchors(car, null, spawns, false, default(Vec3), a);
        Expect(a[0].Kind == AnchorKind.RegionSpawn, "moving car: straight to the regional fallback");
        Expect(budget + 3 * 8 <= RespawnRules.MaxCandidates, "one full pass over every anchor fits the budget (" + budget + ")");
        Expect(RespawnRules.HideoutFallbackAllowed(0) && !RespawnRules.HideoutFallbackAllowed(99) && !RespawnRules.HideoutFallbackAllowed(97) && !RespawnRules.HideoutFallbackAllowed(93) && !RespawnRules.HideoutFallbackAllowed(Regions.None),
            "hideout transition only inside the hideout; Madison / Hillville / jail / unknown never moved to another region");
        var d = Src("Plugin", "DeathSync.cs");
        string lc = Between(d, "bool OnLoadCheckpoint(object gm)", "// ---- W7 in-place respawn ----");
        int g = lc.IndexOf("RespawnRules.HideoutFallbackAllowed(region)", StringComparison.Ordinal), h = lc.IndexOf("_selectHideout.Invoke(gm, null);", StringComparison.Ordinal);
        Expect(g > 0 && g < h && Between(lc, "RespawnRules.HideoutFallbackAllowed(region)", "_fallbacks++;").Contains("_ep.Failed();") && Between(lc, "RespawnRules.HideoutFallbackAllowed(region)", "_fallbacks++;").Contains("co.SetActive(true)"),
            "no spot outside the hideout: episode re-opened, caught screen kept (retry / jail / quit), SelectHideout never reached");
        Expect(Src("Plugin", "VehicleSync.cs").Contains("internal void RegionSpawnPoints(Vector3 near, List<Vec3> output)"), "regional spawns from the original leavePoints / SpawnHideoutPlayer");
    }

    // ---------------------------------------------------------------- 16
    static void MissionIntegrity()
    {
        var d = Src("Plugin", "DeathSync.cs");
        string ip = Between(d, "bool RespawnInPlace(object gm, GameObject caughtObj, out string why)", "// ---- jail / quit ----");
        // W7.2: the only Destroy is End_Chase's own removal of the "PoliceAreaUI" minimap markers (UI, no police object)
        const string areaUi = "foreach (var g in GameObject.FindGameObjectsWithTag(\"PoliceAreaUI\")) { UnityEngine.Object.Destroy(g); areas++; }";
        Expect(ip.Contains(areaUi), "stale pursuit: PoliceAreaUI markers removed as End_Chase does");
        ip = ip.Replace(areaUi, "");
        foreach (var forbidden in new[] { "_world.Host", "Registry.Set", "PublishStory", "SendTxn", "HeavyOp", "Cargo", "Advance", "SaveGameNewSystem", "LoadCheckpoint\")", "Instantiate", "Destroy(" })
            Expect(!ip.Contains(forbidden), "the in-place respawn path never touches authoritative state: no '" + forbidden + "'");
        string dc = Between(d, "string DropCarried(object ps)", "string EndPersonalPursuit");
        Expect(dc.Contains("_psSetCarrying(ps, false)") && dc.Contains("_pickDrop(p)") && dc.Contains("_psSetCarryItem(ps, null)") && !dc.Contains("AddForce"),
            "carried object: original GetTazed IL_000b..0051 order (isCarrying false, Pickupable.DropHeavy, CarryItem null), no push");
        string rs = Between(d, "void Restore(object gm, object ps, GameObject caughtObj)", "string DropCarried");
        Expect(rs.IndexOf("Time.timeScale", StringComparison.Ordinal) < rs.IndexOf("DropCarried(ps)", StringComparison.Ordinal), "time runs again before the drop (the dropped object settles)");
        var h = Src("Plugin", "HeavySync.cs");
        Expect(h.Contains("AccessTools.Method(_pickT, \"DropHeavy\", Type.EmptyTypes)") && Between(h, "void OnDropped(Component pick)", "static void TrunkPostfix").Contains("StartMoving(hit, Now, \"dropped (original DropHeavy)\")"),
            "HeavySync's DropHeavy postfix commits the drop of a leased object (stays tracked, one record)");
    }

    // ---------------------------------------------------------------- 17
    static void StoryRestore()
    {
        var ss = Src("Plugin", "StorySync.cs");
        string hb = Between(ss, "var decision = StoryLoadRule.Decide(", "if (_world.Host.PublishStory(0))");
        Expect(hb.Contains("_lastLocal == int.MinValue") && hb.Contains("RestoreCommitted(sm, local)") && hb.IndexOf("return;", hb.IndexOf("RestoreCommitted", StringComparison.Ordinal), StringComparison.Ordinal) > 0,
            "Restore never falls through to PublishStory");
        Expect(!hb.Contains("published (host state)"), "the old timeout-publish path is gone");
        string rc = Between(ss, "void RestoreCommitted(object sm, int local)", "static void SavePost()");
        Expect(rc.Contains("_scriptKey(scripts[c.Index]), c.Key") && rc.Contains("_setStory(sm, c.Index); _initiate(sm); _saveStory(sm);") && !rc.Contains("_flagSet") && !rc.Contains("Math.Max"),
            "restore = original BeginStory path at the committed stage, stage key checked, no max()");
    }

    // ---------------------------------------------------------------- helpers
    static string Between(string s, string a, string b)
    {
        int i = s.IndexOf(a, StringComparison.Ordinal); Expect(i >= 0, "marker not found: " + a);
        int j = s.IndexOf(b, i + a.Length, StringComparison.Ordinal); Expect(j > i, "end marker not found: " + b);
        return s.Substring(i, j - i);
    }
    static string Root()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && dir != null; i++) { if (Directory.Exists(Path.Combine(dir, "src")) && Directory.Exists(Path.Combine(dir, "tests"))) return dir; dir = Path.GetDirectoryName(dir.TrimEnd('\\', '/')); }
        throw new Exception("repo root not found");
    }
    static string Src(string dir, string f) { return File.ReadAllText(Path.Combine(Root(), "src", dir, f)).Replace("\r\n", "\n"); }
}
