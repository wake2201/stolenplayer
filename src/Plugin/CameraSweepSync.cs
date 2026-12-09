// W9.3.2 security-camera sweep, Unity side (codec / rules: src/Shared/CameraSweep.cs). The region's simulation owner
// (WOBJ region record owner, else the host) polls the ORIGINAL SecurityCamera fields of every census-identified camera of its
// region 10x/s and sends one batch (MsgType 23, unreliable, 10 + 15 B per camera) when a camera changed direction (rot1 /
// rotatingTowards flipped) and every 2 s as a heartbeat. The other PC writes the original fields (RotateObj.localRotation,
// rot1, rotatingTowards, addTime) of the same census camera; its original Update continues the sweep between batches.
// Never touched: isDisabled / reenable / disabledPerma (WOBJ shares the original permanent DisableCamera; a temporary
// disable stays per PC) - a camera disabled on either side is skipped, so an outdated batch cannot resume it.
// Limitations: cameras the census cannot identify unambiguously (id namespace != region) keep their local sweep; detection
// (SecurityCamera.Update spotted / sendSignal) stays per PC against the local player.
// Cost: owner 10 Hz poll = 3 field reads per camera; traffic ~ (10 + 15 n) B per direction change / 2 s; observer field
// writes per batch only.
using System;
using System.Collections.Generic;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class CameraSweepSync : IDisposable
    {
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        Func<object, Transform> _rotObj; Func<object, bool> _rot1, _towards, _disabled, _rotates; Func<object, float> _addTime;
        Action<object, bool> _setRot1, _setTowards; Action<object, float> _setAddTime;
        sealed class Cam { public uint Hash; public Component C; public bool Rot1, Towards, Seen; }
        readonly List<Cam> _cams = new List<Cam>();
        readonly Dictionary<uint, Cam> _byHash = new Dictionary<uint, Cam>();
        readonly List<CameraState> _batch = new List<CameraState>(16), _rx = new List<CameraState>(16);
        readonly CameraSweepFilter _filter = new CameraSweepFilter();
        readonly NetDataWriter _w = new NetDataWriter();
        int _region = Regions.None; uint _seq; double _nextPoll, _nextBeat, _nextRebuild; bool _ok, _owner, _ownerKnown;
        long _sent, _sentBytes, _recv, _applied, _skippedDisabled, _unknown, _malformed, _changes;

        public bool Ready { get { return _ok; } }
        static double Now { get { return Time.realtimeSinceStartup; } }
        bool Live { get { return _node.IsConnected && _world.Synced; } }

        public CameraSweepSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host;
            var t = AccessTools.TypeByName("SecurityCamera");
            if (t == null) { _log.Warn("CAMSWEEP SecurityCamera not found: camera sweeps stay per PC"); return; }
            _rotObj = Fast.Getter<Transform>(t, "RotateObj"); _rot1 = Fast.Getter<bool>(t, "rot1"); _towards = Fast.Getter<bool>(t, "rotatingTowards");
            _disabled = Fast.Getter<bool>(t, "isDisabled"); _rotates = Fast.Getter<bool>(t, "actually_rotate"); _addTime = Fast.Getter<float>(t, "addTime");
            _setRot1 = Fast.Setter<bool>(t, "rot1"); _setTowards = Fast.Setter<bool>(t, "rotatingTowards"); _setAddTime = Fast.Setter<float>(t, "addTime");
            if (_rotObj == null || _rot1 == null || _towards == null || _disabled == null || _rotates == null || _addTime == null || _setRot1 == null || _setTowards == null || _setAddTime == null)
            { _log.Warn("CAMSWEEP original SecurityCamera fields not found: camera sweeps stay per PC"); return; }
            _node.MessageReceived += OnMessage;
            _ok = true;
            _log.Info("CAMSWEEP security-camera sweeps shared (region simulation owner sends the original rot1 / rotatingTowards / addTime / local rotation; disables untouched)");
        }

        public void Dispose()
        {
            if (_ok) _node.MessageReceived -= OnMessage;
            _ok = false; _cams.Clear(); _byHash.Clear();
        }

        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            int region = _world.LocalRegion;
            if (region != _region) { _region = region; _cams.Clear(); _byHash.Clear(); _filter.Reset(); _nextRebuild = now + 1.0; _ownerKnown = false; }
            if (region == Regions.None || !Live) return;
            if (_cams.Count > 0 && _cams[0].C == null && now >= _nextRebuild) { _cams.Clear(); _byHash.Clear(); }   // scene reloaded in the same region
            if (_cams.Count == 0 && now >= _nextRebuild) Rebuild(now);
            if (now < _nextPoll) return;
            _nextPoll = now + CameraRules.PollSeconds;
            byte owner = 0; var wobj = WorldObjectSync.Instance;
            bool known = wobj != null && wobj.TryRegionOwner(region, out owner);
            bool isOwner = CameraRules.IsOwner(_host, known, owner, _world.LocalSlot);
            if (isOwner != _owner || known != _ownerKnown)
            {
                _owner = isOwner; _ownerKnown = known;
                if (_cams.Count > 0) _log.Info("CAMSWEEP " + Regions.Name(region) + ": " + (isOwner ? "this PC supplies" : "this PC follows") + " the sweep of " + _cams.Count + " cameras" + (known ? " (region owner P" + owner + ")" : " (no region record: host)"));
                foreach (var c in _cams) c.Seen = false;
            }
            if (_owner) OwnerPoll(now, region);
        }

        void Rebuild(double now)
        {
            _nextRebuild = now + CameraRules.RebuildSeconds;
            var census = WorldCensus.Instance; if (census == null) return;
            var all = census.Objects(_region); if (all == null) return;
            foreach (var o in all)
            {
                if (o.Kind != ObjectKind.SecurityCamera || o.Comp == null || o.Id.Namespace != _region || _byHash.ContainsKey(o.Id.Hash)) continue;
                var c = new Cam { Hash = o.Id.Hash, C = o.Comp };
                _cams.Add(c); _byHash[c.Hash] = c;
                if (_cams.Count >= CameraSweepCodec.MaxEntries) break;
            }
            if (_cams.Count > 0) _log.Info("CAMSWEEP " + Regions.Name(_region) + ": " + _cams.Count + " census cameras");
        }

        void OwnerPoll(double now, int region)
        {
            if (_cams.Count == 0) return;
            bool changed = false;
            foreach (var c in _cams)
            {
                if (c.C == null) continue;
                bool r1 = _rot1(c.C), tw = _towards(c.C);
                if (!c.Seen || CameraRules.Changed(c.Rot1, c.Towards, r1, tw)) { changed = true; if (c.Seen) _changes++; }
                c.Rot1 = r1; c.Towards = tw; c.Seen = true;
            }
            if (!changed && now < _nextBeat) return;
            _nextBeat = now + CameraRules.HeartbeatSeconds;
            _batch.Clear();
            foreach (var c in _cams)
            {
                if (c.C == null) continue;
                var ro = _rotObj(c.C); if (ro == null || !_rotates(c.C)) continue;
                var q = ro.localRotation;
                _batch.Add(new CameraState { Hash = c.Hash, Rot = Quat16.From(q.x, q.y, q.z, q.w), Rot1 = c.Rot1, Towards = c.Towards, Disabled = _disabled(c.C), AddTime = _addTime(c.C) });
            }
            if (_batch.Count == 0) return;
            _w.Reset(); CameraSweepCodec.Write(_w, region, ++_seq, _batch);
            _node.Send(_w, DeliveryMethod.Unreliable, SessionNode.ChannelState);
            _sent++; _sentBytes += _w.Length;
        }

        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (type != (byte)MsgType.CameraSweep || !_ok) return;
            _recv++;
            int region; uint seq;
            if (!CameraSweepCodec.TryRead(r, out region, out seq, _rx)) { _malformed++; return; }
            if (!_filter.Accept(_world.LocalRegion, region, seq) || _owner) return;
            if (_cams.Count == 0 && Now >= _nextRebuild) Rebuild(Now);
            foreach (var e in _rx)
            {
                Cam c;
                if (!_byHash.TryGetValue(e.Hash, out c) || c.C == null) { _unknown++; continue; }
                var ro = _rotObj(c.C);
                if (ro == null || !CameraRules.Apply(false, _disabled(c.C), _rotates(c.C), e.Disabled)) { _skippedDisabled++; continue; }
                ro.localRotation = new Quaternion(e.Rot.Fx, e.Rot.Fy, e.Rot.Fz, e.Rot.Fw);
                _setRot1(c.C, e.Rot1); _setTowards(c.C, e.Towards); _setAddTime(c.C, e.AddTime);
                _applied++;
            }
        }

        public string Stats
        {
            get
            {
                return "CAMSWEEP_STATS cameras " + _cams.Count + " owner " + _owner + " changes " + _changes + " sent " + _sent + " (" + _sentBytes + " B) recv " + _recv
                    + " applied " + _applied + " skipped(disabled/static) " + _skippedDisabled + " unknown " + _unknown + " stale " + _filter.Stale + " malformed " + _malformed;
            }
        }
    }
}
