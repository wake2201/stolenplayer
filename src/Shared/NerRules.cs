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
        // W11.1 (protocol 59): AI.outOfHouseAndDisabled of the simulator (at work: hidden, collider off, tag Untagged - IL_3641..IL_37ca)
        public const ushort OutDisabled = 0x4000;
        // W11.4 phase 5: AI.armed_weapon active (the bat in hand: AI.Update IL_2985..IL_2999 SetActive(true) at the surprise moment,
        // with armedAnimation - the clip already travels as the dominant clip). Visual + threat only: AI.Update calls no damage on the
        // player (its only PlayerScript calls are AlertNPCsOnPossesion / Detection / GetTazed / PlaySpotted / StartPoliceChase).
        public const ushort Armed = 0x8000;
    }

    // W11.1 R1 / R2: the original visibility of a resident (AI.Update, 1.27c), kept on the observer and extended to both players
    // on the simulator.
    //   LOD IL_0e81..IL_0fda (every 1 s): dist(AI, AI.player) > disableDist and none of PS.closeUp / surprise_moment / Escape_Home /
    //     feel_asleep / waking_after_knockdown / checkItOut -> disabledOnDistance (renderers off, agent off); otherwise the LOD ends
    //     (agent on, renderers on unless outOfHouseAndDisabled - IL_0f7d).
    //   At work IL_3641..IL_37ca: outOfHouseAndDisabled = true, CapsuleCollider off, tag "Untagged", renderers off;
    //   back IL_23db..IL_24ba: renderers on, CapsuleCollider on, tag "NPC".
    public static class NerVisibility
    {
        public const double LodSeconds = 1.0;   // IL_0e82..IL_0e8c: disableOnDistanceUpdate > 1

        public static bool LodDisabled(float distance, float disableDist, bool closeUp, bool surprise, bool escape, bool asleep, bool waking, bool checkItOut)
        {
            return distance > disableDist && !closeUp && !surprise && !escape && !asleep && !waking && !checkItOut;
        }

        public static bool RenderersOn(bool lodDisabled, bool outDisabled) { return !lodDisabled && !outDisabled; }
        public static bool ColliderOn(bool outDisabled) { return !outDisabled; }

        // R2: the distance the simulator's LOD compares - its own player's, or the teammate's when the teammate is closer and this
        // PC simulates the region for both (an NPC next to the teammate must not freeze on the simulator).
        public static float LodDistance(float own, float teammate, bool forTeammate) { return forTeammate && teammate >= 0f && teammate < own ? teammate : own; }
    }

    public static class NerPedestrianBits
    {
        // original SidewalkAI fields: escape, sees_player, callCops, sitting, surprised
        public const ushort Escape = 0x0100, SeesPlayer = 0x0200, CallCops = 0x0400, Sitting = 0x0800, Surprised = 0x1000;
        // chasingPlayer, walkingBack, seeing_illegal
        public const ushort Chasing = 0x2000, WalkingBack = 0x4000, SeeingIllegal = 0x8000;
        // NerState.Aux of a pedestrian: walking / idling (the original walk state continued at a takeover)
        public const ushort AuxWalking = 0x0001, AuxIdling = 0x0002;
    }

    // Pedestrian presentation (SidewalkAI.Update, 1.27c): IL_00ae..IL_00f3 icon exclamationIcon while peace < 140, else
    // exclamationQuestion (checked once per second); IL_0e5f..IL_0eb3 sprite on with Color32(204, (byte)peace, 0, 255) while
    // peace < 250, else off; minimap IconColor (not for isPolice) Color32(255, 209, 120, 200) once sees_player held > 0.5 s
    // (seeTimer IL_0b57), Color32(255, 255, 255, 150) when not seeing (IL_0caf).
    public struct NerPedMarker { public bool SpriteOn, Alert; public byte Green; public int Key; }

    public static class NerPedestrianRules
    {
        public const float AlertPeace = 140f, SpritePeace = 250f, SeenSeconds = 0.5f;
        public static NerPedMarker Marker(byte peace)
        {
            var m = new NerPedMarker { Alert = peace < AlertPeace, SpriteOn = peace < SpritePeace, Green = peace };
            m.Key = 1 | (m.SpriteOn ? 2 : 0) | (m.Alert ? 4 : 0) | (peace << 3);
            return m;
        }
        // seen timer of the observer copy of the original rule: grows while the simulator's state says sees_player, reset otherwise
        public static bool Seen(bool sees, ref float timer, float dt) { timer = sees ? timer + dt : 0f; return timer > SeenSeconds; }
    }

    // ---- traffic (TurnTheGameOn AITrafficController, route fleets and pooled cars) ----
    public static class NerTrafficBits
    {
        // NerState.Aux of a traffic car: driver's car_lights active, driving (controller isDriving), pooled car
        public const ushort AuxLights = 0x0001, AuxDriving = 0x0002, AuxPooled = 0x0004;
        // NPCQA2 (protocol 68): bits 8..15 = the simulator's front wheel steer angle (WheelCollider.steerAngle the controller wrote at
        // FixedUpdate IL_0d60 from moveSteerNL), signed degrees; NerState.Peace of a traffic car = its driver's SidewalkAI.peace_amount.
        public const int SteerShift = 8; public const ushort SteerMask = 0xFF00;
        public static ushort PackSteer(ushort aux, float deg)
        {
            int d = float.IsNaN(deg) ? 0 : (int)Math.Round(deg); if (d > 127) d = 127; if (d < -127) d = -127;
            return (ushort)((aux & ~SteerMask) | ((byte)(sbyte)d << SteerShift));
        }
        public static float Steer(ushort aux) { return (sbyte)(byte)((aux & SteerMask) >> SteerShift); }
    }

    // NPCQA2: observer wheel presentation of a traffic car (the controller's wheel job skips cars whose canProcess is off -
    // AITrafficCarWheelJob.Execute IL_0000..IL_000c - and the kinematic observer body gives the WheelColliders no rotation).
    // Same mirror as the observed player car (VehicleSync.WheelFrame): roll angle from the distance travelled along the car's
    // forward axis, steer from the simulator's stream, a jump of more than MaxRollStep metres is a teleport, not rolling.
    public static class NerWheelRules
    {
        public const float MaxRollStep = 5f, SteerRate = 180f;
        public static float Roll(float spinDeg, float forwardDistance, float radius)
        {
            if (radius < 0.05f || float.IsNaN(forwardDistance) || Math.Abs(forwardDistance) > MaxRollStep) return spinDeg;
            return (spinDeg + forwardDistance / radius * 57.29578f) % 360f;
        }
        public static float SteerToward(float current, float target, float dt) { float step = SteerRate * dt; return Math.Abs(target - current) <= step ? target : current + Math.Sign(target - current) * step; }
    }

    public static class NerTrafficRules
    {
        // W11.2 (D7): seed of the original fleet roll (Random.Range per car, SpawnTrafficVehicles IL_002a) - a function of the
        // route's scene path only, so both PCs roll the same prefab / spawn point sequence for the same route.
        public static int FleetSeed(uint routePathHash) { unchecked { uint h = routePathHash ^ 0x9E3779B9u; h ^= h >> 16; h *= 0x85EBCA6Bu; h ^= h >> 13; return (int)h; } }
        // Route fleet identity (AITrafficWaypointRoute.SpawnTrafficVehicles instantiates spawnTrafficVehicles[] in array order and
        // registers them in that order): route path hash + rank of the car among that route's cars by assignedIndex. The top bit
        // keeps these ids out of the dynamic id space (owner slot 1 / 2 in the top byte, NerKinds.DynamicId).
        public static uint FleetId(uint routeHash, int rank) { return 0x80000000u | (routeHash & 0x7FFFFF00u) | ((uint)rank & 0xFFu); }
        public static bool IsFleetId(uint id) { return (id & 0x80000000u) != 0; }

        // W11.1 (B4): ids for a whole fleet scan. The rank is taken among all cars whose ROUTE KEY (the masked hash that goes into the
        // id) is equal - not per route object - ordered by full route hash, then assignedIndex (the RegisterCar order), so two routes
        // whose masked hashes coincide still get distinct ids and the ids are unique within one controller. Both PCs see the same
        // routes and the same RegisterCar order, so they compute the same ids. 0 = no id (more than 256 cars on one key).
        public static void Assign(IList<uint> routeHash, IList<int> assigned, uint[] ids)
        {
            int n = routeHash.Count; var order = new int[n]; for (int i = 0; i < n; i++) order[i] = i;
            Array.Sort(order, (a, b) =>
            {
                uint ka = routeHash[a] & 0x7FFFFF00u, kb = routeHash[b] & 0x7FFFFF00u;
                if (ka != kb) return ka.CompareTo(kb);
                if (routeHash[a] != routeHash[b]) return routeHash[a].CompareTo(routeHash[b]);
                int c = assigned[a].CompareTo(assigned[b]); return c != 0 ? c : a.CompareTo(b);
            });
            int rank = 0; uint prev = 0;
            for (int k = 0; k < n; k++)
            {
                int i = order[k]; uint key = routeHash[i] & 0x7FFFFF00u;
                rank = k > 0 && key == prev ? rank + 1 : 0; prev = key;
                ids[i] = rank <= 0xFF ? FleetId(routeHash[i], rank) : 0u;
            }
        }

        // Pitch / roll of a car in NerState.Clip (yaw is interpolated in NerState.Yaw): 16 bits each, 0..65535 = 0..360 deg.
        public static uint PackTilt(float pitchDeg, float rollDeg) { return ((uint)NerAngles.Pack(pitchDeg) << 16) | NerAngles.Pack(rollDeg); }
        public static float Pitch(uint clip) { return NerAngles.Unpack((ushort)(clip >> 16)); }
        public static float Roll(uint clip) { return NerAngles.Unpack((ushort)(clip & 0xFFFF)); }
        public static ushort Speed(float mps) { return (ushort)(float.IsNaN(mps) || mps <= 0f ? 0 : mps >= 600f ? 60000 : (int)(mps * 100f + 0.5f)); }
        public static float Speed(ushort v) { return v / 100f; }

        // Vehicle impact on an observed car (CarController.OnCollisionEnter, driver PC, >= 7 m/s IL_007a): the contact against the
        // kinematic observed car resolved this PC's car like an infinite mass; the owner applies the finite-mass share
        // J * m / (M + m) to its original rigidbody.
        public const float MinImpactSpeed = 7f, ImpulseGapSeconds = 0.25f;
        public static float Share(float hitterMass, float carMass) { float s = hitterMass + carMass; return s <= 0f ? 0f : carMass / s; }

        // Driver concern code (SidewalkNPCDetect.Update IL_0150..: concern 1 / 10 / 30 -> "" / "!" green / yellow / red).
        public const byte ConcernNone = 0, ConcernGreen = 1, ConcernYellow = 2, ConcernRed = 3;
        public static byte Concern(float concern) { return concern <= 1f ? ConcernNone : concern < 10f ? ConcernGreen : concern < 30f ? ConcernYellow : ConcernRed; }
    }

    public static class NerAngles
    {
        public static ushort Pack(float deg) { if (float.IsNaN(deg)) return 0; float d = deg % 360f; if (d < 0f) d += 360f; return (ushort)((int)(d / 360f * 65536f + 0.5f) & 0xFFFF); }
        public static float Unpack(ushort v) { float d = v * (360f / 65536f); return d > 180f ? d - 360f : d; }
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
    // W11.2: a resident's pepper spray (AI.Update IL_29ba..IL_29f0 instantiates pepperSprayParticle; PepperSpray.Update IL_002f..
    // IL_0057: while working (1 s) any object its RaySensor detects sprays FindGameObjectWithTag("Player") = this PC's player only).
    // The remote avatar has no collider (RemoteAvatar), so on the simulator the original sensor can never detect the teammate
    // (Hits0381 = negative control). The simulator tests the teammate's body (vertical capsule at the avatar's feet) against the
    // spray's original sensor ray (origin, Direction, Length, Radius).
    public static class NerSpray
    {
        public const float BodyRadius = 0.35f, BodyHeight = 1.8f, OwnerRange = 1.5f;
        public static bool Hits0381() { return false; }
        public static bool Hits(float ox, float oy, float oz, float dx, float dy, float dz, float length, float radius, float fx, float fy, float fz)
        {
            float n = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz); if (n < 1e-5f || length <= 0f) return false;
            dx /= n; dy /= n; dz /= n;
            float reach = radius + BodyRadius, best = float.MaxValue;
            for (int i = 0; i <= 6; i++)
            {
                float px = fx, py = fy + BodyHeight * i / 6f, pz = fz;
                float t = (px - ox) * dx + (py - oy) * dy + (pz - oz) * dz; if (t < 0f) t = 0f; else if (t > length) t = length;
                float qx = ox + dx * t - px, qy = oy + dy * t - py, qz = oz + dz * t - pz;
                float d = qx * qx + qy * qy + qz * qz; if (d < best) best = d;
            }
            return best <= reach * reach;
        }
    }

    public static class NerPerception
    {
        // Gate inputs of the original Player_Is_Seen (AI IL_003a..IL_006d) on the perceiving PC: AI.isOnPossesion / isOnPossesionRange
        // (written only by OnPossesion triggers for THAT PC's player) and PlayerScript.isInvisible. Carried in NerAction.Flags.
        public const byte OnPossession = 1, InPossessionRange = 2, Invisible = 4;
        // W11.2: further inputs of the perceiving PC's PlayerScript read by SidewalkAI / PolicemanAI / CopCar (illegal, recognized, isInside)
        public const byte Illegal = 8, Recognized = 16, Inside = 32;
        // NPCQA2: the perceiving PC's PlayerScript.isOnPossesion / isInPossesionRange (written by PossesionEntered / the residence
        // triggers for THAT player; AI.Update IL_0938 / IL_221b / IL_223b read them for wasSeenIllegal and the possession reaction)
        public const byte PsOnPossession = 64, PsInPossessionRange = 128;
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
                case "EscapeHomeAndCallCops": return NerActionKind.Escape;   // 0.1.11: only player-side alarms call it on an observed copy (laser, gas detector)
                default: return null;   // decided by the simulating PC's own AI (break-in, alerts, warnings, dog range)
            }
        }
    }

    // ---- NPCPAR: native perception parity of both players (docs/milestones/NPCPAR_EXECUTION_PLAN.md) ----
    // The original resident AI is single-player: AI.Update reads ONE hearing flag (player_in_hearing_range, set by the hearing
    // sensor callback of the local player), ONE heard-movement timer (isMovingTimer), the AI's possession gates of the local player
    // (isOnPossesion / isOnPossesionRange, written by OnPossesion triggers for THAT player) and the local PlayerScript. These rules
    // keep those inputs per player on the simulating PC and let the original code evaluate each player's own values.
    public static class NerParity
    {
        // -- live gate inputs (observer -> simulator) --
        public const byte AiGateBits = NerPerception.OnPossession | NerPerception.InPossessionRange;
        // A Gate action is due when the AI's own possession gates of this player changed (an OnPossesion trigger fired), or while the
        // player is in the NPC's possession range when any other gate input changed (PlayerScript possession / invisibility). Out of
        // range the player-wide bits are not sent for every NPC of the region (they are irrelevant there: the original hearing / sight
        // code is gated by isOnPossesionRange / isOnPossesion).
        public static bool GateDue(byte last, byte now)
        {
            if (((last ^ now) & AiGateBits) != 0) return true;
            return (now & NerPerception.InPossessionRange) != 0 && last != now;
        }
        // AI.Update IL_0090..IL_0102: while the AI is out of this player's possession range, its hearing sensor is not pulsed and
        // player_in_hearing_range is cleared - the player's hearing contact ends (the observer's sensor never sends Out_Hear then).
        public static bool RangeLost(byte last, byte now) { return (last & NerPerception.InPossessionRange) != 0 && (now & NerPerception.InPossessionRange) == 0; }

        // -- per-player hearing flag: Player_In_Hear_Range IL_0000..IL_0017 / Player_Out_Hear_Range IL_0000..IL_0007 --
        public static bool HearFlag(bool inHear, bool feelAsleep) { return inHear && !feelAsleep; }

        // -- second hearing pass (AI.Update hearing block IL_1954..IL_2041 run once more in the other player's context) --
        // primary = player whose context the frame runs in (this PC's player when no remote context is active). 0 = no second pass.
        public static byte Secondary(byte primary, byte me, byte other, bool meAvailable, bool meHears, bool otherAvailable, bool otherHears)
        {
            if (other == 0 || other == me) return 0;
            if (primary == me) return otherAvailable && otherHears ? other : (byte)0;
            if (primary == other) return meAvailable && meHears ? me : (byte)0;
            return 0;
        }
        // Peace regeneration IL_2089..IL_20bb (+40 / s) runs only while the context player's isMovingTimer <= 0.5 and MakeNoise <= 0.
        // A player heard in the second pass blocks it as well (the regeneration would otherwise cancel that player's own drain).
        public static bool BlocksRegen(float movingTimer, float makeNoise) { return movingTimer > 0.5f || makeNoise > 0f; }
        public static float RegenNoise(float own, bool blocked) { return blocked && !(own > 0f) ? 0.01f : own; }
        // AI.Update IL_104a..IL_10c1: playerAbove / playerBelow of the player whose hearing is evaluated
        public static bool Above(float playerY, float npcY, float minBelow) { return playerY > npcY + minBelow; }
        public static bool Below(float playerY, float npcY, float minBelow) { return playerY < npcY - minBelow; }
        // a calm NPC that became busy (sees_player / Escape_Home / calling_cops / checkItOut) during the pass / alert of player p
        // reacts to p: its alarm belongs to p, and p becomes its target unless the current target is more than a hearing contact
        public static bool ReactedTo(bool busyBefore, bool busyAfter) { return !busyBefore && busyAfter; }
        public static bool TakesTarget(NerThreat current) { return current <= NerThreat.InHear; }
    }

    // NPCPAR: original player-side alerts of the observing PC's player (PlayerMotorBehavior.OnControllerColliderHit IL_01aa / IL_023e
    // landing, IL_026c / Pickupable.OnCollisionEnter / DestroyObject.Destroy_Thing / CrowbarBreakin / RunCar distance-based). The
    // decrement is the original one (distance, agility_skill3, multiplier); the simulator re-checks the original NPC gates on its
    // authoritative state before it applies it (an observed copy's isSleeping may be older than the simulator's).
    public static class NerAlert
    {
        public const int Landing = 1, DistanceBased = 2;
        // AlertNPCs_Landing IL_0027..IL_0035 / AlertNPCs_DistanceBased IL_0027..IL_004e
        public static bool Applies(int source, bool outOfHouseAndDisabled, bool sickDay, bool sleeping, bool feelAsleep)
        {
            if (outOfHouseAndDisabled || sickDay) return false;
            if (source == DistanceBased) return !sleeping && !feelAsleep;
            return source == Landing;
        }
        public static float Decrement(float before, float after) { float d = before - after; return d > 0.001f && d < 1000f ? d : 0f; }
    }

    // NPCPAR: after this PC's player respawned, the contacts its sensors still hold (no new OnDetected while the player stayed in
    // range) are announced once more for the new life; the simulator forgot them when the old life ended. Hearing only while the AI
    // pulses its hearing sensor for this player (isOnPossesionRange, IL_0091), sight only while the ray sensor is pulsed
    // (distance < detectDistance, IL_01a3); the sensors correct the contact on their next pulse.
    public static class NerContactRefresh
    {
        public const byte Hear = 1, Sight = 2;
        public const double Delay = 0.5;   // after the respawn: the encounter message of the new life reaches the simulator first
        public static bool ResendHear(byte open, bool inPossessionRange) { return (open & Hear) != 0 && inPossessionRange; }
        public static bool ResendSight(byte open, float distance, float detectDistance) { return (open & Sight) != 0 && distance < detectDistance; }
        public static byte Track(byte open, NerActionKind k)
        {
            switch (k)
            {
                case NerActionKind.InHear: return (byte)(open | Hear);
                case NerActionKind.OutHear: return (byte)(open & ~Hear);
                case NerActionKind.Seen: return (byte)(open | Sight);
                case NerActionKind.Lost: return (byte)(open & ~Sight);
                default: return open;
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

namespace TS2MP.Shared
{
    // ---- NPCVIS: native visual perception of both players (docs/milestones/NPCVIS_EXECUTION_PLAN.md) ----
    // The resident's sight RaySensor (AI.ray_sensor, pulsed at AI.Update IL_01a3..IL_0201) points wherever its LookAt component
    // (AI.ray_look_at) turns it. AI.Update aims it every frame (IL_0fe3..IL_1391, after the isWorking return IL_0001..IL_0008 and the
    // disabledOnDistance return IL_0fda..IL_0fe2): playerAbove / playerBelow of the local PlayerScript every second (checkIfAbove > 1,
    // IL_101d..IL_10c1); then, unless associateClose, Angle(player - npc, npc.forward) within +-angleToPlayer1 and !playerAbove ->
    // ray_look_at.ToLook = PS.transform, enabled = true, otherwise enabled = false (IL_11c7..IL_1301; the associateClose branch aims at
    // PS.codenameAI the same way, IL_1306..IL_138c). LookAt.Update turns the sensor towards ToLook while enabled.
    // An observing PC skips AI.Update, so alpha.4 never aimed the ray of an observed resident at that PC's player: the observer pulsed a
    // sensor frozen in its last direction and Player 2 was (almost) never seen. These rules are the original ones, evaluated per player.
    public static class NerSight
    {
        public const float AboveCheck = 1f;   // AI.checkIfAbove > 1 (IL_102f..IL_103a)
        // NerAction.Arg of a Seen action: the perceiving PC's original playerAbove / playerBelow (Player_Is_Seen gates IL_0047..IL_0055)
        public const int ArgKnown = 1, ArgAbove = 2, ArgBelow = 4;
        public static bool AboveDue(ref float timer, float dt) { timer += dt; if (!(timer > AboveCheck)) return false; timer = 0f; return true; }
        // IL_12af..IL_12cc: blt.un / bgt.un leave the ray disabled for an angle outside +-half (or NaN) and while the player is above
        public static bool Aim(float angle, int halfAngle, bool above) { return angle >= -halfAngle && angle <= halfAngle && !above; }
        public static int VertArg(bool above, bool below) { return ArgKnown | (above ? ArgAbove : 0) | (below ? ArgBelow : 0); }
        public static bool Known(int arg) { return (arg & ArgKnown) != 0; }
        public static bool Above(int arg) { return (arg & ArgAbove) != 0; }
        public static bool Below(int arg) { return (arg & ArgBelow) != 0; }
    }

    // Stages of one NPC's reaction to one player life, logged once each (NPCVIS lines) with the time since the first contact.
    public enum NerVisStage : byte { Hear = 0, Sight = 1, Illegal = 2, Target = 3, CallScheduled = 4, CallExecuted = 5, CallReceived = 6, Pursuit = 7 }

    // Bounded timeline of (NPC key, player, life): every stage once, target changes up to MaxTargetLines, MaxLines per session.
    public sealed class NerTimeline
    {
        public const int MaxEntries = 256, MaxLines = 400, MaxTargetLines = 6;
        struct Entry { public double First; public int Stages; public int Targets; }
        readonly Dictionary<ulong, Entry> _e = new Dictionary<ulong, Entry>();
        public long Lines { get; private set; }
        public long Suppressed { get; private set; }

        public static ulong KeyOf(ulong npc, byte player, ushort life) { return (npc * 0x9E3779B97F4A7C15UL) ^ ((ulong)player << 56) ^ ((ulong)life << 40); }

        // true = log this stage now; since = seconds after the first stage of that NPC / player / life on this PC
        public bool Mark(ulong npc, byte player, ushort life, NerVisStage stage, double now, out double since)
        {
            since = 0;
            ulong k = KeyOf(npc, player, life); Entry e;
            if (!_e.TryGetValue(k, out e)) { if (_e.Count >= MaxEntries) _e.Clear(); e = new Entry { First = now }; }
            since = now - e.First;
            int bit = 1 << (int)stage; bool log;
            if (stage == NerVisStage.Target) { log = e.Targets < MaxTargetLines; e.Targets++; }
            else { log = (e.Stages & bit) == 0; e.Stages |= bit; }
            _e[k] = e;
            if (!log) return false;
            if (Lines >= MaxLines) { Suppressed++; return false; }
            Lines++; return true;
        }
        public bool Has(ulong npc, byte player, ushort life, NerVisStage stage) { Entry e; return _e.TryGetValue(KeyOf(npc, player, life), out e) && (e.Stages & (1 << (int)stage)) != 0; }
        public void Clear() { _e.Clear(); }
    }
}
