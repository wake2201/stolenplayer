// W11 NER rules of the original entities (pure C#, used by src/Plugin/Ner*.cs and tests/W11Tests.cs). The IL facts behind each
// rule were verified in 0.37.6 (W10.6 execution plan R4 / R5a / R6) and are kept unchanged; only the transport changed.
using System;
using System.Collections.Generic;

namespace TS2MP.Shared
{
    // Regions the host leases (every CurrentLocation with a region record; Regions table).
    public static class NerRegions { public static readonly int[] Known = { 0, 1, 2, 3, 90, 91, 92, 93, 94, 95, 96, 97, 98, 99, -1 }; }

    // Kind-specific bits of NerState.Flags (common bits 0x00FF: NerFlags).
    public static class NerResidentBits
    {
        // original AI fields: Escape_Home, sees_player, calling_cops, sitting, checkItOut (= HeardSomething), isDog; feel_asleep -> NerFlags.Knocked
        public const ushort EscapeHome = 0x0100, SeesPlayer = 0x0200, CallingCops = 0x0400, Sitting = 0x0800, CheckItOut = 0x1000, Dog = 0x2000;
    }

    public static class NerPedestrianBits
    {
        // original SidewalkAI fields: escape, sees_player, callCops, sitting, surprised
        public const ushort Escape = 0x0100, SeesPlayer = 0x0200, CallCops = 0x0400, Sitting = 0x0800, Surprised = 0x1000;
    }

    // NerDecision.Bits of a resident: the persistent original AI decision fields written into the new simulator at a takeover.
    public static class NerDecisionBits
    {
        public const ushort Sleeping = 0x0001, IsSitting = 0x0002, Sitting = 0x0004, OutOfHouse = 0x0008, OutDisabled = 0x0010, ExploreHome = 0x0020,
            FeelAsleep = 0x0040, EscapeHome = 0x0080, CheckItOut = 0x0100, SeesPlayer = 0x0200, PlayerLocated = 0x0400, CallingCops = 0x0800;
        public static bool Has(ushort bits, ushort f) { return (bits & f) != 0; }
    }

    public static class NerConvert
    {
        public static byte Peace(float v) { return (byte)(float.IsNaN(v) || v <= 0f ? 0 : v >= 255f ? 255 : (int)(v + 0.5f)); }
        public static ushort ClipTime(float normalized) { if (float.IsNaN(normalized) || normalized < 0f) return 0; return (ushort)((int)(normalized * 1000f) & 0xFFFF); }
        public static float ClipTime(ushort t) { return t / 1000f; }
        public static float Finite(float f, float lo, float hi) { return float.IsNaN(f) || float.IsInfinity(f) ? 0f : f < lo ? lo : f > hi ? hi : f; }
    }

    // ---- two-player perception of a resident (W10.6 R4, unchanged IL facts) ----
    public static class NerPerception
    {
        // Gate inputs of the original Player_Is_Seen (AI IL_003a..IL_006d) on the perceiving PC: AI.isOnPossesion / isOnPossesionRange
        // (written only by OnPossesion triggers for THAT PC's player) and PlayerScript.isInvisible. Carried in NerAction.Flags.
        public const byte OnPossession = 1, InPossessionRange = 2, Invisible = 4;
        public static byte Pack(bool onPossession, bool inRange, bool invisible) { return (byte)((onPossession ? OnPossession : 0) | (inRange ? InPossessionRange : 0) | (invisible ? Invisible : 0)); }
        public static bool Has(byte flags, byte f) { return (flags & f) != 0; }

        // The original sensor pulses of AI.Update that an observing PC runs itself (they sit in the decision block it skips):
        // hearing RangeSensor every 0.25 s while isOnPossesionRange (IL_0091..IL_00c8), sight RaySensor every 0.05 s while
        // distance(AI, player) < PlayerScript.detectDistance (IL_01a3..IL_0201).
        public const float HearPulse = 0.25f, RayPulse = 0.05f;
        public static bool PulseHearing(bool inRange, ref float timer, float dt) { if (!inRange) return false; timer += dt; if (timer <= HearPulse) return false; timer = 0f; return true; }
        public static bool PulseRay(float distance, float detectDistance, ref float timer, float dt) { if (!(distance < detectDistance)) return false; timer += dt; if (timer <= RayPulse) return false; timer = 0f; return true; }

