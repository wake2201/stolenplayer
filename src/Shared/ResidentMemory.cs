// 0.1.11 C / E: what one player's encounter leaves behind in an original resident (AI), pure rules.
using System;
using System.Collections.Generic;

namespace TS2MP.Shared
{
    // AI.HeardSoundAction calls the police on a mere noise once the resident was disturbed too often (maxTimesDisturb < 0) or was
    // alarmed for more than 6 s (peaceBelow70SecondsTime). Both are one value per resident: in single player that is the player's
    // own history. With two players, Player 1's noise and arrests filled them and the first noise of Player 2 called the police on
    // Player 2 (0.1.10 client log: call for P2 1 s after a noise, 265 s after that resident last reacted to P2). The memory is
    // kept per player and life: the native fields always hold that of the player the resident reacts to.
    public sealed class DisturbBook
    {
        struct Rec { public ushort Life; public float Below70; public int Disturb; }
        sealed class Entry { public byte Actor; public ushort Life; public readonly Rec[] R = new Rec[NerTargets.Slots]; }
        readonly Dictionary<int, Entry> _d = new Dictionary<int, Entry>(64);
        public int Count { get { return _d.Count; } }
        public void Clear() { _d.Clear(); }

        // The resident now reacts to `player`: true = the native fields must be written with the returned values.
        public bool Turn(int npc, byte player, ushort life, int sceneDisturb, ref float below70, ref int disturb)
        {
            if (player == 0 || player >= NerTargets.Slots || life == 0) return false;
            Entry e;
            if (!_d.TryGetValue(npc, out e)) { _d[npc] = new Entry { Actor = player, Life = life }; return false; }   // first player: the native history is theirs
            if (e.Actor == player && e.Life == life) return false;
            e.R[e.Actor] = new Rec { Life = e.Life, Below70 = below70, Disturb = disturb };
            var r = e.R[player]; bool same = r.Life == life;
            e.Actor = player; e.Life = life;
            float b = same ? r.Below70 : 0f; int n = same ? r.Disturb : sceneDisturb;
            if (b == below70 && n == disturb) return false;
            below70 = b; disturb = n; return true;
        }
    }

    // A resident / guard that caught a player stops for good (AI.Update: agent disabled, catchedPlayer = true; the armed branch
    // never leaves it) because the original arrest reloads the scene. The in-place respawn does not: the capture ends with the
    // caught player's life, or after a bounded time when that life never ends (consequence refused, player left).
    public sealed class CaptureBook
    {
        public const double MaxSeconds = 15.0;
        struct Rec { public byte Player; public ushort Life; public double At; }
        readonly Dictionary<int, Rec> _d = new Dictionary<int, Rec>(8);
        readonly List<int> _due = new List<int>(8);
        public int Count { get { return _d.Count; } }
        public void Clear() { _d.Clear(); }
        public void Record(int npc, byte player, ushort life, double now) { if (player != 0) _d[npc] = new Rec { Player = player, Life = life, At = now }; }
        public static bool Over(ushort lifeAtCapture, ushort lifeNow, double seconds) { return lifeNow != lifeAtCapture || seconds >= MaxSeconds; }
        public List<int> Due(double now, Func<byte, ushort> lifeOf)
        {
            _due.Clear(); foreach (var kv in _d) if (Over(kv.Value.Life, lifeOf(kv.Value.Player), now - kv.Value.At)) _due.Add(kv.Key);
            return _due;
        }
        public byte Take(int npc) { Rec r; if (!_d.TryGetValue(npc, out r)) return 0; _d.Remove(npc); return r.Player; }
    }

    public static class ResidentResume
    {
        // Takeover: the previous simulator had this resident's A* agent off (its own distance LOD, or a capture) although nothing on
        // the new PC keeps it off. Only the original LOD exit (AI.Update: disabledOnDistance true -> false = agent on +
        // ChangeBehaviour) starts it again, so the resident is handed to that path. Bed / chair / work / knocked out: left alone.
        public static bool HandToLod(bool agentOn, bool lodOff, bool sleeping, bool sitting, bool away, bool knocked) { return !agentOn && !lodOff && !sleeping && !sitting && !away && !knocked; }
        // Self-test on the simulator: is this agent off without an original reason? AI.Update keeps it off while the resident sleeps
        // (IL_3a71), lies down (IL_3dd2) or sits (IL_3b14, IL_3be0), and for the far LOD (IL_0e7c); the next hour change starts it again.
        public static bool StuckAgent(bool agentOn, bool lodOff, bool outDisabled, bool sleeping, bool lyingDown, bool sitting) { return !agentOn && !lodOff && !outDisabled && !sleeping && !lyingDown && !sitting; }
        // After a capture: does the resident keep the other player as its target (true) or return to its routine?
        public static bool KeepsOther(byte actor, byte caught, bool otherAvailable) { return actor != 0 && actor != caught && otherAvailable; }
    }

}
