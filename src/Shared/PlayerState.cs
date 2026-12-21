// M2 player-state protocol. Unity-free (shared with offline tests). C# 5.
using System;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    [Flags]
    public enum MoveFlags : byte
    {
        None = 0,
        Present = 1,     // sender has a local player in a gameplay scene
        Grounded = 2,
        Moving = 4,
        Running = 8,
        Crouching = 16,
        InVehicle = 32,
        Hidden = 64,     // in a hiding spot
        Drone = 128      // W6B: piloting the own drone (DroneManager.activated); Pos = the standing body, drone block appended
    }

    public struct Vec3
    {
        public float X, Y, Z;
        public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public static Vec3 Lerp(Vec3 a, Vec3 b, float t) { return new Vec3(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t); }
        public static float Distance(Vec3 a, Vec3 b) { float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z; return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz); }
        public static float HorizontalDistance(Vec3 a, Vec3 b) { float dx = a.X - b.X, dz = a.Z - b.Z; return (float)Math.Sqrt(dx * dx + dz * dz); }
        public override string ToString() { return X.ToString("0.00") + "," + Y.ToString("0.00") + "," + Z.ToString("0.00"); }
    }

    // W3C/W3D presentation state carried in every movement snapshot (self-healing after loss, reconnect and scene reloads;
    // no separate event protocol). Verified IL: flashlight on = PlayerScript.torch (toggled in PlayerScript.Update IL_379c-
    // IL_3883 only with item_IDs2[3].item_amount > 0, forced off when Inventory.hasFlashlight is false, by HidePlayer and by
    // CarController.EnterVehicle); visual = PlayerScript.LightObj. Held tool = PlayerScript.currentItem (Select* methods:
    // 0 hand, 1 crowbar, 2 binoculars, 3 PDA, 4 hacking laptop, 5 baton, 6 blowtorch, 7 gas tank, 8 key fob, 9 meat,
    // 10 tranquilizer, 11 radio, 12 cloak, 99 phone, 102 brick). Heavy carry = PlayerScript.isCarrying + CarryItem
    // (Pickupable.PickUpHeavy / DropHeavy / StopCarryingItem).
    // W3.1: HasLight = owns a flashlight (item_IDs2[3].item_amount > 0) -> chest lamp shown; bits 4-7 of the wire byte carry
    // a 4-bit counter of original attacks (PlayerScript.Attack) -> one remote swing per change (protocol 18).
    [Flags]
    public enum GearFlags : byte { None = 0, Torch = 1, Carrying = 2, HasLight = 4 }

    // W3.1 presentation rules for the remote avatar's equipment (pure; RemoteGear applies them to Unity objects).
    public static class GearRules
    {
        // tool in hand: none while carrying a heavy object or seated (the original puts tools away in cars)
        public static int ToolShown(byte held, GearFlags g, bool seated) { return seated || (g & GearFlags.Carrying) != 0 ? 0 : held; }
        // W3.3: the other player's flashlight is never presented (no remote mesh / light); the HasLight/Torch bits stay on the
        // wire (protocol 19 unchanged) for diagnostics only. The local original flashlight is untouched.
        public const bool RemoteFlashlightVisual = false;
        public static bool IsMelee(int tool) { return tool == 1 || tool == 5; }   // crowbar, baton
        // one swing per counter change; never on the first sample after (re)binding (no replay after reconnect / reload)
        public const float SwingSeconds = 0.55f;
        // degrees about the avatar's right axis (negative = arm forward/up): raise overhead, strike down-forward, recover
        public static float SwingCurve(float t)
        {
            if (t <= 0f || t >= SwingSeconds) return 0f;
            if (t < 0.15f) return -150f * t / 0.15f;
            if (t < 0.32f) return -150f + 110f * (t - 0.15f) / 0.17f;
            return -40f + 40f * (t - 0.32f) / (SwingSeconds - 0.32f);
        }
        // W9.3.2: the Dog Meat throw (tool 9, PlayerScript.<Attack>d__703 IL_045a) shows the same arm swing (raise, forward release)
        public static bool IsThrow(int tool) { return tool == 9; }
        public static bool SwingStarts(int lastSeen, byte current, int tool) { return lastSeen >= 0 && lastSeen != current && (IsMelee(tool) || IsThrow(tool)); }

        // W3.2 held-tool attachment (user decision: simple attachment, no grip animation, no IK, open hand accepted):
        // the tool's long axis runs across the palm (little-finger knuckle -> index knuckle, i.e. through the closed-hand grip
        // line), the MIDDLE of the shaft sits in the palm centre (half-way between the wrist bone and the middle-finger knuckle).
        // W3.1 hung 85 % of the tool below the hand (grip 15 % from the end, 60 deg down) and lifted the upper arm 12 deg.
        public const float GripAlongShaft = 0.5f;   // 0 = one end, 1 = the other end
        public const float PalmCentre = 0.5f;       // wrist (0) -> middle-finger knuckle (1)
        public const float HoldArmLiftDeg = 0f;     // W3.1 used -12; removed (unnatural with the corrected grip)
        // Grip point in the tool's local long-axis coordinate: centre + axis * (2 * GripAlongShaft - 1) (axis = half extent).
        public static float GripOffset(float halfLength) { return halfLength * (2f * GripAlongShaft - 1f); }
    }

    // One movement snapshot. Wire size: 1 type + 1 slot + 4 seq + 4 time + 4 scene + 12 pos + 2 yaw + 1 flags
    // + 1 pitch + 1 gear + 1 held + 2 carry item + 1 life + 1 lean = 36 bytes (W7, protocol 42; 34 bytes W3..protocol 41,
    // 29 bytes before protocol 17).
    public struct PlayerSnapshot
    {
        public byte Slot;        // 1 = host, 2 = client
        public uint Seq;         // per-sender, increments by 1 per snapshot
        public uint TimeMs;      // sender monotonic clock (ms)
        public int SceneHash;    // SceneKeys.Hash of the sender's loaded-scene key
        public Vec3 Pos;         // feet position, world space
        public float Yaw;        // degrees 0..360
        public MoveFlags Flags;
        public sbyte Pitch;      // W3: camera pitch in degrees (-90..90, positive = looking down, Unity euler x)
        public GearFlags Gear;   // W3: flashlight on, carrying a heavy object; W3.1 owns a flashlight
        public byte Swing;       // W3.1: attack counter 0..15 (shares the gear byte on the wire)
        public byte Held;        // W3: PlayerScript.currentItem (0 = empty hands)
        public ushort CarryItem; // W3: item_ID + 1 of the carried heavy object (0 = none / unknown)
        public LifeFlags Life;   // W7: Down = caught / dead (the original caught screen / taze is active on the sender)
        public sbyte Lean;       // W7: measured original head lean -100..100 (+ = left), LeanRules
        // W6B drone block (only on the wire while Flags has Drone): the original drone item id and its world pose.
        public ushort DroneItem; public Vec3 DronePos; public float DroneYaw; public sbyte DronePitch, DroneRoll;
        // W9 (WP12) hideout cat block (only on the wire while the life byte has CatBit): the sender simulates the original CatAI
        // (hideout simulation owner). CatAnim bits = CatRules; CatEvents = meow counter (low nibble) + petting counter (high).
        public bool Cat; public Vec3 CatPos; public float CatYaw; public byte CatAnim, CatEvents;
        // W9.1 (WP13): the sender's own original wanted level (Police_Manager.current_stars while PlayerScript.isPoliceChase,
        // 0..3) in life byte bits 5-6 (no extra bytes on the wire). Personal level only, used to guard shared seats.
        public byte Stars;
        // NPCQA2 (protocol 68): the sender's ORIGINAL noise inputs that AI.Update reads from PlayerScript while a resident reacts to
        // this player (hearing branch IL_19b4 / IL_1a76 / IL_209c MakeNoise, IL_1ce5 / IL_1cfa extraNoiseWeight, IL_1d2e makeFootsteps).
        // Noise / ExtraNoise = value x 100 clamped to 0..255 (QuantizeNoise); NoiseBits: NoiseFootsteps.
        public byte Noise, ExtraNoise, NoiseBits;
        // NPCPAR: NoiseShoes = the sender wears shoes (PlayerScript.shoes_itemID.item_amount > 0, footstep weight x 0.6 at AI.Update
        // IL_1efd..IL_1f18); a spare bit of the existing byte (wire size unchanged)
        // 0.1.2: NoiseInJailCell = the sender's own GameManager.isInJailCell (JailCellTrigger.Update: its sensor sees THAT PC's
        // player and the cell door is closed). AI.Player_Is_Seen IL_0000..IL_0021 / AI.Update IL_1d03: a jail guard (isJailMan)
        // ignores a player sitting in the cell; read from the simulating PC's GameManager, so it must be the target's own value.
        public const byte NoiseFootsteps = 1, NoiseShoes = 2, NoiseInJailCell = 4;

        public bool Has(MoveFlags f) { return (Flags & f) != 0; }
    }

    public static class PlayerStateCodec
    {
        public const int WireSize = 39;   // NPCQA2: 36 B (W7) + noise block (MakeNoise, extraNoiseWeight, footstep bit)
        public const int DroneBlockSize = 18;   // W6B: 2 item + 12 pos + 2 yaw + 1 pitch + 1 roll, only when Flags has Drone
        public const int CatBlockSize = 16;     // W9: 12 pos + 2 yaw + 1 anim + 1 events, only when the life byte has CatBit
        public const byte CatBit = 0x10;        // W9: life byte bit 4 (bits 0-3 = LifeFlags / LifeBits)
        public const int StarsShift = 5; public const byte StarsMask = 0x60;   // W9.1: life byte bits 5-6 = wanted stars 0..3

        public static void Write(NetDataWriter w, PlayerSnapshot s)
        {
            w.Put((byte)MsgType.PlayerState);
            w.Put(s.Slot);
            w.Put(s.Seq);
            w.Put(s.TimeMs);
            w.Put(s.SceneHash);
            w.Put(s.Pos.X); w.Put(s.Pos.Y); w.Put(s.Pos.Z);
            w.Put(QuantizeYaw(s.Yaw));
            w.Put((byte)s.Flags);
            w.Put(s.Pitch); w.Put((byte)(((byte)s.Gear & 0x0F) | ((s.Swing & 0x0F) << 4))); w.Put(s.Held); w.Put(s.CarryItem);
            w.Put((byte)(((byte)s.Life & 0x0F) | (s.Cat ? CatBit : 0) | ((Math.Min(s.Stars, (byte)3) << StarsShift) & StarsMask))); w.Put(s.Lean);
            w.Put(s.Noise); w.Put(s.ExtraNoise); w.Put(s.NoiseBits);
            if (s.Has(MoveFlags.Drone))
            {
                w.Put(s.DroneItem); w.Put(s.DronePos.X); w.Put(s.DronePos.Y); w.Put(s.DronePos.Z);
                w.Put(QuantizeYaw(s.DroneYaw)); w.Put(s.DronePitch); w.Put(s.DroneRoll);
            }
            if (s.Cat) { w.Put(s.CatPos.X); w.Put(s.CatPos.Y); w.Put(s.CatPos.Z); w.Put(QuantizeYaw(s.CatYaw)); w.Put(s.CatAnim); w.Put(s.CatEvents); }
        }

        // Reader positioned after the MsgType byte.
        public static bool TryRead(NetDataReader r, out PlayerSnapshot s)
        {
            s = new PlayerSnapshot();
            if (r.AvailableBytes < WireSize - 1) return false;
            s.Slot = r.GetByte();
            s.Seq = r.GetUInt();
            s.TimeMs = r.GetUInt();
            s.SceneHash = r.GetInt();
            s.Pos = new Vec3(r.GetFloat(), r.GetFloat(), r.GetFloat());
            s.Yaw = DequantizeYaw(r.GetUShort());
            s.Flags = (MoveFlags)r.GetByte();
            s.Pitch = r.GetSByte(); byte g = r.GetByte(); s.Gear = (GearFlags)(g & 7); s.Swing = (byte)(g >> 4); s.Held = r.GetByte(); s.CarryItem = r.GetUShort();
            byte lb = r.GetByte(); s.Life = (LifeFlags)(lb & 0x0F); s.Cat = (lb & CatBit) != 0; s.Stars = (byte)((lb & StarsMask) >> StarsShift); s.Lean = r.GetSByte(); if (s.Lean < -100 || s.Lean > 100) s.Lean = 0;   // W9: + LifeBits Paused / Pursuit / Busy
            s.Noise = r.GetByte(); s.ExtraNoise = r.GetByte(); s.NoiseBits = r.GetByte();
            if (s.Has(MoveFlags.Drone))
            {
                if (r.AvailableBytes < DroneBlockSize) return false;
                s.DroneItem = r.GetUShort(); s.DronePos = new Vec3(r.GetFloat(), r.GetFloat(), r.GetFloat());
                s.DroneYaw = DequantizeYaw(r.GetUShort()); s.DronePitch = r.GetSByte(); s.DroneRoll = r.GetSByte();
            }
            if (s.Cat)
            {
                if (r.AvailableBytes < CatBlockSize) return false;
                s.CatPos = new Vec3(r.GetFloat(), r.GetFloat(), r.GetFloat()); s.CatYaw = DequantizeYaw(r.GetUShort()); s.CatAnim = r.GetByte(); s.CatEvents = r.GetByte();
            }
            return true;
        }

        public static sbyte QuantizeAngle(float euler) { float a = euler > 180f ? euler - 360f : euler; return (sbyte)Math.Max(-127, Math.Min(127, (int)Math.Round(a))); }

        public static sbyte QuantizePitch(float eulerX)
        {
            float p = eulerX > 180f ? eulerX - 360f : eulerX;
            return (sbyte)Math.Max(-90, Math.Min(90, (int)Math.Round(p)));
        }

        public static ushort QuantizeYaw(float deg)
        {
            float d = deg % 360f; if (d < 0) d += 360f;
            return (ushort)Math.Round(d / 360f * 65535f);
        }

        public static float DequantizeYaw(ushort q) { return q / 65535f * 360f; }

        // NPCQA2: original PlayerScript noise floats on the wire (x 100, 0..2.55; the original thresholds are 0.4 / 0.7)
        public static byte QuantizeNoise(float v) { return (byte)(float.IsNaN(v) || v <= 0f ? 0 : v >= 2.55f ? 255 : (int)(v * 100f + 0.5f)); }
        public static float DequantizeNoise(byte q) { return q / 100f; }
    }

    // Reliable: sent on connect and whenever the sender's scene key or presence changes (for logs/overlay).
    public sealed class SceneInfo
    {
        public byte Slot;
        public int SceneHash;
        public string SceneKey = "";
        public bool Present;

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.SceneInfo);
            w.Put(Slot); w.Put(SceneHash); w.Put(SceneKey ?? ""); w.Put(Present);
        }

        public static bool TryRead(NetDataReader r, out SceneInfo s)
        {
            s = new SceneInfo();
            byte slot; int hash; string key; bool present;
            if (!r.TryGetByte(out slot) || !r.TryGetInt(out hash) || !r.TryGetString(out key) || !r.TryGetBool(out present)) return false;
            s.Slot = slot; s.SceneHash = hash; s.SceneKey = key; s.Present = present;
            return true;
        }
    }

    public static class SceneKeys
    {
        // Deterministic FNV-1a (string.GetHashCode is not stable across runtimes/processes).
        public static int Hash(string key)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (char c in key ?? "") { h ^= c; h *= 16777619; }
                return (int)h;
            }
        }
    }

    public enum SnapshotVerdict { Accepted, Stale, WrongSlot, Invalid }

    public static class SnapshotValidation
    {
        public const float MaxCoordinate = 50000f;

        // Wrap-aware "a is newer than b" for sequence numbers.
        public static bool IsNewer(uint a, uint b) { return (int)(a - b) > 0; }

        public static SnapshotVerdict Check(PlayerSnapshot s, byte expectedSlot, bool hasLast, uint lastSeq)
        {
            if (s.Slot != expectedSlot) return SnapshotVerdict.WrongSlot;
            if (!Finite(s.Pos.X) || !Finite(s.Pos.Y) || !Finite(s.Pos.Z) || !Finite(s.Yaw)) return SnapshotVerdict.Invalid;
            if (Math.Abs(s.Pos.X) > MaxCoordinate || Math.Abs(s.Pos.Y) > MaxCoordinate || Math.Abs(s.Pos.Z) > MaxCoordinate) return SnapshotVerdict.Invalid;
            if (s.Has(MoveFlags.Drone) && (s.DroneItem == 0 || !Finite(s.DronePos.X) || !Finite(s.DronePos.Y) || !Finite(s.DronePos.Z) || !Finite(s.DroneYaw)
                || Math.Abs(s.DronePos.X) > MaxCoordinate || Math.Abs(s.DronePos.Y) > MaxCoordinate || Math.Abs(s.DronePos.Z) > MaxCoordinate)) return SnapshotVerdict.Invalid;
            if (s.Cat && (!Finite(s.CatPos.X) || !Finite(s.CatPos.Y) || !Finite(s.CatPos.Z) || !Finite(s.CatYaw) || Math.Abs(s.CatPos.X) > MaxCoordinate || Math.Abs(s.CatPos.Y) > MaxCoordinate || Math.Abs(s.CatPos.Z) > MaxCoordinate || s.CatAnim > 7)) return SnapshotVerdict.Invalid;
            if (hasLast && !IsNewer(s.Seq, lastSeq)) return SnapshotVerdict.Stale;
            return SnapshotVerdict.Accepted;
        }

        static bool Finite(float f) { return !float.IsNaN(f) && !float.IsInfinity(f); }
    }

    public enum RemoteView { NotConnected, NoLocalPlayer, RemoteNotPresent, OtherScene, InVehicle, Hiding, WaitingForData, Visible }

    // Visibility decision for the remote avatar (pure, testable).
    public static class RemoteVisibility
    {
        public static RemoteView Decide(bool connected, bool localPresent, bool remotePresent, int localScene, int remoteScene, MoveFlags remoteFlags, bool hasSamples)
        {
            if (!connected) return RemoteView.NotConnected;
            if (!localPresent) return RemoteView.NoLocalPlayer;
            if (!remotePresent || (remoteFlags & MoveFlags.Present) == 0) return RemoteView.RemoteNotPresent;
            if (localScene != remoteScene) return RemoteView.OtherScene;
            if ((remoteFlags & MoveFlags.InVehicle) != 0) return RemoteView.InVehicle;
            if ((remoteFlags & MoveFlags.Hidden) != 0) return RemoteView.Hiding;
            if (!hasSamples) return RemoteView.WaitingForData;
            return RemoteView.Visible;
        }
    }

    // W6B: drone flight presentation (pure). Original DroneManager (IL 1.27c, internal drone notes section 10):
    //   ActivateDrone: PMB / PCB / main camera off, droneObj placed 3 m above the player and activated, joystick_character (the
    //     standing pilot body) placed at PS.y - 0.829 and activated, playerAttach = true.
    //   Update while activated && playerAttach: PS.transform.position / rotation = droneObj's (the PlayerScript object rides the
    //     drone; the CharacterController is disabled). Exit: PS.transform = joystick_character + 1.2 m, body + drone deactivated.
    // A snapshot built from PS.transform therefore made the other player see the body fly. While the drone is active the
    // snapshot carries the standing body (joystick_character, else the last on-foot feet) and the drone pose separately.
    public static class DroneRules
    {
        public const float JoystickBelowPlayer = 0.829f;   // ActivateDrone: joystick_character.y = PS.y - 0.829 (feet level)

        // Body feet for the snapshot / position reports while piloting: the original joystick_character when it exists,
        // otherwise the feet latched before the flight (never the drone / PlayerScript transform).
        public static Vec3 BodyFeet(bool joystickActive, Vec3 joystick, bool haveLatched, Vec3 latched, Vec3 playerTransform)
        {
            if (joystickActive) return joystick;
            if (haveLatched) return latched;
            return new Vec3(playerTransform.X, playerTransform.Y - JoystickBelowPlayer, playerTransform.Z);
        }

        // Moving / Running cleared: the pilot stands still (original: PMB disabled for the whole flight).
        public static MoveFlags BodyFlags(MoveFlags f) { return (f & ~(MoveFlags.Moving | MoveFlags.Running)) | MoveFlags.Grounded | MoveFlags.Drone; }

        // The drone pose as a snapshot for its own interpolation buffer (same timing / sequence as the body snapshot).
        public static PlayerSnapshot AsDroneSample(PlayerSnapshot s)
        {
            return new PlayerSnapshot { Slot = s.Slot, Seq = s.Seq, TimeMs = s.TimeMs, SceneHash = s.SceneHash, Pos = s.DronePos, Yaw = s.DroneYaw, Pitch = s.DronePitch, Flags = MoveFlags.Present };
        }

        // Remote drone shown only while the sender pilots it in the same scene (cleanup on stop, scene change, disconnect).
        public static bool ShowRemoteDrone(bool connected, bool sameScene, bool fresh, MoveFlags latest) { return connected && sameScene && fresh && (latest & MoveFlags.Drone) != 0; }

        // W6B.1: ActivateDrone IL does assigned_drone_script.item_amount-- at take-off and item_amount++ on an in-range landing
        // (out of range: drop object, UnassignDrone, the item stays 0). A Player-2 inventory capture during the flight therefore
        // saw the drone as gone (host log "items 1" <-> "items 0" per flight); committed at a mid-flight disconnect, the drone
        // would be lost although the original never saves during a flight (CheckIfCanSave). The flown drone counts as owned.
        public static int OwnedCount(int amountNow, bool flyingThisItem) { return flyingThisItem ? amountNow + 1 : amountNow; }

        // The body must never be reported where the drone is (P2 spawn reports, host live position).
        public static bool PositionReportAllowed(bool droneActive) { return !droneActive; }
    }
}
