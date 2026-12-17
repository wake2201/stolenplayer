// W11 Native Entity Replication - Unity-side contract between the hub (NerWorld) and the per-category adapters
// (NerResidents, NerPedestrians, NerTraffic, NerPolice). Every entity is an ORIGINAL game object of this PC:
//   Local     this PC simulates it (original code runs), the hub streams its state and derives its events.
//   Observed  another PC simulates it: the adapter gates the original DECISION code on this object (presentation code keeps
//             running) and the hub drives its pose / animation / flags from the owner's baseline, events and state stream.
//   neither   no session / no lease: the original single-player behaviour.
// Adapters never create look-alike copies: a pursuit entity of the other PC is an original Police_Manager prefab instance
// activated like the original spawn and then observed (NerPolice).
using System;
using System.Collections.Generic;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class NerEntity
    {
        public ulong Key; public NerKind Kind; public NerAdapter A;
        public Component Native; public Transform T; public GameObject Go; public int Iid;
        public bool Local, Observed;
        public bool Remote;                  // created on this PC for another PC's dynamic entity (police): destroyed with its record
        // owner side
        public NerState Last; public bool Sent; public double SentAt; public ushort Life = 1;
        public Vector3 ReadPos; public double ReadAt; public float ReadDist;   // previous tick's read (W11.1 rate: speed / closing speed)
        // observer side
        public byte Owner; public bool HasState; public double RxAt; public NerState Rx; public bool Snapped;
        public readonly NerInterp Ip = new NerInterp();
        public object Ext;                   // adapter data (cached members, clip tables)
        public bool Alive { get { return (object)Native != null && Native != null && Go != null; } }
        public override string ToString() { return NerKinds.Name(Key) + (Go != null ? " '" + Go.name + "'" : " (no native)"); }
    }

    internal abstract class NerAdapter
    {
        protected NerWorld W;
        public void Attach(NerWorld w) { W = w; }
        // W11.4 (B1): second lifecycle stage, after Attach: hooks / subscriptions that need the world. Throwing here rolls the
        // adapter back (Dispose) and records the failure for SELFTEST; a constructor must not touch W.
        public virtual void Initialize() { }
        // W11.4: required parts of this adapter (null = nothing beyond construction). A part that is not ready fails SELFTEST.
        public virtual Readiness Ready() { return null; }
        public abstract string Name { get; }
        public abstract NerKind[] Kinds { get; }
        public virtual bool Regional { get { return true; } }

        // Registers this PC's natives of the region with W.Register (census; every 3 s, new ones only).
        public abstract void Scan(int region, double now);
        // Owner: the current replicated state of a local native (false = skip this tick).
        public abstract bool Read(NerEntity e, out NerState s);
        public virtual NerDecision Decision(NerEntity e) { return default(NerDecision); }
        public virtual uint Variant(NerEntity e) { return 0; }
        // Gate / ungate the original decision code of a native.
        public abstract void SetObserved(NerEntity e, bool observed);
        // This PC becomes the simulator: continue from the previous simulator's record (decision state, flags, engagement, pose).
        public virtual void TakeOver(NerEntity e, NerRecord rec) { }
        // Observer: record / state of the owner on this native (first = snap: baseline, spawn, first state).
        public virtual void LeaveRegion() { }
        public abstract void Apply(NerEntity e, NerState s, NerDecision d, bool first);
        // Observer: per-frame presentation at the interpolated pose.
        public abstract void Present(NerEntity e, Vector3 pos, float yawDeg, float dt);
        public virtual void OnEvent(NerEntity e, NerEvent ev) { }
        public virtual void OnAction(NerEntity e, NerAction a) { }
        public virtual void OnConsequence(NerConsequence c) { }
        // Dynamic entities (police): create the native for another PC's record / remove it.
        public virtual NerEntity Spawn(NerRecord rec, byte owner) { return null; }
        public virtual void Despawn(NerEntity e) { }
        public virtual void Frame(double now, float dt) { }
        public virtual void FixedFrame(float dt) { }
        // Self-test of the real objects: appends problems, returns checked count.
        public virtual int Check(NerEntity e, List<string> problems) { return 0; }
        // W11.1: whether the ORIGINAL presentation rules want this observed native rendered on this PC (legitimate culling: LOD, at work).
        public virtual bool ExpectVisible(NerEntity e) { return true; }
        public abstract string Stats { get; }
        public virtual void Dispose() { }
    }

    // Hit replay scope (ported from 0.37.6 HitRouter, IL unchanged): a ragdoll that happened on the other PC is replayed here with
    // the ORIGINAL method (SidewalkAI / PolicemanAI.ActivateRagdoll); its player-side calls - PlayerScript.StartPoliceChase(int, AI)
    // (SidewalkAI.ActivateRagdoll IL_008c) and Police_Manager.Update_Last_Location (IL_007a) - are skipped here, the hitter's PC
    // made them for its own player. Narrower than NerWorld.Replaying (actions / consequences run StartPoliceChase on purpose).
    internal static class NerHits
    {
        static Harmony _h; static bool _replay; static GameObject _proxy;
        internal static long Skipped, Replays;
        internal static bool Active { get { return _replay; } }

        internal static void Install(InstanceLog log)
        {
            if (_h != null) return;
            var ps = AccessTools.TypeByName("PlayerScript"); var ai = AccessTools.TypeByName("AI"); var pm = AccessTools.TypeByName("Police_Manager");
            var spc = ps != null && ai != null ? AccessTools.Method(ps, "StartPoliceChase", new[] { typeof(int), ai }) : null;
            var ull = pm != null ? AccessTools.Method(pm, "Update_Last_Location", Type.EmptyTypes) : null;
            var killed = pm != null ? AccessTools.Method(pm, "PolicemanKilled", Type.EmptyTypes) : null;   // PolicemanAI.ActivateRagdoll IL_00c2: the hitter's escalation
            if (spc == null || ull == null) { log.Warn("NER hit replay scope incomplete (StartPoliceChase " + (spc != null) + ", Update_Last_Location " + (ull != null) + "): a replayed ragdoll may repeat the hitter's police call here"); }
            _h = new Harmony("com.ts2mp.multiplayer.w11hits");
            var skip = new HarmonyMethod(AccessTools.Method(typeof(NerHits), "Skip"));
            if (spc != null) _h.Patch(spc, skip); if (ull != null) _h.Patch(ull, skip); if (killed != null) _h.Patch(killed, skip);
        }

        internal static void Uninstall() { if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        static bool Skip() { if (!_replay) return true; Skipped++; return false; }

        internal static void Run(NerWorld w, Action a)
        {
            bool was = _replay; _replay = true; Replays++;
            try { if (w != null) w.Replay(a); else a(); } finally { _replay = was; }
        }

        // The ragdolled NPC's original methods take the HITTER's transform (force = hitter.forward * 400): a hidden proxy carries the
        // hitter's direction for a replay.
        internal static Transform Proxy(Vector3 pos, Vector3 forward)
        {
            if (_proxy == null) { _proxy = new GameObject("TS2MP hit proxy"); UnityEngine.Object.DontDestroyOnLoad(_proxy); }
            var f = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
            _proxy.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(f, Vector3.up));
            return _proxy.transform;
        }

        internal static Vector3 Forward(byte yaw256) { float y = yaw256 * (360f / 256f) * Mathf.Deg2Rad; return new Vector3(Mathf.Sin(y), 0f, Mathf.Cos(y)); }
        internal static byte Yaw256(Vector3 f) { float y = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg; if (y < 0f) y += 360f; return (byte)((int)(y / 360f * 256f + 0.5f) & 0xFF); }
    }

    // Original legacy Animation clips of one native: dominant clip (name hash + normalized time) on the simulator, the same clip
    // played / cross-faded on the observer.
    internal sealed class NerClips
    {
        public Animation Anim; AnimationState[] _st; string[] _names; uint[] _hashes; public uint Current;
        public static long Crossfades;
        public NerClips(Animation a)
        {
            Anim = a; var st = new List<AnimationState>(); if (a != null) foreach (AnimationState s in a) st.Add(s);
            _st = st.ToArray(); _names = new string[_st.Length]; _hashes = new uint[_st.Length];
            for (int i = 0; i < _st.Length; i++) { _names[i] = _st[i] != null ? _st[i].name : null; _hashes[i] = NerHash.Of(_names[i]); }
        }
        public void Dominant(out uint clip, out ushort time)
        {
            clip = 0; time = 0; float best = 0f;
            for (int i = 0; i < _st.Length; i++) { var s = _st[i]; if (s == null || !s.enabled || s.weight <= best) continue; best = s.weight; clip = _hashes[i]; time = NerConvert.ClipTime(s.normalizedTime); }
        }
        public void Play(uint clip, ushort time, bool snap)
        {
            if ((!snap && clip == Current) || Anim == null || clip == 0) return;
            for (int i = 0; i < _hashes.Length; i++)
                if (_hashes[i] == clip)
                {
                    if (snap) { Anim.Play(_names[i]); var s = _st[i]; if (s != null) s.normalizedTime = NerConvert.ClipTime(time) % 1f; }
                    else Anim.CrossFade(_names[i], 0.2f);
                    Crossfades++; break;
                }
            Current = clip;
        }
    }

    internal static class NerPaths
    {
        // Scene path of a scene object (scene name + names and sibling indices up to the root): the same on both PCs for the same
        // scene object.
        internal static uint Hash(Transform t)
        {
            if (t == null) return 0;
            var sb = new System.Text.StringBuilder(128);
            sb.Append(t.gameObject.scene.name);
            var stack = new List<Transform>(8); for (var x = t; x != null; x = x.parent) stack.Add(x);
            for (int i = stack.Count - 1; i >= 0; i--) sb.Append('/').Append(stack[i].name).Append('#').Append(stack[i].GetSiblingIndex());
            return NerHash.Of(sb.ToString());
        }
    }
}
