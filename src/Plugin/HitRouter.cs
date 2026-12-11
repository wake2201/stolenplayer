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
            // W10.4 replay scope: while a teammate's consequence is replayed with the original method, the player-side calls of that
            // method (PlayerScript.StartPoliceChase(int, AI): SidewalkAI.ActivateRagdoll IL_008c; Police_Manager.Update_Last_Location:
            // IL_007a) are skipped here - the hitter's PC already made them for its own player.
            try
            {
                if (_h == null) _h = new Harmony("com.ts2mp.multiplayer.w104hits");
                var skip = new HarmonyMethod(AccessTools.Method(typeof(HitRouter), "ReplaySkip"));
                var ps = AccessTools.TypeByName("PlayerScript"); var ai = AccessTools.TypeByName("AI"); var pm = AccessTools.TypeByName("Police_Manager");
                var spc = ps != null && ai != null ? AccessTools.Method(ps, "StartPoliceChase", new[] { typeof(int), ai }) : null;
                var ull = pm != null ? AccessTools.Method(pm, "Update_Last_Location", Type.EmptyTypes) : null;
                if (spc != null) _h.Patch(spc, skip); if (ull != null) _h.Patch(ull, skip);
                var cop = AccessTools.TypeByName("PolicemanAI"); var crag = cop != null ? AccessTools.Method(cop, "ActivateRagdoll", new[] { typeof(Transform) }) : null;
                if (crag != null) _h.Patch(crag, new HarmonyMethod(AccessTools.Method(typeof(HitRouter), "OfficerRagdollPrefix")));
                if (spc == null || ull == null || crag == null) _log.Warn("HITS replay scope incomplete (StartPoliceChase " + (spc != null) + ", Update_Last_Location " + (ull != null) + ", PolicemanAI.ActivateRagdoll " + (crag != null) + ")");
            }
            catch (Exception ex) { _log.Error("HITS replay hooks failed (ragdolls stay on the PC where they happen)", ex); }
            _node.MessageReceived += OnMessage;
            Instance = this; _ok = true;
            _log.Info("HITS ready: impacts of this PC's driven car on the teammate's car copies go to their owner (MsgType 34, original rigidbody, once); NPC ragdolls replayed with the original method on the other PC");
        }

        internal static bool Replaying;
        static bool ReplaySkip() { if (!Replaying) return true; _replaySkipped++; return false; }
        static long _replaySkipped;
        internal Func<object, uint> OfficerId;          // PoliceReplica owner: incident officer -> entity id (0 = not streamed)
        internal Func<uint, Vector3, bool> OfficerCopyHit;   // PoliceReplica viewer: this PC's car hit an officer copy -> original ragdoll visual here

        // A local original PolicemanAI.ActivateRagdoll (this PC's car / crowbar / HitPersonTrigger hit one of this PC's incident officers):
        // the teammate's copy of that officer gets the same ragdoll.
        static void OfficerRagdollPrefix(object __instance, Transform __0)
        {
            var s = Instance; if (s == null || Replaying || s.OfficerId == null) return;
            try
            {
                uint id = s.OfficerId(__instance); var c = __instance as Component; if (id == 0 || c == null) return;
                s.SendRagdoll(EntityKind.PoliceOfficer, id, __0 != null ? __0.forward : c.transform.forward, c.transform.position, 0);
            }
            catch (Exception ex) { s._log.Warn("HITS officer ragdoll routing failed: " + ex.Message); }
        }

        // The ragdolled NPC's original methods take the HITTER's transform (force = hitter.forward * 400): a hidden proxy carries
        // the sender's hitter direction for a replay.
        static GameObject _proxy;
        internal static Transform Proxy(Vector3 pos, Vector3 forward)
        {
            if (_proxy == null) { _proxy = new GameObject("TS2MP hit proxy"); UnityEngine.Object.DontDestroyOnLoad(_proxy); }
            var f = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
            _proxy.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(f, Vector3.up));
            return _proxy.transform;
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
            if (!ReplicaIndex.TryFind(c.transform, out r)) return;
            var rv = c.relativeVelocity; float x, y, z;
            if (r.Kind == EntityKind.PoliceOfficer)
            {
                // the original (IL_01f0..IL_0217) ragdolls an officer it hits at >= 7 m/s: the copy here falls the same way, the owner
                // replays the original PolicemanAI.ActivateRagdoll on its officer (its incident reacts: PolicemanKilled)
                if (rv.magnitude < HitRules.MinRelativeSpeed || Book.Known(EntityKind.PoliceOfficer, r.Id)) return;
                var fwd = ((Component)car).transform.forward; var pos = c.transform.position;
                if (OfficerCopyHit != null) OfficerCopyHit(r.Id, fwd);
                SendRagdoll(EntityKind.PoliceOfficer, r.Id, fwd, pos, r.Owner);
                return;
            }
            if (r.Kind != EntityKind.TrafficCar && r.Kind != EntityKind.PoliceCar) return;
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

        internal string Stats { get { return "HITS replaySkipped " + _replaySkipped + " impulsesSent " + _impulsesSent + " ragdollsSent " + _ragdollsSent + " recv " + _recv + " applied " + _applied + " unhandled " + _unhandled + " refused " + _refused + " malformed " + _malformed + " duplicates " + Book.Duplicates + " throttled " + Book.Throttled + " copiesIndexed " + ReplicaIndex.Count; } }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            if (_ok) _node.MessageReceived -= OnMessage;
            _ok = false;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
