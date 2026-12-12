// W10.5: civilian traffic identity, fixed fleets, physical-replica audit and the passenger wanted HUD (pure rules; Unity side
// src/Plugin/TrafficSync.cs, src/Plugin/WantedShare.cs).
//
// 0.37.4 two-PC evidence (logs 20261211-211347_game_9588 host / 20261211-211403_game_6272 client, MadisonSt):
//   both owners "missedEnable 4 variantUnknown 4", both viewers "copyFailed 4 replicated 0", client "unmapped 7514", while the
//   traffic digest reported no mismatch (it compared the owner's ids with the viewer's BOOK, not with existing copies).
// Original IL (Cecil, Assembly-CSharp 1.27c):
//   AITrafficWaypointRoute.Start IL_0023 -> SpawnTrafficVehicles: unless spawnFromAITrafficController, it instantiates the
//     ROUTE's own spawnTrafficVehicles[] (GameObject prefabs, IL_00f9 / IL_01ce Instantiate) and registers them
//     (AITrafficCar.RegisterCar IL_0105 / IL_01da -> AITrafficController.RegisterCarAI). These cars never pass EnableCar
//     (missedEnable) and their prefab is not an element of AITrafficController.trafficPrefabs: the 0.37.4 variant = index in
//     trafficPrefabs found nothing (0xFFFF) and the viewer could not build a copy.
//   AITrafficController.FixedUpdate IL_120d: the pooled spawner (centerPoint, SpawnTraffic, MoveCarToPool out of zone) runs
//     only with usePooling. The 0.37.4 host drove MadisonSt for 4 minutes with spawnMsgs 4 / despawnMsgs 0: no original
//     pooling there - a fixed fleet of route cars driving the whole region. MoveCarToPool(int) (StopDriving, SetActive(false),
//     trafficPool.Add) parks such a car for good (nothing calls GetCarFromPool without usePooling): the 0.37.4 spawn gate
//     parked the client's 4 cars ("gatePooled 4", activeOriginals 0) and the client saw no traffic at all.
using System;
using System.Collections.Generic;

namespace TS2MP.Shared
{
    // Variant on the wire (EntityLife.Variant) = 16-bit hash of the car's prefab name (GameObject name without "(Clone)").
    // Both PCs load the same scene and prefab assets, so the name identifies the prefab independently of where the original
    // took it from (controller trafficPrefabs, a route's spawnTrafficVehicles, RegisterCarRuntime).
    // W10.6: the "!" above a traffic driver = original SidewalkNPCDetect.Update (IL_0150..IL_027f): concern <= 1 text "",
    // < 10 "!" green, < 30 yellow, else red (same colour on the minimap item). The owner streams the code (NpcState.Peace);
    // a copy keeps the prefab's TextMesh, which 0.37.5 left at its asset text (the "wrong exclamation marks").
    public static class TrafficConcern
    {
        public const byte None = 0, Green = 1, Yellow = 2, Red = 3;
        public static byte Code(float concern) { return concern <= 1f ? None : concern < 10f ? Green : concern < 30f ? Yellow : Red; }
        public static string Text(byte code) { return code == None ? "" : "!"; }
        public static byte Clamp(byte code) { return code > Red ? Red : code; }
    }

    public static class TrafficVariants
    {
        public const ushort Unknown = 0xFFFF;

        public static string BaseName(string goName)
        {
            if (goName == null) return "";
            int k = goName.IndexOf("(Clone)", StringComparison.Ordinal);
            if (k >= 0) goName = goName.Substring(0, k);
            return goName.Trim();
        }

        // FNV-1a 32 over UTF-16 code units, folded to 16 bits; 0xFFFF is reserved for "unknown".
        public static ushort Hash(string baseName)
        {
            if (string.IsNullOrEmpty(baseName)) return Unknown;
            uint h = 2166136261;
            for (int i = 0; i < baseName.Length; i++) { h ^= baseName[i]; h *= 16777619; }
            ushort v = (ushort)((h >> 16) ^ (h & 0xFFFF));
            return v == Unknown ? (ushort)0xFFFE : v;
        }

