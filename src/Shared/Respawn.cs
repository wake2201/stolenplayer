// W7: cooperative player-local respawn (Unity-free rules, unit-tested in tests/W7Tests.cs; Unity side src/Plugin/DeathSync.cs).
//
// Verified original facts (Assembly-CSharp 1.27c IL, scratch reflection dump, see internal code map section 30):
//   - GameManager.GotCaught(r) IL_0000..IL_026c sets GameManager.caught (only a scene load clears it), Time.timeScale = 0,
//     CaughtObject on, MainCanvas / StoryObject alpha 0, PlayerMotorBehavior / PlayerCameraBehavior disabled (GetComponent on
//     GameManager.Player), PS.cursorLock = false, AudioListener.volume = 0.4, CodenameAI.SendOff, DisablePhoneCamera.
//   - PlayerScript.GetTazed IL_0000..IL_00c8: DropHeavy of a carried object, caughtUp = true, hideHands = true, PMB / PCB off,
//     canAttack = false, enemyT / lookAtEnemy; PlayerScript.Update IL_9089..IL_9180 keeps PMB / PCB off every frame while
//     caughtUp and calls GotCaught(caught_reason) after taze_max_time. CollapseFromGas: caughtUp = true, GotCaught(2).
//   - Health = PlayerScript.bloodSprite.fillAmount while uiBloodObj is active (Update IL_0ce3..IL_0d67, GotCaught(5) at 0);
//     PlayerScript.Heal() (gotShotObject / uiBloodObj off, isBleeding false, fill 1) is the original full heal.
//   - Police: Police_Manager.End_Chase starts with `if (!PS.isPoliceChase) return` and otherwise runs SetTodayAsBurglarDay,
//     StoryManager.CheckPoliceEscaped, ESCAPE_COPS / GTA achievements and PS.tryToSave (an autosave): an escape, not an arrest.
//     CodenameAI.CallOffPolice (the original call-off) sends a policeman back to its car (PolicemanAI.SendBackToCar) or the
//     car away (CopCar.DriveAway -> One_Police_Less -> End_Chase at 0 stars).
//   - Vanilla position checkpoint: SaveGame.SaveGameNewSystem(savePos) writes XPlayer/YPlayer/ZPlayer from the player
//     (on foot) or CarController.leave_car_transform (seated, SavePlayerPositionNearCar). CarController.ExitRunningCar sets
//     PS.tryToSave -> PlayerScript.Update IL_0811..IL_0865 autosaves 1 s later when PlayerScript.CheckIfCanSave() and the
//     autosave toggle allow it: the last running-car exit IS a vanilla position checkpoint (with autosave on). The original
//     "may save here" test CheckIfCanSave = not in a chase, not seen by an NPC, not trespassing (isOnPossesion), not passing
//     time, not bleeding, no drone, story not block_saving, not hiding (and the car door not blocked when seated).
// Multiplayer rule (W7): a caught / dead player respawns IN PLACE (same scene, no load, no save, no checkpoint reload) at a
// validated position: beside the player's own parked car in this scene first (Continue after getting caught), else near the teammate when the teammate is alive, present, in the same scene and not in a moving car;
// otherwise at its own most recent safe checkpoint in this region (positions where the original CheckIfCanSave allowed a
// save), then the original regional spawn (leave point / the position the original placed it at on scene load). The
// original hideout transition is only the fallback when no in-scene position validates.
using System;
using System.Collections.Generic;

namespace TS2MP.Shared
{
    [Flags]
    public enum LifeFlags : byte { None = 0, Down = 1, Paused = 2, Pursuit = 4, Busy = 8 }   // W9: bits 1..3 = LifeBits (regeneration eligibility)

    // Why the teammate is not a respawn anchor (diagnostics + tests).
    public enum TeammateState : byte { Available = 0, Disconnected = 1, NoData = 2, OtherScene = 3, NotPresent = 4, Down = 5, Hiding = 6, Drone = 7, MovingVehicle = 8, NoLocalRegion = 9, Pursued = 10 }   // 10: W10 (respawn never next to a chased teammate)

