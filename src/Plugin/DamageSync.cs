// W9.3 (WP5 / WP6) vehicle damage = the ORIGINAL ImpactDeformable state (rules + codecs: src/Shared/VehicleState.cs; evidence:
// internal W9.3 plan §0.2). Supersedes the W9 EVP impact replay: EVP.VehicleDamage exists on no car, its
// ProcessImpact never ran.
//   Original: ImpactDeformable (car root, Car04 / Car05 body mesh) deforms its cumulative deformedVertices on the PC that runs
//     the engine (work = true only between RunCar and ExitCar), applies them via ImmediateApplyChanges; colliders never deform
//     (DeformMeshCollider false); nothing repairs a car in place (Repair has no caller in any scene); a car object recreated by
//     a MainScene load (travel / campaign load) is clean; nothing is persisted.
//   Holder (the PC simulating the car): ImmediateApplyChanges postfix marks the car; <= 4 Hz the per-vertex offsets
//     (deformedVertices - meshCache.Vertices, mm) are diffed against the authoritative state and the changed vertices sent
//     (host: book + Delta to the client; client: Delta to the host).
//   Host: one DeformBook (memory only). Deltas only from the committed holder for the current generation + region. A new
//     generation (clean) starts only when the car's committed region changes = the original MainScene recreation of a
//     travelling car (genuine reset); a local object recreation (observer / holder scene load, reconnect) never resets - the
//     fresh object reconstructs the current state (Full). Stale / foreign deltas are refused and the sender gets the Full state.
//   Observer: ProcessCollision is skipped on a car it does not simulate (no independent observer damage); received state is
//     written into the original deformedVertices and uploaded by the original ImmediateApplyChanges (once per frame).
//   Economy: untouched - the only crash cost stays CarController.OnCollisionEnter on the driver's PC (is_sitting_inside).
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
    internal sealed class DamageSync : IDisposable
    {
        static DamageSync _inst; static bool _applying;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly VehicleSync _veh; readonly bool _host;
        Harmony _h; Type _idT;
        FieldInfo _fVerts, _fCache, _fCacheVerts, _fMesh; MethodInfo _mApply;
        readonly DeformBook _book = new DeformBook();       // host
        readonly DeformMirror _mirror = new DeformMirror(); // client
        readonly NetDataWriter _w = new NetDataWriter();

        sealed class CarDef
        {
            public ushort Id; public Component Car, Def; public Vector3[] Orig; public int N;
            public bool Dirty, Upload, Clean; public double NextSend, NextRequest;
            public short[] Cur;
            public ushort ShownGen; public int ShownRegion = Regions.None; public bool Shown;
        }
        readonly Dictionary<ushort, CarDef> _cars = new Dictionary<ushort, CarDef>();
        readonly Dictionary<Component, CarDef> _byDef = new Dictionary<Component, CarDef>();
        readonly Dictionary<ushort, double> _nextResync = new Dictionary<ushort, double>();
        UnityEngine.Object _scene; double _nextPoll, _nextStats;
        long _deltasSent, _entriesSent, _deltasRecv, _fullsSent, _fullsRecv, _requests, _applied, _uploads, _refused, _stale, _resets, _blocked, _bytes, _lastStatSum = -1;
        long _diffTicks, _cleanSkips; int _diffs;

        internal static bool Active { get { return _inst != null; } }
        public bool Ready { get { return _h != null; } }
        static double Now { get { return Time.realtimeSinceStartup; } }

        // W9.3.1 diagnostic switch (BepInEx [Diagnostics] VehicleDamageSync, default true): false = damage stays local per PC.
        internal static bool Enabled = true;

        public DamageSync(SessionNode node, InstanceLog log, WorldSync world, VehicleSync veh)
        {
            _node = node; _log = log; _world = world; _veh = veh; _host = node.Role == Role.Host;
            if (_host && world.Host != null) world.Host.StolenReset = NoteStolenReset;
            if (!Enabled) { _log.Warn("VDAMAGE disabled by config [Diagnostics] VehicleDamageSync = false: vehicle damage stays local per PC (diagnostic isolation)"); return; }
            try
            {
                _idT = AccessTools.TypeByName("ImpactDeformable");
                var mc = AccessTools.TypeByName("MeshCache");
                if (_idT == null || mc == null || _veh == null) { _log.Warn("VDAMAGE ImpactDeformable / MeshCache not found: vehicle damage stays local"); return; }
                _fVerts = AccessTools.Field(_idT, "deformedVertices"); _fCache = AccessTools.Field(_idT, "meshCache"); _fCacheVerts = AccessTools.Field(mc, "Vertices"); _fMesh = AccessTools.Field(_idT, "deformedMesh");
                _mApply = AccessTools.Method(_idT, "ImmediateApplyChanges", Type.EmptyTypes);
                var coll = AccessTools.Method(_idT, "ProcessCollision", new[] { typeof(Collision) });
                if (_fVerts == null || _fCache == null || _fCacheVerts == null || _mApply == null || coll == null
                    || _fVerts.FieldType != typeof(Vector3[]) || _fCacheVerts.FieldType != typeof(Vector3[]))
                { _log.Warn("VDAMAGE ImpactDeformable layout changed: vehicle damage stays local"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.vdamage");
                _h.Patch(coll, prefix: new HarmonyMethod(AccessTools.Method(typeof(DamageSync), "CollisionPrefix")));
                _h.Patch(_mApply, postfix: new HarmonyMethod(AccessTools.Method(typeof(DamageSync), "AppliedPostfix")));
                _node.MessageReceived += OnMessage;
                _node.RemoteConnected += OnConnected;
                _node.RemoteDisconnected += OnDisconnected;
                _inst = this;
                _log.Info("VDAMAGE vehicle damage shared as the original ImpactDeformable state (sparse vertex offsets, host book, generation = genuine travel reset, not persistent like the original)");
            }
            catch (Exception ex) { _log.Error("VDAMAGE init failed (damage stays local)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        // ---------------------------------------------------------------- hooks
        // An observer's car is simulated elsewhere: its own contacts must not deform it (the holder's state arrives instead).
        static bool CollisionPrefix(Component __instance)
        {
            var i = _inst; if (i == null || __instance == null) return true;
            CarDef cd; if (!i._byDef.TryGetValue(__instance, out cd)) return true;
            bool sim; if (i.Simulated(cd.Id, out sim) && !sim) { i._blocked++; return false; }
            return true;
        }

        static void AppliedPostfix(Component __instance)
        {
            var i = _inst; if (i == null || _applying || __instance == null) return;
            CarDef cd; if (i._byDef.TryGetValue(__instance, out cd)) { cd.Dirty = true; cd.Clean = false; }
        }

        bool Simulated(ushort id, out bool simulated)
        {
            simulated = false;
            for (int k = 0; k < _veh.CarCount; k++) { ushort cid; Component car; if (_veh.CarAt(k, out cid, out car, out simulated) && cid == id) return true; }
            return false;
        }

        // ---------------------------------------------------------------- frame
        public void Update()
        {
            if (_h == null) return;
            var gm = _world.GameManagerObject;
            if (!ReferenceEquals(gm, _scene)) { _scene = gm; _cars.Clear(); _byDef.Clear(); }   // new scene = new car objects (clean meshes)
            double now = Now;
            foreach (var cd in _cars.Values) if (cd.Upload) Upload(cd);
            if (gm == null || now < _nextPoll) return;
            _nextPoll = now + 0.25;
            if (now >= _nextStats) { _nextStats = now + 60; long sum = _deltasSent + _deltasRecv + _fullsSent + _fullsRecv + _refused + _stale + _resets + _blocked; if (sum != _lastStatSum) { _lastStatSum = sum; _log.Info(Stats); } }
            if (_host) HostGenerations();
            int region = _world.LocalRegion;
            for (int k = 0; k < _veh.CarCount; k++)
            {
                ushort id; Component car; bool simulated;
                if (!_veh.CarAt(k, out id, out car, out simulated)) continue;
                var cd = Bind(id, car, region, now);
                if (cd == null) continue;
                if (simulated && cd.Dirty && now >= cd.NextSend) HolderSend(cd, region, now);
            }
        }

        // W9.3.1: bind only an ImpactDeformable the ORIGINAL Awake already initialised (Awake -> UpdateMeshFilter: deformedMesh =
        // MeshFilter.mesh instance, meshCache, deformedVertices). The mod never runs UpdateMeshFilter itself (0.36.0 did: an early
        // call on an object whose Awake had not run instantiated its mesh outside the original order). Not initialised yet ->
        // not cached, retried at the next 4 Hz poll; a destroyed object -> binding dropped.
        CarDef Bind(ushort id, Component car, int region, double now)
        {
            CarDef cd;
            if (_cars.TryGetValue(id, out cd) && ReferenceEquals(cd.Car, car))
            {
                if (cd.Def != null && !Alive(cd.Def)) { Drop(cd); return null; }
                if (cd.Def != null && !cd.Shown) Reconstruct(cd, region, now);
                return cd.Def != null ? cd : null;
            }
            if (cd != null) Drop(cd);
            cd = new CarDef { Id = id, Car = car };
            Component def = null; string why = null;
            try
            {
                def = car.GetComponent(_idT) ?? car.GetComponentInChildren(_idT, true);
                if (def == null) why = "MISSING (no damage on this car)";
                else if (!Initialised(def)) { def = null; why = "not initialised by its original Awake yet"; }
                else
                {
                    var cache = _fCache.GetValue(def);
                    var orig = cache != null ? _fCacheVerts.GetValue(cache) as Vector3[] : null;
                    var dv = _fVerts.GetValue(def) as Vector3[];
                    if (orig != null && dv != null && orig.Length == dv.Length && orig.Length <= DeformMsg.MaxVertices)
                    { cd.Def = def; cd.Orig = orig; cd.N = orig.Length; cd.Cur = new short[cd.N * 3]; cd.Clean = true; _byDef[def] = cd; }
                    else why = "vertex arrays inconsistent (" + (orig != null ? orig.Length : -1) + " / " + (dv != null ? dv.Length : -1) + ")";
                }
            }
            catch (Exception ex) { why = "bind failed: " + ex.Message; }
            if (cd.Def == null && def == null && why != null && why.StartsWith("not initialised", StringComparison.Ordinal))
            {
                if (_waitLogged.Add(id)) _log.Info("VDAMAGE car " + id + " ImpactDeformable " + why + ": retried (nothing written)");
                return null;   // not cached: the original Awake runs when the object activates
            }
            _cars[id] = cd; _waitLogged.Remove(id);
            _log.Info("VDAMAGE car " + id + " bound: ImpactDeformable " + (cd.Def == null ? why : cd.N + " vertices (original Awake initialised it)"));
            if (cd.Def == null) return null;
            LoadGate.Once(LifecycleMarkers.DamageReady, "car " + id + " ImpactDeformable " + cd.N + " vertices bound (state applied only in the gameplay world)");
            Reconstruct(cd, region, now);
            return cd;
        }

        readonly HashSet<ushort> _waitLogged = new HashSet<ushort>();

        bool Initialised(Component def)
        {
            if (!Alive(def)) return false;
            var b = def as Behaviour; if (b != null && !b.isActiveAndEnabled) return false;
            if (_fMesh != null && !(_fMesh.GetValue(def) is Mesh)) return false;
            return _fCache.GetValue(def) != null && _fVerts.GetValue(def) is Vector3[];
        }

        static bool Alive(object o) { var u = o as UnityEngine.Object; return u != null && u; }

        void Drop(CarDef cd)
        {
            if (cd.Def != null) _byDef.Remove(cd.Def);
            cd.Def = null; cd.Upload = false;
            _cars.Remove(cd.Id);
        }

        DeformState StateOf(ushort id) { DeformState s; if (_host ? _book.TryGet(id, out s) : _mirror.TryGet(id, out s)) return s; return null; }

        // A fresh local object (scene load, reconnect, region entry) shows the authoritative state of the current generation
        // if that state belongs to THIS region (Example A); a travelling car's new region has a new, clean generation (Example B).
        void Reconstruct(CarDef cd, int region, double now)
        {
            if (!LoadGate.Ready) return;   // W9.3.1: mesh state only in the gameplay world (retried by the next poll: Shown stays false)
            var s = StateOf(cd.Id);
            if (s == null || s.Gen == 0)
            {
                if (!_host && _node.IsConnected && now >= cd.NextRequest) { cd.NextRequest = now + 2; SendRequest(cd.Id); }
                return;
            }
            if (s.Region != region) return;   // state of another region (car travelled): this object is the clean new generation
            if (s.VertexCount != 0 && s.VertexCount != cd.N) { _refused++; if (_refused <= 5) _log.Warn("VDAMAGE car " + cd.Id + " state for " + s.VertexCount + " vertices, local mesh " + cd.N + ": not applied"); cd.Shown = true; return; }
            ApplyFull(cd, s);
        }

        void ApplyFull(CarDef cd, DeformState s)
        {
            if (!LoadGate.Ready) return;
            if (!Alive(cd.Def)) { Drop(cd); return; }
            // W9.3.1: an empty state on a mesh that nothing deformed is already shown - no write, no upload (no mesh / collider
            // rebuild just to confirm a clean car).
            if (DeformApplyRules.SkipUpload(s.Offsets.Count, cd.Clean))
            { cd.Shown = true; cd.ShownGen = s.Gen; cd.ShownRegion = s.Region; _cleanSkips++; return; }
            var dv = _fVerts.GetValue(cd.Def) as Vector3[];
            if (dv == null || dv.Length != cd.N) return;
            Array.Copy(cd.Orig, dv, cd.N);
            foreach (var e in s.Offsets.Values) if (e.Index < cd.N) dv[e.Index] = cd.Orig[e.Index] + Off(e);
            cd.Upload = true; cd.Shown = true; cd.ShownGen = s.Gen; cd.ShownRegion = s.Region; cd.Clean = s.Offsets.Count == 0;
            _applied++;
            if (_applied <= 10 || _applied % 50 == 0) _log.Info("VDAMAGE car " + cd.Id + " shows generation " + s.Gen + " (" + s.Offsets.Count + " deformed vertices, rev " + s.Rev + ")");
        }

        void ApplyEntries(CarDef cd, List<DeformEntry> entries)
        {
            if (!LoadGate.Ready) { cd.Shown = false; return; }   // the mirror keeps the entries; the next poll in the world reconstructs the full state
            if (!Alive(cd.Def)) { Drop(cd); return; }
            var dv = _fVerts.GetValue(cd.Def) as Vector3[];
            if (dv == null || dv.Length != cd.N) return;
            foreach (var e in entries) if (e.Index < cd.N) dv[e.Index] = cd.Orig[e.Index] + Off(e);
            cd.Upload = true; cd.Clean = false;
        }

        static Vector3 Off(DeformEntry e) { return new Vector3(e.X / DeformEntry.Scale, e.Y / DeformEntry.Scale, e.Z / DeformEntry.Scale); }

        // The original upload (mesh.vertices, bounds, normals, OnDeform) once per frame, never re-reported as a holder change.
        void Upload(CarDef cd)
        {
            cd.Upload = false;
            if (cd.Def == null) return;
            if (!Alive(cd.Def)) { cd.Upload = false; return; }   // Bind drops it at the next poll (no change of _cars while it is enumerated)
            _applying = true;
            try { _mApply.Invoke(cd.Def, null); _uploads++; }
            catch (Exception ex) { _log.Warn("VDAMAGE upload failed: " + ex.Message); }
            finally { _applying = false; }
        }

        // ---------------------------------------------------------------- holder
        void HolderSend(CarDef cd, int region, double now)
        {
            var s = StateOf(cd.Id);
            if (s == null || s.Gen == 0 || s.Region != region) { if (!_host && now >= cd.NextRequest) { cd.NextRequest = now + 2; SendRequest(cd.Id); } return; }   // keep Dirty until the generation is known
            cd.Dirty = false; cd.NextSend = now + 0.25;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var dv = _fVerts.GetValue(cd.Def) as Vector3[];
            if (dv == null || dv.Length != cd.N) return;
            var cur = cd.Cur; var o = cd.Orig;
            for (int i = 0; i < cd.N; i++)
            {
                var d = dv[i] - o[i];
                cur[i * 3] = DeformEntry.Q(d.x); cur[i * 3 + 1] = DeformEntry.Q(d.y); cur[i * 3 + 2] = DeformEntry.Q(d.z);
            }
            var changes = DeformDiff.Changes(cur, cd.N, s.Offsets);
            _diffTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0; _diffs++;
            if (changes.Count == 0) return;
            if (_host)
            {
                for (int start = 0; start < changes.Count; start += DeformMsg.MaxEntries)
                {
                    int n = Math.Min(DeformMsg.MaxEntries, changes.Count - start);
                    var part = changes.GetRange(start, n);
                    var m = new DeformMsg { Kind = DeformKind.Delta, Car = cd.Id, Gen = s.Gen, Region = s.Region, VertexCount = cd.N, Part = 0, Parts = 1, Entries = part };
                    var v = _book.ApplyDelta(1, _veh.HolderOf(cd.Id), m);
                    if (v != DeformVerdict.Accepted) { _refused++; if (_refused <= 5) _log.Info("VDAMAGE own change of car " + cd.Id + " not committed: " + v); return; }
                    m.Rev = s.Rev;
                    Send(m, part, 0, n);
                }
            }
            else
            {
                _mirror.OnOwn(cd.Id, s.Gen, s.Region, cd.N, changes);   // a local reload reconstructs it; a host refusal answers with a Full
                for (int start = 0; start < changes.Count; start += DeformMsg.MaxEntries)
                {
                    int n = Math.Min(DeformMsg.MaxEntries, changes.Count - start);
                    Send(new DeformMsg { Kind = DeformKind.Delta, Car = cd.Id, Gen = s.Gen, Region = s.Region, VertexCount = cd.N, Rev = s.Rev, Part = 0, Parts = 1 }, changes, start, n);
                }
            }
            _deltasSent++; _entriesSent += changes.Count;
            if (_deltasSent <= 5 || _deltasSent % 20 == 0)
                _log.Info("VDAMAGE " + (_host ? "Player 1" : "Player 2") + " holder deformation on car " + cd.Id + ": " + changes.Count + " vertices changed (generation " + s.Gen + ", " + s.Offsets.Count + " deformed) -> " + (_host ? "committed + sent" : "sent to the host"));
        }

        // ---------------------------------------------------------------- host
        internal void NoteStolenReset(ushort car) { DeformState s; if (_book.TryGet(car, out s)) s.Region = Regions.None; }   // 0.1.8: the region scene recreates it -> next HostGenerations starts a clean generation
        void HostGenerations()
        {
            foreach (var kv in _veh.FleetAll)
            {
                if (kv.Value.Reserved) continue;   // travel in progress: the reset belongs to the commit
                DeformState before; bool had = _book.TryGet(kv.Key, out before); int oldRegion = had ? before.Region : Regions.None;
                if (!_book.NoteRegion(kv.Key, kv.Value.Region)) continue;
                DeformState s; _book.TryGet(kv.Key, out s);
                if (had) { _resets++; _log.Info("VDAMAGE car " + kv.Key + " travelled " + Regions.Name(oldRegion) + " -> " + Regions.Name(s.Region) + ": genuine original reset (MainScene recreation) -> clean generation " + s.Gen); }
                SendFull(kv.Key, s);
                CarDef cd; if (had && _cars.TryGetValue(kv.Key, out cd) && cd.Def != null && s.Region == _world.LocalRegion) ApplyFull(cd, s);
            }
        }

        void HostDelta(DeformMsg m)
        {
            var v = _book.ApplyDelta(_world.RemoteSlot, _veh.HolderOf(m.Car), m);
            if (v != DeformVerdict.Accepted)
            {
                if (v == DeformVerdict.StaleGeneration || v == DeformVerdict.WrongRegion) _stale++; else _refused++;
                if (_stale + _refused <= 10) _log.Info("VDAMAGE Player 2 deformation of car " + m.Car + " refused: " + v + " (generation " + m.Gen + ")");
                double at; if (!_nextResync.TryGetValue(m.Car, out at) || Now >= at) { _nextResync[m.Car] = Now + 1; DeformState s; if (_book.TryGet(m.Car, out s)) SendFull(m.Car, s); }
                return;
            }
            CarDef cd;
            if (_cars.TryGetValue(m.Car, out cd) && cd.Def != null && cd.Shown && cd.ShownGen == m.Gen) { bool sim; if (Simulated(m.Car, out sim) && !sim) ApplyEntries(cd, m.Entries); }
        }

        void SendFull(ushort car, DeformState s)
        {
            if (!_node.IsConnected || s == null) return;
            var list = s.List();
            int parts = Math.Max(1, (list.Count + DeformMsg.MaxEntries - 1) / DeformMsg.MaxEntries);
            for (int p = 0; p < parts; p++)
            {
                int start = p * DeformMsg.MaxEntries, n = Math.Min(DeformMsg.MaxEntries, list.Count - start);
                Send(new DeformMsg { Kind = DeformKind.Full, Car = car, Gen = s.Gen, Region = s.Region, VertexCount = s.VertexCount, Rev = s.Rev, Part = (ushort)p, Parts = (ushort)parts }, list, start, Math.Max(0, n));
            }
            _fullsSent++;
        }

        void OnConnected(string id)
        {
            if (!_host) return;
            foreach (var kv in _book.All) SendFull(kv.Key, kv.Value);   // Example A: the rejoining PC reconstructs, nothing is reset
        }

        // ---------------------------------------------------------------- client
        void SendRequest(ushort car) { _requests++; Send(new DeformMsg { Kind = DeformKind.Request, Car = car, Region = Regions.None, Part = 0, Parts = 1 }, new List<DeformEntry>(), 0, 0); }

        void ClientHost(DeformMsg m)
        {
            var r = _mirror.OnHost(m);
            if (r == DeformMirror.Result.NeedFull) { double at; if (!_nextResync.TryGetValue(m.Car, out at) || Now >= at) { _nextResync[m.Car] = Now + 1; SendRequest(m.Car); } return; }
            if (r != DeformMirror.Result.Applied && r != DeformMirror.Result.Replaced) return;
            if (!LoadGate.Ready) return;   // W9.3.1: cached in the mirror; the bound car reconstructs it once the world is ready
            CarDef cd; if (!_cars.TryGetValue(m.Car, out cd) || cd.Def == null) return;
            DeformState s; _mirror.TryGet(m.Car, out s);
            if (s.Region != _world.LocalRegion) return;
            if (r == DeformMirror.Result.Replaced)
            {
                if (cd.Shown && cd.ShownGen != s.Gen) { _resets++; _log.Info("VDAMAGE car " + m.Car + " generation " + cd.ShownGen + " -> " + s.Gen + " from the host (genuine reset)"); }
                ApplyFull(cd, s);
                return;
            }
            bool sim; if (cd.Shown && cd.ShownGen == s.Gen && Simulated(m.Car, out sim) && !sim) ApplyEntries(cd, m.Entries);
        }

        // ---------------------------------------------------------------- wire
        void Send(DeformMsg m, List<DeformEntry> src, int start, int count)
        {
            if (!_node.IsConnected) return;
            _w.Reset(); m.Write(_w, src, start, count);
            _node.Send(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
            _bytes += _w.Length;
        }

        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (type != (byte)MsgType.VehicleDeform || _h == null) return;
            DeformMsg m;
            if (!DeformMsg.TryRead(r, out m)) { _refused++; return; }
            if (_host)
            {
                if (m.Kind == DeformKind.Delta) { _deltasRecv++; HostDelta(m); }
                else if (m.Kind == DeformKind.Request) { DeformState s; if (_book.TryGet(m.Car, out s)) SendFull(m.Car, s); }
                else _refused++;   // the host is the only Full source
                return;
            }
            if (m.Kind == DeformKind.Request) { _refused++; return; }
            if (m.Kind == DeformKind.Full) _fullsRecv++; else _deltasRecv++;
            ClientHost(m);
        }

        void OnDisconnected(string reason)
        {
            _nextResync.Clear();
            if (!_host) { _mirror.Clear(); foreach (var cd in _cars.Values) cd.NextRequest = 0; }   // the host's Full follows the next connect
        }

        public string Stats
        {
            get
            {
                return "VDAMAGE_STATS deltas sent " + _deltasSent + " (" + _entriesSent + " vertices) recv " + _deltasRecv + " fulls sent " + _fullsSent + " recv " + _fullsRecv + " requests " + _requests
                    + " applied " + _applied + " uploads " + _uploads + " resets " + _resets + " refused " + _refused + " stale " + _stale + " observerCollisionsSkipped " + _blocked
                    + " cleanSkips " + _cleanSkips + " bytes " + _bytes + " diff avg " + (_diffs > 0 ? (_diffTicks * 1e6 / System.Diagnostics.Stopwatch.Frequency / _diffs).ToString("0") : "0") + " us";
            }
        }

        public void Dispose()
        {
            if (ReferenceEquals(_inst, this)) _inst = null;
            _node.MessageReceived -= OnMessage; _node.RemoteConnected -= OnConnected; _node.RemoteDisconnected -= OnDisconnected;
            _cars.Clear(); _byDef.Clear(); _book.Clear(); _mirror.Clear();
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