        // 0.37.4 behaviour (negative control): the index of the name in the controller's trafficPrefabs, else Unknown.
        public static ushort LegacyIndexOf(IList<string> trafficPrefabNames, string carGoName)
        {
            string n = BaseName(carGoName);
            if (trafficPrefabNames != null) for (int i = 0; i < trafficPrefabNames.Count && i < Unknown; i++) if (trafficPrefabNames[i] == n) return (ushort)i;
            return Unknown;
        }
    }

    // name-hash -> prefab, built once per region from every original source; a hash shared by two different names is
    // ambiguous and never resolved (a wrong model is worse than a logged missing copy).
    public sealed class TrafficCatalog<T> where T : class
    {
        readonly Dictionary<ushort, T> _byHash = new Dictionary<ushort, T>();
        readonly Dictionary<ushort, string> _names = new Dictionary<ushort, string>();
        readonly HashSet<ushort> _ambiguous = new HashSet<ushort>();
        public int Count { get { return _byHash.Count - _ambiguous.Count; } }
        public int Ambiguous { get { return _ambiguous.Count; } }
        public void Clear() { _byHash.Clear(); _names.Clear(); _ambiguous.Clear(); }

        // returns false for an empty name or a collision with a different name
        public bool Add(string goName, T prefab)
        {
            string n = TrafficVariants.BaseName(goName); if (n.Length == 0 || prefab == null) return false;
            ushort h = TrafficVariants.Hash(n);
            string had; if (_names.TryGetValue(h, out had)) { if (had == n) return true; _ambiguous.Add(h); return false; }
            _names[h] = n; _byHash[h] = prefab; return true;
        }

        public bool TryGet(ushort hash, out T prefab)
        {
            prefab = null;
            if (hash == TrafficVariants.Unknown || _ambiguous.Contains(hash)) return false;
            return _byHash.TryGetValue(hash, out prefab);
        }
        public bool Contains(ushort hash) { T p; return TryGet(hash, out p); }
        public string NameOf(ushort hash) { string n; return _names.TryGetValue(hash, out n) ? n : "?"; }
        public IEnumerable<string> Names { get { return _names.Values; } }
    }

    public static class TrafficFleetRules
    {
        // Pooled controller (usePooling): W10.4 per-car owners around both players (TrafficOwnerRules.SpawnAllowed).
        // Fixed fleet (no pooling): the cars are not spawned around a player - they drive the whole region, so ONE fleet is
        // simulated per region: the region authority's PC; the other PC parks its own fleet while the authority's player is in
        // the region and resumes it (taking the copies' poses) when that player leaves or this PC becomes the authority.
        public static bool OwnAllowed(bool pooled, bool live, bool teammateHere, bool localIsAuthority, float distance, float shareRadius)
        {
            if (pooled) return TrafficOwnerRules.SpawnAllowed(live, teammateHere, localIsAuthority, distance, shareRadius);
            return !live || !teammateHere || localIsAuthority;
        }

        // While not allowed: pooled -> only own cars inside the authority player's zone are pooled; fleet -> every own car parks.
        public static bool ParkOwnCar(bool pooled, bool allowed, float carToTeammate, float shareRadius)
        {
            if (allowed) return false;
            return pooled ? TrafficOwnerRules.PoolOwnCar(false, carToTeammate, shareRadius) : true;
        }

        // Takeover pairing: every parked own original takes the pose of an unclaimed copy of the same prefab (nearest first is
        // not needed - copies of one prefab are interchangeable). Returns (parkedIndex -> copyId); originals without a copy
        // resume where they were parked.
        public static Dictionary<int, uint> PairTakeover(IList<KeyValuePair<int, ushort>> parked, IList<KeyValuePair<uint, ushort>> copies)
        {
            var map = new Dictionary<int, uint>(); var used = new HashSet<uint>();
            if (parked == null || copies == null) return map;
            foreach (var p in parked)
            {
                if (p.Value == TrafficVariants.Unknown) continue;
                foreach (var c in copies) { if (c.Value != p.Value || used.Contains(c.Key)) continue; used.Add(c.Key); map[p.Key] = c.Key; break; }
            }
            return map;
        }
    }

