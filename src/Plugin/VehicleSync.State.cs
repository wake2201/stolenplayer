// W9.3 complete vehicle state on the ORIGINAL car objects (verified IL / assets: docs/milestones/W9.3_EXECUTION_PLAN.md §0).
//   Continuous audio: the holder reads its original EVP.VehicleAudio sources (engine, turbo, transmission, tire skid / offroad,
//     hard / soft body drag, wind: playing + pitch + volume, exactly what VehicleAudio.ProcessContinuousAudio computed) into the
//     snapshot audio block; the observer (EVP paused) applies them to the SAME original sources: Play once when the holder's
//     source plays, Stop when it stops, pitch / volume eased over ~50 ms between 20 Hz samples. Replaces the W7.2 speed
//     approximation (one engine source). Revving while parked is an audible change -> sent (VehicleSendPolicy).
//   Lights: the holder's original result (main_light_object active, CarController.Update IL_0add..0c2b) travels as LightsOn;
//     the observer's own CarController.Update forces them off (its engine_running is false) -> a postfix re-applies the same
//     SetActive + _EmissionColor (white x emmisive_intensity / black) the original uses, only when the state differs.
//   One-shots (VehicleEvent): engine on (RunCar MoveNext IL_01af, only if !startingcar), engine off (ExitRunningCar IL_0081,
//     the only writer of engine_running = false), handbrake (handbrake_source.Play), crash effect (OnCollisionEnter
//     IL_009d..00dd: ImpactParticle at contacts[0], pitch Random 0.9..1.1) and EVP PlayOneTime clips (bump / impacts / scratch /
//     turbo dump) - captured on the holder, replayed once on the observer through the same original calls.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class VehicleSync
    {
        // ---------------------------------------------------------------- API (resolved once)
        static VehicleSync _stateOwner; static bool _replayingEv;
        Harmony _stateHarmony;
        Type _vaT;
        Func<object, object> _vaEngine, _vaExtras, _vaWheels, _vaImpacts, _vaDrags, _vaWind;
        FieldInfo _fEngSrc, _fTurboSrc, _fTransSrc, _fSkidSrc, _fOffroadSrc, _fHardDragSrc, _fSoftDragSrc, _fWindSrc;
        FieldInfo _fBumpClip, _fHardClip, _fSoftClip, _fScratchClip, _fTurboDumpClip;
        MethodInfo _playOneTime;
        static Func<object, bool> _ccCanImpact;
        Func<object, GameObject> _ccLights; Func<object, Material[]> _ccEmissive; Func<object, float> _ccEmissiveI;
        Func<object, AudioSource> _ccSound, _ccHandbrake; Func<object, AudioClip> _ccOnClip, _ccOffClip; Func<object, GameObject> _ccImpactParticle;
        readonly Dictionary<object, bool> _runCarStarting = new Dictionary<object, bool>();   // CarController -> RunCar(startingcar) of the latest start
        readonly VehicleEventFilter _evFilter = new VehicleEventFilter();
        readonly VehicleEventLimiter _evLimit = new VehicleEventLimiter();
        readonly Dictionary<ushort, ushort> _evSeq = new Dictionary<ushort, ushort>();
        readonly NetDataWriter _ew = new NetDataWriter();
        long _evSent, _evRecv, _evReplayed, _evDropped, _evDup, _evExpired, _evNoStream, _evRefused, _evMalformed, _evLimited;
        long _audioPlays, _audioStops, _lightApplies;
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

        // W9.3.1 diagnostic switch (BepInEx [Diagnostics] VehicleStateSync, default true): false = no W9.3 audio / lights / one-shot
        // hooks at all (isolates the feature in a two-PC test; vehicles then sound / light like the original on each PC).
        internal static bool StateSyncEnabled = true;

        void InstallStateHooks()
        {
            _stateOwner = this;
            if (!StateSyncEnabled) { _log.Warn("VSTATE disabled by config [Diagnostics] VehicleStateSync = false: vehicle audio / lights / one-shots stay local (diagnostic isolation)"); return; }
            try
            {
                var cc = AccessTools.TypeByName("CarController");
                _vaT = AccessTools.TypeByName("EVP.VehicleAudio");
                if (cc == null || _vaT == null) { _log.Warn("VSTATE CarController / EVP.VehicleAudio not found: vehicle audio / lights / one-shots stay local"); return; }
                _vaEngine = Fast.Getter<object>(_vaT, "engine"); _vaExtras = Fast.Getter<object>(_vaT, "engineExtras"); _vaWheels = Fast.Getter<object>(_vaT, "wheels");
                _vaImpacts = Fast.Getter<object>(_vaT, "impacts"); _vaDrags = Fast.Getter<object>(_vaT, "drags"); _vaWind = Fast.Getter<object>(_vaT, "wind");
                Func<string, string, FieldInfo> nf = (nested, f) => { var t = AccessTools.Inner(_vaT, nested); return t != null ? AccessTools.Field(t, f) : null; };
                _fEngSrc = nf("Engine", "audioSource"); _fTurboSrc = nf("EngineExtras", "turboAudioSource"); _fTransSrc = nf("EngineExtras", "transmissionAudioSource");
                _fSkidSrc = nf("Wheels", "skidAudioSource"); _fOffroadSrc = nf("Wheels", "offroadAudioSource");
                _fHardDragSrc = nf("Drags", "hardDragAudioSource"); _fSoftDragSrc = nf("Drags", "softDragAudioSource"); _fWindSrc = nf("Wind", "windAudioSource");
                _fBumpClip = nf("Wheels", "bumpAudioClip"); _fHardClip = nf("Impacts", "hardImpactAudioClip"); _fSoftClip = nf("Impacts", "softImpactAudioClip");
                _fScratchClip = nf("Drags", "scratchAudioClip"); _fTurboDumpClip = nf("EngineExtras", "turboDumpClip");
                _playOneTime = AccessTools.Method(_vaT, "PlayOneTime", new[] { typeof(AudioClip), typeof(Vector3), typeof(float), typeof(float) });
                _ccCanImpact = Fast.Getter<bool>(cc, "canImpact");
                _ccLights = Fast.Getter<GameObject>(cc, "main_light_object"); _ccEmissive = Fast.Getter<Material[]>(cc, "emmisive_materials"); _ccEmissiveI = Fast.Getter<float>(cc, "emmisive_intensity");
                _ccSound = Fast.Getter<AudioSource>(cc, "sound_source"); _ccHandbrake = Fast.Getter<AudioSource>(cc, "handbrake_source");
                _ccOnClip = Fast.Getter<AudioClip>(cc, "engine_on_sound"); _ccOffClip = Fast.Getter<AudioClip>(cc, "engine_off_sound");
                _ccImpactParticle = Fast.Getter<GameObject>(cc, "ImpactParticle");
                if (_fEngSrc == null || _fSkidSrc == null) { _log.Warn("VSTATE EVP.VehicleAudio layout changed (engine / skid source missing): vehicle audio stays local"); _vaT = null; }

                _stateHarmony = new Harmony("com.ts2mp.multiplayer.vstate");
                var upd = AccessTools.Method(cc, "Update");
                if (upd != null && _ccLights != null) _stateHarmony.Patch(upd, postfix: new HarmonyMethod(AccessTools.Method(typeof(VehicleSync), "CarUpdatePostfix")));
                var run = AccessTools.Method(cc, "RunCar", new[] { typeof(bool) });
                if (run != null) _stateHarmony.Patch(run, prefix: new HarmonyMethod(AccessTools.Method(typeof(VehicleSync), "RunCarPrefix")));
                var col = AccessTools.Method(cc, "OnCollisionEnter", new[] { typeof(Collision) });
                if (col != null && _ccCanImpact != null) _stateHarmony.Patch(col, prefix: new HarmonyMethod(AccessTools.Method(typeof(VehicleSync), "CrashPrefix")), postfix: new HarmonyMethod(AccessTools.Method(typeof(VehicleSync), "CrashPostfix")));
                if (_playOneTime != null) _stateHarmony.Patch(_playOneTime, prefix: new HarmonyMethod(AccessTools.Method(typeof(VehicleSync), "OneShotPrefix")));
                _log.Info("VSTATE original vehicle state mirror: audio roles " + VehicleAudioRoles.Count + " (" + (_vaT != null ? "bound" : "OFF") + "), lights " + (upd != null && _ccLights != null ? "on" : "OFF")
                    + ", one-shots engine on/off " + (run != null ? "on" : "OFF") + " crash " + (col != null ? "on" : "OFF") + " EVP clips " + (_playOneTime != null ? "on" : "OFF"));
            }
            catch (Exception ex) { _log.Warn("VSTATE hooks failed (vehicle audio / lights / one-shots stay local): " + ex.Message); }
        }

        void UninstallStateHooks()
        {
            if (ReferenceEquals(_stateOwner, this)) _stateOwner = null;
            if (_stateHarmony != null) { try { _stateHarmony.UnpatchSelf(); } catch { } _stateHarmony = null; }
        }

        // ---------------------------------------------------------------- binding
        // The car's original EVP sources in role order (null = the car has no such source, e.g. Shadowhawk transmission / wind).
        void BindAudio(LocalCar lc)
        {
            lc.AudBound = true; lc.Aud = null; lc.Va = null;
            if (_vaT == null || lc.Go == null) return;
            try
            {
                var va = lc.Go.GetComponentInChildren(_vaT, true);
                if (va == null) return;
                lc.Va = va;
                var a = new AudioSource[VehicleAudioRoles.Count];
                object eng = _vaEngine(va), ex = _vaExtras(va), wh = _vaWheels(va), dr = _vaDrags(va), wi = _vaWind(va);
                a[VehicleAudioRoles.Engine] = Src(_fEngSrc, eng); a[VehicleAudioRoles.Turbo] = Src(_fTurboSrc, ex); a[VehicleAudioRoles.Transmission] = Src(_fTransSrc, ex);
                a[VehicleAudioRoles.Skid] = Src(_fSkidSrc, wh); a[VehicleAudioRoles.Offroad] = Src(_fOffroadSrc, wh);
                a[VehicleAudioRoles.HardDrag] = Src(_fHardDragSrc, dr); a[VehicleAudioRoles.SoftDrag] = Src(_fSoftDragSrc, dr); a[VehicleAudioRoles.Wind] = Src(_fWindSrc, wi);
                lc.Aud = a;
                if (_warned.Add(94000 + lc.Kind))
                {
                    var names = new List<string>();
                    for (int i = 0; i < a.Length; i++) if (a[i] != null) names.Add(VehicleAudioRoles.Names[i]);
                    _log.Info("VSTATE " + CarName(lc.Id) + ": original EVP audio roles " + string.Join(",", names.ToArray()));
                }
            }
            catch (Exception e) { lc.Aud = null; if (_warned.Add(95000 + lc.Kind)) _log.Warn("VSTATE " + CarName(lc.Id) + ": audio roles not bound (" + e.Message + ")"); }
        }
        static AudioSource Src(FieldInfo f, object owner) { return f != null && owner != null ? f.GetValue(owner) as AudioSource : null; }

        // ---------------------------------------------------------------- holder: what the original computed this frame
        VehicleAudioState ReadAudio(LocalCar lc)
        {
            var st = default(VehicleAudioState);
            if (!lc.AudBound) BindAudio(lc);
            var a = lc.Aud; if (a == null) return st;
            for (int i = 0; i < a.Length; i++)
            {
                var s = a[i];
                if (s != null && s.isPlaying && s.isActiveAndEnabled) st.Set(i, true, s.pitch, s.volume);
            }
            return st;
        }

        bool ReadLights(LocalCar lc)
        {
            if (_ccLights == null) return false;
            var g = _ccLights(lc.Car);
            return g != null && g.activeInHierarchy;
        }

        // Holder one-shots derived from the original state: engine start / stop and the handbrake source rising edge.
        void HolderEvents(LocalCar lc, bool engine, double now)
        {
            if (engine != lc.LastEngine && lc.EngineSeen)
            {
                if (engine)
                {
                    bool starting; bool had = _runCarStarting.TryGetValue(lc.Car, out starting);
                    if (had && !starting) Emit(lc, VehicleEventKind.EngineStart, VehicleClipRole.None, default(Vec3), 0f, 0f, now);
                }
                else Emit(lc, VehicleEventKind.EngineStop, VehicleClipRole.None, default(Vec3), 0f, 0f, now);
            }
            if (engine) _runCarStarting.Remove(lc.Car);
            lc.EngineSeen = true;
            var hb = _ccHandbrake != null ? _ccHandbrake(lc.Car) : null;
            bool hbPlaying = hb != null && hb.isPlaying;
            if (hbPlaying && !lc.HandbrakeWas) Emit(lc, VehicleEventKind.Handbrake, VehicleClipRole.None, default(Vec3), 0f, 0f, now);
            lc.HandbrakeWas = hbPlaying;
        }

        void Emit(LocalCar lc, VehicleEventKind kind, VehicleClipRole role, Vec3 local, float volume, float pitch, double now)
        {
            if (!_node.IsConnected) return;
            if (!_evLimit.Allow(lc.Id, now)) { _evLimited++; return; }
            ushort seq; _evSeq.TryGetValue(lc.Id, out seq); _evSeq[lc.Id] = ++seq;
            var e = new VehicleEvent { Car = lc.Id, Seq = seq, TimeMs = (uint)(now * 1000.0), Kind = kind, Role = role, Local = local, Volume = volume, Pitch = pitch };
            _ew.Reset(); e.Write(_ew);
            _node.Send(_ew, DeliveryMethod.ReliableUnordered, SessionNode.ChannelVehicle);
            _evSent++; _sentBytes += _ew.Length;
            if (_evSent <= 5 || kind != VehicleEventKind.OneShot && _evSent % 50 == 0) _log.Info("VSTATE event " + kind + (role != VehicleClipRole.None ? "/" + role : "") + " of " + CarName(lc.Id) + " sent (#" + seq + ")");
        }

        LocalCar Simulated(object car)
        {
            for (int i = 0; i < _local.Count; i++) { var lc = _local[i]; if (ReferenceEquals(lc.Car, car) && lc.Mine && lc.Active && !lc.IsProxy) return lc; }
            return null;
        }

        static void RunCarPrefix(object __instance, bool __0)
        {
            var o = _stateOwner; if (o == null || __instance == null) return;
            o._runCarStarting[__instance] = __0;
        }

        static void CrashPrefix(object __instance, out bool __state) { __state = _ccCanImpact != null && __instance != null && _ccCanImpact(__instance); }

        static void CrashPostfix(object __instance, Collision __0, bool __state)
        {
            var o = _stateOwner;
            if (o == null || !__state || __0 == null || _ccCanImpact(__instance)) return;   // the original spawned its crash effect this call
            try
            {
                var lc = o.Simulated(__instance); if (lc == null || __0.contactCount < 1) return;
                var p = lc.T.InverseTransformPoint(__0.GetContact(0).point);
                o.Emit(lc, VehicleEventKind.Crash, VehicleClipRole.None, new Vec3(p.x, p.y, p.z), 0f, 0f, o.Now);
            }
            catch (Exception ex) { if (o._warned.Add(96001)) o._log.Warn("VSTATE crash capture failed: " + ex.Message); }
        }

        static void OneShotPrefix(object __instance, AudioClip __0, Vector3 __1, float __2, float __3)
        {
            var o = _stateOwner;
            if (o == null || _replayingEv || __0 == null) return;
            try
            {
                LocalCar lc = null;
                for (int i = 0; i < o._local.Count; i++) { var c = o._local[i]; if (ReferenceEquals(c.Va, __instance)) { lc = c; break; } }
                if (lc == null || !lc.Mine || lc.IsProxy || !lc.Active) return;
                var role = o.ClipRole(__instance, __0);
                if (role == VehicleClipRole.None) return;
                var p = lc.T.InverseTransformPoint(__1);
                o.Emit(lc, VehicleEventKind.OneShot, role, new Vec3(p.x, p.y, p.z), __2, __3, o.Now);
            }
            catch (Exception ex) { if (o._warned.Add(96002)) o._log.Warn("VSTATE one-shot capture failed: " + ex.Message); }
        }

        VehicleClipRole ClipRole(object va, AudioClip c)
        {
            if (ReferenceEquals(Clip(_fBumpClip, _vaWheels, va), c)) return VehicleClipRole.Bump;
            if (ReferenceEquals(Clip(_fHardClip, _vaImpacts, va), c)) return VehicleClipRole.HardImpact;
            if (ReferenceEquals(Clip(_fSoftClip, _vaImpacts, va), c)) return VehicleClipRole.SoftImpact;
            if (ReferenceEquals(Clip(_fScratchClip, _vaDrags, va), c)) return VehicleClipRole.Scratch;
            if (ReferenceEquals(Clip(_fTurboDumpClip, _vaExtras, va), c)) return VehicleClipRole.TurboDump;
            return VehicleClipRole.None;
        }
        AudioClip ClipOf(object va, VehicleClipRole r)
        {
            switch (r)
            {
                case VehicleClipRole.Bump: return Clip(_fBumpClip, _vaWheels, va);
                case VehicleClipRole.HardImpact: return Clip(_fHardClip, _vaImpacts, va);
                case VehicleClipRole.SoftImpact: return Clip(_fSoftClip, _vaImpacts, va);
                case VehicleClipRole.Scratch: return Clip(_fScratchClip, _vaDrags, va);
                case VehicleClipRole.TurboDump: return Clip(_fTurboDumpClip, _vaExtras, va);
            }
            return null;
        }
        static AudioClip Clip(FieldInfo f, Func<object, object> group, object va) { if (f == null || group == null) return null; var g = group(va); return g != null ? f.GetValue(g) as AudioClip : null; }

        // ---------------------------------------------------------------- observer: events
        void OnVehicleEvent(NetPacketReader r)
        {
            _recvBytes += r.AvailableBytes + 1;
            VehicleEvent e;
            if (!VehicleEvent.TryRead(r, out e)) { _evMalformed++; return; }
            _evRecv++;
            EnsureView();
            VehicleRecord rec;
            if (!Rec(e.Car, out rec) || !FleetView.SenderSimulates(rec, _other, _region)) { _evRefused++; return; }
            LocalCar lc = null;
            foreach (var c in _local) if (c.Id == e.Car && c.Observed && c.Active) { lc = c; break; }
            if (lc == null) { _evDropped++; return; }
            var v = _evFilter.Check(e, lc.HasSnap && Now - lc.FollowRecv < 3.0, lc.LastSnapMs);
            switch (v)
            {
                case VehicleEventVerdict.Duplicate: _evDup++; return;
                case VehicleEventVerdict.Expired: _evExpired++; return;
                case VehicleEventVerdict.NoStream: _evNoStream++; return;
                case VehicleEventVerdict.TooMany: _evDropped++; return;
            }
            Replay(lc, e);
        }

        void Replay(LocalCar lc, VehicleEvent e)
        {
            if (!LoadGate.Ready || !StateSyncEnabled || lc.T == null) return;   // W9.3.1
            _replayingEv = true;
            try
            {
                var world = lc.T.TransformPoint(new Vector3(e.Local.X, e.Local.Y, e.Local.Z));
                switch (e.Kind)
                {
                    case VehicleEventKind.EngineStart:
                    case VehicleEventKind.EngineStop:
                    {
                        var src = _ccSound != null ? _ccSound(lc.Car) : null;
                        var clip = e.Kind == VehicleEventKind.EngineStart ? (_ccOnClip != null ? _ccOnClip(lc.Car) : null) : (_ccOffClip != null ? _ccOffClip(lc.Car) : null);
                        if (src == null || clip == null) return;   // e.g. the Shadowhawk has no engine-off clip: silent like the original
                        if (!src.gameObject.activeInHierarchy) return;
                        src.PlayOneShot(clip);
                        break;
                    }
                    case VehicleEventKind.Handbrake:
                    {
                        var hb = _ccHandbrake != null ? _ccHandbrake(lc.Car) : null;
                        if (hb == null || !hb.gameObject.activeInHierarchy) return;
                        hb.Play();
                        break;
                    }
                    case VehicleEventKind.Crash:
                    {
                        var pre = _ccImpactParticle != null ? _ccImpactParticle(lc.Car) : null;
                        if (pre == null) return;
                        var go = UnityEngine.Object.Instantiate(pre, world, Quaternion.identity);
                        var a = go.GetComponent<AudioSource>();
                        if (a != null) { a.pitch = UnityEngine.Random.Range(0.9f, 1.1f); a.Play(); }
                        break;
                    }
                    case VehicleEventKind.OneShot:
                    {
                        if (lc.Va == null || _playOneTime == null) return;
                        var clip = ClipOf(lc.Va, e.Role);
                        if (clip == null) return;
                        _playOneTime.Invoke(lc.Va, new object[] { clip, world, e.Volume, e.Pitch });
                        break;
                    }
                }
                _evReplayed++;
                if (_evReplayed <= 5 || e.Kind != VehicleEventKind.OneShot && _evReplayed % 50 == 0) _log.Info("VSTATE event " + e.Kind + (e.Role != VehicleClipRole.None ? "/" + e.Role : "") + " of " + CarName(lc.Id) + " replayed once on the original object (#" + e.Seq + ")");
            }
            catch (Exception ex) { if (_warned.Add(96003)) _log.Warn("VSTATE event replay failed: " + ex.Message); }
            finally { _replayingEv = false; }
        }

        // ---------------------------------------------------------------- observer: continuous audio
        void ObservedAudioFrame(double now)
        {
            if (_observedBodies.Count == 0 || !LoadGate.Ready || !StateSyncEnabled) return;   // W9.3.1: only in the gameplay world; diagnostic switch
            float k = Mathf.Clamp01(Time.unscaledDeltaTime * 20f);
            for (int i = 0; i < _local.Count; i++)
            {
                var lc = _local[i];
                if (!lc.Observed || !lc.Active) continue;
                if (!lc.AudBound) BindAudio(lc);
                var a = lc.Aud; if (a == null) continue;
                bool live = lc.HasSnap && now - lc.FollowRecv < 3.0 && Time.timeScale > 0f;   // stale stream / pause: silent like the original
                var t = live ? lc.AudTarget : default(VehicleAudioState);
                for (int r = 0; r < a.Length; r++)
                {
                    var s = a[r]; if (s == null) continue;
                    if (!t.Playing(r)) { if (s.isPlaying) { s.Stop(); _audioStops++; } continue; }
                    float tp = t.Pitch(r), tv = t.Volume(r);
                    if (!s.isPlaying)
                    {
                        if (!s.gameObject.activeInHierarchy) ActivateAudioObj(lc, s);
                        s.pitch = tp; s.volume = tv; s.loop = true;   // ProcessContinuousAudio: loop + Play when not playing
                        if (s.isActiveAndEnabled && s.clip != null) { s.Play(); _audioPlays++; }
                        continue;
                    }
                    s.pitch = Mathf.Lerp(s.pitch, tp, k); s.volume = Mathf.Lerp(s.volume, tv, k);
                }
            }
        }

        void StopMirroredAudio(LocalCar lc)
        {
            if (lc.Aud != null) foreach (var s in lc.Aud) if (s != null && s.isPlaying) { s.Stop(); _audioStops++; }
            lc.AudTarget = default(VehicleAudioState); lc.HasSnap = false; lc.LightsTarget = false;
        }

        // ---------------------------------------------------------------- observer: lights (after the original Update)
        static void CarUpdatePostfix(object __instance)
        {
            var o = _stateOwner;
            if (o == null || o._observedBodies.Count == 0 || !LoadGate.Ready) return;
            for (int i = 0; i < o._local.Count; i++)
            {
                var lc = o._local[i];
                if (!ReferenceEquals(lc.Car, __instance)) continue;
                if (lc.Observed) o.ApplyLights(lc, lc.LightsTarget && lc.HasSnap && o.Now - lc.FollowRecv < 3.0);
                return;
            }
        }

        void ApplyLights(LocalCar lc, bool on)
        {
            var g = _ccLights(lc.Car); if (g == null || g.activeSelf == on) return;
            g.SetActive(on);
            var mats = _ccEmissive != null ? _ccEmissive(lc.Car) : null;
            if (mats != null)
            {
                var c = on ? Color.white * _ccEmissiveI(lc.Car) : Color.black;
                for (int i = 0; i < mats.Length; i++) if (mats[i] != null) mats[i].SetColor(EmissionId, c);
            }
            _lightApplies++;
            if (_lightApplies <= 5) _log.Info("VSTATE " + CarName(lc.Id) + " lights " + (on ? "on" : "off") + " like the holder's original CarController.Update");
        }

        string StateStats { get { return " vstate[events sent " + _evSent + " recv " + _evRecv + " replayed " + _evReplayed + " dup " + _evDup + " expired " + _evExpired + " noStream " + _evNoStream + " refused " + _evRefused + " dropped " + _evDropped + " limited " + _evLimited + " malformed " + _evMalformed + "; audio plays " + _audioPlays + " stops " + _audioStops + "; lights " + _lightApplies + "]"; } }
    }
}