    public enum AnchorKind : byte { Teammate = 0, TeammateVehicle = 1, Checkpoint = 2, RegionSpawn = 3, SceneStart = 4, OwnVehicle = 5 }   // 5: Continue respawns beside the player's own car first

    public struct RespawnAnchor
    {
        public AnchorKind Kind; public Vec3 Pos; public bool TryCenter;
        public float[] Radii;
        public override string ToString() { return Kind + " " + Pos; }
    }

    // The teammate as the respawning instance sees it (latest snapshot of the other player).
    public struct TeammateView
    {
        public bool Connected, HasData, SameScene, Present, Down, InVehicle, Hiding, Drone, Pursued;   // Pursued: W10 (LifeFlags.Pursuit of the snapshot)
        public double AgeSeconds; public float Speed; public Vec3 Feet;
        // NPCQA2: the teammate's original noise inputs (PlayerSnapshot noise block) and crouch state, for the remote NPC context
        public bool Crouching, Footsteps; public float Noise, ExtraNoise;
        // NPCPAR: PlayerMotorBehavior.isRunning (MoveFlags.Running, AI.Update IL_1f25 drain 80 vs 50) and worn shoes (NoiseShoes)
        public bool Running, Shoes;
        // 0.1.2: the teammate's own GameManager.isInJailCell (PlayerSnapshot.NoiseInJailCell)
        public bool InJailCell;
    }

    public static class RespawnRules
    {
        public static bool RepairOnFoot(bool seated, bool locked, bool hiding, bool hacking, bool down)
        {
            return !seated && !locked && !hiding && !hacking && !down;
        }
        public const double MaxSnapshotAge = 1.5;     // older = loading / frozen instance (the sender sends at 20 Hz, 2 Hz when absent)
        public const float MaxVehicleSpeed = 2.5f;    // m/s: a car slower than this counts as stopped (stand next to it)
        public const float PoliceClearance = 15f;     // m from a spawned policeman / police car, first pass
        public const float MinPlayerGap = 1.2f;       // m from the other player (no collider on the remote avatar)
        public const int MaxCandidates = 400;         // physics-tested candidates per respawn, all anchors and passes together
        public const int MaxRegionSpawns = 6;         // original leave points of this region tried (nearest first)
        public const int HideoutRegion = 0;           // CurrentLocation 0 (CampaignPolicy / GameManager.Start)
        public static readonly float[] FootRadii = { 1.6f, 2.4f, 3.4f };
        public static readonly float[] CarRadii = { 3.2f, 4.4f, 5.8f };
        public static readonly float[] PointRadii = { 0f, 1.5f, 3.0f };
        public const int Angles = 8;

        public static TeammateState Teammate(TeammateView t)
        {
            if (!t.Connected) return TeammateState.Disconnected;
            if (!t.HasData || t.AgeSeconds > MaxSnapshotAge) return TeammateState.NoData;
            if (!t.Present) return TeammateState.NotPresent;
            if (!t.SameScene) return TeammateState.OtherScene;
            if (t.Down) return TeammateState.Down;
            if (t.Pursued) return TeammateState.Pursued;   // W10: a pursued teammate is not a safe anchor (own checkpoint instead)
            if (t.Hiding) return TeammateState.Hiding;
            if (t.Drone) return TeammateState.Drone;
            if (t.InVehicle && t.Speed > MaxVehicleSpeed) return TeammateState.MovingVehicle;
            return TeammateState.Available;
        }