    // Viewer-side physical audit: a book entry counts only while its copy is a real, visible object (GameObject alive, active
    // in the hierarchy, at least one enabled renderer). Missing ones are rebuilt with a bounded retry; ids after the last
    // attempt stay failed (logged once) until their next spawn. The digest is compared with the HEALTHY set, so a missing
    // physical replica is a mismatch even when the books agree (0.37.4: "digestMismatch 0" with 0 copies).
    public sealed class ReplicaAudit
    {
        public const int MaxAttempts = 3;
        public const double RetrySeconds = 2.0;
        sealed class St { public int Attempts; public double Next; public bool Failed; }
        readonly Dictionary<uint, St> _st = new Dictionary<uint, St>();
        readonly List<uint> _drop = new List<uint>();
        public long Repairs, GaveUp, Checks; public int LastHealthy, LastMissing, LastFailed;

        public void Reset() { _st.Clear(); LastHealthy = LastMissing = LastFailed = 0; }
        public void Forget(uint id) { _st.Remove(id); }

        // book: ids the owner announced; healthy(id): copy exists and is visible; claimed(id): taken over locally (no repair).
        // repair receives the ids to rebuild now.
        public void Evaluate(IEnumerable<uint> book, Func<uint, bool> healthy, Func<uint, bool> claimed, double now, List<uint> repair)
        {
            Checks++; LastHealthy = LastMissing = LastFailed = 0;
            var seen = new HashSet<uint>();
            foreach (var id in book)
            {
                seen.Add(id);
                if (claimed != null && claimed(id)) continue;
                if (healthy(id)) { LastHealthy++; _st.Remove(id); continue; }
                LastMissing++;
                St s; if (!_st.TryGetValue(id, out s)) { s = new St(); _st[id] = s; }
                if (s.Failed) { LastFailed++; continue; }
                if (now < s.Next) continue;
                if (s.Attempts >= MaxAttempts) { s.Failed = true; GaveUp++; LastFailed++; continue; }
                s.Attempts++; s.Next = now + RetrySeconds; Repairs++;
                repair.Add(id);
            }
            _drop.Clear(); foreach (var kv in _st) if (!seen.Contains(kv.Key)) _drop.Add(kv.Key);
            foreach (var id in _drop) _st.Remove(id);
        }

        public bool IsFailed(uint id) { St s; return _st.TryGetValue(id, out s) && s.Failed; }
    }

    // Passenger wanted HUD (W10.5). Original UI (Cecil 1.27c): Activate_Chase IL_0076..IL_00cd (Police_Chase_UI text +
    // animation, minimap_cop), SpawnPoliceSimple IL_002f..IL_0070 (stars_parent active, StarsPolice[i].enabled = i < stars),
    // AddNewStar IL_0018..IL_0052 (stars loop), End_Chase IL_002d..IL_004d (Police_Chase_UI2, minimap_cop_off). On the PC that
    // does not simulate the merged vehicle pursuit only this presentation runs (no isPoliceChase / current_stars: the original
    // Police_Manager.Update would end a chase without officers after 7 s, IL_01ac..IL_01de).
    public enum HudAction { None, Show, Update, Hide, Release }

    public static class WantedHudRules
    {
        // shown: level currently presented by the mod (0 = nothing); target: vehicle level to present (0 = none);
        // ownChase: this PC's original pursuit runs (its own UI owns the HUD).
        public static HudAction Plan(int shown, int target, bool ownChase)
        {
            if (ownChase) return shown > 0 ? HudAction.Release : HudAction.None;   // own Activate_Chase already drew it: forget, no hide
            if (target <= 0) return shown > 0 ? HudAction.Hide : HudAction.None;
            if (shown <= 0) return HudAction.Show;
            return shown != target ? HudAction.Update : HudAction.None;
        }
    }
}
