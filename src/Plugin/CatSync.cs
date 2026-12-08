// W9 (WP12): one hideout cat for both players (rules: src/Shared/Lives.cs CatRules; verified 1.27c CatAI IL):
//   Start: tag "Cat", random meow timer, FindRandomPoint; Update: meow timer -> meowSource.PlayOneShot(random meowClips) unless
//   GM.car_lights_on; walking -> Animator "walking" true, RichAI maxSpeed 0.75 until reachedDestination / reachedEndOfPath ->
//   BeginIdle; idling -> maxSpeed 0, "sitting" (or "sleeping" while car_lights_on) until idleTime ran out -> FindRandomPoint.
//   TouchCat (player interaction): own CatPref week check -> XP once per week (+ ultraMeow); W9.2: the XP goes into the ONE shared total (SharedXpSync XpSource.Cat).
// Owner (CatRules.IsOwner: the host while it is in the hideout, else Player 2): runs the ORIGINAL CatAI unchanged and appends
//   the cat block (pose, Animator bools, meow / petting counters) to its 20 Hz player snapshot (16 B, only in the hideout).
// Observer: the original CatAI and its RichAI are disabled (no second random walk / meow decision), the same cat object follows
//   the owner's pose (smoothed), the original Animator bools are set, meows / purrs play the original clips. No owner block for
//   CatRules.StaleSeconds (owner left / disconnected) -> the original components are re-enabled from the current pose.
// Petting stays the original interaction on each PC (TouchCat works with the component disabled; the weekly CatPref is
// personal per PC, the XP is shared since W9.2: SharedXpSync XpSource.Cat).
using System;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class CatSync : IDisposable
    {
        static CatSync _inst;
        readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host; Harmony _h;
        Type _catT; Func<object, object> _anim, _ai, _gm, _meowSrc, _meowClips, _ultra; Func<object, float> _meowTimer; Func<object, bool> _lights;
        Component _cat; Behaviour _catB, _aiB; Animator _animator; UnityEngine.Object _scene; double _nextFind;
        bool _observing; int _meows, _pets; byte _lastEvents; bool _haveEvents;
        Vec3 _tPos; float _tYaw; byte _tAnim; double _tAt = -100; bool _haveTarget;
        long _blocksSent, _blocksRecv, _takeovers, _releases, _meowsPlayed;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _h != null; } }

        public CatSync(InstanceLog log, WorldSync world, bool host)
        {
            _log = log; _world = world; _host = host;
            try
            {
                _catT = AccessTools.TypeByName("CatAI");
                _anim = Fast.Getter<object>(_catT, "myAnim"); _ai = Fast.Getter<object>(_catT, "thisAI"); _gm = Fast.Getter<object>(_catT, "GM");
                _meowSrc = Fast.Getter<object>(_catT, "meowSource"); _meowClips = Fast.Getter<object>(_catT, "meowClips"); _ultra = Fast.Getter<object>(_catT, "ultraMeow");
                _meowTimer = Fast.Getter<float>(_catT, "randomMeowTimer");
                _lights = Fast.Getter<bool>(AccessTools.TypeByName("GameManager"), "car_lights_on");
                var upd = _catT != null ? AccessTools.Method(_catT, "Update", Type.EmptyTypes) : null; var touch = _catT != null ? AccessTools.Method(_catT, "TouchCat", Type.EmptyTypes) : null;
                if (upd == null || touch == null || _anim == null || _ai == null || _meowSrc == null || _meowClips == null || _ultra == null || _meowTimer == null)
                { _log.Warn("CAT CatAI API incomplete: the hideout cat stays local on each PC"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.cat");
                _h.Patch(upd, new HarmonyMethod(AccessTools.Method(typeof(CatSync), "UpdatePrefix")), new HarmonyMethod(AccessTools.Method(typeof(CatSync), "UpdatePostfix")));
                _h.Patch(touch, null, new HarmonyMethod(AccessTools.Method(typeof(CatSync), "TouchPostfix")));
                _inst = this;
                _log.Info("CAT shared hideout cat ready (owner: " + (_host ? "this PC while in the hideout" : "this PC only while the host is elsewhere") + "; original CatAI on the owner, presentation on the observer)");
            }
            catch (Exception ex) { _log.Error("CAT init failed (cat stays local)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        // ---- owner: event counters from the original Update / TouchCat ----
        static void UpdatePrefix(object __instance, out float __state) { var i = _inst; __state = i != null ? i._meowTimer(__instance) : 0f; }
        static void UpdatePostfix(object __instance, float __state)
        {
            var i = _inst; if (i == null) return;
            // Update IL_0012..IL_0057: the timer is reset to Random(30,120) exactly when it ran out; the meow plays unless car_lights_on
            if (i._meowTimer(__instance) > __state + 1f) { var gm = i._gm(__instance); if (gm == null || i._lights == null || !i._lights(gm)) i._meows++; }
        }
        static void TouchPostfix() { var i = _inst; if (i != null) i._pets++; }

        bool FindCat()
        {
            var gm = _world.GameManagerObject;
            if (!ReferenceEquals(gm, _scene)) { Release("scene change"); _scene = gm; _cat = null; _nextFind = 0; _haveTarget = false; _haveEvents = false; }
            if (_cat != null) return true;
            if (gm == null || _world.LocalRegion != HomeRules.Hideout || Now < _nextFind) return false;
            _nextFind = Now + 1.0;
            _cat = UnityEngine.Object.FindObjectOfType(_catT) as Component;
            if (_cat == null) return false;
            _catB = _cat as Behaviour; _aiB = _ai(_cat) as Behaviour; _animator = _anim(_cat) as Animator;
            return true;
        }

        bool Owner
        {
            get
            {
                int mine = _world.LocalRegion;
                int hostRegion = _host ? mine : RegionDirectory.RegionOf(_world.Registry, 1);
                return CatRules.IsOwner(_host, mine, hostRegion);
            }
        }

        // PlayerSync sender (20 Hz): the cat block while this PC is the owner and simulating.
        internal static void Fill(ref PlayerSnapshot s)
        {
            var i = _inst; s.Cat = false;
            if (i == null) return;
            try
            {
                if (!i.FindCat() || i._observing || !i.Owner || i._catB == null || !i._catB.isActiveAndEnabled) return;
                var t = i._cat.transform; var a = i._animator;
                s.Cat = true; s.CatPos = new Vec3(t.position.x, t.position.y, t.position.z); s.CatYaw = t.eulerAngles.y;
                s.CatAnim = a != null ? CatRules.Anim(a.GetBool("walking"), a.GetBool("sleeping"), a.GetBool("sitting")) : (byte)0;
                s.CatEvents = CatRules.Events(i._meows, i._pets);
                i._blocksSent++;
            }
            catch { s.Cat = false; }
        }

        // PlayerSync receiver: the owner's block (same scene only).
        internal static void OnRemote(PlayerSnapshot s, bool sameScene)
        {
            var i = _inst; if (i == null || !sameScene) return;
            i._tPos = s.CatPos; i._tYaw = s.CatYaw; i._tAnim = s.CatAnim; i._tAt = Now; i._haveTarget = true; i._blocksRecv++;
            if (i._haveEvents && i._observing)
            {
                int m = CatRules.NewCount(i._lastEvents, s.CatEvents, false), p = CatRules.NewCount(i._lastEvents, s.CatEvents, true);
                if (m > 0) i.PlayMeow(); if (p > 0) i.PlayPurr();
            }
            i._lastEvents = s.CatEvents; i._haveEvents = true;
        }

        void PlayMeow()
        {
            try
            {
                var src = _meowSrc(_cat) as AudioSource; var clips = _meowClips(_cat) as AudioClip[];
                if (src != null && clips != null && clips.Length > 0) { src.PlayOneShot(clips[UnityEngine.Random.Range(0, clips.Length)]); _meowsPlayed++; }
            }
            catch { }
        }

        void PlayPurr() { try { var u = _ultra(_cat) as AudioSource; if (u != null && !u.isPlaying) u.Play(); } catch { } }

        public void Update()
        {
            if (_h == null) return;
            if (!FindCat()) return;
            bool fresh = _haveTarget && Now - _tAt < CatRules.StaleSeconds;
            bool observe = !Owner && fresh;
            if (observe && !_observing) TakeOver();
            else if (!observe && _observing) Release(fresh ? "this PC is the owner now" : "no owner data for " + CatRules.StaleSeconds + " s");
            if (!_observing) return;
            var t = _cat.transform;
            var target = new Vector3(_tPos.X, _tPos.Y, _tPos.Z);
            if ((t.position - target).sqrMagnitude > 25f) t.position = target;   // > 5 m: snap (late join / teleport)
            else t.position = Vector3.Lerp(t.position, target, 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime));
            t.rotation = Quaternion.Slerp(t.rotation, Quaternion.Euler(0f, _tYaw, 0f), 1f - Mathf.Exp(-10f * Time.unscaledDeltaTime));
            if (_animator != null)
            {
                _animator.SetBool("walking", (_tAnim & CatRules.Walking) != 0);
                _animator.SetBool("sleeping", (_tAnim & CatRules.Sleeping) != 0);
                _animator.SetBool("sitting", (_tAnim & CatRules.Sitting) != 0);
            }
        }

        void TakeOver()
        {
            if (_catB != null) _catB.enabled = false;
            if (_aiB != null) _aiB.enabled = false;
            _observing = true; _takeovers++;
            _log.Info("CAT observer: the original CatAI / RichAI paused here, the hideout cat follows the other PC's simulation");
        }

        void Release(string why)
        {
            if (!_observing) return;
            try { if (_cat != null) { if (_aiB != null) _aiB.enabled = true; if (_catB != null) _catB.enabled = true; } } catch { }
            _observing = false; _releases++;
            _log.Info("CAT original CatAI resumed on this PC (" + why + ")");
        }

        public string Stats { get { return "CAT_STATS observing " + _observing + " sent " + _blocksSent + " recv " + _blocksRecv + " takeovers " + _takeovers + " releases " + _releases + " meowsPlayed " + _meowsPlayed + " meows " + _meows + " pets " + _pets; } }

        public void Dispose()
        {
            Release("session end");
            if (ReferenceEquals(_inst, this)) _inst = null;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
