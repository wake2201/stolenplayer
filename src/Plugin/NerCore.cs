// W11 Native Entity Replication - Unity-side contract between the hub (NerWorld) and the per-category adapters
// (NerResidents, NerPedestrians, NerTraffic, NerPolice). Every entity is an ORIGINAL game object of this PC:
//   Local     this PC simulates it (original code runs), the hub streams its state and derives its events.
//   Observed  another PC simulates it: the adapter gates the original DECISION code on this object (presentation code keeps
//             running) and the hub drives its pose / animation / flags from the owner's baseline, events and state stream.
//   neither   no session / no lease: the original single-player behaviour.
// Adapters never create look-alike copies: a pursuit entity of the other PC is an original Police_Manager prefab instance
// activated like the original spawn and then observed (NerPolice).
using System.Collections.Generic;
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
        public abstract string Stats { get; }
        public virtual void Dispose() { }
    }
}
