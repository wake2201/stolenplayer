// W11.2 pepper spray per player (audit item of W11 / W11.1).
// Original (Cecil, 1.27c): AI.Update IL_297d..IL_2a82 (surprise moment, hasPepperSpray): pepperSprayObj.SetActive(true) once
// (spawnedPepper), Instantiate(pepperSprayParticle, spawnPepperSprayPos) IL_29f0, pepperSprayAnimation, after 3 s
// EscapeHomeAndCallCops. PepperSpray.Update IL_002f..IL_0057: while `working` (1 s, .ctor sets it true) and its RaySensor detects
// anything -> FindGameObjectWithTag("Player").GotSprayed() = this PC's player only, once.
// 0.38.1: the spray exists only on the simulator; the remote avatar has no collider, so a resident spraying the teammate (remote
// context, rotated towards the avatar) never sprayed it and the teammate never saw the spray.
// Now: the simulator keeps the original spray for its own player (sensor) and tests the teammate's body against the same sensor ray
// (NerSpray.Hits) while the spray works; consequence Sprayed to the teammate's PC: Arg 0 = shown (the original can and particle on
// this PC's copy of the resident; the copy's PepperSpray is disarmed: working = false), Arg 1 = hit (original GotSprayed on that
// PC's own player: cough, canRun, sprayOffTimer, screen effect - its own expiry path, DeathSync keeps it).
using System;
using System.Collections.Generic;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NerResidents
    {
        Type _sprayT; Func<object, object> _spraySensor; Func<object, bool> _sprayWorking; Action<object, bool> _spraySetWorking;
        Func<object, float> _rsLength, _rsRadius; Func<object, Vector3> _rsDir; Func<object, bool> _rsWorld;
        Func<object, GameObject> _aiSprayObj, _aiSprayParticle; Func<object, Transform> _aiSprayPos; System.Reflection.MethodInfo _psGotSprayed;
        bool _sprayOk;
        sealed class Spray { public Component C; public NerEntity Owner; public bool Hit; }
        readonly Dictionary<int, Spray> _sprays = new Dictionary<int, Spray>();
        readonly HashSet<int> _sprayVisual = new HashSet<int>();
        long _spraysSeen, _spraysOwned, _sprayHitsSent, _sprayShown, _sprayHitsApplied;
        Func<object, GameObject> _armedWeapon; long _armedShown;   // W11.4 phase 5: AI.armed_weapon (bat) mirrored by NerResidentBits.Armed

        void InstallSpray(Type ai, Type ps)
        {
            _sprayT = AccessTools.TypeByName("PepperSpray"); var rsT = AccessTools.TypeByName("SensorToolkit.RaySensor");
            if (_sprayT == null || rsT == null) return;
            _spraySensor = Fast.Getter<object>(_sprayT, "sensor"); _sprayWorking = Fast.Getter<bool>(_sprayT, "working"); _spraySetWorking = Fast.Setter<bool>(_sprayT, "working");
            _rsLength = Fast.Getter<float>(rsT, "Length"); _rsRadius = Fast.Getter<float>(rsT, "Radius"); _rsDir = Fast.Getter<Vector3>(rsT, "Direction"); _rsWorld = Fast.Getter<bool>(rsT, "WorldSpace");
            _aiSprayObj = Fast.Getter<GameObject>(ai, "pepperSprayObj"); _aiSprayParticle = Fast.Getter<GameObject>(ai, "pepperSprayParticle"); _aiSprayPos = Fast.Getter<Transform>(ai, "spawnPepperSprayPos");
            _psGotSprayed = AccessTools.Method(ps, "GotSprayed", Type.EmptyTypes);
            var upd = AccessTools.Method(_sprayT, "Update", Type.EmptyTypes);
            _sprayOk = _spraySensor != null && _sprayWorking != null && _spraySetWorking != null && _rsLength != null && _rsRadius != null && _rsDir != null && _rsWorld != null
                && _aiSprayObj != null && _aiSprayParticle != null && _aiSprayPos != null && _psGotSprayed != null && upd != null;
            if (_sprayOk) _h.Patch(upd, new HarmonyMethod(AccessTools.Method(typeof(NerResidents), "SprayPrefix")));
        }

        static void SprayPrefix(object __instance) { var s = _inst; if (s == null || !s._sprayOk) return; try { s.OnSpray(__instance as Component); } catch { } }

        void OnSpray(Component sp)
        {
            if (sp == null || W == null || !W.Live) return;
            int id = sp.GetInstanceID();
            if (_sprayVisual.Contains(id)) return;   // a shown copy: disarmed, never sprays
            Spray st;
            if (!_sprays.TryGetValue(id, out st))
            {
                if (!_sprayWorking(sp)) return;
                if (_sprays.Count > 16) Prune();
                st = new Spray { C = sp, Owner = OwnerOf(sp.transform.position) }; _sprays[id] = st; _spraysSeen++;
                if (st.Owner == null) return;
                _spraysOwned++;
                if (W.TeammateHere) W.SendConsequence(st.Owner.Key, NerConsequenceKind.Sprayed, W.Other, 0);
            }
            if (st.Owner == null || st.Hit || !_sprayWorking(sp) || !W.TeammateHere) return;
            var tv = W.Players.Teammate(); var av = W.Players.AvatarTransform;
            if (av == null || !tv.Connected || !tv.HasData || tv.Down || tv.InVehicle) return;
            var rs = _spraySensor(sp) as Component; if (rs == null) return;
            Vector3 o = rs.transform.position, d = _rsDir(rs); if (!_rsWorld(rs)) d = rs.transform.TransformDirection(d);
            Vector3 f = av.position;
            if (!NerSpray.Hits(o.x, o.y, o.z, d.x, d.y, d.z, _rsLength(rs), _rsRadius(rs), f.x, f.y, f.z)) return;
            st.Hit = true; _sprayHitsSent++;
            W.SendConsequence(st.Owner.Key, NerConsequenceKind.Sprayed, W.Other, 1);
            W.Log.Info("NPCACTOR pepper spray of " + st.Owner + " hit P" + W.Other + " (original sensor ray vs the teammate's body): GotSprayed on its PC");
        }

        // the resident whose spawnPepperSprayPos made this spray (AI.Update IL_29f0) among the ones this PC simulates
        NerEntity OwnerOf(Vector3 at)
        {
            NerEntity best = null; float bd = NerSpray.OwnerRange * NerSpray.OwnerRange;
            foreach (var e in _byIid.Values)
            {
                if (e == null || !e.Local || !e.Alive) continue;
                var p = _aiSprayPos(e.Native); if (p == null) continue;
                float dd = (p.position - at).sqrMagnitude; if (dd < bd) { bd = dd; best = e; }
            }
            return best;
        }

        readonly List<int> _sprayDrop = new List<int>();
        void Prune()
        {
            _sprayDrop.Clear(); foreach (var kv in _sprays) if (kv.Value.C == null) _sprayDrop.Add(kv.Key);
            foreach (var k in _sprayDrop) _sprays.Remove(k);
            if (_sprayVisual.Count > 16) _sprayVisual.Clear();
        }

        // ---- the teammate's PC ----
        void ApplySpray(NerEntity e, object ps, int arg)
        {
            if (!_sprayOk) return;
            if (arg == 1) { _psGotSprayed.Invoke(ps, null); _sprayHitsApplied++; W.Log.Info("NPCACTOR pepper spray of '" + e.Native.name + "' hit this PC's player (decided by the region's simulator): original GotSprayed"); return; }
            if (!e.Observed) return;   // this PC simulates it: the original spray is already here
            var obj = _aiSprayObj(e.Native); if (obj != null && !obj.activeSelf) obj.SetActive(true);
            var prefab = _aiSprayParticle(e.Native); var pos = _aiSprayPos(e.Native);
            if (prefab == null || pos == null) return;
            var go = UnityEngine.Object.Instantiate(prefab, pos.position, pos.rotation);
            foreach (var c in go.GetComponentsInChildren(_sprayT, true)) { _spraySetWorking(c, false); _sprayVisual.Add(c.GetInstanceID()); }
            _sprayShown++;
        }

        string SprayStats { get { return " | spray seen " + _spraysSeen + " byResident " + _spraysOwned + " hitsSent " + _sprayHitsSent + " shown " + _sprayShown + " hitsApplied " + _sprayHitsApplied + " | armedShown " + _armedShown + (_armedWeapon == null ? " (armed_weapon missing)" : ""); } }
    }
}
