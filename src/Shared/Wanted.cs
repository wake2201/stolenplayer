using System;

namespace TS2MP.Shared
{
    public static class SeatSafety
    {
        public static bool Clear(int stars, bool pursuit) { return stars == 0 && !pursuit; }
        public static bool CanRelease(bool stopped, bool fresh, bool joint, bool ui)
        {
            return stopped && fresh && !joint && !ui;
        }
    }

    // W10.6 police call gate (moved from Police.cs in W11; unchanged): one call per calling NPC per 2 s (the original surprise
    // cool-down, AI.Update IL_2da7 / IL_2a13) unless the stars escalate.
    public sealed class PoliceCallGate
    {
        public const double MinSeconds = 2.0;
        readonly System.Collections.Generic.Dictionary<int, double> _last = new System.Collections.Generic.Dictionary<int, double>();
        readonly System.Collections.Generic.Dictionary<int, int> _stars = new System.Collections.Generic.Dictionary<int, int>();
        readonly System.Collections.Generic.List<int> _old = new System.Collections.Generic.List<int>(8);
        public long Accepted { get; private set; }
        public long Duplicates { get; private set; }

        public bool Accept(int caller, int stars, double now)
        {
            double at; int had;
            if (_last.TryGetValue(caller, out at) && now - at < MinSeconds && now >= at && _stars.TryGetValue(caller, out had) && stars <= had) { Duplicates++; return false; }
            if (_last.Count >= 64)
            {
                _old.Clear(); foreach (var kv in _last) if (now - kv.Value >= MinSeconds) _old.Add(kv.Key);
                foreach (var k in _old) { _last.Remove(k); _stars.Remove(k); }
                if (_last.Count >= 64) { _last.Clear(); _stars.Clear(); }
            }
            _last[caller] = now; _stars[caller] = stars; Accepted++;
            return true;
        }

        public void Clear() { _last.Clear(); _stars.Clear(); }
    }
}
