// 0.1.9: one parked robbable van per town for both players (rules and original facts: src/Shared/Vans.cs).
//   Host: a new region epoch of Madison / Hillville gets one choice - from this PC's own original roll when the host is in that region, else
//   from an equal roll - with the host's original Item_ keys. Both PCs: RandomVan.Start waits for that choice in a session; the original
//   van object is then switched on, nothing is created. Without a usable choice within WaitSeconds the original Start runs.
// Cost: two registry reads when the state changed; nothing per frame otherwise.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class VanSync : IDisposable
    {
        static VanSync _inst;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host; readonly Harmony _h;
        readonly bool _ok; const double WaitSeconds = 20;
        static Func<string, int> _getInt; static MethodInfo _start; static Func<object, object> _vans; static Func<object, List<string>> _pendingKeys;
        Component _scene; double _since; bool _shown, _resume; VanChoice _last; uint _head = uint.MaxValue; bool _wasReady;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _ok; } }

        public VanSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host; _h = new Harmony("com.ts2mp.multiplayer.v019van");
            var t = AccessTools.TypeByName("RandomVan"); var get = AccessTools.Method(AccessTools.TypeByName("SPrefs"), "GetInt", new[] { typeof(string) });
            _start = t != null ? AccessTools.Method(t, "Start") : null; _vans = Fast.Getter<object>(t, "randomVans"); _pendingKeys = Fast.Getter<List<string>>(AccessTools.TypeByName("GameManager"), "parcel_strings_to_set");
            if (_start == null || _vans == null || get == null || _pendingKeys == null) { _log.Error("VAN original RandomVan members missing: parked vans stay different per PC"); return; }
            _getInt = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), get);
            _inst = this;
            try { _h.Patch(_start, prefix: new HarmonyMethod(typeof(VanSync), "StartPre")); }
            catch (Exception ex) { _log.Error("VAN hook failed: parked vans stay different per PC", ex); _inst = null; _h.UnpatchSelf(); return; }
            _ok = true; _log.Info("VAN parked robbable vans shared (" + (_host ? "host choice per region epoch" : "host choice") + ")");
        }

        public void Dispose() { if (_inst == this) _inst = null; _h.UnpatchSelf(); }

        // The vans are off in the scene file; they stay off until the shared choice is known.
        static bool StartPre(object __instance)
        {
            var i = _inst; if (i == null || i._resume || !i._host && !i._node.IsConnected) return true;
            i._scene = __instance as Component; i._since = Now; i._shown = false; i._head = uint.MaxValue;
            return false;
        }

        public void Update()
        {
            var reg = _world.Registry; if (reg == null) return;
            bool changed = reg.HeadRev != _head;
            if (changed) { _head = reg.HeadRev; if (_host) Choose(reg); }
            if ((object)_scene == null) return;
            if (_scene == null) { _scene = null; return; }   // region unloaded
            int region = Regions.None; ushort epoch = 0; byte owner; var w = WorldObjectSync.Instance;
            bool ready = w != null && w.TryReadyRegion(out region, out epoch, out owner);
            if (ready != _wasReady) { _wasReady = ready; changed = true; }
            if (ready && changed)
            {
                var e = reg.Get(StateScope.Region, region, VanRules.Key); VanChoice c;
                if (e != null && VanRules.TryRead(e.Value, out c) && c.Epoch == epoch && (!_shown || c.Van != _last.Van)) { Show(c, region); return; }
            }
            if (_shown || !_host && _node.IsConnected && Now - _since < WaitSeconds || _host && Now - _since < WaitSeconds) return;
            _shown = true; _last.Van = -2; _log.Warn("VAN no shared choice for this region: original RandomVan.Start");
            _resume = true; try { _start.Invoke(_scene, null); } finally { _resume = false; }
        }

        void Choose(StateRegistry reg)
        {
            foreach (int region in VanRules.Regions)
            {
                var rec = reg.Get(StateScope.Region, region, ObjectStateRules.RegionKey); RegionObjectRecord r; VanChoice c;
                if (rec == null || !RegionObjectRecord.TryParse(rec.Value, out r) || !r.Active) continue;
                var cur = reg.Get(StateScope.Region, region, VanRules.Key);
                if (cur != null && VanRules.TryRead(cur.Value, out c) && c.Epoch == r.Epoch) continue;
                bool own = _world.Host.RegionOf(1) == region; int roll = own ? _getInt(VanRules.RollPref) : UnityEngine.Random.Range(0, VanRules.Rolls);
                var gm = _world.GameManagerObject; var pending = gm != null ? _pendingKeys(gm) : null;
                int van = VanRules.Select(roll, region, k => _getInt(k) != 0 || pending != null && pending.Contains(k));
                _world.Host.CommitVan(region, new VanChoice { Epoch = r.Epoch, Van = (sbyte)van });
                _log.Info("VAN " + Regions.Name(region) + " epoch " + r.Epoch + ": roll " + roll + (own ? " (this PC's travel)" : " (host not there)") + " -> " + (van < 0 ? "no van" : "van " + van));
            }
            if (_world.Host.Outbox.Count > 0) _world.FlushOutbox();
        }

        void Show(VanChoice c, int region)
        {
            _shown = true; _last = c;
            var vans = _vans(_scene) as GameObject[]; if (vans == null) return;
            // Hillville lists one van object twice: all off first, then the chosen one (RandomVan.Start)
            foreach (var v in vans) if (v != null && (c.Van < 0 || c.Van >= vans.Length || !ReferenceEquals(v, vans[c.Van]))) v.SetActive(false);
            var pick = c.Van >= 0 && c.Van < vans.Length ? vans[c.Van] : null; if (pick != null && !pick.activeSelf) pick.SetActive(true);
            _log.Info("VAN " + Regions.Name(region) + " epoch " + c.Epoch + ": " + (pick != null ? "'" + pick.name + "' parked" : "no van"));
        }
    }
}
