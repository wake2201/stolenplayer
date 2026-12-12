// W11 NER police replication (phase 5). Phase 3 intermediate: lifecycle only, no pursuit entity is replicated yet.
using System;
using System.Collections.Generic;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class NerPolice
    {
        internal static bool Spawning;
        void InstallReplication(Type pmT, Type copT, Type carT, Type heliT) { }
        void ReplicationFrame(double now, float dt) { }
        void OnOwnHelicopter(Component c) { }
        void DisposeReplication() { }

        public override void Scan(int region, double now) { }
        public override bool Read(NerEntity e, out NerState s) { s = default(NerState); return false; }
        public override void SetObserved(NerEntity e, bool observed) { }
        public override void Apply(NerEntity e, NerState s, NerDecision d, bool first) { }
        public override void Present(NerEntity e, Vector3 pos, float yawDeg, float dt) { }
        public override string Stats { get { return LifeStats; } }
    }
}
