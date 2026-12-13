// W11.2 (T1) multi-player perception of one NPC: an independent perception record per player and a stable target selection.
// Replaces the 0.38.1 exclusive engagement (NerEngagement: the first actor stays engaged, the simulator's own sensor callbacks are
// refused, a remote Seen is ignored while the NPC is busy). The record only decides WHICH player the original AI reacts to; the
// region's simulating PC (network authority, NER lease) is unaffected and runs the original AI against the selected target.
//   Threat class per player: Attack (10 s after an attack on the NPC) > SeenIllegal (seen while trespassing: the original
//   possession gates) > Seen (sensor contact; kept 2.5 s after Lost - the original Player_Lost search runs in the meantime) >
//   InHear (between Player_In_Hear_Range and Player_Out_Hear_Range) > None.
//   Selection: keep the current target unless it is unavailable (gone / down / not in the region) or has no threat left; switch at
//   once to a HIGHER class; switch within the same class only to a clearly closer player (score 1.25 x) after a dwell of 1.5 s
//   (no oscillation between two players at similar distances). While the NPC is still busy with its target (alarm states of the
//   original AI) and nobody else has a threat, the target is kept.
using System;

namespace TS2MP.Shared
{
    public enum NerThreat : byte { None = 0, InHear = 1, Seen = 2, SeenIllegal = 3, Attack = 4 }

    public sealed class NerTargets
    {
        public const double SeenMemory = 2.5, AttackMemory = 10.0, Dwell = 1.5;
        public const float SwitchRatio = 1.25f, MinDistance = 0.5f;
        public const int Slots = 8;   // player slots 1..7 (wire Target range)

        struct Rec { public bool Seen, Hear, Illegal, Available; public double LostAt, AttackAt; public float Dist; }
        readonly Rec[] _r = new Rec[Slots];
        public byte Target { get; private set; }
        public double TargetSince { get; private set; }
        public long Switches { get; private set; }

        public NerTargets() { for (int i = 0; i < Slots; i++) { _r[i].LostAt = -1; _r[i].AttackAt = -1; _r[i].Available = true; _r[i].Dist = float.MaxValue; } }

        static bool Ok(byte p) { return p >= 1 && p < Slots; }

        // ---- stimuli (the original callbacks of that player's PC) ----
        public void Seen(byte p, bool illegal, double now) { if (!Ok(p)) return; _r[p].Seen = true; _r[p].Illegal = illegal; _r[p].LostAt = -1; }
        public void Lost(byte p, double now) { if (!Ok(p) || !_r[p].Seen) return; _r[p].Seen = false; _r[p].LostAt = now; }
        public void InHear(byte p) { if (Ok(p)) _r[p].Hear = true; }
        public void OutHear(byte p) { if (Ok(p)) _r[p].Hear = false; }
        public void Attacked(byte p, double now) { if (Ok(p)) _r[p].AttackAt = now; }
        public void SetAvailable(byte p, bool available) { if (Ok(p)) _r[p].Available = available; }
        public void SetDistance(byte p, float d) { if (Ok(p)) _r[p].Dist = d; }
        public bool Available(byte p) { return Ok(p) && _r[p].Available; }
        public bool InSight(byte p) { return Ok(p) && _r[p].Seen; }
        // the player hid / left: an open sight contact ends like an original Player_Lost
        public bool ForceLost(byte p, double now) { if (!Ok(p) || !_r[p].Seen) return false; Lost(p, now); return true; }
        public void Forget(byte p) { if (!Ok(p)) return; _r[p].Seen = _r[p].Hear = _r[p].Illegal = false; _r[p].LostAt = -1; _r[p].AttackAt = -1; }

        public NerThreat Threat(byte p, double now)
        {
            if (!Ok(p)) return NerThreat.None;
            var r = _r[p];
            if (r.AttackAt >= 0 && now - r.AttackAt < AttackMemory) return NerThreat.Attack;
            bool seen = r.Seen || (r.LostAt >= 0 && now - r.LostAt < SeenMemory);
            if (seen) return r.Illegal ? NerThreat.SeenIllegal : NerThreat.Seen;
            return r.Hear ? NerThreat.InHear : NerThreat.None;
        }

        float Score(byte p) { float d = _r[p].Dist; return 1f / (d < MinDistance ? MinDistance : d); }

        public bool Any(double now) { for (byte p = 1; p < Slots; p++) if (Threat(p, now) != NerThreat.None) return true; return false; }

        // Make p the target (takeover: the previous simulator's selection continues here).
        public void Force(byte p, double now) { Target = Ok(p) ? p : (byte)0; TargetSince = now; }

        // The target the original AI reacts to now. busy = the original alarm state of the NPC (sees_player / Escape_Home /
        // calling_cops / checkItOut): its target is kept while available and nobody else is a threat.
        public byte Select(double now, bool busy)
        {
            byte best = 0; NerThreat bc = NerThreat.None; float bs = 0f;
            for (byte p = 1; p < Slots; p++)
            {
                if (!_r[p].Available) continue;
                var c = Threat(p, now); if (c == NerThreat.None) continue;
                float s = Score(p);
                if (c > bc || (c == bc && s > bs)) { best = p; bc = c; bs = s; }
            }
            byte cur = Target;
            bool curOk = cur != 0 && _r[cur].Available;
            NerThreat cc = curOk ? Threat(cur, now) : NerThreat.None;
            byte next = cur;
            if (!curOk) next = best;
            else if (cc == NerThreat.None) next = best != 0 ? best : (busy ? cur : (byte)0);
            else if (best != 0 && best != cur)
            {
                if (bc > cc) next = best;
                else if (bc == cc && bs >= Score(cur) * SwitchRatio && now - TargetSince >= Dwell) next = best;
            }
            if (next != cur) { Target = next; TargetSince = now; if (next != 0 && cur != 0) Switches++; }
            return Target;
        }
    }
}

namespace TS2MP.Shared
{
    // W11.2 (D6): which player a police call of an NPC belongs to when it is made OUTSIDE the remote context. 0 = this PC's player.
    public static class NerCallAttribution
    {
        // when AI.Delayed_Police_Call creates its coroutine: the remote context's target, else the sender of the replayed hearing /
        // knockout action being applied (cause), else this PC's player
        public static byte AtCreation(bool inContext, byte contextActor, byte cause) { return inContext ? contextActor : cause; }
        // at PlayerScript.StartPoliceChase: the player captured for the resumed delayed call, else the replayed action's sender
        public static byte AtCall(byte resumedFor, byte cause) { return resumedFor != 0 ? resumedFor : cause; }
        // negative control (0.38.1): the player engaged at RESUME time
        public static byte AtResume0381(byte engagedAtResume) { return engagedAtResume; }
    }
}