        // Ordered anchors: teammate (Rule A) -> own checkpoints newest first (Rule B/C) -> original regional spawn -> the
        // position the original placed this player at on scene load. Never another region (all inputs are this scene's).
        public static void Anchors(TeammateView t, IList<Vec3> checkpointsNewestFirst, bool hasRegionSpawn, Vec3 regionSpawn, bool hasSceneStart, Vec3 sceneStart, List<RespawnAnchor> output)
        {
            Anchors(t, checkpointsNewestFirst, hasRegionSpawn ? new List<Vec3> { regionSpawn } : null, hasSceneStart, sceneStart, output);
        }

        // W7.1: every original regional spawn of THIS scene (leave points nearest first, or the hideout spawn), bounded.
        public static void Anchors(TeammateView t, IList<Vec3> checkpointsNewestFirst, IList<Vec3> regionSpawnsNearestFirst, bool hasSceneStart, Vec3 sceneStart, List<RespawnAnchor> output)
        {
            Anchors(false, default(Vec3), t, checkpointsNewestFirst, regionSpawnsNearestFirst, hasSceneStart, sceneStart, output);
        }

        // Continue on the caught screen: beside the player's own (parked, same-scene) car first, then the teammate, then the
        // own checkpoints / regional spawns / scene start as before.
        public static void Anchors(bool hasVehicle, Vec3 vehicle, TeammateView t, IList<Vec3> checkpointsNewestFirst, IList<Vec3> regionSpawnsNearestFirst, bool hasSceneStart, Vec3 sceneStart, List<RespawnAnchor> output)
        {
            output.Clear();
            if (hasVehicle) output.Add(new RespawnAnchor { Kind = AnchorKind.OwnVehicle, Pos = vehicle, Radii = CarRadii });
            if (Teammate(t) == TeammateState.Available)
                output.Add(t.InVehicle ? new RespawnAnchor { Kind = AnchorKind.TeammateVehicle, Pos = t.Feet, Radii = CarRadii }
                                       : new RespawnAnchor { Kind = AnchorKind.Teammate, Pos = t.Feet, Radii = FootRadii });
            if (checkpointsNewestFirst != null)
                for (int i = 0; i < checkpointsNewestFirst.Count; i++) output.Add(new RespawnAnchor { Kind = AnchorKind.Checkpoint, Pos = checkpointsNewestFirst[i], TryCenter = true, Radii = PointRadii });
            if (regionSpawnsNearestFirst != null)
                for (int i = 0; i < regionSpawnsNearestFirst.Count && i < MaxRegionSpawns; i++) output.Add(new RespawnAnchor { Kind = AnchorKind.RegionSpawn, Pos = regionSpawnsNearestFirst[i], TryCenter = true, Radii = FootRadii });
            if (hasSceneStart) output.Add(new RespawnAnchor { Kind = AnchorKind.SceneStart, Pos = sceneStart, TryCenter = true, Radii = FootRadii });
        }

        // W7.1: nothing in this region validated. The original hideout transition is a fallback ONLY when the player already
        // is in the hideout (same region, the original's own respawn there). Anywhere else: no cross-region move - the
        // caught screen stays open (retry Continue, Go to Jail or Quit to menu).
        public static bool HideoutFallbackAllowed(int localRegion) { return localRegion == HideoutRegion; }

        // Candidate positions around one anchor. Slot 2 starts half a step rotated and skips the exact centre so two players
        // respawning at the same shared spot in the same moment never pick the same point.
        public static void Candidates(RespawnAnchor a, byte slot, List<Vec3> output)
        {
            output.Clear();
            bool center = a.TryCenter && slot != 2;
            if (center) output.Add(a.Pos);
            double start = slot == 2 ? 180.0 + 180.0 / Angles : 0.0;
            var radii = a.Radii ?? FootRadii;
            foreach (var r in radii)
            {
                if (r <= 0f) continue;
                for (int i = 0; i < Angles; i++)
                {
                    double ang = (start + i * 360.0 / Angles) * Math.PI / 180.0;
                    output.Add(new Vec3(a.Pos.X + (float)(Math.Sin(ang) * r), a.Pos.Y, a.Pos.Z + (float)(Math.Cos(ang) * r)));
                }
            }
            if (a.TryCenter && slot == 2) output.Add(a.Pos);   // still possible as the last choice
        }

