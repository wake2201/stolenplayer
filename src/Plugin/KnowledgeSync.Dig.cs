// 0.1.3 shared excavation on the original DigHole (facts, transaction and hole table: src/Shared/Dig.cs).
//   DigHole.WasDug prefix   host: runs unless the other player already dug it; Player 2: proposed, runs after the commit.
//   DigHole.WasDug postfix  host: the loot object the original just spawned becomes one shared world item.
// Player 2's commit: the host registers the item (also when it is in another region); the original WasDug runs on Player 2 with
// exactly that item (message, sound, counter, mound) and its local object gives way to the shared one, so the loot exists once.
// No per-frame work beyond one dictionary count; scene searches only when a hole was dug.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class KnowledgeSync
    {
        static Type _digT; static Func<object, object> _digTrigger; static Func<object, GameObject> _digMound, _digObject; static Func<object, int[]> _digItems; static Action<object, int[]> _setDigItems; static Func<object, object> _digSpawn;
        static MethodInfo _wasDug; static bool _digResume;
        sealed class DigPending { public DigRequest Req; public Component Hole; public double At; }
        readonly Dictionary<uint, DigPending> _digPending = new Dictionary<uint, DigPending>();
        long _digs, _digLoot, _digRefused;

        void InitDig()
        {
            _digT = AccessTools.TypeByName("DigHole"); if (_digT == null || !_discOk) return;
            _digTrigger = Fast.Getter<object>(_digT, "trigger"); _digMound = Fast.Getter<GameObject>(_digT, "mainObject"); _digObject = Fast.Getter<GameObject>(_digT, "activateSomeObject");
            _digItems = Fast.Getter<int[]>(_digT, "randomItemsSpawnIDs"); _setDigItems = Fast.Setter<int[]>(_digT, "randomItemsSpawnIDs"); _digSpawn = Fast.Getter<object>(_digT, "spawnPos");
            _wasDug = AccessTools.Method(_digT, "WasDug", Type.EmptyTypes);
            if (_digTrigger == null || _digMound == null || _digObject == null || _digItems == null || _setDigItems == null || _digSpawn == null || _wasDug == null) { _digT = null; _log.Warn("KNOW original DigHole API incomplete: excavations stay per PC"); return; }
            _h.Patch(_wasDug, prefix: new HarmonyMethod(AccessTools.Method(typeof(KnowledgeSync), "DugPre")), postfix: new HarmonyMethod(AccessTools.Method(typeof(KnowledgeSync), "DugPost")));
        }

        static string DigKey(object hole) { var t = _digTrigger(hole); return !ReferenceEquals(t, null) ? _stashPref(t) : null; }   // managed field: readable after the icon object was destroyed
        bool Dug(string key) { return _disc.ContainsKey(new DiscoveryEntry { Kind = DiscoveryKind.Stash, Key = key }.Id) || _getInt(key) == 1; }

        static bool DugPre(object __instance, ref bool __state)
        {
            __state = false; var i = _inst; if (i == null || _digResume) return true;
            try { __state = i.AllowDug((Component)__instance); return __state; }
            catch (Exception ex) { i._log.Error("KNOW dig hook failed (nothing dug)", ex); return false; }
        }

        bool AllowDug(Component hole)
        {
            var key = DigKey(hole); if (string.IsNullOrEmpty(key) || DigCatalog.Find(key) == null) return true;     // not a listed hole: original, this PC only
            if (Dug(key)) { _log.Info("KNOW dig '" + key + "': already dug by the other player"); ClearHole(hole); return false; }
            if (_host) return true;
            foreach (var p in _digPending.Values) if (p.Req.Key == key) return false;
            if (!_node.IsConnected || !_world.Synced) { _log.Info("KNOW dig '" + key + "' refused: not connected (the hole stays)"); return false; }
            var items = _digItems(hole); bool scene = _digObject(hole) != null; int item = scene || items == null || items.Length == 0 ? -1 : items[UnityEngine.Random.Range(0, items.Length)];   // WasDug IL_0040, rolled once
            var at = (_digSpawn(hole) as Component ?? hole).transform.position;
            var q = new DigRequest { Key = key, Region = _world.LocalRegion, ItemId = item, Pos = new Vec3(at.x, at.y, at.z), Nonce = ++_nonce };
            uint id = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.DigReport, Value = q.ToBytes() });
            _digPending[id] = new DigPending { Req = q, Hole = hole, At = Now };
            _log.Info("KNOW Player-2 finished " + q + ": proposed #" + id);
            return false;
        }

        static void DugPost(object __instance, bool __state)
        {
            var i = _inst; if (i == null || !i._host || !__state) return;
            try { i.HostDug((Component)__instance); } catch (Exception ex) { i._log.Error("KNOW dig loot registration failed (the loot stays on this PC)", ex); }
        }

        // Host's own dig: DestroyIcon already committed the key (StashPostfix); the object the original just spawned is the loot.
        void HostDug(Component hole)
        {
            _digs++; var key = DigKey(hole); if (_digObject(hole) != null) { _log.Info("KNOW dig '" + key + "' by P1: scene object uncovered (shared)"); return; }
            var go = GameObject.Find(key + "_dig"); string why = "no spawned object"; uint wid = 0; var items = WorldItemSync.Instance;
            if (go != null && items != null && items.HostRegisterBuried(go, out wid, out why)) { _digLoot++; _log.Info("KNOW dig '" + key + "' by P1: loot is shared world item #" + wid); }
            else _log.Info("KNOW dig '" + key + "' by P1: loot stays on this PC (" + why + ")");
        }

        ProposalCode HostDig(byte slot, StateEntry p)
        {
            DigRequest q; if (!DigRequest.TryParse(p.Value, out q)) return ProposalCode.Invalid;
            ProposalCode prev; if (_answered.TryGetValue(q.Nonce, out prev)) return prev;
            string why; var code = DigRules.Decide(q, _world.Host.RegionOf(slot), Dug(q.Key), out why);
            uint wid = 0;
            if (code == ProposalCode.Accepted && q.ItemId >= 0)
            {
                var items = WorldItemSync.Instance;
                if (items == null) { why = "shared items inactive"; code = ProposalCode.Busy; } else code = items.HostPlaceBuried(q.Region, q.ItemId, q.Pos, out wid, out why);
            }
            if (code != ProposalCode.Accepted) { _digRefused++; _log.Info("KNOW P" + slot + " " + q + " -> " + code + " (" + why + ")"); return code == ProposalCode.Busy ? code : Remember(q.Nonce, code); }
            var e = new DiscoveryEntry { Kind = DiscoveryKind.Stash, Key = q.Key };
            _disc[e.Id] = e; _discDirty[DiscoveryBook.Bucket(e.Key)] = true; _discMerged++; _digs++; if (wid != 0) _digLoot++;
            int n = ApplyDiscovery(e);
            _log.Info("KNOW P" + slot + " " + q + " committed once: key written, " + n + " object(s) here updated" + (wid != 0 ? ", loot is shared world item #" + wid : ""));
            FlushDiscoveries(); _world.FlushOutbox();
            return Remember(q.Nonce, ProposalCode.Accepted);
        }

        bool OnDigResult(uint id, ProposalCode code)
        {
            DigPending p; if (!_digPending.TryGetValue(id, out p)) return false;
            _digPending.Remove(id);
            _log.Info("KNOW Player-2 " + p.Req + " #" + id + " -> " + code);
            var e = new DiscoveryEntry { Kind = DiscoveryKind.Stash, Key = p.Req.Key };
            if (code == ProposalCode.Accepted) { _disc[e.Id] = e; RunDug(p); ApplyDiscovery(e); }
            else if (code == ProposalCode.Stale) { _disc[e.Id] = e; ApplyDiscovery(e); }
            else _digRefused++;                                              // the hole stays: it can be dug again
            return true;
        }

        void RunDug(DigPending p)
        {
            if (p.Hole == null) return;                                      // scene left meanwhile: the shared item and the key are committed
            var before = _digItems(p.Hole); string name = p.Req.Key + "_dig";
            _digResume = true; _dApplying = true;
            try { if (p.Req.ItemId >= 0) _setDigItems(p.Hole, new[] { p.Req.ItemId }); _wasDug.Invoke(p.Hole, null); }
            catch (Exception ex) { _log.Error("KNOW original DigHole.WasDug after the commit failed", ex); }
            finally { _digResume = false; _dApplying = false; if (p.Hole != null) _setDigItems(p.Hole, before); }
            if (p.Req.ItemId < 0) return;
            var go = GameObject.Find(name); if (go != null) { go.SetActive(false); UnityEngine.Object.Destroy(go); }   // shown as the shared item (WorldItemSync)
        }

        void DigFrame(double now)
        {
            if (_digPending.Count == 0) return;
            foreach (var kv in _digPending)
                if (!_node.IsConnected || now - kv.Value.At > 10)
                {
                    _digPending.Remove(kv.Key); _log.Warn("KNOW Player-2 " + kv.Value.Req + " #" + kv.Key + " unanswered: the shared book decides");
                    var e = new DiscoveryEntry { Kind = DiscoveryKind.Stash, Key = kv.Value.Req.Key }; if (_disc.ContainsKey(e.Id)) ApplyDiscovery(e);
                    break;
                }
        }
        bool DigWaiting(string key) { foreach (var p in _digPending.Values) if (p.Req.Key == key) return true; return false; }

        // The other PC's hole of a committed key: DigHole.Start's result for key 1 (IL_0038 object on, IL_005a mound gone).
        int ClearHoles(HashSet<string> keys)
        {
            if (_digT == null) return 0; int n = 0;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_digT)) { var k = DigKey(o); if (k != null && keys.Contains(k)) { ClearHole((Component)o); n++; } }
            return n;
        }
        static void ClearHole(Component hole)
        {
            var show = _digObject(hole); if (show != null && !show.activeSelf) show.SetActive(true);
            var mound = _digMound(hole); if (mound != null) UnityEngine.Object.Destroy(mound);
        }
        string DigStats { get { return " digs=" + _digs + " digLoot=" + _digLoot + " digRefused=" + _digRefused; } }
    }
}
