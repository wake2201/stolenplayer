// W11.3 encounter / pursuit generations and the police, consequence and escalation rules built on them (0.38.3, protocol 61).
// Authority: each player's OWN PC decides its player's encounter (it runs GotCaught, StartPoliceChase / Activate_Chase,
// End_Chase); the other PC only learns it (MsgType 45 Encounter, reliable, entity channel) and never writes it.
//   Life    +1 at every caught / death episode begin: everything bound to the previous life (an NPC alarm, a delayed call, a taser
//           decision, a PolicemanKilledResponse step) belongs to an encounter that ended - the original single player reloads the
//           scene at that point (GameManager.GotCaught -> LoadCheckpoint / jail), the in-place respawn does not.
//   Pursuit +1 at every original Activate_Chase that opens a pursuit (PlayerScript.isPoliceChase false -> true).
//   Active  = PlayerScript.isPoliceChase of that player (the original pursuit flag), Stars = Police_Manager.current_stars.
using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public struct EncounterState
    {
        public byte Slot; public ushort Life; public ushort Pursuit; public bool Active; public byte Stars;
        public override string ToString() { return "P" + Slot + " life " + Life + " pursuit " + Pursuit + (Active ? " active" : " none") + " stars " + Stars; }
    }

    public static class EncounterCodec
    {
        public const int Size = 1 + 2 + 2 + 1;   // slot, life, pursuit, flags (bit 0 active, bits 1-2 stars)
        public static void Write(NetDataWriter w, EncounterState s)
        {
            w.Put((byte)MsgType.Encounter); w.Put(s.Slot); w.Put(s.Life); w.Put(s.Pursuit);
            w.Put((byte)((s.Active ? 1 : 0) | ((Math.Min(s.Stars, (byte)3) & 3) << 1)));
        }
        // reader positioned after the MsgType byte
        public static bool TryRead(NetDataReader r, out EncounterState s)
        {
            s = default(EncounterState); if (r.AvailableBytes < Size) return false;
            s.Slot = r.GetByte(); s.Life = r.GetUShort(); s.Pursuit = r.GetUShort(); byte f = r.GetByte(); s.Active = (f & 1) != 0; s.Stars = (byte)((f >> 1) & 3);
            return s.Slot >= 1 && s.Slot <= 7 && s.Life != 0;
        }
    }

    public static class EncounterRules
    {
        // ushort generations wrap: a is newer than b when it is ahead by less than half the range
        public static bool Newer(ushort a, ushort b) { return a != b && (ushort)(a - b) < 0x8000; }
        public static ushort Next(ushort g) { g++; return g == 0 ? (ushort)1 : g; }   // 0 = "never" / unknown

        // G2: may a police unit actively pursue / ram / tase / arrest this player? Only a player with an active pursuit, and not one
        // whose earlier encounter this unit already served (bound = Key(life, pursuit) when the unit first engaged that player,
        // 0 = never engaged). Original police never establish an offence themselves (no PolicemanAI / CopCar caller of
        // StartPoliceChase): a new offence opens a pursuit first. Perception (sight / hearing) is recorded regardless.
        public static bool PoliceEligible(bool available, bool active, uint current, uint bound)
        {
            return available && active && (bound == 0 || bound == current);
        }
        public static uint Key(ushort life, ushort pursuit) { return ((uint)life << 16) | pursuit; }
        // 0.38.2 negative control (NerActors.Select): every present player that is not down was a candidate
        public static bool PoliceCandidate0382(bool available) { return available; }

        // G1: the target PC validates a consequence against its own current encounter before running the original player method.
        public static ConsequenceVerdict Accept(NerConsequenceKind k, ushort stampLife, ushort stampPursuit, EncounterState cur, bool down)
        {
            if (k == NerConsequenceKind.Marked) return ConsequenceVerdict.Accept;   // a world fact (the NPC was highlighted), no player effect
            if (stampLife == 0) return ConsequenceVerdict.NoStamp;
            if (stampLife != cur.Life) return ConsequenceVerdict.StaleLife;
            if (down && k != NerConsequenceKind.SeenByNpc) return ConsequenceVerdict.Down;   // caught screen: the encounter is closing
            if (k == NerConsequenceKind.Tazed)
            {
                if (!cur.Active) return ConsequenceVerdict.NotPursued;
                if (stampPursuit != cur.Pursuit) return ConsequenceVerdict.StalePursuit;
            }
            return ConsequenceVerdict.Accept;
        }

        // 0.38.2 negative control: every consequence ran (no stamp existed)
        public static ConsequenceVerdict Accept0382() { return ConsequenceVerdict.Accept; }
    }

    public enum ConsequenceVerdict : byte { Accept, NoStamp, StaleLife, StalePursuit, NotPursued, Down }

    // Per-slot book of the encounters this PC knows (own = written locally, the teammate's = from its Encounter messages).
    public sealed class EncounterBook
    {
        readonly EncounterState[] _s = new EncounterState[8];
        public long Accepted { get; private set; }
        public long Ignored { get; private set; }

        public EncounterState Get(byte slot) { return slot >= 1 && slot < 8 ? _s[slot] : default(EncounterState); }

        // returns true when the life changed (the player's previous encounter ended); out-of-order / repeated states are ignored
        public bool Apply(EncounterState s, out bool lifeChanged, out bool pursuitChanged)
        {
            lifeChanged = pursuitChanged = false;
            if (s.Slot < 1 || s.Slot >= 8 || s.Life == 0) { Ignored++; return false; }
            var c = _s[s.Slot];
            if (c.Life != 0)
            {
                if (EncounterRules.Newer(c.Life, s.Life)) { Ignored++; return false; }
                if (c.Life == s.Life && EncounterRules.Newer(c.Pursuit, s.Pursuit)) { Ignored++; return false; }
            }
            lifeChanged = c.Life != 0 && c.Life != s.Life; pursuitChanged = c.Pursuit != s.Pursuit;
            _s[s.Slot] = s; Accepted++;
            return true;
        }

        public void Forget(byte slot) { if (slot >= 1 && slot < 8) _s[slot] = default(EncounterState); }
    }

    // G3: who an NPC's current alarm belongs to. The player that caused it (offence perceived: seen in a possession, attack /
    // knockout, a heard action), else the NPC's target when it became busy - with that player's life at that moment. Calls of the
    // NPC are charged to the owner only while the owner's life is unchanged; a new offence re-owns the encounter.
    public sealed class NpcEncounter
    {
        public byte Owner { get; private set; }
        public ushort Life { get; private set; }
        public bool Open { get { return Owner != 0; } }
        public void Offence(byte player, ushort life) { if (player == 0 || life == 0) return; Owner = player; Life = life; }
        public void Busy(byte target, ushort life) { if (Owner == 0 && target != 0 && life != 0) { Owner = target; Life = life; } }
        public void Calm() { Owner = 0; Life = 0; }
        public bool Stale(ushort currentLifeOfOwner) { return Owner != 0 && currentLifeOfOwner != Life; }
    }

    // G4: AI.policeStarsAmount (AI..ctor IL_00f6 = 1; <Delayed_Police_Call>d__277.MoveNext IL_0093..IL_00a5 +1 up to 3 after each call)
    // kept per NPC, player and life instead of once per NPC object: the original memory lives until the scene reloads (= the
    // arrest in single player), so a new life starts at the constructor value again and one player's calls never raise the other's.
    public sealed class NpcStarMemory
    {
        public const int Initial = 1, Max = 3;
        readonly Dictionary<long, int> _m = new Dictionary<long, int>();
        public long Escalations { get; private set; }
        static long K(int npc, byte player, ushort life) { return ((long)npc << 24) | ((long)player << 16) | life; }
        public int Get(int npc, byte player, ushort life) { int v; return _m.TryGetValue(K(npc, player, life), out v) ? v : Initial; }
        public void Store(int npc, byte player, ushort life, int stars)
        {
            if (stars < Initial) stars = Initial; if (stars > Max) stars = Max;
            if (_m.Count > 1024) _m.Clear();
            int had = Get(npc, player, life); if (stars > had) Escalations++;
            _m[K(npc, player, life)] = stars;
        }
        // the original increment (MoveNext IL_0093..IL_00a5)
        public static int Escalate(int stars) { return stars < Max ? stars + 1 : stars; }
        public int Count { get { return _m.Count; } }
        public void Clear() { _m.Clear(); }
    }

    // 0.38.2 negative control of E4: one field per NPC object, never reset by the in-place respawn
    public sealed class NpcStarField0382
    {
        int _v = NpcStarMemory.Initial;
        public int Call() { int s = _v; _v = NpcStarMemory.Escalate(_v); return s; }
    }

    public enum WantedOrigin : byte { Original, Replicated }

    // Structured wanted-level diagnostics (event-based, never per frame).
    public static class WantedDiag
    {
        public static string Line(byte player, int from, int to, string how, string source, string reason, WantedOrigin origin, ushort life, ushort pursuit)
        {
            return "WANTED P" + player + " " + from + " -> " + to + " by " + how + " | source " + (source ?? "-") + " | reason " + (reason ?? "-")
                + " | origin " + origin + " | encounter life " + life + " pursuit " + pursuit;
        }
    }
}

namespace TS2MP.Shared
{
    // G3: who a police call belongs to (WantedGate.Resolve on the simulating PC). Order: a resumed delayed call's captured encounter,
    // then the NPC's open encounter, then the fallback (the remote context's target / a replayed action's sender / this PC's player)
    // with that player's current life. Valid only while the owner's life is unchanged.
    public static class CallOwnerRule
    {
        public static bool Resolve(byte resumeOwner, ushort resumeLife, NpcEncounter enc, byte fallback, byte me, System.Func<byte, ushort> lifeOf, out byte owner, out ushort life)
        {
            if (resumeOwner != 0) { owner = resumeOwner; life = resumeLife; }
            else if (enc != null && enc.Open) { owner = enc.Owner; life = enc.Life; }
            else { owner = fallback != 0 ? fallback : me; life = lifeOf(owner); }
            return life == lifeOf(owner);
        }
    }
}
