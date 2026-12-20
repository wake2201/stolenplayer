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

        // QA3: police consequences never cross peers. A resident or guard acts in its own encounter,
        // no pursuit required: the original single player runs it while isPoliceChase is false) - bound to the player's LIFE only,
        // which the common checks above already validated. 0.38.3 applied the pursuit rule to every source: client 19:10:37
        // "consequence Tazed(6) of Resident:748B6F3C for P2 rejected: NotPursued".
        public static ConsequenceVerdict Accept(NerKind source, NerConsequenceKind k, ushort stampLife, ushort stampPursuit, EncounterState cur, bool down)
        {
            if (NerKinds.Police(source) || k == NerConsequenceKind.CarCompromised || k == NerConsequenceKind.CarUncompromised) return ConsequenceVerdict.RemotePolice;
            if (k == NerConsequenceKind.Tazed)
                return Accept(NerConsequenceKind.Spotted, stampLife, stampPursuit, cur, down);   // the life / caught-screen checks only
            return Accept(k, stampLife, stampPursuit, cur, down);
        }

        // 0.38.2 negative control: every consequence ran (no stamp existed)
        public static ConsequenceVerdict Accept0382() { return ConsequenceVerdict.Accept; }
    }

    public enum ConsequenceVerdict : byte { Accept, NoStamp, StaleLife, StalePursuit, NotPursued, Down, RemotePolice }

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

    // NPCQA2: the end of a player's life on the PC that SIMULATES the NPC. In single player the arrest reloads the scene, so every
    // resident starts the next life with its scene values; with an in-place respawn the simulator keeps the NPC object, and its
    // alarm memory of the ended encounter (peace_amount, peaceBelow70SecondsTime > 6 s, maxTimesDisturb < 0 - the disturbance
    // branch of HeardSoundAction IL_011f..IL_015b calls the police on the next mere noise) produced a new call against the respawned
    // player (alpha.2 NPCQA1 host log: delayed PoliceCall(1) routed to P2 life 2 right after the respawn). Only NPCs whose alarm
    // belongs to the ended life are reset (an NPC that a new offence of the other player re-owned is left alone).
    public static class EncounterLifeEnd
    {
        // original scene values (AI..ctor IL_0085 peace_amount = 248, IL_00c7 maxTimesDisturb = 4; peaceBelow70SecondsTime 0)
        public const float CtorPeace = 248f; public const int CtorMaxDisturb = 4;
        // actor = the player the NPC reacts to now (0 none); contactLife = that player's life at the NPC's last contact with him
        public static bool Bound(NpcEncounter enc, byte player, ushort endedLife, byte actor, bool busy, ushort contactLife)
        {
            if (player == 0 || endedLife == 0) return false;
            if (enc != null && enc.Open) return enc.Owner == player && enc.Life == endedLife;   // the alarm's owner decides
            if (actor != 0 && actor != player) return false;   // reacting to the other player now: that encounter's memory
            return contactLife == endedLife || (busy && actor == player);
        }
        // the scene value captured when the NPC was registered calm, else the constructor value
        public static float Peace(bool captured, float capturedPeace) { return captured && capturedPeace > 0f && !float.IsNaN(capturedPeace) ? capturedPeace : CtorPeace; }
        public static int MaxDisturb(bool captured, int capturedValue) { return captured && capturedValue >= 0 ? capturedValue : CtorMaxDisturb; }
    }

    // G4: AI.policeStarsAmount (AI..ctor IL_00f6 = 1; <Delayed_Police_Call>d__277.MoveNext IL_0093..IL_00a5 +1 up to 3 after each call)
    // kept per NPC, player and life instead of once per NPC object: the original memory lives until the scene reloads (= the
    // arrest in single player), so a new life starts at the constructor value again and one player's calls never raise the other's.
    public sealed class NpcStarMemory
    {
        public const int Initial = 1, Max = 3;
        readonly Dictionary<long, int> _m = new Dictionary<long, int>();
        public long Escalations { get; private set; }
        // W11.4: npc = a stable id (NpcIds.Stable: NER kind + census id, the same on both PCs) so the memory survives a simulator
        // handover; NpcIds.Local (instance id) only for an NPC the census does not know
        static long K(long npc, byte player, ushort life) { return (npc << 24) | ((long)player << 16) | life; }
        public int Get(long npc, byte player, ushort life) { int v; return _m.TryGetValue(K(npc, player, life), out v) ? v : Initial; }
        // every (player, life, stars) entry of one NPC (handover export)
        public int Export(long npc, List<NpcAlarmStars> into)
        {
            into.Clear();
            foreach (var kv in _m) if ((kv.Key >> 24) == npc && into.Count < NpcAlarm.MaxStars) into.Add(new NpcAlarmStars { Player = (byte)((kv.Key >> 16) & 0xFF), Life = (ushort)(kv.Key & 0xFFFF), Stars = (byte)kv.Value });
            return into.Count;
        }
        // handover import: the previous simulator's memory, never lowering what this PC already knows
        public void Import(long npc, NpcAlarmStars s) { if (s.Player == 0 || s.Life == 0) return; if (Get(npc, s.Player, s.Life) < s.Stars) Store(npc, s.Player, s.Life, s.Stars); }
        public void Store(long npc, byte player, ushort life, int stars)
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

    // W11.4 (phase 6) stable NPC identity for the alarm owner / escalation memory: NER key (kind << 32 | census id) of a regional
    // NPC, identical on both PCs; an NPC without a census id keeps its local instance id (bit 35 set, never sent).
    public static class NpcIds
    {
        public const long LocalFlag = 1L << 35;
        public static long Stable(ulong nerKey) { return (long)(nerKey & 0x7FFFFFFFFUL); }
        public static long Local(int iid) { return LocalFlag | (uint)iid; }
        public static bool IsStable(long id) { return id != 0 && (id & LocalFlag) == 0; }
        public static ulong NerKey(long id) { return (ulong)id; }
    }

    public struct NpcAlarmStars { public byte Player; public ushort Life; public byte Stars; }

    // MsgType 46 NpcAlarm (W11.4, reliable, entity channel): the alarm owner (G3) and escalation memory (G4) of one regional NPC,
    // sent by the PC that simulates it on every change, so the PC that takes the region over (lease handover) continues the same
    // encounter: same owner + life, same next-call star level. Owner 0 = the NPC is calm again.
    public struct NpcAlarm
    {
        public const int MaxStars = 8, Header = 1 + 4 + 1 + 2 + 1, Entry = 1 + 2 + 1, MaxSize = 1 + Header + MaxStars * Entry;
        public NerKind Kind; public uint Id; public byte Owner; public ushort Life;
        public List<NpcAlarmStars> Stars;
        public ulong Key { get { return NerKinds.Key(Kind, Id); } }
        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.NpcAlarm); w.Put((byte)Kind); w.Put(Id); w.Put(Owner); w.Put(Life);
            int n = Stars != null ? Math.Min(Stars.Count, MaxStars) : 0; w.Put((byte)n);
            for (int i = 0; i < n; i++) { w.Put(Stars[i].Player); w.Put(Stars[i].Life); w.Put(Stars[i].Stars); }
        }
        // reader positioned after the MsgType byte
        public static bool TryRead(NetDataReader r, out NpcAlarm a, List<NpcAlarmStars> stars)
        {
            a = default(NpcAlarm); if (r.AvailableBytes < Header) return false;
            a.Kind = (NerKind)r.GetByte(); a.Id = r.GetUInt(); a.Owner = r.GetByte(); a.Life = r.GetUShort(); int n = r.GetByte();
            if (n > MaxStars || r.AvailableBytes < n * Entry) return false;
            if (a.Kind != NerKind.Resident && a.Kind != NerKind.Dog && a.Kind != NerKind.Pedestrian) return false;
            if (a.Owner > 7 || (a.Owner != 0 && a.Life == 0)) return false;
            stars.Clear();
            for (int i = 0; i < n; i++)
            {
                var s = new NpcAlarmStars { Player = r.GetByte(), Life = r.GetUShort(), Stars = r.GetByte() };
                if (s.Player < 1 || s.Player > 7 || s.Life == 0 || s.Stars < NpcStarMemory.Initial || s.Stars > NpcStarMemory.Max) return false;
                stars.Add(s);
            }
            a.Stars = stars; return true;
        }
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