        // Original void entry points of AI that decide / perceive. Perception ones become NerActions on an observing PC.
        public static NerActionKind? ActionOf(string originalMethod)
        {
            switch (originalMethod)
            {
                case "Player_Is_Seen": return NerActionKind.Seen;
                case "Player_Lost": return NerActionKind.Lost;
                case "Player_In_Hear_Range": return NerActionKind.InHear;
                case "Player_Out_Hear_Range": return NerActionKind.OutHear;
                case "HeardSoundAction": return NerActionKind.Heard;
                case "FallAsleep": return NerActionKind.Knockout;
                default: return null;   // decided by the simulating PC's own AI (break-in, alerts, warnings, dog range)
            }
        }
    }

    // ---- engagement: which player an NPC reacts to (persisted in NerState.Engaged; survives a takeover) ----
    public static class NerEngagement
    {
        public const double CalmRelease = 5.0, PollSeconds = 0.5;
        // 0 = nobody engaged. The first actor stays engaged: no switching to another (closer) player.
        public static byte Engage(byte current, byte actor) { return current == 0 ? actor : current; }
        public static bool Applies(byte engaged, byte actor) { return engaged == 0 || engaged == actor; }
        public static bool Release(bool calm, double calmSeconds, bool actorGone) { return actorGone || (calm && calmSeconds >= CalmRelease); }
        // On the simulating PC a local sensor callback is ignored while the NPC is engaged with the remote player.
        public static bool LocalSensorIgnored(byte engaged, byte localSlot) { return engaged != 0 && engaged != localSlot; }
        // Consequence target of a player-side call made by an NPC: the engaged player, else the simulating PC's own player.
        public static byte Target(byte engaged, byte localSlot) { return engaged != 0 ? engaged : localSlot; }
    }

    // ---- presentation of an observed resident (W10.6 R5a / R6, unchanged IL facts) ----
    public struct NerIndicator { public bool Alert, SpriteOn, Colored; public byte Green; }

    public static class NerPresentation
    {
        // IL_2f40..IL_2f8f: gasCollapseAnim plays at speed 1 until normalizedTime 0.8, then it is frozen (speed 0).
        public const float CollapseFreeze = 0.8f;
        public static float CollapseSpeed(float normalizedTime) { return normalizedTime < CollapseFreeze ? 1f : 0f; }

        // IL_000b..IL_008b: icon "!" (exclamationIcon) while Escape_Home || peace < 100 || HeardSomething || sees_player, else "?".
        // IL_205a..IL_2188: peace < 240 -> sprite on while spotted && !outOfHouseAndDisabled, colour Color32(204, peace + 15, 0, a);
        // peace >= 240 -> sprite off, minimap white.
        public static NerIndicator Indicator(byte peace, bool escape, bool sees, bool heard, bool spotted, bool outDisabled)
        {
            var r = new NerIndicator { Alert = escape || peace < 100 || heard || sees };
            if (peace < 240) { r.Colored = true; r.SpriteOn = spotted && !outDisabled; r.Green = unchecked((byte)(peace + 15)); }
            return r;
        }

        public static int IndicatorKey(byte peace, ushort flags, bool spotted, bool outDisabled)
        {
            int f = (flags & (NerResidentBits.EscapeHome | NerResidentBits.SeesPlayer | NerResidentBits.CheckItOut)) >> 8;
            return 1 | (peace << 1) | (f << 9) | ((spotted ? 1 : 0) << 25) | ((outDisabled ? 1 : 0) << 26);
        }

