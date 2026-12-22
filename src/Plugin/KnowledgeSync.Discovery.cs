// W9.3.4 shared environmental knowledge on the ORIGINAL code (DiscoveryBook in Shared/ResidenceMissions.cs):
//   - security cameras (SecurityCamera.SpotCamera), stash icons (StashTrigger.DestroyIcon), residences (OnPossesion
//     prefDiscover): either player's original discovery is reported once, the host merges it into "w93d0..7" and both PCs
//     apply it with the ORIGINAL method on loaded objects (SpotCamera / DestroyIcon) or the original key (residence); keys
//     with the original naming pattern are also written for objects not loaded yet (Start / OnEnable read them). No reward
//     exists for these discoveries in the original, so nothing is granted.
//   - RobTips hint bulbs (Diamond_Marker require_pref = "<house>_tip<n>"): Diamond_Marker.Start caches SPrefs.GetInt(require_pref)
//     once (IL_003c..IL_005a; Update IL_0013 only reads the cache), so a tip bought on the other PC (or later this session)
//     never lit the loaded bulb. The cache is re-read from the same key when a tip key changes and after each scene load.
using System;
using System.Collections.Generic;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class KnowledgeSync
    {
        static Type _camT, _stashT, _posT, _dmT;
        static Func<object, string> _camPref, _stashPref, _posPref, _dmReq; static Action<object> _spotCamera, _destroyIcon;
        static Action<object, int> _dmSetPref; static Func<object, bool> _stashDeleted, _camDisabled;
        static bool _dApplying;
        readonly Dictionary<long, DiscoveryEntry> _disc = new Dictionary<long, DiscoveryEntry>();   // merged (host) / committed (client)
        readonly HashSet<long> _discReported = new HashSet<long>();                               // client: proposed, not yet committed
        readonly bool[] _discDirty = new bool[DiscoveryBook.Buckets];
        readonly uint[] _discRev = new uint[DiscoveryBook.Buckets];
        readonly Dictionary<uint, long> _discPending = new Dictionary<uint, long>();
        object _passScene; double _passAt = -1;
        bool _discOk;
        long _discReports, _discMerged, _discApplied, _markerRefresh;

        void InitDiscovery()
        {
            _camT = AccessTools.TypeByName("SecurityCamera"); _stashT = AccessTools.TypeByName("StashTrigger"); _posT = AccessTools.TypeByName("OnPossesion"); _dmT = AccessTools.TypeByName("Diamond_Marker");
            _camPref = Fast.Getter<string>(_camT, "discovered_camera_prefs"); _spotCamera = Fast.Call0(_camT, "SpotCamera"); _camDisabled = Fast.Getter<bool>(_camT, "isDisabled");
            _stashPref = Fast.Getter<string>(_stashT, "pref"); _destroyIcon = Fast.Call0(_stashT, "DestroyIcon"); _stashDeleted = Fast.Getter<bool>(_stashT, "deleted");
            _posPref = Fast.Getter<string>(_posT, "prefDiscover");
            _dmReq = Fast.Getter<string>(_dmT, "require_pref"); _dmSetPref = Fast.Setter<int>(_dmT, "pref");
            var spot = _camT != null ? AccessTools.Method(_camT, "SpotCamera", Type.EmptyTypes) : null;
            var icon = _stashT != null ? AccessTools.Method(_stashT, "DestroyIcon", Type.EmptyTypes) : null;
            var enter = _posT != null ? AccessTools.Method(_posT, "OnTriggerEnter", new[] { typeof(Collider) }) : null;
            if (_camPref == null || _spotCamera == null || _stashPref == null || _destroyIcon == null || _stashDeleted == null || _camDisabled == null || _posPref == null || spot == null || icon == null || enter == null)
            { _log.Warn("KNOW original discovery API incomplete: cameras / stash icons / residences stay per PC"); }
            else
            {
                _h.Patch(spot, postfix: new HarmonyMethod(AccessTools.Method(typeof(KnowledgeSync), "CameraPostfix")));
                _h.Patch(icon, postfix: new HarmonyMethod(AccessTools.Method(typeof(KnowledgeSync), "StashPostfix")));
                _h.Patch(enter, postfix: new HarmonyMethod(AccessTools.Method(typeof(KnowledgeSync), "ResidencePostfix")));
                _discOk = true;
                InitDig();   // 0.1.3 DigHole (KnowledgeSync.Dig.cs)
            }
            if (_dmReq == null || _dmSetPref == null) _log.Warn("KNOW Diamond_Marker fields not found: hint bulbs refresh only on the next scene load");
        }

        // ---------------------------------------------------------------- original discoveries (both roles)
        static void CameraPostfix(object __instance) { Found(DiscoveryKind.Camera, _camPref, __instance); }
        static void StashPostfix(object __instance) { Found(DiscoveryKind.Stash, _stashPref, __instance); }
        static void ResidencePostfix(object __instance)
        {
            var i = _inst; if (i == null || _dApplying) return;
            string key; try { key = _posPref(__instance); } catch { return; }
            if (string.IsNullOrEmpty(key) || _getInt(key) != 1) return;                     // only after the original wrote it (PossesionCollider entered)
            i.OnFound(new DiscoveryEntry { Kind = DiscoveryKind.Residence, Key = key });
        }
        static void Found(DiscoveryKind k, Func<object, string> pref, object inst)
        {
            var i = _inst; if (i == null || _dApplying) return;
            string key; try { key = pref(inst); } catch { return; }
            i.OnFound(new DiscoveryEntry { Kind = k, Key = key });
        }

        void OnFound(DiscoveryEntry e)
        {
            if (!DiscoveryBook.Valid(e.Kind, e.Key)) return;
            long id = e.Id;
            if (_disc.ContainsKey(id)) return;                                                 // known (either player): nothing to report
            if (_host)
            {
                _disc[id] = e; _discDirty[DiscoveryBook.Bucket(e.Key)] = true; _discMerged++;
                FlushDiscoveries(); _world.FlushOutbox();   // W11.2 (D1): committed and sent at once (0.38.1: next 0.5 s flush tick)
                _log.Info("KNOW host P1 discovered " + e + " (original): shared");
                return;
            }
            if (_discReported.Contains(id) || !_node.IsConnected || !_world.Synced) return;
            _discReported.Add(id);
            uint pid = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.DiscoveryReport, Value = DiscoveryBook.EncodeReport(e, ++_nonce) });
            _discPending[pid] = id; _discReports++;
            _log.Info("KNOW Player-2 discovered " + e + " (original) reported #" + pid);
        }

        ProposalCode HostDiscovery(byte slot, StateEntry p)
        {
            DiscoveryEntry e; uint nonce;
            if (!DiscoveryBook.TryDecodeReport(p.Value, out e, out nonce)) return ProposalCode.Invalid;
            if (_disc.ContainsKey(e.Id)) return ProposalCode.Unchanged;
            _disc[e.Id] = e; _discDirty[DiscoveryBook.Bucket(e.Key)] = true; _discMerged++;
            int n = ApplyDiscovery(e);
            _log.Info("KNOW P" + slot + " discovered " + e + ": merged, " + (DiscoveryBook.Persistable(e.Kind, e.Key) ? "original key written" : "applied through loaded objects only") + ", " + n + " loaded object(s) here");
            FlushDiscoveries(); _world.FlushOutbox();
            return ProposalCode.Accepted;
        }

        bool OnDiscoveryResult(uint id, ProposalCode code)
        {
            long d; if (!_discPending.TryGetValue(id, out d)) return false;
            _discPending.Remove(id);
            if (code != ProposalCode.Accepted && code != ProposalCode.Unchanged) _discReported.Remove(d);
            return true;
        }

        void FlushDiscoveries()
        {
            if (!_host || _world.Host == null) return;
            for (int b = 0; b < DiscoveryBook.Buckets; b++)
            {
                if (!_discDirty[b]) continue;
                _discDirty[b] = false;
                var list = new List<DiscoveryEntry>();
                foreach (var e in _disc.Values) if (DiscoveryBook.Bucket(e.Key) == b) list.Add(e);
                _world.Host.CommitW9(0, DiscoveryBook.BucketKey(b), DiscoveryBook.Encode(list));
            }
        }

        // Client: the committed buckets (new entries only).
        void FollowDiscoveries(StateRegistry reg)
        {
            for (int b = 0; b < DiscoveryBook.Buckets; b++)
            {
                var ent = reg.Get(StateScope.Session, 0, DiscoveryBook.BucketKey(b)); List<DiscoveryEntry> list;
                if (ent == null || ent.Rev == _discRev[b] || !DiscoveryBook.TryDecode(ent.Value, out list)) continue;
                _discRev[b] = ent.Rev;
                foreach (var e in list)
                {
                    if (_disc.ContainsKey(e.Id)) continue;
                    _disc[e.Id] = e; _discReported.Remove(e.Id);
                    if (e.Kind == DiscoveryKind.Stash && DigWaiting(e.Key)) continue;   // 0.1.3: Player 2's own dig, its answer runs the original
                    int n = ApplyDiscovery(e);
                    if (n > 0 || DiscoveryBook.Persistable(e.Kind, e.Key)) _log.Info("KNOW " + e + " discovered by the other player: applied (" + n + " loaded object(s))");
                }
            }
        }

        // The original effect: persistable keys written first (objects loaded later read them), then the original method on every
        // loaded object of the key (SpotCamera / DestroyIcon also write the key themselves). Residence: the key only.
        int ApplyDiscovery(DiscoveryEntry e)
        {
            int n = 0;
            _dApplying = true;
            try
            {
                if (DiscoveryBook.Persistable(e.Kind, e.Key) && _getInt(e.Key) != 1) _setInt(e.Key, 1);
                if (!_discOk) return 0;
                if (e.Kind == DiscoveryKind.Camera)
                {
                    foreach (var o in UnityEngine.Object.FindObjectsOfType(_camT)) if (_camPref(o) == e.Key && !_camDisabled(o)) { _spotCamera(o); n++; }   // OnEnable IL_015b: a disabled camera is not re-spotted (its light stays off)
                }
                else if (e.Kind == DiscoveryKind.Stash)
                {
                    foreach (var o in UnityEngine.Object.FindObjectsOfType(_stashT)) if (_stashPref(o) == e.Key && !_stashDeleted(o)) { _destroyIcon(o); n++; }
                    if (DigCatalog.Find(e.Key) != null) n += ClearHoles(new HashSet<string>(StringComparer.Ordinal) { e.Key });
                }
                else
                {
                    foreach (var o in UnityEngine.Object.FindObjectsOfType(_posT)) if (_posPref(o) == e.Key) { if (_getInt(e.Key) != 1) _setInt(e.Key, 1); n++; }
                }
                _discApplied += n;
            }
            catch (Exception ex) { _log.Error("KNOW discovery apply failed for " + e, ex); }
            finally { _dApplying = false; }
            return n;
        }

        // ---------------------------------------------------------------- hint bulbs
        // Diamond_Marker.Start IL_003c..IL_005a again for the loaded bulbs of one key (null = every bulb with a require_pref).
        int RefreshMarkers(string pref)
        {
            if (_dmT == null || _dmReq == null || _dmSetPref == null) return 0;
            int n = 0;
            try
            {
                foreach (var o in UnityEngine.Object.FindObjectsOfType(_dmT))
                {
                    var req = _dmReq(o);
                    if (string.IsNullOrEmpty(req) || (pref != null && req != pref)) continue;
                    _dmSetPref(o, _getInt(req)); n++;
                }
                _markerRefresh += n;
            }
            catch (Exception ex) { _log.Error("KNOW hint bulb refresh failed", ex); }
            return n;
        }

        // After a scene load (world UI ready + 1 s): the committed discoveries onto the freshly loaded objects, bulbs re-read.
        void ScenePass(double now)
        {
            var gm = _world.GameManagerObject;
            if (gm == null) { _passScene = null; return; }
            if (!ReferenceEquals(gm, _passScene)) { _passScene = gm; _passAt = now + 1.0; return; }
            if (_passAt < 0 || now < _passAt) return;
            _passAt = -1;
            int objs = 0;
            if (_disc.Count > 0)
            {   // one pass per original type (not one scene search per entry)
                var cams = new HashSet<string>(StringComparer.Ordinal); var stashes = new HashSet<string>(StringComparer.Ordinal); var res = new HashSet<string>(StringComparer.Ordinal);
                foreach (var e in _disc.Values) (e.Kind == DiscoveryKind.Camera ? cams : e.Kind == DiscoveryKind.Stash ? stashes : res).Add(e.Key);
                _dApplying = true;
                try
                {
                    foreach (var e in _disc.Values) if (DiscoveryBook.Persistable(e.Kind, e.Key) && _getInt(e.Key) != 1) _setInt(e.Key, 1);
                    if (_discOk)
                    {
                        if (cams.Count > 0) foreach (var o in UnityEngine.Object.FindObjectsOfType(_camT)) { var k = _camPref(o); if (k != null && cams.Contains(k) && !_camDisabled(o)) { _spotCamera(o); objs++; } }
                        if (stashes.Count > 0) foreach (var o in UnityEngine.Object.FindObjectsOfType(_stashT)) { var k = _stashPref(o); if (k != null && stashes.Contains(k) && !_stashDeleted(o)) { _destroyIcon(o); objs++; } }
                        if (stashes.Count > 0) objs += ClearHoles(stashes);
                        if (res.Count > 0) foreach (var o in UnityEngine.Object.FindObjectsOfType(_posT)) { var k = _posPref(o); if (k != null && res.Contains(k)) { if (_getInt(k) != 1) _setInt(k, 1); objs++; } }
                    }
                    _discApplied += objs;
                }
                catch (Exception ex) { _log.Error("KNOW scene discovery pass failed", ex); }
                finally { _dApplying = false; }
            }

            int bulbs = RefreshMarkers(null);
            if (_disc.Count > 0 || bulbs > 0) _log.Info("KNOW scene pass: " + _disc.Count + " shared discovery(ies) on " + objs + " loaded object(s), " + bulbs + " hint bulb(s) re-read");
        }

        string DiscoveryStats { get { return " discoveries=" + _disc.Count + " discReports=" + _discReports + " discMerged=" + _discMerged + " discApplied=" + _discApplied + " bulbRefresh=" + _markerRefresh; } }
    }
}
