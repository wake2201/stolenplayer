// W10.4: world consequences between the two PCs (wire / rules: src/Shared/WorldConsequences.cs, MsgType 34 EntityHit).
//   Vehicle impacts on copies: CarController.OnCollisionEnter (Cecil 1.27c IL_0000..IL_0008: only while is_sitting_inside =
//     on the driver's PC) - a postfix looks the collider up in ReplicaIndex (traffic / police car copies of the teammate's
//     original cars). Relative speed >= 7 m/s (the original threshold, IL_007a) -> EntityHit Impulse to the owner, at most one
//     per car per 0.25 s. The owner applies it once to the ORIGINAL rigidbody (+ original reaction); the copy here is kinematic
//     and moved by the stream, so this PC's car got PhysX's contact response from it and nobody gets a second impulse.
//   Ragdolls (pedestrians / officers): the PC whose original code ran ActivateRagdoll sends EntityHit Ragdoll; the receiver
//     replays the original method on its own copy of that NPC (NpcSync / PoliceReplica) with the player-side calls of the
//     replay scope skipped. Exactly once per (kind, id) (HitBook).
// Cost: the postfix runs only on contacts of this PC's driven car (one dictionary walk up the hit transform's parents).
using System;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class HitRouter : IDisposable
    {
        internal static HitRouter Instance { get; private set; }
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world;
        readonly NetDataWriter _w = new NetDataWriter();
        internal readonly HitBook Book = new HitBook();
        Harmony _h; bool _ok; Func<object, bool> _sitting;
        long _impulsesSent, _ragdollsSent, _recv, _applied, _refused, _malformed, _unhandled;
        internal Func<EntityHit, bool> Ragdoll;        // NpcSync (pedestrians) / PoliceReplica (officers) register here
        internal Func<EntityHit, bool> PoliceImpulse;   // PoliceReplica owner side

        public HitRouter(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world;
            var cc = AccessTools.TypeByName("CarController");
            var m = cc != null ? AccessTools.Method(cc, "OnCollisionEnter", new[] { typeof(Collision) }) : null;
            _sitting = cc != null ? Fast.Getter<bool>(cc, "is_sitting_inside") : null;
            if (m == null || _sitting == null) { _log.Warn("HITS CarController.OnCollisionEnter / is_sitting_inside not found: vehicle hits on the teammate's cars stay local"); }
            else
            {
                try { _h = new Harmony("com.ts2mp.multiplayer.w104hits"); _h.Patch(m, postfix: new HarmonyMethod(AccessTools.Method(typeof(HitRouter), "CollisionPostfix"))); }
                catch (Exception ex) { _log.Error("HITS collision hook failed (vehicle hits on copies stay local)", ex); _h = null; }
            }
            _node.MessageReceived += OnMessage;
            Instance = this; _ok = true;
            _log.Info("HITS ready: impacts of this PC's driven car on the teammate's car copies go to their owner (MsgType 34, original rigidbody, once); NPC ragdolls replayed with the original method on the other PC");
        }

        static void CollisionPostfix(object __instance, Collision __0)
        {
            var s = Instance; if (s == null || __0 == null) return;
            try { s.OnCollision(__instance, __0); } catch (Exception ex) { s._log.Warn("HITS collision routing failed: " + ex.Message); }
        }

        void OnCollision(object car, Collision c)
        {
            if (!_node.IsConnected || !_sitting(car) || c.transform == null) return;
            ReplicaIndex.Ref r;
            if (!ReplicaIndex.TryFind(c.transform, out r) || (r.Kind != EntityKind.TrafficCar && r.Kind != EntityKind.PoliceCar)) return;
            var rv = c.relativeVelocity; float x, y, z;
            if (!HitRules.Impulse(rv.x, rv.y, rv.z, c.impulse.magnitude, out x, out y, out z)) return;
            if (!Book.ImpulseAllowed(r.Kind, r.Id, Time.realtimeSinceStartup)) return;
            var p = c.contactCount > 0 ? c.GetContact(0).point : c.transform.position;
            Send(new EntityHit { Region = _world.LocalRegion, Sender = _world.LocalSlot, Target = r.Owner, Kind = r.Kind, Op = HitOp.Impulse, Id = r.Id, Ax = x, Ay = y, Az = z, Px = p.x, Py = p.y, Pz = p.z, F = rv.magnitude });
            _impulsesSent++;
        }

        // Ragdoll that the original ran on THIS PC (its player hit the NPC): tell the other PC. Marked done here first.
        internal void SendRagdoll(EntityKind kind, uint id, Vector3 forward, Vector3 pos, byte target)
        {
            if (!_ok || !_node.IsConnected || id == 0) return;
            if (!Book.FirstRagdoll(kind, id)) return;
            Send(new EntityHit { Region = _world.LocalRegion, Sender = _world.LocalSlot, Target = target, Kind = kind, Op = HitOp.Ragdoll, Id = id, Ax = forward.x, Ay = forward.y, Az = forward.z, Px = pos.x, Py = pos.y, Pz = pos.z });
            _ragdollsSent++;
        }

        void Send(EntityHit h) { _w.Reset(); h.Write(_w); _node.TrySend(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable); }

        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (type != (byte)MsgType.EntityHit) return;
            _recv++;
            EntityHit h;
            if (!EntityHit.TryRead(r, out h)) { _malformed++; return; }
            if (h.Sender == _world.LocalSlot || h.Region != _world.LocalRegion || (h.Target != 0 && h.Target != _world.LocalSlot)) { _refused++; return; }
            bool ok = false;
            if (h.Op == HitOp.Impulse)
            {
                var v = new Vector3(h.Ax, h.Ay, h.Az); var p = new Vector3(h.Px, h.Py, h.Pz);
                if (h.Kind == EntityKind.TrafficCar) { var t = TrafficSync.Instance; ok = t != null && t.ApplyImpulse(h.Id, v, p); }
                else if (h.Kind == EntityKind.PoliceCar) ok = PoliceImpulse != null && PoliceImpulse(h);
            }
            else
            {
                if (!Book.FirstRagdoll(h.Kind, h.Id)) return;   // already happened here (both PCs hit the same NPC): nothing twice
                ok = Ragdoll != null && Ragdoll(h);
            }
            if (ok) _applied++; else _unhandled++;
        }

        internal string Stats { get { return "HITS impulsesSent " + _impulsesSent + " ragdollsSent " + _ragdollsSent + " recv " + _recv + " applied " + _applied + " unhandled " + _unhandled + " refused " + _refused + " malformed " + _malformed + " duplicates " + Book.Duplicates + " throttled " + Book.Throttled + " copiesIndexed " + ReplicaIndex.Count; } }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            if (_ok) _node.MessageReceived -= OnMessage;
            _ok = false;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
