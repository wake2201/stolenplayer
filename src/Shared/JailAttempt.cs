// 0.1.4: one cooperative escape attempt in the Jail (pure logic, offline-tested; Unity side: src/Plugin/JailSync.cs).
//
// Logged defect (0.1.3 two-PC run, host log 795..1353): an arrest inside the Jail reloaded only the caught player's scene. The
// teammate kept the region epoch alive, so the new scene was reconciled to alerted guards, opened doors, the freed associate and the
// taken crowbar; the guards arrested the returned player again within seconds.
//
// Rule: the host counts attempts (Region scope, Jail, WorldKeys.JailAttempt). A player caught inside the Jail asks the host to end the
// attempt it is playing. The host ends it once: every player whose committed region is the Jail takes part (one or both; a player
// elsewhere is never touched), the shared Jail state starts a new region epoch, and each participant runs the original Jail scene load.
// Gameplay continues when every participant reported its new scene as synchronized (or left / disconnected / the time limit passed).
// Stale work is refused by identity: region epoch (objects, interactables), lease epoch (NER baselines, events, states), the scene
// serials of the ended attempt (scene reports) and the attempt number itself (requests, ready reports, NPC actions and consequences).
using LiteNetLib.Utils;

namespace TS2MP.Shared
{
    public enum JailPhase : byte { Active = 0, Resetting = 1 }

    public struct JailAttemptRecord
    {
        public const int WireSize = 6;
        public ushort Attempt; public JailPhase Phase; public byte Players, Ready, By;   // Players / Ready: bit per slot of the running reset
        public static readonly JailAttemptRecord First = new JailAttemptRecord { Attempt = 1 };
        public bool Has(byte slot) { return slot >= 1 && slot <= 7 && (Players & (1 << slot)) != 0; }
        public bool IsReady(byte slot) { return slot >= 1 && slot <= 7 && (Ready & (1 << slot)) != 0; }
        public bool AllReady { get { return (Players & ~Ready) == 0; } }
        public byte[] ToBytes() { return new[] { (byte)Attempt, (byte)(Attempt >> 8), (byte)Phase, Players, Ready, By }; }
        public static bool TryParse(byte[] b, out JailAttemptRecord r)
        {
            r = default(JailAttemptRecord);
            if (b == null || b.Length != WireSize || b[2] > 1 || b[5] > 7) return false;
            r.Attempt = (ushort)(b[0] | b[1] << 8); r.Phase = (JailPhase)b[2]; r.Players = b[3]; r.Ready = b[4]; r.By = b[5];
            return r.Attempt != 0;
        }
        public override string ToString() { return "attempt " + Attempt + " " + Phase + (Phase == JailPhase.Resetting ? " players " + Players.ToString("X2") + " ready " + Ready.ToString("X2") : "") + (By != 0 ? " (caught: P" + By + ")" : ""); }
    }

    public static class JailAttemptRules
    {
        public const double ReadyTimeout = 60.0;    // host: a participant that never reports ends the wait, never the attempt
        public const double HoldMax = 25.0;         // participant: longest wait for the teammate after its own scene is ready
        public const double AnswerSeconds = 6.0;    // caught player: without an answer the original caught screen stays in charge
        public const double ScreenSeconds = 1.5;    // the caught player sees the original caught screen at least this long

        public static ushort Next(ushort a) { return (ushort)(a == ushort.MaxValue ? 1 : a + 1); }
        public static byte[] Wire(ushort attempt) { return new[] { (byte)attempt, (byte)(attempt >> 8) }; }
        public static bool TryWire(byte[] b, out ushort attempt) { attempt = b != null && b.Length == 2 ? (ushort)(b[0] | b[1] << 8) : (ushort)0; return attempt != 0; }

        // NPC action / consequence stamps: 0 = not sent from an attempt (every other region, or a PC without the module).
        public static bool SameAttempt(ushort stamp, ushort mine) { return stamp == 0 || mine == 0 || stamp == mine; }

        // This PC runs the reset of a record: named as a participant, not done yet, and really playing inside the Jail right now.
        public static bool MustReload(JailAttemptRecord r, ushort done, byte me) { return r.Phase == JailPhase.Resetting && r.Attempt != done && r.Has(me); }

        // Wait at the start of the new attempt: own scene ready, teammate not yet, bounded.
        public static bool Hold(JailAttemptRecord r, byte me, double waited)
        {
            return r.Phase == JailPhase.Resetting && r.Has(me) && r.IsReady(me) && !r.AllReady && waited < HoldMax;
        }

        // Hardcore: the original SelectJail empties ItemJail0..29 before it stores the newly confiscated items, so items of an earlier
        // arrest that still lie in the Jail would be gone. kept = old entries that still lie there; fresh = the new list. Max 30 keys.
        public static System.Collections.Generic.List<int> MergeConfiscated(System.Collections.Generic.IList<int> old, System.Collections.Generic.IDictionary<int, int> lying, System.Collections.Generic.IList<int> fresh, int max)
        {
            var all = new System.Collections.Generic.List<int>(fresh); var left = new System.Collections.Generic.Dictionary<int, int>(lying);
            foreach (int id in old) { int n; if (id <= 0 || all.Count >= max || !left.TryGetValue(id, out n) || n <= 0) continue; left[id] = n - 1; all.Add(id); }
            return all;
        }
    }
}