        public static bool NearAny(Vec3 p, IList<Vec3> points, float radius)
        {
            if (points == null) return false;
            for (int i = 0; i < points.Count; i++) if (Vec3.HorizontalDistance(p, points[i]) < radius) return true;
            return false;
        }
    }

    // Per-player safe positions in the CURRENT region (scene). Recorded only while the original would allow a save there
    // (CheckIfCanSave) and the player stands grounded on foot; reset on every scene change (positions never cross regions).
    public sealed class CheckpointRing
    {
        public const int Capacity = 8;
        public const float MinSpacing = 4f;          // m between kept checkpoints
        public const double MinInterval = 2.0;       // s between recordings
        readonly List<Vec3> _pts = new List<Vec3>(Capacity);   // oldest first
        int _scene; bool _hasScene; double _lastAt = -1e9;
        public Vec3 SceneStart { get; private set; }
        public bool HasSceneStart { get; private set; }
        public int Count { get { return _pts.Count; } }
        public long Recorded { get; private set; }

        public void BeginScene(int sceneHash)
        {
            if (_hasScene && sceneHash == _scene) return;
            _scene = sceneHash; _hasScene = true; _pts.Clear(); _lastAt = -1e9; HasSceneStart = false;
        }

        // The original's own placement on this scene load (first grounded on-foot sample) - kept apart from the ring.
        public void SetSceneStart(int sceneHash, Vec3 p)
        {
            BeginScene(sceneHash);
            if (!HasSceneStart) { SceneStart = p; HasSceneStart = true; }
        }

        public bool Record(int sceneHash, Vec3 p, double now)
        {
            BeginScene(sceneHash);
            if (now - _lastAt < MinInterval) return false;
            if (_pts.Count > 0 && Vec3.Distance(_pts[_pts.Count - 1], p) < MinSpacing) { _lastAt = now; return false; }
            _pts.Add(p); _lastAt = now; Recorded++;
            while (_pts.Count > Capacity) _pts.RemoveAt(0);
            return true;
        }

        public void NewestFirst(int sceneHash, List<Vec3> output)
        {
            output.Clear();
            if (!_hasScene || sceneHash != _scene) return;
            for (int i = _pts.Count - 1; i >= 0; i--) output.Add(_pts[i]);
        }
    }

    // Lean replication (W7 WP6). Original: PlayerScript.leaning (Update IL_1ef3..IL_2149: "activate_peak" held, standing still,
    // not carrying / in a vehicle / on the phone ...) and HeadTilt.Update: head local position x -> -peaking/2 and roll
    // Euler(0,0,peaking*8) while leaning toward a clear side (leftClear for peaking > 0, rightClear for < 0). The sender
    // measures the ACTUAL head offset (blocked sides and the original lerp included) -> -1..1, +1 = full left lean.
    public static class LeanRules
    {
        public const float FullOffset = 0.5f;     // m: |HeadTilt head x| at full lean (peaking / 2)
        public const float MaxSpineRollDeg = 24f; // remote body roll at full lean (visual only, distributed over the spine)
        public const float RemoteRate = 10f;      // 1/s exponential smoothing on the remote avatar

        public static sbyte Quantize(float lean) { return (sbyte)Math.Max(-100, Math.Min(100, (int)Math.Round(lean * 100f))); }
        public static float Dequantize(sbyte q) { return Math.Max(-1f, Math.Min(1f, q / 100f)); }

        // headLocalX - normalX = -peaking/2 -> lean = +peaking (left positive). Not leaning -> 0 (released / never strafing).
        public static float FromHead(bool leaning, float headLocalX, float normalX)
        {
            if (!leaning) return 0f;
            float v = -(headLocalX - normalX) / FullOffset;
            return v > 1f ? 1f : v < -1f ? -1f : v;
        }