        // Observer pose follow between interpolated samples: snap beyond 6 m (teleport / respawn), else exact sample.
        public const float SnapDistance = 6f;
    }

    // ---- this PC's own original pursuit (local lifecycle; ported from 0.37.6 PoliceIncidents, wire part retired) ----
    public enum IncidentState : byte { Active = 1, Escaped = 2, Arrested = 3, Ended = 4 }
    public enum EntityDecision : byte { Ignore = 0, Record = 1, RemoveLate = 2 }

    public static class PoliceRules
    {
        // A pending original coroutine step (SpawnDelayPolice / PolicemanKilledResponse) runs only within the generation it was
        // started in: an arrest invalidates it.
        public static bool StepAllowed(uint startedEpoch, uint currentEpoch) { return startedEpoch == currentEpoch; }
        // While the arrested player's caught screen is open the original End_Chase must not award an escape.
        public static bool EndChaseAllowed(bool arrestPending) { return !arrestPending; }
        // Shared vehicle: the car is wanted with the HIGHEST star level of its occupants, never the sum.
        public static byte VehicleWanted(byte a, byte b) { return a > b ? a : b; }
        public static IncidentState CaughtState(bool police) { return police ? IncidentState.Arrested : IncidentState.Ended; }
        public static byte Clamp(int n) { return (byte)(n < 0 ? 0 : n > 255 ? 255 : n); }
    }

    // Which original police objects belong to this PC's current pursuit (officers present before it opened are not its own),
    // and which late arrivals (created during the caught screen / for a terminated pursuit) are removed on arrival.
    public sealed class PursuitEntities
    {
        public const int MaxDead = 64;
        readonly HashSet<int> _pre = new HashSet<int>(), _cars = new HashSet<int>(), _dead = new HashSet<int>();
        readonly Queue<int> _deadOrder = new Queue<int>();
        public bool Active { get; private set; }
        public bool ArrestPending { get; private set; }
        public int CarCount { get { return _cars.Count; } }
        public long LateRemoved;

        public void Open(IEnumerable<int> officersAlreadyThere)
        {
            _pre.Clear(); _cars.Clear(); Active = true; ArrestPending = false;
            if (officersAlreadyThere != null) foreach (var o in officersAlreadyThere) _pre.Add(o);
        }

        public bool IsCar(int car) { return _cars.Contains(car); }

        public EntityDecision CarCreated(int car)
        {
            if (car == 0) return EntityDecision.Ignore;
            if (Active) { _cars.Add(car); return EntityDecision.Record; }
            if (ArrestPending || _dead.Contains(car)) { LateRemoved++; return EntityDecision.RemoveLate; }
            return EntityDecision.Ignore;
        }

        public EntityDecision Officer(int officer, int car)
        {
            if (Active) return car != 0 && _cars.Contains(car) || !_pre.Contains(officer) ? EntityDecision.Record : EntityDecision.Ignore;
            if (car != 0 && _dead.Contains(car)) { LateRemoved++; return EntityDecision.RemoveLate; }
            if (ArrestPending && !_pre.Contains(officer)) { LateRemoved++; return EntityDecision.RemoveLate; }
            return EntityDecision.Ignore;
        }

        public bool Owned(int officer, int car) { return Active && (car != 0 && _cars.Contains(car) || !_pre.Contains(officer)); }

        public List<int> Terminate(bool markDead)
        {
            var list = new List<int>(_cars);
            if (markDead) foreach (var c in _cars) { if (_dead.Add(c)) _deadOrder.Enqueue(c); }
            while (_deadOrder.Count > MaxDead) _dead.Remove(_deadOrder.Dequeue());
            _cars.Clear(); Active = false;
            return list;
        }

        public void ArrestBegin() { ArrestPending = true; }
        public void Respawned() { ArrestPending = false; }
        public void SceneChanged() { _pre.Clear(); _cars.Clear(); _dead.Clear(); _deadOrder.Clear(); Active = false; ArrestPending = false; }
    }
}
