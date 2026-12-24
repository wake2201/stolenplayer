// M5 W1: world object identity census (design + rules: src/Shared/WorldIdentity.cs). Read-only observer of the original scene:
// it never enables, moves, renames or destroys anything. Runs once per loaded scene instance inside
// SceneManager.sceneLoaded (after Awake/OnEnable, before any Start of that scene, so the hierarchy is the pristine serialized
// asset on every instance). Work: one GetComponentsInChildren(type, includeInactive) per census kind and scene root (0.1.10: one pass per
// root for all kinds once src/Shared/CensusPass.cs proved the same component sequence for that scene in this session), one
// name read per visited transform (memoized), no per-frame code, no network traffic. The registry keeps 32-bit ids and
// component references per namespace; tables are dropped on scene unload / single scene load; references to destroyed
// objects are released on lookup. Optional full export (World.CensusExport) is written on a worker thread.
// W4.1: for every Pickupable the census also reads its serialized loot flags (before any Start) into a LootCatalog per
// namespace (src/Shared/WorldLoot.cs); RandomFileCabinet contents are marked (random per instance). Catalog metadata is kept
// after the scene unloads (the host validates a Player-2 pickup against it); live component references are released.
// W4.2B: object maps for the shared kinds Door / Lockpick / LockedWindow (component -> id, per-namespace enumeration), the
// window -> sash link (LockedWindow and its Door on the same GameObject = ONE logical window id), story/mission metadata
// read from the serialized fields before any Start (Lockpick.on_unlock_advance_story / story_name / is_tutorial,
// LockedWindow.complete_mission / isTutorial / Mission_Item), and an object digest (sorted ids of the three kinds) used as
// scene metadata. LATE census: scenes that were already loaded when the census was created (the host pressed F8 inside a
// region) are censused once for the three object kinds only (no loot catalog: their loot state is no longer pristine).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TS2MP.Plugin
{
    internal sealed class WorldCensus : IDisposable
    {
        public static WorldCensus Instance;
        readonly InstanceLog _log; readonly bool _export; readonly string _logDir;
        readonly IdentityRegistry _registry = new IdentityRegistry();
        readonly CensusGate _gate = new CensusGate();
        readonly Type[] _types = new Type[ObjectKinds.All.Length];
        CensusPass _pass; readonly CensusProof _proof = new CensusProof(); readonly List<MonoBehaviour> _scripts = new List<MonoBehaviour>(); long _single;
        Func<object, bool> _wasDropped;
        // W4.1 loot flags (serialized Pickupable fields)
        Func<object, int> _pItem, _pMoney; Func<object, string> _pStory;   // _pMoney: Pickupable.add_money (W4.1B)
        readonly List<KeyValuePair<LootFlags, Func<object, bool>>> _pFlags = new List<KeyValuePair<LootFlags, Func<object, bool>>>();
        Func<object, bool> _pAnyXp; Type _cabinetT;
        readonly Dictionary<int, LootCatalog> _loot = new Dictionary<int, LootCatalog>();
        readonly HashSet<Transform> _cabinet = new HashSet<Transform>();
        readonly Func<object, bool> _alive = o => (o as UnityEngine.Object) != null;

        // census-scoped scratch (cleared after each run)
        readonly List<GameObject> _roots = new List<GameObject>();
        readonly Dictionary<Transform, string> _paths = new Dictionary<Transform, string>();
        readonly Dictionary<Transform, SiblingNames> _siblings = new Dictionary<Transform, SiblingNames>();
        readonly Dictionary<long, int> _occurrence = new Dictionary<long, int>();
        SiblingNames _rootNames;
        long _runs; double _totalMs, _maxMs;

        public IdentityRegistry Registry { get { return _registry; } }

        public WorldCensus(InstanceLog log, string logDir, bool export)
        {
            _log = log; _logDir = logDir; _export = export;
            int found = 0;
            for (int i = 0; i < ObjectKinds.All.Length; i++)
            {
                _types[i] = AccessTools.TypeByName(ObjectKinds.All[i].TypeName);
                if (_types[i] != null) found++; else _log.Warn("CENSUS type not found: " + ObjectKinds.All[i].TypeName + " (kind skipped)");
            }
            _pass = new CensusPass(_types);
            var pick = AccessTools.TypeByName("Pickupable");
            _wasDropped = pick != null ? Fast.Getter<bool>(pick, "wasDropped") : null;
            if (pick != null) InitLootFlags(pick);
            InitObjectMeta();
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            Instance = this;
            _log.Info("CENSUS ready: " + found + "/" + ObjectKinds.All.Length + " kinds, once per scene load (no per-frame work)" + (_export ? ", export ON" : ""));
        }

        void OnSceneLoaded(Scene s, LoadSceneMode mode)
        {
            try
            {
                if (mode == LoadSceneMode.Single) { _registry.Clear(); foreach (var c in _loot.Values) c.ReleaseTargets(); _objIds.Clear(); _objByNs.Clear(); _windowDoor.Clear(); _cabinetIds.Clear(); }   // every other scene was unloaded
                int ns = IdentityNamespace.ForScene(s.name);
                if (!_gate.TryBegin(s.handle, ns)) return;
                Run(s, ns, false);
            }
            catch (Exception ex) { _log.Error("CENSUS failed for scene " + s.name + " (no gameplay effect)", ex); }
            finally { _roots.Clear(); _paths.Clear(); _siblings.Clear(); _occurrence.Clear(); _rootNames = null; _cabinet.Clear(); _pass.Clear(); _scripts.Clear(); }
        }

        void OnSceneUnloaded(Scene s)
        {
            _gate.Unloaded(s.handle);
            int ns = IdentityNamespace.ForScene(s.name);
            if (ns != IdentityNamespace.None) { _registry.Remove(ns); LootCatalog c; if (_loot.TryGetValue(ns, out c)) c.ReleaseTargets(); ForgetObjects(ns); }
        }

        // ---- W4.2/W4.2B shared objects: component -> id (live scene only) + retained catalogs per namespace ----
        public struct ObjectRef { public WorldObjectId Id; public ObjectKind Kind; public Component Comp; }
        readonly Dictionary<int, ObjectRef> _objIds = new Dictionary<int, ObjectRef>();             // component instance id -> ref
        readonly Dictionary<int, List<ObjectRef>> _objByNs = new Dictionary<int, List<ObjectRef>>();
        readonly Dictionary<int, WorldObjectId> _windowDoor = new Dictionary<int, WorldObjectId>(); // sash Door instance id -> window id
        readonly Dictionary<long, HashSet<uint>> _catalog = new Dictionary<long, HashSet<uint>>();  // (kind, ns) -> unambiguous ids
        readonly Dictionary<int, HashSet<uint>> _restricted = new Dictionary<int, HashSet<uint>>(); // ns -> story locks / mission windows
        readonly Dictionary<int, uint> _objDigest = new Dictionary<int, uint>();
        readonly Dictionary<int, int> _objCount = new Dictionary<int, int>();
        readonly HashSet<int> _late = new HashSet<int>();
        Func<object, bool> _lpStory, _lpTut, _lwMission, _lwTut, _doMission; Func<object, string> _lpStoryName; Type _missionItemT;
        public event Action<int, bool> ObjectsCensused;   // (namespace, late)

        internal sealed class InteractionMap
        {
            internal readonly List<ObjectRef> Items = new List<ObjectRef>();
            internal string Problem;
        }
        readonly Dictionary<int, InteractionMap> _interactions = new Dictionary<int, InteractionMap>();
        internal InteractionMap Interactions(int ns) { InteractionMap map; return _interactions.TryGetValue(ns, out map) ? map : null; }

        static bool Shared(ObjectKind k) { return ObjectStateRules.SupportedKind(k); }   // doors, locks, windows, W2A breakables
        static long CK(ObjectKind k, int ns) { return ((long)(byte)k << 32) | (uint)ns; }

        // W9.1 (WP11): unambiguous scene residents (original AI component, census path identity of its scene; never Unity
        // instance ids on the wire) -> both PCs address the same resident.
        readonly Dictionary<int, WorldObjectId> _npcIds = new Dictionary<int, WorldObjectId>();
        readonly Dictionary<long, Component> _npcByHash = new Dictionary<long, Component>();
        static long NK(int ns, uint hash) { return ((long)ns << 32) | hash; }
        public bool TryNpcId(Component ai, out WorldObjectId id) { id = default(WorldObjectId); return (object)ai != null && _npcIds.TryGetValue(ai.GetInstanceID(), out id); }
        public Component Npc(int ns, uint hash) { Component c; return _npcByHash.TryGetValue(NK(ns, hash), out c) && c != null ? c : null; }
        public int NpcCount { get { return _npcIds.Count; } }
        // W10: every census AI (residents, dogs, jail guards) of a namespace, (hash, component); no allocation besides the list.
        public void NpcsOf(int ns, List<KeyValuePair<uint, Component>> into)
        {
            into.Clear();
            foreach (var kv in _npcIds) { if (kv.Value.Namespace != ns) continue; var c = Npc(ns, kv.Value.Hash); if (c != null) into.Add(new KeyValuePair<uint, Component>(kv.Value.Hash, c)); }
        }

        // W10.3: unambiguous scene pedestrians (original SidewalkAI placed by SidewalkSpawner, never instantiated), same identity
        // rule as residents; kept apart from _npcIds (the W9.1 hearing bridge / W10 actor layer address AI components only).
        readonly Dictionary<int, WorldObjectId> _pedIds = new Dictionary<int, WorldObjectId>();
        readonly Dictionary<long, Component> _pedByHash = new Dictionary<long, Component>();
        public void PedestriansOf(int ns, List<KeyValuePair<uint, Component>> into)
        {
            into.Clear();
            foreach (var kv in _pedIds) { if (kv.Value.Namespace != ns) continue; Component c; if (_pedByHash.TryGetValue(NK(ns, kv.Value.Hash), out c) && c != null) into.Add(new KeyValuePair<uint, Component>(kv.Value.Hash, c)); }
        }

        void ForgetObjects(int ns)
        {
            var drop = new List<int>();
            foreach (var kv in _npcIds) if (kv.Value.Namespace == ns) drop.Add(kv.Key);
            foreach (var k in drop) { WorldObjectId id; if (_npcIds.TryGetValue(k, out id)) _npcByHash.Remove(NK(id.Namespace, id.Hash)); _npcIds.Remove(k); }
            drop.Clear();
            foreach (var kv in _pedIds) if (kv.Value.Namespace == ns) drop.Add(kv.Key);
            foreach (var k in drop) { WorldObjectId id; if (_pedIds.TryGetValue(k, out id)) _pedByHash.Remove(NK(id.Namespace, id.Hash)); _pedIds.Remove(k); }
            var map = Interactions(ns);
            if (map != null)
            {
                foreach (var r in map.Items) if ((object)r.Comp != null) _objIds.Remove(r.Comp.GetInstanceID());
                _interactions.Remove(ns);
            }
            List<ObjectRef> l;
            if (!_objByNs.TryGetValue(ns, out l)) return;
            foreach (var r in l) { if ((object)r.Comp == null) continue; int iid = r.Comp.GetInstanceID(); _objIds.Remove(iid); _windowDoor.Remove(iid); }
            _objByNs.Remove(ns);
        }

        // A shared object of a loaded scene -> its census id; false for ambiguous / unknown objects (never shared).
        public bool TryObjectId(Component c, ObjectKind kind, out WorldObjectId id)
        {
            id = default(WorldObjectId); ObjectRef r;
            if ((object)c == null || !_objIds.TryGetValue(c.GetInstanceID(), out r) || r.Kind != kind) return false;
            id = r.Id; return true;
        }
        public bool TryDoorId(Component door, out WorldObjectId id) { return TryObjectId(door, ObjectKind.Door, out id); }
        // The sash Door of a LockedWindow (same GameObject) -> the window's logical id.
        public bool TryWindowOfDoor(Component door, out WorldObjectId id) { id = default(WorldObjectId); return (object)door != null && _windowDoor.TryGetValue(door.GetInstanceID(), out id); }
        public List<ObjectRef> Objects(int ns) { List<ObjectRef> l; return _objByNs.TryGetValue(ns, out l) ? l : null; }
        public bool IsLate(int ns) { return _late.Contains(ns); }
        // W4.2D: census identity of a RandomFileCabinet component (seed of its original roll; same on both instances).
        readonly Dictionary<int, uint> _cabinetIds = new Dictionary<int, uint>();
        public bool TryCabinetId(Component c, out uint hash) { hash = 0; return (object)c != null && _cabinetIds.TryGetValue(c.GetInstanceID(), out hash); }
        public bool TryDigest(int ns, out uint digest, out int count) { count = 0; _objCount.TryGetValue(ns, out count); return _objDigest.TryGetValue(ns, out digest); }

        // Host validation: null = this process never censused the namespace (unverified), else known/unknown.
        public bool? ObjectKnown(ObjectKind k, int ns, uint hash) { HashSet<uint> s; return _catalog.TryGetValue(CK(k, ns), out s) ? s.Contains(hash) : (bool?)null; }
        public bool? DoorKnown(int ns, uint hash) { return ObjectKnown(ObjectKind.Door, ns, hash); }
        // W9.3.4: story locks / tutorial objects stay host-only; residence-mission targets (toilets, sinks, plates, mission windows)
        // are refused only while the shared mission system is not running on the host (ObjectProtectionRules).
        public bool ObjectRestricted(ObjectKind k, int ns, uint hash) { return ObjectProtectionRules.RefusedForPlayer2(k, ProtectionOf(ns, hash), MissionSync.Active); }
        public ObjectProtection ProtectionOf(int ns, uint hash)
        {
            HashSet<uint> s;
            if (_restricted.TryGetValue(ns, out s) && s.Contains(hash)) return ObjectProtection.Story;
            if (_missionObjs.TryGetValue(ns, out s) && s.Contains(hash)) return ObjectProtection.Mission;
            return ObjectProtection.Free;
        }
        readonly Dictionary<int, HashSet<uint>> _missionObjs = new Dictionary<int, HashSet<uint>>(); // ns -> residence-mission targets

        void InitObjectMeta()
        {
            var lp = AccessTools.TypeByName("Lockpick"); var lw = AccessTools.TypeByName("LockedWindow");
            if (lp != null) { _lpStory = Fast.Getter<bool>(lp, "on_unlock_advance_story"); _lpStoryName = Fast.Getter<string>(lp, "story_name"); _lpTut = Fast.Getter<bool>(lp, "is_tutorial"); }
            if (lw != null) { _lwMission = Fast.Getter<bool>(lw, "complete_mission"); _lwTut = Fast.Getter<bool>(lw, "isTutorial"); }
            _missionItemT = AccessTools.TypeByName("Mission_Item");
            var dob = AccessTools.TypeByName("DestroyObject");
            if (dob != null) _doMission = Fast.Getter<bool>(dob, "activate_mission_completion");
        }

        // W9.3.4: one classification for the host validator (fail closed on unreadable metadata).
        ObjectProtection Protection(ObjectKind k, Component c)
        {
            bool mi = _missionItemT != null && c.GetComponent(_missionItemT) != null;
            if (k == ObjectKind.Lockpick)
                return ObjectProtectionRules.Classify(k, _lpStory != null && _lpStoryName != null && _lpTut != null, _lpTut != null && _lpTut(c),
                    _lpStory != null && (_lpStory(c) || !string.IsNullOrEmpty(_lpStoryName(c))), false, false);
            if (k == ObjectKind.LockedWindow)
                return ObjectProtectionRules.Classify(k, _lwMission != null && _lwTut != null, _lwTut != null && _lwTut(c), false, _lwMission != null && _lwMission(c), mi);
            if (k == ObjectKind.Breakable)   // W2A: DestroyObject.Destroy_Thing IL_00a3..IL_00b6 calls Mission_Item.Mission_Complete when the flag is set
                return ObjectProtectionRules.Classify(k, _doMission != null, false, false, _doMission != null && _doMission(c), mi);
            return ObjectProtection.Free;
        }

        // Fail closed: when the metadata cannot be read the object counts as story-critical.
        bool StoryCritical(ObjectKind k, Component c)
        {
            if (k == ObjectKind.Lockpick)
                return _lpStory == null || _lpStoryName == null || _lpTut == null || _lpStory(c) || !string.IsNullOrEmpty(_lpStoryName(c)) || _lpTut(c);
            if (k == ObjectKind.LockedWindow)
                return _lwMission == null || _lwTut == null || _lwMission(c) || _lwTut(c) || (_missionItemT != null && c.GetComponent(_missionItemT) != null);
            // W2A: DestroyObject.Destroy_Thing IL_00a3..IL_00b6 calls Mission_Item.Mission_Complete when this flag is set.
            if (k == ObjectKind.Breakable)
                return _doMission == null || _doMission(c) || (_missionItemT != null && c.GetComponent(_missionItemT) != null);
            return false;
        }

        // Scenes already loaded when the census was created (F8 host inside a region): object kinds only, once.
        public void CensusLoadedScenes()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (!s.isLoaded) continue;
                int ns = IdentityNamespace.ForScene(s.name);
                if (ns == IdentityNamespace.None || ns == IdentityNamespace.MainScene || !_gate.TryBegin(s.handle, ns)) continue;
                try { Run(s, ns, true); }
                catch (Exception ex) { _log.Error("CENSUS late run failed for scene " + s.name + " (no gameplay effect)", ex); }
                finally { _roots.Clear(); _paths.Clear(); _siblings.Clear(); _occurrence.Clear(); _rootNames = null; _cabinet.Clear(); _pass.Clear(); _scripts.Clear(); }
            }
        }

        void InitLootFlags(Type pick)
        {
            _pItem = Fast.Getter<int>(pick, "item_ID"); _pStory = Fast.Getter<string>(pick, "story_name"); _pAnyXp = Fast.Getter<bool>(pick, "add_any_XP"); _pMoney = Fast.Getter<int>(pick, "add_money");
            Flag(pick, "is_heavy_item", LootFlags.Heavy); Flag(pick, "is_money", LootFlags.Money); Flag(pick, "destroy_if_was_picked", LootFlags.DestroyIfPicked);
            Flag(pick, "deleteIfPref", LootFlags.DeleteIfPref); Flag(pick, "lock_parcel_after_pickup", LootFlags.Parcel); Flag(pick, "advance_story_if_picked", LootFlags.StoryPick);
            Flag(pick, "advance_story_if_placed_car", LootFlags.StoryCar); Flag(pick, "isContractItem", LootFlags.Contract); Flag(pick, "never_destroy", LootFlags.NeverDestroy);
            Flag(pick, "dontDestroyDays", LootFlags.NoDays); Flag(pick, "cant_pick_reason", LootFlags.CantPick);
            _cabinetT = AccessTools.TypeByName("RandomFileCabinet");
            if (_pItem == null || _pStory == null || _pAnyXp == null || _pMoney == null || _pFlags.Count != 11) { _log.Warn("CENSUS loot flag fields incomplete: shared world loot disabled (no catalog)"); _pItem = null; }
        }
        void Flag(Type t, string field, LootFlags f) { var g = Fast.Getter<bool>(t, field); if (g != null) _pFlags.Add(new KeyValuePair<LootFlags, Func<object, bool>>(f, g)); }

        // W4.1: retained loot catalog of a namespace (null = never censused in this process or flags unavailable).
        public LootCatalog Loot(int ns) { LootCatalog c; return _loot.TryGetValue(ns, out c) ? c : null; }

        LootFlags FlagsOf(Component comp, bool dropped)
        {
            var f = LootFlags.None;
            for (int i = 0; i < _pFlags.Count; i++) if (_pFlags[i].Value(comp)) f |= _pFlags[i].Key;
            if (!string.IsNullOrEmpty(_pStory(comp))) f |= LootFlags.StoryName;
            if (!_pAnyXp(comp)) f |= LootFlags.NoXp;
            if (dropped) f |= LootFlags.Dropped;
            for (var t = comp.transform; t != null; t = t.parent) if (_cabinet.Contains(t)) { f |= LootFlags.RandomCabinet; break; }
            return f;
        }

        // RandomFileCabinet.Start activates random child objects per instance: its own transform and every GameObject it
        // references (firstCabinetRandom, ...) are marked; loot below them is not the same on both instances.
        void MarkCabinets()
        {
            _cabinet.Clear();
            if (_cabinetT == null) return;
            var fields = _cabinetT.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            for (int r = 0; r < _roots.Count; r++)
                foreach (var c in _roots[r].GetComponentsInChildren(_cabinetT, true))
                {
                    _cabinet.Add(c.transform);
                    foreach (var f in fields)
                    {
                        object v = f.GetValue(c);
                        var go = v as GameObject; if (go != null) { _cabinet.Add(go.transform); continue; }
                        var list = v as System.Collections.IEnumerable;
                        if (list != null && !(v is string)) foreach (var o in list) { var g = o as GameObject; if (g != null) _cabinet.Add(g.transform); }
                    }
                }
        }


        // W9 (WP11.2): the Jail scene is a shared object region; W9 kept the player's imprisonment objects local (verified
        // 1.27c IL): JailCellTrigger.cellDoor (Update: isInJailCell while the sensor sees the player and the door is closed),
        // ActivateAssociateJail.cellDoor (story: its tag "Door" + current story -> AdvanceStory, frees the associate) and its
        // bailCellObject, plus every Lockpick whose unlockDoor is one of those doors. Each player is imprisoned on their own PC:
        // these stay local (no census id -> never proposed, never applied, never in an initializer); same rule on both PCs, so
        // the scene digests still match.
        // W9.1 (WP14.1): the PLAYER cell (JailCellTrigger.cellDoor + the Lockpick whose unlockDoor holds it) is a physical
        // shared object again: the census gives it its normal scene-path identity (the Jail census reports dupPaths=0 /
        // ambiguous=0, so every Door_Cell_mesh has its own deterministic path; no name matching). Personal inmate state stays
        // in the original per-PC code (JailCellTrigger.isInJailCell = own sensor + the shared door). Only the story associate
        // (ActivateAssociateJail: its door tag + the current story -> AdvanceStory) stays local, or Player 2's replica of a
        // Player-1 opening would run a private story step. A fresh arrest re-imprisons: WorldObjectSync.Reimprison.
        readonly HashSet<int> _personal = new HashSet<int>();   // 0.1.2: empty (kept as the census exclusion hook)
        readonly HashSet<int> _assoc = new HashSet<int>(); int _assocLocks; Component _assocLock;
        // 0.1.3: the player who opened the associate's cell (committed lock state), 0 = unknown (no Jail scene on the host).
        internal byte AssociateOpener(WorldHost host)
        {
            WorldObjectId id; ObjectState s;
            return _assocLock != null && host != null && TryObjectId(_assocLock, ObjectKind.Lockpick, out id) && host.Objects.TryGet(ObjectKind.Lockpick, id.Namespace, id.Hash, out s) && s.State != ObjectStateRules.LockLocked ? s.By : (byte)0;
        }
        readonly List<Component> _cellObjs = new List<Component>();   // player cell doors + their locks (this scene instance)
        internal List<Component> JailCellObjects { get { return _cellObjs; } }
        // Host validation of an arrest reset: is this id an object of the player cell? null = no Jail census in memory now.
        internal bool? JailCellObject(ObjectKind k, uint hash)
        {
            bool any = false;
            foreach (var c in _cellObjs)
            {
                if (c == null) continue;
                var kind = c.GetType().Name == "Door" ? ObjectKind.Door : ObjectKind.Lockpick; WorldObjectId id;
                if (!TryObjectId(c, kind, out id)) continue;
                any = true; if (kind == k && id.Hash == hash) return true;
            }
            return any ? false : (bool?)null;
        }
        Func<object, object> _lpUnlockDoors;
        void PersonalJailObjects(Scene scene)
        {
            _personal.Clear(); _cellObjs.Clear(); _assoc.Clear(); _assocLocks = 0; _assocLock = null;
            if (scene.name != "Jail") return;
            var doorT = AccessTools.TypeByName("Door"); var cellT = AccessTools.TypeByName("JailCellTrigger"); var assocT = AccessTools.TypeByName("ActivateAssociateJail"); var lpT = AccessTools.TypeByName("Lockpick");
            if (doorT == null) return;
            var cellDoor = Fast.Getter<object>(cellT, "cellDoor"); var aDoor = Fast.Getter<object>(assocT, "cellDoor"); var aBail = Fast.Getter<object>(assocT, "bailCellObject");
            if (_lpUnlockDoors == null && lpT != null) _lpUnlockDoors = Fast.Getter<object>(lpT, "unlockDoor");
            var cell = new HashSet<int>();
            for (int r = 0; r < _roots.Count; r++)
            {
                if (cellT != null && cellDoor != null) foreach (var c in _roots[r].GetComponentsInChildren(cellT, true)) AddDoors(cellDoor(c) as Component, doorT, cell, _cellObjs);
                // 0.1.2: the associate cell is a shared world object (its door / lock / bail); the story step it unlocks is a listed
                // shared trigger (StoryTriggers AssociateJail), so each PC's original ActivateAssociateJail fires on the shared state
                if (assocT != null) foreach (var c in _roots[r].GetComponentsInChildren(assocT, true)) { if (aDoor != null) AddDoors(aDoor(c) as Component, doorT, _assoc, null); if (aBail != null) AddDoors(aBail(c) as Component, doorT, _assoc, null); }
            }
            cell.ExceptWith(_assoc);
            _cellObjs.RemoveAll(c => !cell.Contains(c.GetInstanceID()));
            if (lpT != null && _lpUnlockDoors != null)
                for (int r = 0; r < _roots.Count; r++)
                    foreach (var lp in _roots[r].GetComponentsInChildren(lpT, true))
                    {
                        var arr = _lpUnlockDoors(lp) as Array; if (arr == null) continue;
                        foreach (var o in arr)
                        {
                            var d = o as Component; if (d == null) continue;
                            if (_assoc.Contains(d.GetInstanceID())) { _assocLocks++; _assocLock = lp; break; }
                            if (cell.Contains(d.GetInstanceID())) { _cellObjs.Add(lp); break; }
                        }
                    }
            _log.Info("WORLD_CENSUS Jail: player cell = " + _cellObjs.Count + " shared object(s) (" + string.Join(", ", _cellObjs.ConvertAll(c => c.GetType().Name + " '" + c.name + "'" + (c.GetType().Name == "Lockpick" && StoryCritical(ObjectKind.Lockpick, c) ? " [story lock: Player 1 only]" : "")).ToArray())
                + "); story-associate cell = " + _assoc.Count + " door object(s) + " + _assocLocks + " lock(s), shared (0.1.2)");
        }

        static void AddDoors(Component c, Type doorT, HashSet<int> set, List<Component> list)
        {
            if (c == null) return;
            foreach (var d in c.GetComponentsInChildren(doorT, true)) { if (set.Add(d.GetInstanceID()) && list != null) list.Add(d); }
        }
        // Old search: every component of one kind, root by root.
        List<object> Search(Type type)
        {
            var l = new List<object>();
            for (int r = 0; r < _roots.Count; r++) l.AddRange(_roots[r].GetComponentsInChildren(type, true));
            return l;
        }
        // 0.1.10: every script of every root once, sorted into the kinds. Milliseconds, or -1 = failed (the old search decides).
        double SinglePass()
        {
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                _pass.Clear();
                for (int r = 0; r < _roots.Count; r++) { _roots[r].GetComponentsInChildren<MonoBehaviour>(true, _scripts); for (int i = 0; i < _scripts.Count; i++) _pass.Add(_scripts[i]); }
            }
            catch (Exception ex) { _log.Error("CENSUS single pass failed (old search stays in use)", ex); return -1; }
            return Ms(t0);
        }
        static double Ms(long since) { return (Stopwatch.GetTimestamp() - since) * 1000.0 / Stopwatch.Frequency; }

        void Run(Scene scene, int ns, bool late)
        {
            long t0 = Stopwatch.GetTimestamp();
            int gc0 = GC.CollectionCount(0); long mem0 = GC.GetTotalMemory(false);
            var table = _registry.Begin(ns);
            ForgetObjects(ns);
            var objs = new List<ObjectRef>(); var windowsByTransform = new Dictionary<Transform, WorldObjectId>(); var restricted = new HashSet<uint>(); var missionObjs = new HashSet<uint>();
            scene.GetRootGameObjects(_roots);
            _rootNames = new SiblingNames();
            for (int i = 0; i < _roots.Count; i++) _rootNames.Add(_roots[i].name);
            var loot = new NameCensus();
            LootCatalog catalog = _pItem != null && !late ? new LootCatalog(ns) : null;
            if (catalog != null) MarkCabinets();
            PersonalJailObjects(scene);
            List<string> lines = _export ? new List<string>(4096) : null;
            int visitedComponents = 0;
            double searchMs = 0; bool single = !late && _proof.Proven(ns);
            if (single) { searchMs = SinglePass(); if (searchMs < 0) { _proof.Refuse(ns); single = false; searchMs = 0; } }
            var reference = !late && !single && _proof.Unknown(ns) ? new List<object>[_types.Length] : null;   // first load of this scene: compared below

            for (int k = 0; k < _types.Length; k++)
            {
                var type = _types[k]; if (type == null) continue;
                var info = ObjectKinds.All[k];
                if (late && !Shared(info.Kind)) continue;
                List<object> comps;
                if (single) comps = _pass.Of(k); else { long s0 = Stopwatch.GetTimestamp(); comps = Search(type); searchMs += Ms(s0); if (reference != null) reference[k] = comps; }
                for (int c = 0; c < comps.Count; c++)
                {
                    var comp = comps[c] as Component; if (comp == null) continue;
                    visitedComponents++;
                    var t = comp.transform;
                    string path = PathOf(t);
                    long occKey = ((long)t.GetInstanceID() << 8) | (byte)info.Kind;
                    int occ; _occurrence.TryGetValue(occKey, out occ); _occurrence[occKey] = occ + 1;
                    path = IdentityPath.WithOccurrence(path, occ);
                    var cat = info.Category;
                    if (info.Kind == ObjectKind.Pickupable)
                    {
                        string name = t.name;
                        bool dropped = _wasDropped != null && _wasDropped(comp);
                        cat = ObjectKinds.PickupableCategory(name, dropped);
                        if (cat == IdentityCategory.Persistent) loot.Add(name);
                    }
                    uint hash = IdentityHash.ForObject(scene.name, path, info.Kind);
                    var res = table.Add(hash, path, info.Kind, cat, comp);
                    if (info.Kind == ObjectKind.FileCabinet && res == AddResult.Added) _cabinetIds[comp.GetInstanceID()] = hash;   // W4.2D cabinet roll seed
                    if (info.Kind == ObjectKind.Resident && res == AddResult.Added && comp.GetType().Name == "AI")   // W9.1 (WP11) NPC hearing bridge identity
                    { var nid = new WorldObjectId(ns, hash); _npcIds[comp.GetInstanceID()] = nid; _npcByHash[NK(ns, hash)] = comp; }
                    if (info.Kind == ObjectKind.Pedestrian && res == AddResult.Added && comp.GetType().Name == "SidewalkAI")   // W10.3 pedestrian identity
                    { var pid = new WorldObjectId(ns, hash); _pedIds[comp.GetInstanceID()] = pid; _pedByHash[NK(ns, hash)] = comp; }
                    if (Shared(info.Kind) && res == AddResult.Added && !_personal.Contains(comp.GetInstanceID()))
                    {
                        var oref = new ObjectRef { Id = new WorldObjectId(ns, hash), Kind = info.Kind, Comp = comp };
                        objs.Add(oref);
                        if (info.Kind == ObjectKind.LockedWindow) windowsByTransform[t] = oref.Id;
                        var prot = Protection(info.Kind, comp);   // W9.3.4: story locks vs residence-mission targets
                        if (prot == ObjectProtection.Story) restricted.Add(hash); else if (prot == ObjectProtection.Mission) missionObjs.Add(hash);
                    }
                    if (info.Kind == ObjectKind.Pickupable && catalog != null)
                    {
                        string lname = t.name;
                        catalog.Add(hash, lname, _pItem(comp), FlagsOf(comp, cat == IdentityCategory.Dynamic), comp, comp.GetInstanceID(), _pMoney(comp));
                    }
                    if (lines != null) lines.Add(hash.ToString("X8") + "\t" + info.Kind + "\t" + cat + "\t" + res + "\t" + path);
                }
            }
            var stable = late ? null : _registry.Finish(table);
            if (late) table.Seal();
            if (single && stable == false)
            {   // the ids differ from the last load: never trust the single pass for this scene again, take the census with the old search
                _proof.Refuse(ns); _log.Warn("WORLD_CENSUS_PASS " + IdentityNamespace.Name(ns) + ": digest " + table.Digest.ToString("X8") + " differs from the previous load; repeated with the old search");
                _roots.Clear(); _paths.Clear(); _siblings.Clear(); _occurrence.Clear(); _cabinet.Clear();
                Run(scene, ns, late); return;
            }
            if (single) _single++;
            FinishObjects(ns, table, objs, windowsByTransform, restricted, missionObjs, late);
            if (catalog != null)
            {
                IdentityCategory ic;
                catalog.Seal(h => !table.TryCategory(h, out ic) || ic == IdentityCategory.Unsupported);
                catalog.Digest = table.Digest;
                _loot[ns] = catalog;
            }
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            long alloc = GC.GetTotalMemory(false) - mem0; int gcs = GC.CollectionCount(0) - gc0;
            _runs++; _totalMs += ms; if (ms > _maxMs) _maxMs = ms;

            var sb = new StringBuilder();
            sb.Append(late ? "WORLD_CENSUS(late: objects only) " : "WORLD_CENSUS ").Append(IdentityNamespace.Name(ns)).Append(" scene='").Append(scene.name).Append("' ").Append(table.Summary())
              .Append(" components=").Append(visitedComponents).Append(" transforms=").Append(_paths.Count)
              .Append(" loot=").Append(table.CountOf(ObjectKind.Pickupable)).Append(" lootSharedNames=").Append(loot.SharedNames).Append("/").Append(loot.Names)
              .Append(" (").Append(loot.ObjectsWithSharedNames).Append(" objects share an ItemDay_ key)")
              .Append(" stable=").Append(stable == null ? "first" : stable.Value ? "yes" : "NO")
              .Append(" time=").Append(ms.ToString("0.0")).Append("ms search=").Append(searchMs.ToString("0.0")).Append(single ? "ms(single pass)" : "ms(per kind)").Append(" heapDelta~").Append(alloc / 1024).Append("KB gc0+").Append(gcs);
            _log.Info(sb.ToString());
            if (reference != null)
            {
                double one = SinglePass(); string diff = one < 0 ? "failed" : _pass.Difference(reference); _proof.Compared(ns, diff == null);
                _log.Info("WORLD_CENSUS_PASS " + IdentityNamespace.Name(ns) + (diff == null ? ": single pass identical for every kind, used from the next load" : ": single pass NOT identical (" + diff + "), old search stays in use")
                    + "; " + visitedComponents + " components of " + _pass.Seen + " scripts, search per kind " + searchMs.ToString("0.0") + " ms, single pass " + one.ToString("0.0") + " ms");
            }
            var perKind = new StringBuilder("WORLD_CENSUS_KINDS ").Append(IdentityNamespace.Name(ns));
            foreach (var info in ObjectKinds.All) { int n = table.CountOf(info.Kind); if (n > 0) perKind.Append(' ').Append(info.Kind).Append('=').Append(n); }
            _log.Info(perKind.ToString());
            foreach (var d in table.Diagnostics) _log.Info("WORLD_CENSUS_DIAG " + IdentityNamespace.Name(ns) + " " + d);
            if (loot.SharedNames > 0) _log.Info("WORLD_CENSUS_LOOT_NAMES " + IdentityNamespace.Name(ns) + " examples: " + string.Join(", ", loot.Examples(8).ToArray()));
            if (catalog != null && catalog.Count > 0) LogLoot(catalog);
            if (stable == false) _log.Warn("WORLD_CENSUS " + IdentityNamespace.Name(ns) + " digest differs from the previous load of this namespace in this process");
            if (lines != null) Export(ns, scene.name, lines);
            uint od; int oc; TryDigest(ns, out od, out oc);
            _log.Info("WORLD_CENSUS_OBJECTS " + IdentityNamespace.Name(ns) + " shared=" + oc + " digest=" + od.ToString("X8") + " windowSashes=" + _windowDoorCount + " storyLocked=" + restricted.Count + " missionTargets=" + (_missionObjs.ContainsKey(ns) ? _missionObjs[ns].Count : 0) + (late ? " (late census)" : ""));
            var handler = ObjectsCensused; if (handler != null) handler(ns, late);
        }

        int _windowDoorCount;
        void FinishObjects(int ns, IdentityTable table, List<ObjectRef> objs, Dictionary<Transform, WorldObjectId> windows, HashSet<uint> restricted, HashSet<uint> missionObjs, bool late)
        {
            var keep = new List<ObjectRef>(objs.Count); IdentityCategory cat;
            var cats = new Dictionary<long, HashSet<uint>>();
            var sorted = new List<ulong>(objs.Count);
            _windowDoorCount = 0;
            foreach (var r in objs)
            {
                if (!table.TryCategory(r.Id.Hash, out cat) || cat == IdentityCategory.Unsupported) continue;   // ambiguous after sealing
                keep.Add(r);
                _objIds[r.Comp.GetInstanceID()] = r;
                HashSet<uint> s; long key = CK(r.Kind, ns);
                if (!cats.TryGetValue(key, out s)) cats[key] = s = new HashSet<uint>();
                s.Add(r.Id.Hash);
                sorted.Add(((ulong)(byte)r.Kind << 32) | r.Id.Hash);
                WorldObjectId wid;
                if (r.Kind == ObjectKind.Door && windows.TryGetValue(r.Comp.transform, out wid)) { _windowDoor[r.Comp.GetInstanceID()] = wid; _windowDoorCount++; }
            }
            _objByNs[ns] = keep;
            // Keep the legacy digest, initialization and bridge strictly on their own kinds.
            var map = new InteractionMap();
            map.Problem = table.BindInteractions((kind, hash, target) =>
            {
                var component = target as Component;
                if (component == null || _personal.Contains(component.GetInstanceID())) return false;
                var entry = new ObjectRef { Kind = kind, Id = new WorldObjectId(ns, hash), Comp = component };
                map.Items.Add(entry);
                _objIds[component.GetInstanceID()] = entry;
                return true;
            });
            _interactions[ns] = map;
            if (map.Problem != null) _log.Error("INTERACT NOT READY " + IdentityNamespace.Name(ns) + " " + map.Problem);
            foreach (var kv in cats) _catalog[kv.Key] = kv.Value;
            foreach (var k in new[] { ObjectKind.Door, ObjectKind.Lockpick, ObjectKind.LockedWindow, ObjectKind.Breakable, ObjectKind.ParcelLocker, ObjectKind.SecurityCamera }) if (!cats.ContainsKey(CK(k, ns))) _catalog[CK(k, ns)] = new HashSet<uint>();
            _restricted[ns] = restricted; _missionObjs[ns] = missionObjs;
            sorted.Sort();
            uint d = IdentityHash.Fnv1a32("objects");
            foreach (var v in sorted) for (int b = 0; b < 5; b++) d = IdentityHash.Append(d, (byte)(v >> (8 * b)));
            _objDigest[ns] = d; _objCount[ns] = sorted.Count;
            if (late) _late.Add(ns); else _late.Remove(ns);
        }

        // W4.1: one line per census with the flag distribution (which loot is in the supported subset and why the rest is not).
        void LogLoot(LootCatalog c)
        {
            var counts = new Dictionary<LootFlags, int>();
            foreach (var e in c.Entries)
                for (int b = 0; b < 32; b++) { var x = (LootFlags)(1u << b); if ((e.Flags & x) != 0) { int n; counts.TryGetValue(x, out n); counts[x] = n + 1; } }
            var sb = new StringBuilder("WORLD_LOOT_FLAGS ").Append(IdentityNamespace.Name(c.Namespace)).Append(" objects=").Append(c.Count)
                .Append(" flagFree=").Append(c.Eligible).Append(" uniqueFlagOnly=").Append(c.EligibleUnique).Append(" money=").Append(c.EligibleMoney).Append(" supportedRegion=").Append(LootRules.SupportedNamespace(c.Namespace) ? "yes" : "no");
            foreach (var kv in counts) sb.Append(' ').Append(kv.Key).Append('=').Append(kv.Value);
            _log.Info(sb.ToString());
        }

        // Scene-relative hierarchy path; a sibling index only where siblings share the name. Memoized per transform.
        string PathOf(Transform t)
        {
            string p;
            if (_paths.TryGetValue(t, out p)) return p;
            var parent = t.parent;
            string name = t.name;
            if (parent == null) p = IdentityPath.Segment(name, t.GetSiblingIndex(), _rootNames.Shared(name));
            else
            {
                SiblingNames sib;
                if (!_siblings.TryGetValue(parent, out sib))
                {
                    sib = new SiblingNames();
                    for (int i = 0; i < parent.childCount; i++) sib.Add(parent.GetChild(i).name);
                    _siblings[parent] = sib;
                }
                p = IdentityPath.Join(PathOf(parent), IdentityPath.Segment(name, t.GetSiblingIndex(), sib.Shared(name)));
            }
            _paths[t] = p;
            return p;
        }

        void Export(int ns, string scene, List<string> lines)
        {
            string file = Path.Combine(_logDir, "census-" + IdentityNamespace.Name(ns) + "-" + _runs + ".tsv");
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { File.WriteAllLines(file, lines.ToArray()); }
                catch (Exception ex) { _log.Warn("CENSUS export failed: " + ex.Message); }
            });
            _log.Info("WORLD_CENSUS export " + lines.Count + " rows -> " + file);
        }

        // Future network events (W3+): resolve an id without any scene search.
        public bool TryResolve(WorldObjectId id, out Component c)
        {
            object o; c = null;
            if (!_registry.TryResolve(id, _alive, out o)) return false;
            c = o as Component;
            return c != null;
        }

        public string Stats
        {
            get
            {
                return "CENSUS_STATS runs=" + _runs + " singlePass=" + _single + " provenScenes=" + _proof.Text + " refused=" + _gate.Refused + " avg=" + (_runs > 0 ? (_totalMs / _runs).ToString("0.0") : "0") + "ms max=" + _maxMs.ToString("0.0")
                    + "ms namespaces=" + _registry.Count + " mem~" + (_registry.EstimatedBytes / 1024) + "KB";
            }
        }

        public void Dispose()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            _registry.Clear();
            if (Instance == this) Instance = null;
        }
    }
}
