// W10 phase 6: two-player NPC perception (wire + pure rules). Unity side: src/Plugin/NpcSync.Actors.cs.
// The ORIGINAL AI perceives one player through AI.player / AI.PS. Without a global player swap:
//   Observer -> authority (MsgType 26 ActorEvent, reliable): what the observer's copy of an NPC perceived of the OBSERVER's
//     player - original sensor callbacks Player_Is_Seen / Player_Lost / Player_In_Hear_Range / Player_Out_Hear_Range, the
//     position-based HeardSoundAction(pos, bool, float) and FallAsleep(float) (crowbar / tranquilizer / car hit). The authority
//     applies the same original method on its NPC.
//   Engaged actor: an NPC reacts to the first actor that triggered it and keeps it until it is calm for CalmRelease s (no
//     switching to the closer player). While the engaged actor is the remote player, the authority runs that NPC's original
//     AI.Update in the remote context: AI.player = the remote avatar, the local PlayerScript's perception inputs
//     (is_in_vehicle, isHiding, isMoving, isSeenByNPC, wasSeenIllegal) temporarily from the remote snapshot, restored after.
//   Authority -> actor (MsgType 27 ActorConsequence, reliable): the player-side calls the original makes during that update
//     (StartPoliceChase(stars, ai), GetTazed(transform, int), PlaySpotted, Detection, isSeenByNPC / wasSeenIllegal /
//     GameManager.was_seen_stealth set) are not executed on the simulating PC but on the engaged player's PC, with the
//     original method on its local PlayerScript and its copy of the NPC.
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum ActorEventKind : byte { Seen = 1, Lost = 2, InHear = 3, OutHear = 4, Heard = 5, Asleep = 6 }
    public enum ConsequenceKind : byte { PoliceCall = 1, Tazed = 2, Spotted = 3, Detection = 4, SeenByNpc = 5, SeenIllegal = 6, StealthSeen = 7 }

    public struct ActorEvent
    {
        public int Region; public ushort Generation; public uint Npc; public ActorEventKind Kind; public byte Actor; public float X, Y, Z, F; public bool B;
        public const int WireSize = 4 + 2 + 4 + 1 + 1 + 16 + 1;   // 29 B (+ type)

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.ActorEvent); w.Put(Region); w.Put(Generation); w.Put(Npc); w.Put((byte)Kind); w.Put(Actor); w.Put(X); w.Put(Y); w.Put(Z); w.Put(F); w.Put((byte)(B ? 1 : 0));
        }

        public static bool TryRead(NetDataReader r, out ActorEvent e)
        {
            e = default(ActorEvent);
            if (r.AvailableBytes != WireSize) return false;
            e.Region = r.GetInt(); e.Generation = r.GetUShort(); e.Npc = r.GetUInt(); byte k = r.GetByte(); e.Actor = r.GetByte();
            e.X = r.GetFloat(); e.Y = r.GetFloat(); e.Z = r.GetFloat(); e.F = r.GetFloat(); byte b = r.GetByte();
            if (k < 1 || k > 6 || b > 1 || e.Npc == 0 || e.Actor < 1 || e.Actor > 7 || float.IsNaN(e.X) || float.IsNaN(e.Y) || float.IsNaN(e.Z) || float.IsNaN(e.F)) return false;
            e.Kind = (ActorEventKind)k; e.B = b == 1;
            return true;
        }
    }

    public struct ActorConsequence
    {
        public int Region; public uint Npc; public ConsequenceKind Kind; public byte Target; public int Arg;
        public const int WireSize = 4 + 4 + 1 + 1 + 4;   // 14 B (+ type)

        public void Write(NetDataWriter w) { w.Put((byte)MsgType.ActorConsequence); w.Put(Region); w.Put(Npc); w.Put((byte)Kind); w.Put(Target); w.Put(Arg); }

        public static bool TryRead(NetDataReader r, out ActorConsequence c)
        {
            c = default(ActorConsequence);
            if (r.AvailableBytes != WireSize) return false;
            c.Region = r.GetInt(); c.Npc = r.GetUInt(); byte k = r.GetByte(); c.Target = r.GetByte(); c.Arg = r.GetInt();
            if (k < 1 || k > 7 || c.Npc == 0 || c.Target < 1 || c.Target > 7) return false;
            if (k == (byte)ConsequenceKind.PoliceCall && (c.Arg < 0 || c.Arg > 5)) return false;
            c.Kind = (ConsequenceKind)k;
            return true;
        }
    }

    public static class ActorRules
    {
        // W10.1: census namespace of a forwarded NPC: the region's additive scene or MainScene (all residents live there).
        public static bool ForwardNamespace(int ns, int region) { return ns == region || ns == IdentityNamespace.MainScene; }
        public const double CalmRelease = 5.0, PollSeconds = 0.5;

        public static ActorEventKind? Of(string originalMethod)
        {
            switch (originalMethod)
            {
                case "Player_Is_Seen": return ActorEventKind.Seen;
                case "Player_Lost": return ActorEventKind.Lost;
                case "Player_In_Hear_Range": return ActorEventKind.InHear;
                case "Player_Out_Hear_Range": return ActorEventKind.OutHear;
                case "HeardSoundAction": return ActorEventKind.Heard;
                case "FallAsleep": return ActorEventKind.Asleep;
                default: return null;   // decided by the authority's own simulation (break-in, alerts, warnings, dog range)
            }
        }

        // Events that concern a specific player's perception (engage the actor); hearing a noise / being knocked out do not.
        public static bool Perception(ActorEventKind k) { return k == ActorEventKind.Seen || k == ActorEventKind.Lost || k == ActorEventKind.InHear || k == ActorEventKind.OutHear; }

        // 0 = nobody engaged. The first actor stays engaged: no switching to another (closer) player.
        public static byte Engage(byte current, byte actor) { return current == 0 ? actor : current; }

        // A perception event of `actor` is applied when that actor is (now) the engaged one.
        public static bool Applies(byte engaged, byte actor) { return engaged == actor; }

        public static bool Release(bool calm, double calmSeconds, bool actorGone) { return actorGone || (calm && calmSeconds >= CalmRelease); }

        // On the simulating PC a local sensor callback is ignored while the NPC is engaged with the remote player.
        public static bool LocalSensorIgnored(byte engaged, byte localSlot) { return engaged != 0 && engaged != localSlot; }

        // W10.6 (R4): the perceiving PC's own gate inputs of the original Player_Is_Seen (AI IL_003a..IL_006d): AI.isOnPossesion /
        // isOnPossesionRange (written only by OnPossesion triggers for THAT PC's player, OnPossesion IL_007e / IL_012a / IL_008f /
        // IL_012b) and PlayerScript.isInvisible. Carried in ActorEvent.F of a perception event (unused there before; wire size
        // unchanged); the authority's remote context uses them instead of its own player's values.
        public const byte OnPossession = 1, InPossessionRange = 2, Invisible = 4;
        public static float PackPerception(bool onPossession, bool inRange, bool invisible) { return (onPossession ? OnPossession : 0) | (inRange ? InPossessionRange : 0) | (invisible ? Invisible : 0); }
        public static byte PerceptionFlags(float f) { return f >= 0f && f <= 7f && f == (float)(int)f ? (byte)(int)f : (byte)0; }
        public static bool Has(byte flags, byte f) { return (flags & f) != 0; }

        // W10.6 (R4): the original sensor pulses of AI.Update that the observer PC must run itself (they sit in the decision block
        // the observer skips): hearing RangeSensor every 0.25 s while isOnPossesionRange (IL_0091..IL_00c8), sight RaySensor every
        // 0.05 s while distance(AI, player) < PlayerScript.detectDistance (IL_01a3..IL_0201).
        public const float HearPulse = 0.25f, RayPulse = 0.05f;
        public static bool PulseHearing(bool inRange, ref float timer, float dt) { if (!inRange) return false; timer += dt; if (timer <= HearPulse) return false; timer = 0f; return true; }
        public static bool PulseRay(float distance, float detectDistance, ref float timer, float dt) { if (!(distance < detectDistance)) return false; timer += dt; if (timer <= RayPulse) return false; timer = 0f; return true; }
    }
}
