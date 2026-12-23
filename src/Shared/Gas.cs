// W11.4 phase 5: the teammate's sleeping gas on this PC, built from the ORIGINAL gas objects.
// Original (Cecil, 1.27c):
//   SleepingGas.Release (the player's valve tool) toggles is_released, plays air_release, Instantiates Gas_Prefab at gas_position
//     (ParticleSystem; later Play / Stop). SleepingGas.Update while released and gas left: the tool's RangeSensor (SensorRange grows
//     with dt) sets AI.is_inhaling_gas on "NPC" objects and GasDetector.TriggerAlarm on "Gas_Detector" objects (IL_00a8..IL_013c);
//     the holder inhales unless PS.respirator_on (IL_0195..IL_01b9); every interval it Instantiates gas_fog_prefab (SleepGasCloud)
//     at the holder's position (IL_0201..IL_021b); PS.gasLeft decreases.
//   SleepGasCloud.Update: its RangeSensor sets AI.is_inhaling_gas on "NPC", adds 3*dt to PlayerScript.inhaled_gas of the "Player"
//     object (this PC's own player), PolicemanAI.WearMask on "Policeman", GasDetector.TriggerAlarm on "Gas_Detector".
//   PlayerScript.Update IL_18ab..IL_18ed: respirator_on -> inhaled_gas = 0 every frame, else it decays; > 5 -> CollapseFromGas;
//     > 1 -> dither screen effect.
// Multiplayer: the holder's PC sends its released state + the tool pose + SensorRange (5 Hz, unreliable) and every fog cloud it
// spawns (reliable). The other PC shows the original Gas_Prefab particle at that pose, applies the tool sensor effect to the NPCs
// IT simulates and its gas detectors, and Instantiates the original gas_fog_prefab at the same place: the original cloud then gasses
// that PC's own player (its own respirator protects it - each player's mask protects only that player), its simulated NPCs, police
// masks and detectors.
using System;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public struct GasMessage
    {
        public const byte KindState = 1, KindFog = 2;
        public const byte Released = 1, RanOut = 2, Inside = 4;   // Inside (0.1.9): the holder's PlayerScript.isInside
        public byte Kind, Slot, Flags; public int Region; public ushort Seq;
        public float X, Y, Z, Fx, Fy, Fz, Range;
        public bool IsReleased { get { return (Flags & Released) != 0 && (Flags & RanOut) == 0; } }

        public const int StateBytes = 1 + 1 + 1 + 1 + 4 + 2 + 12 + 6 + 2, FogBytes = 1 + 1 + 1 + 1 + 4 + 2 + 12;
        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.PlayerGas); w.Put(Kind); w.Put(Slot); w.Put(Flags); w.Put(Region); w.Put(Seq); w.Put(X); w.Put(Y); w.Put(Z);
            if (Kind == KindState) { w.Put(GasRules.Dir(Fx)); w.Put(GasRules.Dir(Fy)); w.Put(GasRules.Dir(Fz)); w.Put((ushort)Math.Round(GasRules.ClampRange(Range) * 100f)); }
        }
        // r positioned after the type byte
        public static bool TryRead(NetDataReader r, out GasMessage m)
        {
            m = default(GasMessage);
            if (r.AvailableBytes < FogBytes - 1) return false;
            m.Kind = r.GetByte(); m.Slot = r.GetByte(); m.Flags = r.GetByte(); m.Region = r.GetInt(); m.Seq = r.GetUShort(); m.X = r.GetFloat(); m.Y = r.GetFloat(); m.Z = r.GetFloat();
            if (m.Kind == KindState)
            {
                if (r.AvailableBytes < 8) return false;
                m.Fx = GasRules.UnDir(r.GetShort()); m.Fy = GasRules.UnDir(r.GetShort()); m.Fz = GasRules.UnDir(r.GetShort()); m.Range = r.GetUShort() / 100f;
            }
            else if (m.Kind != KindFog) return false;
            return m.Slot >= 1 && m.Slot <= 7 && GasRules.Finite(m.X) && GasRules.Finite(m.Y) && GasRules.Finite(m.Z) && Math.Abs(m.X) < 1e5f && Math.Abs(m.Y) < 1e5f && Math.Abs(m.Z) < 1e5f && m.Range <= GasRules.MaxRange;
        }
    }

    public static class GasRules
    {
        public const float MaxRange = 30f;          // the tool sensor grows with dt while released; bounded against garbage
        public const double StateHz = 5, StaleSeconds = 1.5;
        public const float MaxFogDistance = 60f;    // a fog cloud farther than this from the sender's last tool pose is refused
        public static bool Finite(float f) { return !float.IsNaN(f) && !float.IsInfinity(f); }
        public static float ClampRange(float r) { return !Finite(r) || r < 0 ? 0 : (r > MaxRange ? MaxRange : r); }
        public static short Dir(float f) { if (!Finite(f)) f = 0; if (f > 1) f = 1; if (f < -1) f = -1; return (short)Math.Round(f * 32767f); }
        public static float UnDir(short s) { return s / 32767f; }

        // Applies on this PC only in the sender's region (the cloud is a world effect there), only from the teammate, newest state.
        public static bool Accept(GasMessage m, byte localSlot, int localRegion, ushort lastSeq, bool haveSeq)
        {
            if (m.Slot == localSlot || localRegion == int.MinValue || m.Region != localRegion) return false;
            if (m.Kind == GasMessage.KindState && haveSeq && (short)(m.Seq - lastSeq) <= 0) return false;
            return true;
        }

        // The tool sensor of the teammate affects an NPC on this PC only when this PC simulates it (an observed copy follows its
        // simulator) and it is inside the sensor range.
        public static bool ToolAffectsNpc(bool observed, float distance, float range, bool released) { return released && !observed && distance <= range; }

        // 0.1.9: this PC's own player in the teammate's released gas. The tool sensor of the original filters "NPC" and "Gas_Detector" only
        // (there is one player); the one player who stands in the gas, its holder, inhales 2 per second while isInside without a
        // respirator (SleepingGas.Update IL_0195..IL_01b9). The same rule for the second player standing inside the gas (tool sensor
        // range). Decay, dither effect, collapse above 5 (GotCaught(2)) and the respirator stay in the original PlayerScript.Update.
        public const float InhalePerSecond = 2f;
        public static float Inhale(bool released, double age, float distanceSqr, float range, bool gasInside, bool selfInside, bool respirator, bool inVehicle, bool down, float dt)
        {
            if (!released || age > StaleSeconds || !gasInside || !selfInside || respirator || inVehicle || down) return 0f;
            return range > 0f && distanceSqr <= range * range && dt > 0f ? InhalePerSecond * dt : 0f;
        }
    }
}