        // Remote presentation target: no lean while seated, hiding, flying a drone or when the sample is not live.
        public static float Target(float lean, MoveFlags f, bool live)
        {
            if (!live || (f & (MoveFlags.InVehicle | MoveFlags.Hidden | MoveFlags.Drone)) != 0 || (f & MoveFlags.Present) == 0) return 0f;
            return lean;
        }

        public static float Smooth(float current, float target, float dt)
        {
            float k = 1f - (float)Math.Exp(-Math.Max(0f, dt) * RemoteRate);
            float v = current + (target - current) * k;
            return Math.Abs(v) < 0.002f && target == 0f ? 0f : v;
        }

        // Roll of the avatar about its own forward axis (degrees, positive = toward its left).
        public static float SpineRoll(float lean) { return lean * MaxSpineRollDeg; }
    }
}

namespace TS2MP.Shared
{
    // W9.3.2 jail cell placement (DeathSync.JailArrival). The original has ONE prisoner spawn (GameManager.Start IL_0c9b..
    // IL_0ccc). Symmetric rule: the arriving player keeps that spawn unless the teammate stands within 0.8 m of it (then the
    // arriving player takes the nearest free spot inside the same cell). Candidates: rings 0.5 / 0.8 / 1.1 / 1.5 m x 16
    // directions (Player 2 starts on the opposite side, so two simultaneous arrivals never pick the same spot), then a 0.4 m
    // grid over the cell trigger bounds (inset 0.3 m), nearest first, inside the cell only. Pure.
    public static class JailPlacement
    {
        public const float TeammateClear = 0.8f, Inset = 0.3f, Grid = 0.4f;
        public static readonly float[] Rings = { 0.5f, 0.8f, 1.1f, 1.5f };
        public const int Directions = 16, MaxCandidates = 256;

        public static bool KeepSpawn(bool teammateHere, Vec3 teammate, Vec3 spawn) { return !teammateHere || Vec3.HorizontalDistance(teammate, spawn) >= TeammateClear; }

        public static bool InsideCell(Vec3 p, Vec3 min, Vec3 max)
        {
            return p.X >= min.X + Inset && p.X <= max.X - Inset && p.Z >= min.Z + Inset && p.Z <= max.Z - Inset;
        }

        // right = the arriving player's horizontal right axis (x, z); slot 2 starts at the opposite direction.
        public static void Candidates(Vec3 anchor, float rightX, float rightZ, int slot, bool haveCell, Vec3 min, Vec3 max, List<Vec3> output)
        {
            output.Clear();
            double start = Math.Atan2(rightZ, rightX) + (slot == 2 ? Math.PI : 0);
            foreach (var r in Rings)
                for (int a = 0; a < Directions && output.Count < MaxCandidates; a++)
                {
                    double ang = start + a * 2 * Math.PI / Directions;
                    var c = new Vec3(anchor.X + (float)(Math.Cos(ang) * r), anchor.Y, anchor.Z + (float)(Math.Sin(ang) * r));
                    if (!haveCell || InsideCell(c, min, max)) output.Add(c);
                }
            if (!haveCell) return;
            var grid = new List<Vec3>();
            for (float x = min.X + Inset; x <= max.X - Inset + 1e-4f; x += Grid)
                for (float z = min.Z + Inset; z <= max.Z - Inset + 1e-4f; z += Grid)
                {
                    var c = new Vec3(x, anchor.Y, z);
                    if (Vec3.HorizontalDistance(c, anchor) >= TeammateClear * 0.5f) grid.Add(c);
                }
            grid.Sort((p, q) => Vec3.HorizontalDistance(p, anchor).CompareTo(Vec3.HorizontalDistance(q, anchor)));
            foreach (var c in grid) { if (output.Count >= MaxCandidates) break; output.Add(c); }
        }
    }
}
