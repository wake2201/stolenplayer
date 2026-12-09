// W9.3.2 thrown Dog Meat, Unity side (codec / rules: src/Shared/Throws.cs). Verified 1.27c IL:
//   PlayerScript.<Attack>d__703 IL_045a..IL_058a (currentItem 9): R_Hand "brick_throw_Rhand", attacking = true, 0.45 s, meat_obj
//   hidden, brick_throw_position AudioSource.Play, Instantiate(meat_prefab, brick_throw_position pos / rot), GetComponent
//   <Rigidbody>.AddForce(forward * 900) + AddTorque(right * 200), 0.2 s, RemoveItem(50) ... attacking = false.
//   Dog_Meat: Start (thisRigid, durability by meatUpgrade), OnCollisionEnter (groundedTimer = 0, MakeSound if |v| > 2 and
//   canMakeSound), Update (range_sensor armed after groundedTimer > 3 s unless enabledSensor), DetectedDogs -> AI.DogSmellMeat,
//   which can call Mission_Item.Mission_Complete (got_fed_meat) - dog AI runs per PC (no NPC authority yet).
// Design: the thrower's PC owns the ORIGINAL projectile and its physics. Capture = postfix on Dog_Meat.Start while the local
//   PlayerScript is in that attack (currentItem 9, attacking). The owner sends ThrowEvent Spawn, streams the original pose as
//   ItemMotion kind Projectile (<= 15 Hz after a real change, Final at rest), Sound when the original landing sound fires,
//   Gone when the original object disappears (a dog ate it there). The observer instantiates its own copy of the same
//   original meat_prefab, kinematic (no second physics), follows the interpolated pose, plays the original throw clip and the
//   original MakeSound. The copy's range sensor is never armed (enabledSensor = true): the other PC's dogs are not distracted
//   by it, so no second Mission_Complete can come from a presentation copy. Avatar animation: the existing remote arm swing
//   (GearRules.SwingStarts, tool 9). Cost: per throw one reliable 31 B event + <= 15 x 39 B/s for the flight (~1-3 s).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class ThrowSync : IDisposable
    {
        static ThrowSync _inst;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world;
        Harmony _h; Type _psT; Component _ps;
        Func<object, GameObject> _meatPrefab; Func<object, Transform> _throwPos; Func<object, int> _held; Func<object, bool> _attacking;
        Func<object, bool> _canSound; Func<object, Rigidbody> _thisRigid; Action<object, bool> _setEnabledSensor; MethodInfo _makeSound;
        sealed class Own { public uint Id; public Component Meat; public Rigidbody Rb; public int Region; public double Born, Last, SlowFor; public VehicleSendPolicy Policy; public bool Rested; public double RestAt, NextReg; public bool RegPending, Shared; }
        sealed class Copy { public GameObject Go; public Component Meat; public VehiclePoseBuffer Buf; public double LastMotion; public bool Final; }
        readonly ThrowBook<Own> _own = new ThrowBook<Own>(ThrowRules.MaxOwn);
        readonly ThrowBook<Copy> _copies = new ThrowBook<Copy>(ThrowRules.MaxCopies);
        readonly HashSet<int> _copyGo = new HashSet<int>();
        readonly List<uint> _done = new List<uint>(4);
        readonly ItemMotionFilter _filter = new ItemMotionFilter();
        readonly NetDataWriter _w = new NetDataWriter();
        uint _nextId, _seq; int _region = Regions.None; bool _ok;
        long _registered, _thrown, _spawned, _sounds, _gone, _sent, _sentBytes, _recv, _applied, _refused, _malformed;

        public bool Ready { get { return _ok; } }
        static double Now { get { return Time.realtimeSinceStartup; } }
        bool Live { get { return _node.IsConnected && _world.Synced; } }

        public ThrowSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world;
            var meatT = AccessTools.TypeByName("Dog_Meat"); _psT = AccessTools.TypeByName("PlayerScript");
            if (meatT == null || _psT == null) { _log.Warn("THROW Dog_Meat / PlayerScript not found: thrown meat stays local"); return; }
            _meatPrefab = Fast.Getter<GameObject>(_psT, "meat_prefab"); _throwPos = Fast.Getter<Transform>(_psT, "brick_throw_position");
            _held = Fast.Getter<int>(_psT, "currentItem"); _attacking = Fast.Getter<bool>(_psT, "attacking");
            _canSound = Fast.Getter<bool>(meatT, "canMakeSound"); _thisRigid = Fast.Getter<Rigidbody>(meatT, "thisRigid");
            _setEnabledSensor = Fast.Setter<bool>(meatT, "enabledSensor"); _makeSound = AccessTools.Method(meatT, "MakeSound");
            var start = AccessTools.Method(meatT, "Start"); var hit = AccessTools.Method(meatT, "OnCollisionEnter");
            if (_meatPrefab == null || _throwPos == null || _held == null || _attacking == null || _canSound == null || _thisRigid == null
                || _setEnabledSensor == null || _makeSound == null || start == null || hit == null)
            { _log.Warn("THROW original Dog_Meat / PlayerScript members not found: thrown meat stays local"); return; }
            _h = new Harmony("com.ts2mp.multiplayer.throw");
            _h.Patch(start, null, new HarmonyMethod(AccessTools.Method(typeof(ThrowSync), "StartPostfix")));
            _h.Patch(hit, new HarmonyMethod(AccessTools.Method(typeof(ThrowSync), "HitPrefix")));
            _node.MessageReceived += OnMessage;
            WorldItemSync.ProjectileMotion = OnMotion;                               // MsgType 21 kind Projectile
            WorldItemSync.ThrownRegistered = OnRegistered;                           // W9.3.3: at rest the meat becomes a shared world item
            _ok = true; _inst = this;
            _log.Info("THROW thrown Dog Meat shared (thrower's original projectile + physics, observer kinematic copy of the original prefab, original sounds; dogs per PC)");
        }

        public void Dispose()
        {
            if (_ok) { _node.MessageReceived -= OnMessage; WorldItemSync.ProjectileMotion = null; WorldItemSync.ThrownRegistered = null; }
            if (_inst == this) _inst = null;
            ClearCopies("released"); _own.Clear();
            if (_h != null) { try { _h.UnpatchSelf(); } catch { } _h = null; }
            _ok = false;
        }

        Component Ps() { if (_ps == null) _ps = UnityEngine.Object.FindObjectOfType(_psT) as Component; return _ps; }

        // ======================================================================== owner
        static void StartPostfix(Component __instance)
        {
            var i = _inst; if (i == null || __instance == null) return;
            try { i.OnStart(__instance); } catch (Exception ex) { i._log.Error("THROW start hook failed (this throw stays local)", ex); }
        }

        void OnStart(Component meat)
        {
            if (_copyGo.Contains(meat.gameObject.GetInstanceID())) return;              // our presentation copy
            var ps = Ps();
            if (ps == null || _held(ps) != 9 || !_attacking(ps)) return;                  // not the local meat throw (<Attack> IL_045a)
            int region = _world.LocalRegion;
            if (!Live || region == Regions.None) return;
            var rb = _thisRigid(meat) ?? meat.GetComponent<Rigidbody>();
            if (rb == null) return;
            unchecked { if (++_nextId == 0) _nextId = 1; }
            var o = new Own { Id = _nextId, Meat = meat, Rb = rb, Region = region, Born = Now, Policy = MotionRules.NewPolicy() };
            _own.Add(o.Id, o);
            _thrown++;
            var t = meat.transform;
            SendEvent(ThrowOp.Spawn, o.Id, region, t.position, t.rotation);
            _log.Info("THROW dog meat #" + o.Id + " thrown at " + V3(t.position) + " (original projectile, streamed to the other PC)");
        }

        static void HitPrefix(Component __instance)
        {
            var i = _inst; if (i == null || __instance == null) return;
            try { i.OnHit(__instance); } catch (Exception ex) { i._log.Error("THROW landing hook failed", ex); }
        }

        void OnHit(Component meat)
        {
            if (_copyGo.Contains(meat.gameObject.GetInstanceID())) return;
            foreach (var kv in _own.All)
            {
                if (kv.Value.Meat != meat) continue;
                var rb = kv.Value.Rb;
                // the same decision the original takes right after this prefix (Dog_Meat.OnCollisionEnter IL_0011..IL_002b)
                if (rb != null && ThrowRules.LandingSound(rb.velocity.magnitude, _canSound(meat)) && Live)
                { _sounds++; SendEvent(ThrowOp.Sound, kv.Key, kv.Value.Region, meat.transform.position, meat.transform.rotation); }
                return;
            }
        }

        // ======================================================================== frame
        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            int region = _world.LocalRegion;
            if (region != _region || !Live)
            {
                if (_copies.Count > 0) ClearCopies(region != _region ? "region changed" : "session not live");
                if (region != _region) { _own.Clear(); _filter.Clear(); }
                _region = region;
                if (!Live) { _own.Clear(); return; }
            }
            OwnerFrame(now, region);
            ObserverFrame(now);
        }

        void OwnerFrame(double now, int region)
        {
            if (_own.Count == 0) return;
            _done.Clear();
            foreach (var kv in _own.All)
            {
                var o = kv.Value;
                if (o.Shared) { _done.Add(kv.Key); continue; }
                if (o.Meat == null)                                                       // the original object is gone (a dog ate it here)
                { SendEvent(ThrowOp.Gone, o.Id, o.Region, Vector3.zero, Quaternion.identity); _gone++; _done.Add(kv.Key); continue; }
                if (o.Rested) { TryRegister(o, now); continue; }
                double dt = now - (o.Last > 0 ? o.Last : o.Born); o.Last = now;
                var t = o.Meat.transform;
                float speed = o.Rb != null ? o.Rb.velocity.magnitude : 0f;
                o.SlowFor = speed < ThrowRules.RestSpeed ? o.SlowFor + dt : 0;
                bool rest = o.Rb == null || ThrowRules.AtRest(now - o.Born, o.Rb.IsSleeping(), speed, o.SlowFor);
                var vp = new Vec3(t.position.x, t.position.y, t.position.z); var q = t.rotation;
                if (!rest && !o.Policy.ShouldSend(now, vp, new Quat(q.x, q.y, q.z, q.w), VehicleStateFlags.None, region)) continue;
                SendMotion(o, vp, q, rest);
                if (rest) { o.Rested = true; o.RestAt = now; _log.Info("THROW dog meat #" + o.Id + " at rest " + V3(t.position) + " after " + (now - o.Born).ToString("0.0") + " s (final pose sent)"); }
            }
            foreach (var id in _done) { Own x; _own.Remove(id, out x); }
        }

        // W9.3.3: the resting ORIGINAL projectile becomes one shared world item (WorldItemSync ItemOp.Place); until then (and if the
        // registration is impossible) it keeps the W9.3.2 behaviour: local object + the other PC's kinematic copy.
        public const double RegisterGiveUp = 20.0;
        void TryRegister(Own o, double now)
        {
            if (o.RegPending || now < o.NextReg || now - o.RestAt > RegisterGiveUp) return;
            var wis = WorldItemSync.Instance; if (wis == null) return;
            string why; bool retry;
            if (wis.RegisterThrown(o.Meat, out why, out retry)) { if (_node.Role != Role.Host) o.RegPending = true; return; }   // host: OnRegistered already ran
            if (retry) { o.NextReg = now + 0.5; return; }
            o.NextReg = double.MaxValue;
            _log.Info("THROW dog meat #" + o.Id + " not shared as a world item (" + why + "): it stays the thrower's local object, the other PC keeps its copy");
        }

        static void OnRegistered(Component meat, uint wid)
        {
            var i = _inst; if (i == null || meat == null) return;
            try
            {
                foreach (var kv in i._own.All)
                {
                    if (kv.Value.Meat != meat) continue;
                    var o = kv.Value;
                    i.SendEvent(ThrowOp.Gone, o.Id, o.Region, Vector3.zero, Quaternion.identity);   // the other PC drops its copy: the registry shows the item
                    o.Shared = true; i._registered++;   // removed by OwnerFrame (never while it enumerates)
                    return;
                }
            }
            catch (Exception ex) { i._log.Error("THROW registration hand-over failed", ex); }
        }

        internal static bool IsCopy(GameObject go) { var i = _inst; return i != null && go != null && i._copyGo.Contains(go.GetInstanceID()); }

        void ObserverFrame(double now)
        {
            if (_copies.Count == 0) return;
            _done.Clear();
            foreach (var kv in _copies.All)
            {
                var c = kv.Value;
                if (c.Go == null) { _done.Add(kv.Key); continue; }
                if (c.Buf == null) continue;
                VehiclePose p;
                if (c.Buf.Sample(now, out p)) { c.Go.transform.SetPositionAndRotation(new Vector3(p.Pos.X, p.Pos.Y, p.Pos.Z), new Quaternion(p.Rot.X, p.Rot.Y, p.Rot.Z, p.Rot.W)); _applied++; }
                if (c.Buf.Drained(now) && (c.Final || now - c.LastMotion > 3.0)) c.Buf = null;   // rest pose reached / stream lost: keep the last pose
            }
            foreach (var id in _done) { Copy x; if (_copies.Remove(id, out x)) Forget(x); }
        }

        // ======================================================================== observer
        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (!_ok) return;
            if (type == (byte)MsgType.ThrowEvent)
            {
                _recv++;
                ThrowEvent e;
                if (!ThrowEvent.TryRead(r, out e)) { _malformed++; return; }
                OnEvent(e);
            }
        }

        // ItemMotion kind Projectile, handed on by WorldItemSync (it owns the MsgType 21 dispatch)
        internal static void OnMotion(ItemMotion m) { var i = _inst; if (i != null) { try { i.Motion(m); } catch (Exception ex) { i._log.Error("THROW motion failed", ex); } } }

        void Motion(ItemMotion m)
        {
            if (_filter.Check(m, _world.LocalRegion) != MotionVerdict.Follow) { _refused++; return; }
            Copy c;
            if (!_copies.TryGet(m.Id, out c) || c.Go == null) { _refused++; return; }          // spawn event not here (yet) / other region
            if (c.Buf == null) c.Buf = new VehiclePoseBuffer();
            c.Buf.Add(m.TimeMs, m.Pos, m.RotQ, Now);
            c.LastMotion = Now; if (m.Final) c.Final = true;
        }

        void OnEvent(ThrowEvent e)
        {
            Copy c;
            switch (e.Op)
            {
                case ThrowOp.Spawn:
                    if (!ThrowRules.Show(_world.LocalRegion, e.Region)) { _refused++; return; }
                    if (_copies.TryGet(e.Id, out c)) return;
                    var ps = Ps(); var prefab = ps != null ? _meatPrefab(ps) : null;
                    if (prefab == null) { _log.Warn("THROW dog meat #" + e.Id + " of the other player not shown: no local PlayerScript.meat_prefab"); return; }
                    var pos = new Vector3(e.Pos.X, e.Pos.Y, e.Pos.Z); var rot = new Quaternion(e.Rot.Fx, e.Rot.Fy, e.Rot.Fz, e.Rot.Fw);
                    var go = UnityEngine.Object.Instantiate(prefab, pos, rot);
                    _copyGo.Add(go.GetInstanceID());
                    var rb = go.GetComponent<Rigidbody>(); if (rb != null) { rb.isKinematic = true; rb.useGravity = false; }
                    var meat = go.GetComponent(_makeSound.DeclaringType);
                    if (meat != null) _setEnabledSensor(meat, true);                         // Dog_Meat.Update never arms the range sensor
                    c = new Copy { Go = go, Meat = meat, LastMotion = Now };
                    var evicted = _copies.Add(e.Id, c); if (evicted != null) Forget(evicted);
                    _filter.Forget(MotionKind.Projectile, e.Id);
                    var tp = _throwPos(ps); var src = tp != null ? tp.GetComponent<AudioSource>() : null;   // the original throw clip
                    if (src != null && src.clip != null) AudioSource.PlayClipAtPoint(src.clip, pos, src.volume);
                    _spawned++;
                    _log.Info("THROW dog meat #" + e.Id + " of the other player shown at " + V3(pos) + " (kinematic copy of the original prefab)");
                    return;
                case ThrowOp.Sound:
                    if (_copies.TryGet(e.Id, out c) && c.Meat != null && _canSound(c.Meat))
                        ((MonoBehaviour)c.Meat).StartCoroutine((IEnumerator)_makeSound.Invoke(c.Meat, null));   // original MakeSound (hit_clip, pitch 0.9..1.1)
                    return;
                case ThrowOp.Gone:
                    if (_copies.Remove(e.Id, out c)) { Forget(c); _log.Info("THROW dog meat #" + e.Id + " of the other player removed (eaten on the thrower's PC, or now a shared world item)"); }
                    _filter.Forget(MotionKind.Projectile, e.Id);
                    return;
            }
        }

        void Forget(Copy c)
        {
            if (c.Go != null) { _copyGo.Remove(c.Go.GetInstanceID()); UnityEngine.Object.Destroy(c.Go); }
        }

        void ClearCopies(string why)
        {
            int n = _copies.Count;
            foreach (var kv in _copies.All) Forget(kv.Value);
            _copies.Clear(); _copyGo.Clear();
            if (n > 0) _log.Info("THROW " + n + " copies of the other player's thrown meat removed (" + why + ")");
        }

        // ======================================================================== wire
        void SendEvent(ThrowOp op, uint id, int region, Vector3 p, Quaternion q)
        {
            var e = new ThrowEvent { Op = op, Kind = ThrowKind.DogMeat, Region = region, Id = id, Pos = new Vec3(p.x, p.y, p.z), Rot = Quat16.From(q.x, q.y, q.z, q.w) };
            _w.Reset(); e.Write(_w);
            _node.Send(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
            _sent++; _sentBytes += _w.Length;
        }

        void SendMotion(Own o, Vec3 p, Quaternion q, bool final)
        {
            var m = new ItemMotion { Kind = MotionKind.Projectile, Region = o.Region, Id = o.Id, Seq = ++_seq, TimeMs = (uint)(Now * 1000.0), Pos = p, Rot = Quat16.From(q.x, q.y, q.z, q.w), Final = final };
            _w.Reset(); m.Write(_w);
            // reliable for the final rest pose, unreliable for the flight samples
            _node.Send(_w, final ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable, final ? SessionNode.ChannelReliable : SessionNode.ChannelState);
            _sent++; _sentBytes += _w.Length;
        }

        static string V3(Vector3 v) { return "(" + v.x.ToString("0.0") + ", " + v.y.ToString("0.0") + ", " + v.z.ToString("0.0") + ")"; }

        public string Stats
        {
            get
            {
                return "THROW_STATS thrown " + _thrown + " shared " + _registered + " own " + _own.Count + " shown " + _spawned + " copies " + _copies.Count + " sounds " + _sounds + " gone " + _gone
                    + " sent " + _sent + " (" + _sentBytes + " B) recv " + _recv + " applied " + _applied + " refused " + _refused + " malformed " + _malformed;
            }
        }
    }
}
