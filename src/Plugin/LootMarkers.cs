// W9.3.2 loot-diamond audit (split from MissionMarkers.cs, which stays event-only).
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    // W9.3.2: green loot diamonds of Pickupables (verified 1.27c IL). Pickupable.<Start>d__68 IL_01b4..IL_028a: when the item's
    //   loot_marker_translation_pref is >= 1 and Item_<name> is 0, it Instantiates a clone of the "DiamondMarker"-tagged
    //   template at the item position (parented only for heavy items, IL_022f) -> Pickupable.spawned_marker. Only the original
    //   pickup (<PickingItem>d__72 IL_002e) or Pickupable.DestroyMarker (VanHeavyItems.SaveXPForItems) destroys it again.
    //   A mod-side Destroy of the item (shared dropped / crashed-drone copies, loot removals) left the diamond floating where the
    //   item was - the "unidentified diamond" of the 0.36.1 two-PC test (both players recovered the other's crashed drone).
    // Fix: every mod-side removal calls DestroyLoot (= the original DestroyMarker first); a tracker records (item, diamond)
    //   pairs from a postfix on the original <Start> coroutine and a 1 s audit removes a diamond whose item no longer exists
    //   (whatever destroyed it). A diamond whose item exists is never touched (legitimate original indicator).
    // Cost: postfix = 2 field reads per <Start> MoveNext step (scene load); audit = one null check per tracked pair per second.
    internal sealed class LootMarkers : IDisposable
    {
        internal static LootMarkers Instance;
        static Type _pickT; static Func<object, object> _spawned, _startThis; static Action<object> _destroyMarker;
        sealed class Pair { public Component Item; public Component Diamond; public int DiamondId; public string Name; public Vector3 Pos; }
        readonly List<Pair> _pairs = new List<Pair>(64);
        readonly HashSet<int> _known = new HashSet<int>();
        readonly InstanceLog _log; Harmony _h; double _next;
        public const int MaxTracked = 4096;
        static long _tracked, _orphans, _modRemoved, _overflow;
        public bool Ready { get; private set; }

        public LootMarkers(InstanceLog log)
        {
            _log = log;
            try
            {
                _pickT = AccessTools.TypeByName("Pickupable");
                Type start = null;
                if (_pickT != null) foreach (var n in _pickT.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)) if (n.Name.StartsWith("<Start>", StringComparison.Ordinal)) start = n;
                _spawned = Fast.Getter<object>(_pickT, "spawned_marker");
                _destroyMarker = Fast.Call0(_pickT, "DestroyMarker");
                _startThis = start != null ? Fast.Getter<object>(start, "<>4__this") : null;
                var mn = start != null ? AccessTools.Method(start, "MoveNext") : null;
                if (_spawned == null || _destroyMarker == null || _startThis == null || mn == null) { _log.Warn("MARKER Pickupable spawned_marker / DestroyMarker / <Start> not found: loot diamonds not audited"); return; }
                _h = new Harmony("ts2mp.lootmarkers");
                _h.Patch(mn, postfix: new HarmonyMethod(typeof(LootMarkers), "StartPostfix"));
                Instance = this; Ready = true;
                _log.Info("MARKER loot diamond audit ready (original Pickupable.<Start> spawned_marker; DestroyMarker on every mod removal; orphans of destroyed items removed)");
            }
            catch (Exception ex) { _log.Error("MARKER loot diamond audit init failed (diamonds unmanaged)", ex); }
        }

        static void StartPostfix(object __instance)
        {
            var i = Instance; if (i == null) return;
            try
            {
                var p = _startThis(__instance) as Component; if (p == null) return;
                var d = _spawned(p) as Component; if (d == null) return;
                i.Track(p, d);
            }
            catch { }
        }

        void Track(Component item, Component diamond)
        {
            if (!_known.Add(diamond.GetInstanceID())) return;
            if (_pairs.Count >= MaxTracked) { Sweep(Time.realtimeSinceStartup, true); if (_pairs.Count >= MaxTracked) { _overflow++; return; } }
            _pairs.Add(new Pair { Item = item, Diamond = diamond, DiamondId = diamond.GetInstanceID(), Name = item.name, Pos = diamond.transform.position });
            _tracked++;
        }

        // Every mod-side removal of a Pickupable: the original DestroyMarker first (exactly what the original pickup does).
        internal static void DestroyLoot(InstanceLog log, Component pick, string why)
        {
            if (pick == null || _spawned == null || _destroyMarker == null) return;
            try
            {
                var d = _spawned(pick) as Component;
                if (d == null) return;
                var at = d.transform.position;
                _destroyMarker(pick);
                _modRemoved++;
                if (log != null && (_modRemoved <= 32 || _modRemoved % 50 == 0)) log.Info("MARKER loot diamond of '" + pick.name + "' at " + V(at) + " removed with its object (original DestroyMarker; " + why + ") [" + _modRemoved + "]");
            }
            catch (Exception ex) { if (log != null) log.Error("MARKER DestroyMarker failed for '" + pick.name + "'", ex); }
        }

        public void Update()
        {
            double now = Time.realtimeSinceStartup;
            if (now < _next || _pairs.Count == 0) return;
            _next = now + 1.0;
            Sweep(now, false);
        }

        void Sweep(double now, bool full)
        {
            for (int k = _pairs.Count - 1; k >= 0; k--)
            {
                var p = _pairs[k];
                if (p.Diamond == null) { Forget(k); continue; }                 // removed by the original pickup / DestroyMarker / its scene
                if (p.Item != null) continue;                                   // target exists: legitimate indicator
                var at = p.Diamond.transform.position;
                UnityEngine.Object.Destroy(p.Diamond.gameObject);
                _orphans++;
                _log.Warn("MARKER orphan loot diamond of '" + p.Name + "' at " + V(at) + " removed: its item was destroyed without the original DestroyMarker [orphans " + _orphans + "]");
                Forget(k);
            }
        }

        void Forget(int k) { _known.Remove(_pairs[k].DiamondId); _pairs.RemoveAt(k); }

        static string V(Vector3 v) { return "(" + v.x.ToString("0.0") + ", " + v.y.ToString("0.0") + ", " + v.z.ToString("0.0") + ")"; }

        public string Stats { get { return "MARKER_STATS tracked " + _pairs.Count + " (total " + _tracked + ") orphansRemoved " + _orphans + " modRemovals " + _modRemoved + " overflow " + _overflow; } }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
            _pairs.Clear(); _known.Clear();
        }
    }
}
