// W6B.4 mission minimap blips on the ORIGINAL marker instances (verified 1.27c IL, docs/research/STORY_SYSTEM.md section 4e).
//   Original: a story marker is a "STORY MARKER" child (StoryObject-gated) holding a bl_MiniMapItem (story icon) and a
//   Diamond_Marker (3D diamond: its Update re-enables its SpriteRenderer every frame within 2.5..30 m). bl_MiniMapItem.OnEnable
//   -> CreateIcon (one UI icon under the minimap, Target = own transform when unset) + RegisterItem; OnDisable -> HideItem
//   (icon inactive); the icon is drawn at Target.position every minimap update. The icon is NOT a child of the item, so hiding
//   the item's renderers (HeavySync.Hide: remote carry, cargo / unpack / sale removal, synthetic cargo outside its car) left
//   the icon and the diamond at the old place: the 0.29.0 ghost markers at the house / car / table, and a second marker next
//   to the cargo copy that carries its own original marker.
//   This helper only toggles those original components: hidden object -> its markers disabled (original OnDisable hides the
//   icon; a disabled behaviour also never runs OnEnable when StoryObject re-activates the marker); hidden because the other
//   player carries it -> the same original icon follows the remote avatar (Target retargeted, no new marker); shown again ->
//   targets and enabled flags restored (original OnEnable creates the icon as on every vanilla re-activation).
// Cost: event-only (HeavySync presentation changes), one GetComponentsInChildren per object per hide; no per-frame work.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class MarkerState
    {
        public bool Active, Off; public Transform Following;
        public readonly List<Behaviour> Items = new List<Behaviour>(2);
        public readonly List<Transform> Targets = new List<Transform>(2);
        public readonly List<Behaviour> Diamonds = new List<Behaviour>(2);
    }

    internal static class MissionMarkers
    {
        static bool _tried, _ok; static Type _itemT, _diamondT;
        static Func<object, Transform> _getTarget; static Action<object, Transform> _setTarget;
        public static long Hidden, Followed, Restored;
        static InstanceLog _log;

        static bool Ready(InstanceLog log)
        {
            if (_tried) return _ok;
            _tried = true; _log = log;
            _itemT = AccessTools.TypeByName("bl_MiniMapItem"); _diamondT = AccessTools.TypeByName("Diamond_Marker");
            _getTarget = Fast.Getter<Transform>(_itemT, "Target"); _setTarget = Fast.Setter<Transform>(_itemT, "Target");
            _ok = _itemT != null && _diamondT != null && _getTarget != null && _setTarget != null;
            if (!_ok && log != null) log.Warn("BLIP bl_MiniMapItem / Diamond_Marker members not found: markers of hidden objects are not managed");
            return _ok;
        }

        static bool Alive(UnityEngine.Object o) { return o != null; }

        // The object is hidden by the mod. follow != null: the other player carries it -> its icon follows that avatar.
        public static void Hide(InstanceLog log, GameObject go, MarkerState st, Transform follow, string why)
        {
            if (go == null || st == null || !Ready(log)) return;
            if (!st.Active)
            {
                st.Items.Clear(); st.Targets.Clear(); st.Diamonds.Clear();
                foreach (var c in go.GetComponentsInChildren(_itemT, true)) { var b = c as Behaviour; if (b != null && b.enabled) { st.Items.Add(b); st.Targets.Add(_getTarget(b)); } }
                foreach (var c in go.GetComponentsInChildren(_diamondT, true)) { var b = c as Behaviour; if (b != null && b.enabled) st.Diamonds.Add(b); }
                st.Active = true; st.Following = null; st.Off = false;
                if (st.Items.Count == 0 && st.Diamonds.Count == 0) return;   // no original marker on this object: nothing to log
                foreach (var d in st.Diamonds) if (Alive(d)) d.enabled = false;
            }
            else if (st.Items.Count == 0) return;
            if (!Alive(follow)) follow = null;
            if (follow == st.Following && st.Following != null) return;
            if (follow != null)
            {
                for (int i = 0; i < st.Items.Count; i++) { var b = st.Items[i]; if (!Alive(b)) continue; _setTarget(b, follow); if (!b.enabled) b.enabled = true; }
                st.Following = follow; st.Off = false; Followed++;
                if (!_follow.Contains(st)) { _follow.Add(st); _followGo.Add(go); }
                if (st.Items.Count > 0) _log.Info("BLIP '" + go.name + "' " + st.Items.Count + " minimap marker(s) follow " + follow.name + " (" + why + ")");
                return;
            }
            Unfollow(st);   // presentation decided "no carrier" (W7: also ends a parked follow)
            if (st.Off) return;
            bool was = st.Following != null;
            for (int i = 0; i < st.Items.Count; i++) { var b = st.Items[i]; if (!Alive(b)) continue; if (b.enabled) b.enabled = false; _setTarget(b, st.Targets[i]); }
            st.Following = null; st.Off = true; Hidden++; Unfollow(st);
            _log.Info("BLIP '" + go.name + "' " + st.Items.Count + " minimap marker(s) + " + st.Diamonds.Count + " diamond(s) hidden (" + why + (was ? ", no longer following the carrier" : "") + ")");
        }

        // The object is shown by the original again: targets + enabled flags as they were before the mod hid it.
        public static void Show(GameObject go, MarkerState st, string why)
        {
            if (st == null || !st.Active) return;
            st.Active = false;
            int n = st.Items.Count + st.Diamonds.Count;
            for (int i = 0; i < st.Items.Count; i++) { var b = st.Items[i]; if (!Alive(b)) continue; _setTarget(b, st.Targets[i]); if (!b.enabled) b.enabled = true; }
            foreach (var d in st.Diamonds) if (Alive(d)) d.enabled = true;
            st.Items.Clear(); st.Targets.Clear(); st.Diamonds.Clear(); st.Following = null; st.Off = false; Unfollow(st);
            if (n > 0) { Restored++; _log.Info("BLIP '" + (go != null ? go.name : "?") + "' original marker(s) restored (" + why + ")"); }
        }

        // W7 (WP7): markers that follow the remote avatar. The avatar is destroyed / recreated / hidden on respawn, scene change,
        // drone, disconnect and rejoin WITHOUT a heavy registry change, so HeavySync would not re-run Hide: a marker would keep
        // a destroyed (Unity-null) or hidden Target. Revalidate (HeavySync.Update, 4 Hz, only while something follows) retargets
        // to the avatar shown now, or switches the marker off until the next registry presentation decides again.
        static readonly List<MarkerState> _follow = new List<MarkerState>(2);
        static readonly List<GameObject> _followGo = new List<GameObject>(2);
        public static long Retargeted;
        public static int FollowingCount { get { return _follow.Count; } }

        static void Unfollow(MarkerState st)
        {
            int i = _follow.IndexOf(st);
            if (i >= 0) { _follow.RemoveAt(i); _followGo.RemoveAt(i); }
        }

        public static void Revalidate(Transform avatar)
        {
            if (_follow.Count == 0 || !_ok) return;
            bool shown = Alive(avatar) && avatar.gameObject.activeInHierarchy;
            for (int i = _follow.Count - 1; i >= 0; i--)
            {
                var st = _follow[i]; var go = _followGo[i];
                if (!Alive(go) || !st.Active) { _follow.RemoveAt(i); _followGo.RemoveAt(i); continue; }   // object gone with its scene
                var f = st.Following;
                if (Alive(f) && f.gameObject.activeInHierarchy && ReferenceEquals(f, avatar)) continue;
                if (f == null && st.Off && !shown) continue;   // already parked off, carrier still not shown
                Retargeted++;
                if (shown)
                {
                    if (_log != null) _log.Info("BLIP '" + go.name + "' carrier avatar " + (st.Off ? "shown again" : "replaced") + " -> marker follows the current avatar");
                    st.Following = null; st.Off = false;
                    Hide(_log, go, st, avatar, "carrier avatar changed");
                    continue;
                }
                // parked: icons off with their original targets, kept in the list so a re-shown avatar gets them back
                for (int k = 0; k < st.Items.Count; k++) { var b = st.Items[k]; if (!Alive(b)) continue; if (b.enabled) b.enabled = false; _setTarget(b, st.Targets[k]); }
                st.Following = null; st.Off = true;
                if (_log != null) _log.Info("BLIP '" + go.name + "' carrier avatar " + (Alive(f) ? "hidden" : "destroyed") + " -> marker off until the carrier is shown again");
            }
        }

        // A new scene: every original object of the old one is gone (HeavySync.SceneChanged).
        public static void ResetScene() { _follow.Clear(); _followGo.Clear(); }

        public static string Stats { get { return "BLIP_STATS hidden " + Hidden + " followed " + Followed + " restored " + Restored + " retargeted " + Retargeted; } }
    }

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
