// M2 movement replication. Main-thread only (driven by NetRunner.Update after SessionNode.Tick, which dispatches
// LiteNetLib events on the same thread). Reads the original local player via reflection; never writes to it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TS2MP.Plugin
{
    public sealed class SyncSettings
    {
        public int SendRateHz = 20;
        public int InterpolationDelayMs = 100;
        public float YawOffset = 0f;
        public bool ShowNameTag = true;
        public float FallbackAfterSeconds = 15f;
    }

    internal sealed class PlayerSync : IDisposable
    {
        readonly SessionNode _node;
        readonly InstanceLog _log;
        readonly SyncSettings _cfg;
        readonly byte _localSlot, _remoteSlot;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly NetDataWriter _w = new NetDataWriter();

        // local player (read-only access to original game objects)
        Type _psType, _pmbType;
        Component _ps, _pmb;
        CharacterController _cc;
        FieldInfo _fCC, _fPMB;
        Func<object, Camera> _fCam; Func<object, bool> _fInVehicle, _fHiding, _fGrounded, _fMoving, _fRunning, _fCrouching;   // 0.1.10: read 20 times per second, compiled (no boxing)
        float _walkRef = 2.5f, _runRef = 5f, _crouchRef = 1.5f;
        // W3C/W3D local presentation state (compiled accessors, read at the send rate only)
        Func<object, bool> _torch, _carrying; Func<object, int> _held, _pickItemId, _itemAmount; Func<object, object> _carryItem, _psItems2; Type _pickT;
        Func<object, object> _psGm; Func<object, bool> _inJailCell;   // 0.1.2: GameManager.isInJailCell of this PC's player
        Func<object, float> _makeNoise, _extraNoise; Func<object, bool> _footsteps; Func<object, object> _shoesItem;   // NPCQA2: original noise inputs for the remote NPC context (NPCPAR: + shoes_itemID)
        static int _attacks;                    // W3.1: original attacks of the local player (PlayerScript.Attack postfix)
        Harmony _h;
        Transform _carryT; ushort _carryId;
        RemoteGear _gear;
        float _nextProbe;
        bool _localPresent;

        string _sceneKey = "";
        int _sceneHash;
        bool _sceneInfoDirty = true;

        uint _seq;
        double _nextSend;
        long _sent;

        // remote
        readonly SnapshotBuffer _buffer = new SnapshotBuffer();
        bool _hasLast; uint _lastSeq; int _lastRemoteScene;
        double _lastRecvAt = -100;
        // W9.2 (WP7): last received teammate feet position (any scene) for the jail re-imprisonment rule (JailRules).
        internal static Vec3 RemoteFeet; internal static double RemoteFeetAt = -1;
        MoveFlags _remoteFlags;
        int _remoteSceneHash;
        byte _remoteStars; bool _remoteDown, _remoteChase;   // W9.1 (WP13) teammate's original wanted level / caught state from the snapshot
        string _remoteSceneKey = "?";
        bool _remotePresent;
        RemoteAvatar _avatar;
        RemoteView _view = RemoteView.NotConnected;
        double _visibleConditionsSince = -1;
        int _seatFrame = -10;   // M4.2.2: last Time.frameCount VehicleSync posed the avatar in a driver seat
        long _accepted, _stale, _invalid, _wrongSlot;
        double _nextStats;
        // W6B drone flight: local body latch (feet / yaw before the flight) + the remote drone's own interpolation buffer
        Vec3 _latchedFeet, _lastDronePos; float _latchedYaw; bool _haveLatched, _localDrone;
        readonly SnapshotBuffer _droneBuffer = new SnapshotBuffer { TeleportDistance = 30f };
        RemoteDrone _drone; sbyte _droneRoll; ushort _remoteDroneItem; long _droneSent, _droneRecv;
        // W7: measured original lean (HeadTilt head offset while PlayerScript.leaning) + remote lean presentation
        Type _headTiltT; Component _headTilt; Func<object, bool> _leaning; Func<object, Transform> _headT; Func<object, Vector3> _headNormal; bool _leanWarned;
        float _leanTarget; long _leanChanges; sbyte _lastLeanSent;

        public PlayerSync(SessionNode node, InstanceLog log, SyncSettings cfg)
        {
            _node = node; _log = log; _cfg = cfg;
            _localSlot = node.Role == Role.Host ? (byte)1 : (byte)2;
            _remoteSlot = node.Role == Role.Host ? (byte)2 : (byte)1;
            _buffer.InterpolationDelay = cfg.InterpolationDelayMs / 1000.0;
            _droneBuffer.InterpolationDelay = _buffer.InterpolationDelay;
            node.MessageReceived += OnMessage;
            node.RemoteConnected += OnRemoteConnected;
            node.RemoteDisconnected += OnRemoteDisconnected;
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            ResolveTypes();
            RecomputeSceneKey();
            log.Info("SYNC_INIT slot=" + _localSlot + " sendRate=" + cfg.SendRateHz + "Hz interpDelay=" + cfg.InterpolationDelayMs + "ms snapshot=" + PlayerStateCodec.WireSize + "B");
        }

        double Now { get { return _clock.Elapsed.TotalSeconds; } }

        void ResolveTypes()
        {
            _psType = AccessTools.TypeByName("PlayerScript");
            _pmbType = AccessTools.TypeByName("PlayerMotorBehavior");
            if (_psType == null || _pmbType == null) { _log.Error("SYNC PlayerScript/PlayerMotorBehavior type not found; local state cannot be read"); return; }
            _fCC = AccessTools.Field(_psType, "CC");
            _fPMB = AccessTools.Field(_psType, "PMB");
            _fCam = Fast.Getter<Camera>(_psType, "MainCam");
            _fInVehicle = Fast.Getter<bool>(_psType, "is_in_vehicle");
            _fHiding = Fast.Getter<bool>(_psType, "isHiding");
            _fGrounded = Fast.Getter<bool>(_pmbType, "isGrounded");
            _fMoving = Fast.Getter<bool>(_pmbType, "isMoving");
            _fRunning = Fast.Getter<bool>(_pmbType, "isRunning");
            _fCrouching = Fast.Getter<bool>(_pmbType, "isCrouching");
            _torch = Fast.Getter<bool>(_psType, "torch"); _carrying = Fast.Getter<bool>(_psType, "isCarrying"); _held = Fast.Getter<int>(_psType, "currentItem");
            _carryItem = Fast.Getter<object>(_psType, "CarryItem"); _pickT = AccessTools.TypeByName("Pickupable"); _pickItemId = Fast.Getter<int>(_pickT, "item_ID");
            if (_torch == null || _carrying == null || _held == null || _carryItem == null || _pickItemId == null) _log.Warn("SYNC gear fields not found (held tool / carry / flashlight presentation degraded)");
            _headTiltT = AccessTools.TypeByName("HeadTilt"); _leaning = Fast.Getter<bool>(_psType, "leaning");
            _headT = Fast.Getter<Transform>(_headTiltT, "headT"); _headNormal = Fast.Getter<Vector3>(_headTiltT, "position_normal");
            if (_headTiltT == null || _leaning == null || _headT == null || _headNormal == null) _log.Warn("SYNC lean fields not found (HeadTilt.headT / position_normal / PlayerScript.leaning): lean not replicated");
            _headTiltT = AccessTools.TypeByName("HeadTilt"); _leaning = Fast.Getter<bool>(_psType, "leaning");
            _headT = _headTiltT != null ? Fast.Getter<Transform>(_headTiltT, "headT") : null; _headNormal = _headTiltT != null ? Fast.Getter<Vector3>(_headTiltT, "position_normal") : null;
            if (_headTiltT == null || _leaning == null || _headT == null || _headNormal == null) _log.Warn("SYNC lean fields not found (HeadTilt.headT / position_normal / PlayerScript.leaning): lean not replicated");
            _makeNoise = Fast.Getter<float>(_psType, "MakeNoise"); _extraNoise = Fast.Getter<float>(_psType, "extraNoiseWeight"); _footsteps = Fast.Getter<bool>(_psType, "makeFootsteps");
            if (_makeNoise == null || _extraNoise == null || _footsteps == null) _log.Warn("SYNC PlayerScript MakeNoise / extraNoiseWeight / makeFootsteps not found: residents simulated here hear this player as silent");
            _psItems2 = Fast.Getter<object>(_psType, "item_IDs2"); _itemAmount = Fast.Getter<int>(AccessTools.TypeByName("ItemID"), "item_amount");
            _shoesItem = Fast.Getter<object>(_psType, "shoes_itemID");   // NPCPAR (optional: missing -> never NoiseShoes)
            _psGm = Fast.Getter<object>(_psType, "GM"); var gmT = AccessTools.TypeByName("GameManager"); _inJailCell = gmT != null ? Fast.Getter<bool>(gmT, "isInJailCell") : null;   // 0.1.2
            if (_psGm == null || _inJailCell == null) _log.Warn("SYNC GameManager.isInJailCell not found: a jail guard simulated on the other PC judges this player as outside the cell");
            try
            {
                var atk = AccessTools.Method(_psType, "Attack", Type.EmptyTypes);   // IEnumerator factory, called once per original attack (PlayerScript.Update IL_3994)
                if (atk != null) { _h = new Harmony("com.ts2mp.multiplayer.gear"); _h.Patch(atk, null, new HarmonyMethod(AccessTools.Method(typeof(PlayerSync), "AttackPostfix"))); }
                else _log.Warn("SYNC PlayerScript.Attack not found: remote swing not shown");
            }
            catch (Exception ex) { _log.Error("SYNC attack hook failed (remote swing not shown)", ex); }
            try { _gear = new RemoteGear(_log); } catch (Exception ex) { _log.Error("AVATAR_GEAR init failed (held/carried objects not shown)", ex); _gear = null; }
            var missing = new[] { "CC", "PMB", "MainCam", "is_in_vehicle", "isHiding", "isGrounded", "isMoving", "isRunning", "isCrouching" }
                .Where((n, i) => new object[] { _fCC, _fPMB, _fCam, _fInVehicle, _fHiding, _fGrounded, _fMoving, _fRunning, _fCrouching }[i] == null).ToArray();
            if (missing.Length > 0) _log.Warn("SYNC fields not found (state degraded): " + string.Join(",", missing));
        }

        // ---------------- per frame ----------------
        public void Update()
        {
            ProbeLocal();
            if (_node.IsConnected)
            {
                if (_sceneInfoDirty) SendSceneInfo();
                double now = Now;
                double interval = _localPresent ? 1.0 / Math.Max(1, _cfg.SendRateHz) : 0.5;
                if (now >= _nextSend)
                {
                    _nextSend = SendSchedule.Next(_nextSend, now, interval);
                    SendSnapshot();
                }
            }
            UpdateRemote();
            if (Now >= _nextStats)
            {
                _nextStats = Now + 30;
                if (_node.IsConnected)
                    _log.Info("SYNC_STATS sent=" + _sent + " accepted=" + _accepted + " stale=" + (_stale + _buffer.StaleDropped) + " invalid=" + _invalid + " wrongSlot=" + _wrongSlot
                        + " buffer=" + _buffer.Count + " drone sent/recv=" + _droneSent + "/" + _droneRecv + (_drone != null ? " shown" : "") + " view=" + _view + " clip=" + (_avatar != null ? _avatar.CurrentClip : "-") + " gear " + (_gear != null ? _gear.Status : "off") + " localScene=" + _sceneKey + " remoteScene=" + _remoteSceneKey);
            }
        }

        void ProbeLocal()
        {
            bool alive = _ps != null && _ps.gameObject.activeInHierarchy;
            if (!alive && Time.unscaledTime >= _nextProbe && _psType != null)
            {
                _nextProbe = Time.unscaledTime + 1f;
                _ps = UnityEngine.Object.FindObjectOfType(_psType) as Component;
                if (_ps != null)
                {
                    _cc = _fCC != null ? _fCC.GetValue(_ps) as CharacterController : null;
                    _pmb = _fPMB != null ? _fPMB.GetValue(_ps) as Component : null;
                    _headTilt = _headTiltT != null ? _ps.GetComponentInChildren(_headTiltT, true) : null;
                    if (_headTilt == null && _headTiltT != null && !_leanWarned) { _leanWarned = true; _log.Warn("SYNC HeadTilt not found under the local player: lean not replicated"); }
                    ReadRefSpeeds();
                    _log.Info("LOCAL_PLAYER found '" + _ps.name + "' scene=" + _ps.gameObject.scene.name + " cc=" + (_cc != null) + " pmb=" + (_pmb != null)
                        + " speeds walk/run/crouch=" + _walkRef + "/" + _runRef + "/" + _crouchRef);
                    alive = _ps.gameObject.activeInHierarchy;
                }
            }
            if (alive != _localPresent)
            {
                _localPresent = alive;
                _sceneInfoDirty = true;
                _log.Info("LOCAL_PLAYER " + (alive ? "present" : "absent"));
            }
        }

        void ReadRefSpeeds()
        {
            if (_pmb == null) return;
            _walkRef = ReadFloat(_pmb, "moveSpeed", _walkRef);
            _runRef = ReadFloat(_pmb, "runSpeed", _runRef);
            _crouchRef = ReadFloat(_pmb, "crouchSpeed", _crouchRef);
            if (_walkRef < 0.5f) _walkRef = 2.5f;
            if (_runRef <= _walkRef) _runRef = _walkRef * 2f;
            if (_crouchRef < 0.3f) _crouchRef = 1.5f;
        }

        static float ReadFloat(object o, string field, float def)
        {
            var f = AccessTools.Field(o.GetType(), field);
            if (f == null || f.FieldType != typeof(float)) return def;
            return (float)f.GetValue(o);
        }

        static bool ReadBool(Func<object, bool> f, object o) { return f != null && o != null && f(o); }

        void RecomputeSceneKey()
        {
            var names = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (s.isLoaded) names.Add(s.name);
            }
            names.Sort(StringComparer.Ordinal);
            string key = string.Join("+", names.ToArray());
            if (key == _sceneKey) return;
            _sceneKey = key;
            _sceneHash = SceneKeys.Hash(key);
            _sceneInfoDirty = true;
            _log.Info("SCENE local=" + key + " hash=" + _sceneHash.ToString("X8"));
        }

        void OnSceneLoaded(Scene s, LoadSceneMode m) { RecomputeSceneKey(); _nextProbe = 0; }
        void OnSceneUnloaded(Scene s) { RecomputeSceneKey(); }

        // ---------------- sending ----------------
        void SendSceneInfo()
        {
            if (_sceneKey.Length == 0) RecomputeSceneKey();
            _w.Reset();
            new SceneInfo { Slot = _localSlot, SceneHash = _sceneHash, SceneKey = _sceneKey, Present = _localPresent }.Write(_w);
            _node.Send(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
            _sceneInfoDirty = false;
        }

        void SendSnapshot()
        {
            var s = new PlayerSnapshot { Slot = _localSlot, Seq = ++_seq, TimeMs = (uint)_clock.ElapsedMilliseconds, SceneHash = _sceneHash };
            if (_localPresent)
            {
                var flags = MoveFlags.Present;
                Vector3 feet;
                if (_cc != null && _cc.enabled)
                {
                    var b = _cc.bounds;
                    feet = new Vector3(b.center.x, b.min.y, b.center.z);
                }
                else feet = _ps.transform.position;
                Camera cam = _fCam != null ? _fCam(_ps) : null;
                float yaw = cam != null ? cam.transform.eulerAngles.y : _ps.transform.eulerAngles.y;
                if (ReadBool(_fGrounded, _pmb)) flags |= MoveFlags.Grounded;
                if (ReadBool(_fMoving, _pmb)) flags |= MoveFlags.Moving;
                if (ReadBool(_fRunning, _pmb)) flags |= MoveFlags.Running;
                if (ReadBool(_fCrouching, _pmb)) flags |= MoveFlags.Crouching;
                if (ReadBool(_fInVehicle, _ps) || LocalSeated) flags |= MoveFlags.InVehicle;
                if (ReadBool(_fHiding, _ps)) flags |= MoveFlags.Hidden;
                s.Pos = new Vec3(feet.x, feet.y, feet.z);
                s.Yaw = yaw;
                s.Flags = flags;
                ReadGear(ref s, cam);
                s.Life = (LifeFlags)(LifeSync.LocalBits | (DeathSync.LocalDown ? (byte)LifeFlags.Down : (byte)0));   // W9: bit 0 Down (W7) + regeneration eligibility bits (LifeBits)
                s.Lean = ReadLean(flags);
                ReadNoise(ref s);
                var ner = NerWorld.Instance;
                s.Stars = ner != null ? ner.Enc.Own.Stars : (byte)0;
                // W6B: while the original DroneManager flies the drone, PS.transform rides the drone (DroneManager.Update
                // playerAttach): send the standing body (joystick_character / feet latched before the flight) + the drone pose.
                Transform dT, bT; int did;
                bool drone = LocalDrone.Active(_ps, out dT, out bT, out did);
                if (drone)
                {
                    var p = _ps.transform.position;
                    s.Pos = DroneRules.BodyFeet(bT != null, bT != null ? new Vec3(bT.position.x, bT.position.y, bT.position.z) : default(Vec3), _haveLatched, _latchedFeet, new Vec3(p.x, p.y, p.z));
                    s.Yaw = _haveLatched ? _latchedYaw : yaw; s.Pitch = 0;
                    if (did > 0 && did <= ushort.MaxValue)
                    {
                        s.Flags = DroneRules.BodyFlags(flags);
                        var e = dT.eulerAngles;
                        s.DroneItem = (ushort)did; s.DronePos = new Vec3(dT.position.x, dT.position.y, dT.position.z); s.DroneYaw = e.y;
                        s.DronePitch = PlayerStateCodec.QuantizeAngle(e.x); s.DroneRoll = PlayerStateCodec.QuantizeAngle(e.z);
                        _droneSent++;
                    }
                    else s.Flags = DroneRules.BodyFlags(flags) & ~MoveFlags.Drone;
                }
                else { _latchedFeet = s.Pos; _latchedYaw = yaw; _haveLatched = true; }
                if (drone) _lastDronePos = s.DronePos;
                if (drone != _localDrone)
                {
                    _localDrone = drone;
                    var pt = _ps.transform.position;
                    if (drone) _log.Info("DRONE local flight started (item " + did + "): body " + s.Pos + (bT != null ? " (joystick_character)" : " (latched feet)") + ", drone " + s.DronePos + ", PlayerScript transform " + new Vec3(pt.x, pt.y, pt.z) + " (rides the drone, never sent)");
                    else _log.Info("DRONE local flight ended: body back at " + s.Pos + ", last drone " + _lastDronePos + " (original exit: PlayerScript = joystick_character + 1.2 m)");
                }
            }
            CatSync.Fill(ref s);   // W9 (WP12): hideout cat block while this PC simulates the original CatAI
            _w.Reset();
            PlayerStateCodec.Write(_w, s);
            _node.Send(_w, DeliveryMethod.Sequenced, SessionNode.ChannelState);
            _sent++;
        }

        // W3C/W3D: flashlight (PlayerScript.torch), held tool (currentItem), heavy carry (isCarrying + CarryItem's
        // Pickupable.item_ID, resolved once per carried object), camera pitch.
        void ReadGear(ref PlayerSnapshot s, Camera cam)
        {
            try
            {
                if (cam != null) s.Pitch = PlayerStateCodec.QuantizePitch(cam.transform.eulerAngles.x);
                var g = GearFlags.None;
                if (_torch != null && _torch(_ps)) g |= GearFlags.Torch;
                var items = _psItems2 != null ? _psItems2(_ps) as Array : null;   // item_IDs2[3] = flashlight (ownership, PlayerScript.Update IL_37c0)
                if (items != null && items.Length > 3 && items.GetValue(3) != null && _itemAmount(items.GetValue(3)) > 0) g |= GearFlags.HasLight;
                s.Swing = (byte)(_attacks & 0x0F);
                if (_carrying != null && _carrying(_ps))
                {
                    g |= GearFlags.Carrying;
                    var t = _carryItem != null ? _carryItem(_ps) as Transform : null;
                    if (!ReferenceEquals(t, _carryT))
                    {
                        _carryT = t; _carryId = 0;
                        var p = t != null ? t.GetComponent(_pickT) : null;
                        if (p != null) { int id = _pickItemId(p); if (id >= 0 && id < ushort.MaxValue) _carryId = (ushort)(id + 1); }
                    }
                    s.CarryItem = _carryId;
                }
                s.Gear = g;
                int held = _held != null ? _held(_ps) : 0;
                s.Held = held >= 0 && held <= 255 ? (byte)held : (byte)0;
            }
            catch { }
        }

        // W7: the ACTUAL original lean (HeadTilt moves its head transform to x = -peaking/2 while PlayerScript.leaning toward a
        // clear side). Read at the send rate only; ordinary strafing never sets PlayerScript.leaning (Update IL_1f42: not moving).
        sbyte ReadLean(MoveFlags flags)
        {
            if (_leaning == null || _headTilt == null || (flags & (MoveFlags.InVehicle | MoveFlags.Hidden | MoveFlags.Drone)) != 0) return 0;
            try
            {
                var head = _headT(_headTilt);
                float lean = head != null ? LeanRules.FromHead(_leaning(_ps), head.localPosition.x, _headNormal(_headTilt).x) : 0f;
                sbyte q = LeanRules.Quantize(lean);
                if ((q == 0) != (_lastLeanSent == 0)) _leanChanges++;
                _lastLeanSent = q;
                return q;
            }
            catch { return 0; }
        }

        // NPCQA2: this player's original noise values as PlayerScript calculated them this frame (no own noise model)
        void ReadNoise(ref PlayerSnapshot s)
        {
            if (_makeNoise == null || _ps == null) return;
            try
            {
                s.Noise = PlayerStateCodec.QuantizeNoise(_makeNoise(_ps));
                s.ExtraNoise = PlayerStateCodec.QuantizeNoise(_extraNoise(_ps));
                if (_footsteps(_ps)) s.NoiseBits |= PlayerSnapshot.NoiseFootsteps;
                if (_shoesItem != null && _itemAmount != null) { var sh = _shoesItem(_ps); if (sh != null && _itemAmount(sh) > 0) s.NoiseBits |= PlayerSnapshot.NoiseShoes; }   // NPCPAR: AI.Update IL_1efd..IL_1f18
                if (_psGm != null && _inJailCell != null) { var gm = _psGm(_ps); if (gm != null && _inJailCell(gm)) s.NoiseBits |= PlayerSnapshot.NoiseInJailCell; }   // 0.1.2: AI.Player_Is_Seen IL_0000..IL_0021
            }
            catch { }
        }

        // W7: the teammate as seen from here (latest snapshot, not the delayed render sample) for the respawn decision.
        public TeammateView Teammate()
        {
            var v = new TeammateView { Connected = _node.IsConnected };
            PlayerSnapshot n;
            if (!_buffer.TryNewest(out n)) return v;
            v.HasData = true; v.AgeSeconds = Now - _lastRecvAt;
            v.Present = _remotePresent && (_remoteFlags & MoveFlags.Present) != 0;
            v.SameScene = _localPresent && _remoteSceneHash == _sceneHash;
            v.Down = (n.Life & LifeFlags.Down) != 0;
            v.Pursued = (n.Life & LifeFlags.Pursuit) != 0;   // W10: respawn never next to a chased teammate
            v.InVehicle = (n.Flags & MoveFlags.InVehicle) != 0; v.Hiding = (n.Flags & MoveFlags.Hidden) != 0; v.Drone = (n.Flags & MoveFlags.Drone) != 0;
            v.Feet = n.Pos;
            v.Crouching = (n.Flags & MoveFlags.Crouching) != 0; v.Footsteps = (n.NoiseBits & PlayerSnapshot.NoiseFootsteps) != 0;
            v.Noise = PlayerStateCodec.DequantizeNoise(n.Noise); v.ExtraNoise = PlayerStateCodec.DequantizeNoise(n.ExtraNoise);
            v.Running = (n.Flags & MoveFlags.Running) != 0; v.Shoes = (n.NoiseBits & PlayerSnapshot.NoiseShoes) != 0;   // NPCPAR
            v.InJailCell = (n.NoiseBits & PlayerSnapshot.NoiseInJailCell) != 0;   // 0.1.2
            RemoteSample s; if (_buffer.TrySample(Now, out s)) v.Speed = s.HorizontalSpeed;
            return v;
        }

        public bool RemoteDown { get { PlayerSnapshot n; return _buffer.TryNewest(out n) && (n.Life & LifeFlags.Down) != 0 && Now - _lastRecvAt < 3.0; } }
        // W9: the remote life / eligibility bits of the newest snapshot and whether it is fresh (regeneration on the host)
        internal LifeBits RemoteLifeBits { get { PlayerSnapshot n; return _buffer.TryNewest(out n) ? (LifeBits)(byte)n.Life : LifeBits.Busy; } }
        internal bool RemoteFresh { get { return _node.IsConnected && _remotePresent && Now - _lastRecvAt < 1.0; } }
        public long LeanChanges { get { return _leanChanges; } }

        static void AttackPostfix() { unchecked { _attacks++; } }

        // W3.1: procedural arm pose of the remote avatar (after the legacy Animation evaluated this frame).
        public void LateUpdate()
        {
            if (_avatar == null || !_avatar.Visible) return;
            // W7: spine roll after the legacy Animation evaluated (visual only; the arm pose below follows the rolled chest)
            if (!_avatar.IsFallback) { try { _avatar.ApplyLean(_seatFrame >= Time.frameCount - 1 ? 0f : _leanTarget, Time.unscaledDeltaTime); } catch (Exception ex) { _log.Error("AVATAR lean pose failed (lean presentation off)", ex); _leanTarget = 0f; } }
            if (_gear == null) return;
            try { _gear.LateFrame(Time.deltaTime); } catch (Exception ex) { _log.Error("AVATAR_GEAR arm pose failed (disabled)", ex); _gear = null; }
        }

        // ---------------- receiving ----------------
        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (type == (byte)MsgType.PlayerState)
            {
                PlayerSnapshot s;
                if (!PlayerStateCodec.TryRead(r, out s)) { _invalid++; return; }
                var verdict = SnapshotValidation.Check(s, _remoteSlot, _hasLast, _lastSeq);
                if (verdict == SnapshotVerdict.Stale) { _stale++; return; }
                if (verdict == SnapshotVerdict.WrongSlot) { if (_wrongSlot++ == 0) _log.Warn("SNAPSHOT wrong slot " + s.Slot + " (expected " + _remoteSlot + ")"); return; }
                if (verdict == SnapshotVerdict.Invalid) { if (_invalid++ == 0) _log.Warn("SNAPSHOT invalid values pos=" + s.Pos + " yaw=" + s.Yaw); return; }
                _hasLast = true; _lastSeq = s.Seq; _accepted++;
                _remoteFlags = s.Flags;
                _remoteSceneHash = s.SceneHash;
                _remoteStars = s.Stars; _remoteChase = (s.Life & LifeFlags.Pursuit) != 0; _remoteDown = (s.Life & LifeFlags.Down) != 0;
                if (s.SceneHash != _lastRemoteScene) { _buffer.Clear(); _droneBuffer.Clear(); _lastRemoteScene = s.SceneHash; }
                if (s.Has(MoveFlags.Present)) { _buffer.Add(s, Now); _lastRecvAt = Now; RemoteFeet = s.Pos; RemoteFeetAt = Time.realtimeSinceStartup; }
                if (s.Cat) CatSync.OnRemote(s, s.SceneHash == _sceneHash && _localPresent);
                if (s.Has(MoveFlags.Drone) && s.Has(MoveFlags.Present)) { _droneBuffer.Add(DroneRules.AsDroneSample(s), Now); _droneRoll = s.DroneRoll; _remoteDroneItem = s.DroneItem; _droneRecv++; }
                else if (_droneBuffer.HasData) _droneBuffer.Clear();
                if (_node.Role == Role.Host)
                {
                    // Host authority: only validated states are relayed (no other clients exist while MaxClients = 1).
                    _w.Reset(); PlayerStateCodec.Write(_w, s);
                    _node.SendToOthers(_w, DeliveryMethod.Sequenced, SessionNode.ChannelState, peer);
                }
            }
            else if (type == (byte)MsgType.SceneInfo)
            {
                SceneInfo si;
                if (!SceneInfo.TryRead(r, out si) || si.Slot != _remoteSlot) { _invalid++; return; }
                _remoteSceneKey = si.SceneKey;
                _remotePresent = si.Present;
                _log.Info("SCENE remote=" + si.SceneKey + " hash=" + si.SceneHash.ToString("X8") + " present=" + si.Present
                    + (si.SceneHash == _sceneHash ? " (same as local)" : " (local=" + _sceneKey + ")"));
            }
            else if (type < (byte)MsgType.StateSnapshot) _log.Warn("SYNC unknown message type " + type);   // 4+ handled by WorldSync
        }

        void OnRemoteConnected(string id)
        {
            _hasLast = false; _buffer.Clear(); _remotePresent = false; _remoteSceneKey = "?";
            _sceneInfoDirty = true;
            _nextSend = 0;
        }

        void OnRemoteDisconnected(string reason)
        {
            _hasLast = false; _buffer.Clear(); _droneBuffer.Clear(); _remotePresent = false; _remoteSceneKey = "?";
            DestroyAvatar("remote disconnected (" + reason + ")");
            DestroyDrone("remote disconnected");
        }

        // W6B: the other player's drone (visual clone of the original model), shown only while it is flown in our scene.
        void UpdateRemoteDrone(bool fresh)
        {
            bool show = DroneRules.ShowRemoteDrone(_node.IsConnected, _localPresent && _remoteSceneHash == _sceneHash, fresh, _remoteFlags) && _droneBuffer.HasData;
            if (!show) { if (_drone != null) { _drone.Hide(); if (!_node.IsConnected || (_remoteFlags & MoveFlags.Drone) == 0) DestroyDrone(null); } return; }
            if (_drone != null && _drone.ItemId != _remoteDroneItem) DestroyDrone("drone item changed");
            if (_drone == null)
            {
                _drone = RemoteDrone.Spawn(_ps, _remoteDroneItem, _log);
                if (_drone == null) { _remoteFlags &= ~MoveFlags.Drone; return; }
                RemoteSample rb; bool hb = _buffer.TrySample(Now, out rb);
                _log.Info("DRONE remote flight shown (item " + _remoteDroneItem + ", slot " + _remoteSlot + "); remote body stands at " + (hb ? rb.Pos.ToString() : "?"));
            }
            RemoteSample d;
            if (_droneBuffer.TrySample(Now, out d)) _drone.Apply(d, _droneRoll);
        }

        void DestroyDrone(string why)
        {
            if (_drone == null) return;
            _drone.Destroy(); _drone = null;
            _log.Info("DRONE remote flight hidden" + (why != null ? " (" + why + ")" : " (landed / left the scene)"));
        }

        // ---------------- remote avatar ----------------
        void UpdateRemote()
        {
            double now = Now;
            bool fresh = _buffer.HasData && now - _lastRecvAt < 3.0;
            UpdateRemoteDrone(fresh);
            var view = RemoteVisibility.Decide(_node.IsConnected, _localPresent, _remotePresent, _sceneHash, _remoteSceneHash, _remoteFlags, fresh);
            if (view != _view)
            {
                _log.Info("REMOTE_VIEW " + _view + " -> " + view + (view == RemoteView.OtherScene ? " (local=" + _sceneKey + " remote=" + _remoteSceneKey + ")" : ""));
                _view = view;
            }

            if (view != RemoteView.Visible)
            {
                _visibleConditionsSince = -1;
                _leanTarget = 0f;   // W7: seated / hidden / drone / other scene / disconnected -> neutral
                // M4.2.2: in a car, VehicleSync (runs after this) poses the avatar in the driver seat every frame it finds
                // the car presented here; without a pose in the previous frame the avatar is hidden (as before M4.2.2).
                if (view == RemoteView.InVehicle && _avatar != null && _seatFrame >= Time.frameCount - 1) return;
                if (_avatar != null) _avatar.SetVisible(false);
                if (view == RemoteView.NotConnected) DestroyAvatar(null);
                return;
            }

            if (_visibleConditionsSince < 0) _visibleConditionsSince = now;
            if (_avatar == null)
            {
                bool haveTemplate = RemoteAvatar.TryEnsureTemplate(_log);
                bool allowFallback = !haveTemplate && now - _visibleConditionsSince > _cfg.FallbackAfterSeconds;
                if (!haveTemplate && !allowFallback) return;
                _avatar = RemoteAvatar.Spawn(_node.RemoteInstanceId ?? "remote", _log, allowFallback);
                if (_avatar == null) return;
            }
            RemoteSample sample;
            if (_buffer.TrySample(now, out sample))
            {
                _avatar.Apply(sample, Time.unscaledDeltaTime, _cfg.YawOffset, _walkRef, _runRef, _crouchRef);
                _avatar.SetVisible(true);
                _leanTarget = LeanRules.Target(sample.Lean, sample.Flags, now - _lastRecvAt < 1.0);
                if (_gear != null && !_avatar.IsFallback) { try { _gear.Apply(_avatar.Root, sample, _ps); } catch (Exception ex) { _log.Error("AVATAR_GEAR presentation failed (disabled)", ex); _gear = null; } }
            }
        }

        // ---------------- M4.2.2 seated remote driver (called by VehicleSync after the car moved this frame) ----------------
        // M4.3: set by VehicleSync while the local player sits in a passenger seat (the game's is_in_vehicle stays false:
        // the passenger is no driver, see VehicleSync.EnterSeat).
        public bool LocalSeated;

        public bool RemoteSeatRequested { get { return _view == RemoteView.InVehicle && Now - _lastRecvAt < 3.0; } }

        public void PoseSeated(Vector3 anchorPos, Quaternion anchorRot, bool codenameRoot)
        {
            if (_view != RemoteView.InVehicle) return;
            if (_avatar == null)
            {
                if (!RemoteAvatar.TryEnsureTemplate(_log)) return;   // no capsule fallback for seats
                _avatar = RemoteAvatar.Spawn(_node.RemoteInstanceId ?? "remote", _log, false);
                if (_avatar == null) return;
            }
            _avatar.ApplySeated(anchorPos, anchorRot, codenameRoot);
            _avatar.SetVisible(true);
            if (_gear != null) { try { _gear.Seated(_avatar.Root); } catch (Exception ex) { _log.Error("AVATAR_GEAR seated presentation failed (disabled)", ex); _gear = null; } }
            _seatFrame = Time.frameCount;
        }

        void DestroyAvatar(string why)
        {
            if (_avatar == null) return;
            _avatar.Destroy();
            _avatar = null;
            if (why != null) _log.Info("AVATAR_DESTROYED (" + why + ")");
        }

        // ---------------- overlay ----------------
        public string StatusLine
        {
            get
            {
                string s = "remote " + _view;
                if (_view == RemoteView.OtherScene) s += " [" + _remoteSceneKey + "]";
                if (_avatar != null && _avatar.Visible) s += " clip=" + _avatar.CurrentClip + (_avatar.IsFallback ? " (capsule)" : "");
                return s;
            }
        }

        // W9.1 (WP13): the teammate's wanted level (same scene, fresh data only)
        // Seat reliability: the teammate's snapshot report (fresh = <= 3 s, the frequent stream); combined with the reliable encounter
        // report in SeatStatus.Remote. A stale or missing snapshot is UNKNOWN, never a pursuit.
        internal SeatWanted RemoteSeatState(bool bookKnown, int bookStars, bool bookActive)
        {
            bool fresh = _node.IsConnected && _remotePresent && Now - _lastRecvAt <= 3.0;
            return SeatStatus.Remote(bookKnown, bookStars, bookActive, fresh, _remoteSceneHash == _sceneHash, _remoteStars, _remoteChase, _remoteDown);
        }

        // M4.2 arrival placement: the remote player's latest feet position (same scene, fresh data only). Read-only.
        public bool TryGetRemote(out Vector3 feet, out bool inVehicle, out float horizontalSpeed)
        {
            feet = Vector3.zero; inVehicle = false; horizontalSpeed = 0f;
            if (!_node.IsConnected || !_remotePresent || !_buffer.HasData || Now - _lastRecvAt > 3.0 || _remoteSceneHash != _sceneHash) return false;
            RemoteSample s;
            if (!_buffer.TrySample(Now, out s)) return false;
            feet = new Vector3(s.Pos.X, s.Pos.Y, s.Pos.Z);
            inVehicle = (s.Flags & MoveFlags.InVehicle) != 0;
            horizontalSpeed = s.HorizontalSpeed;
            return true;
        }

        // W9.3.3 minimap arrow (PlayerLabels): the remote player's pose on foot AND in a vehicle (same scene, fresh data only)
        internal bool TryGetRemotePose(out Vector3 pos, out float yaw) { bool v; return TryGetRemotePose(out pos, out yaw, out v); }

        // W10.1 minimap: + whether the remote player sits in a vehicle (MoveFlags.InVehicle: driver is_in_vehicle or passenger LocalSeated)
        internal bool TryGetRemotePose(out Vector3 pos, out float yaw, out bool inVehicle)
        {
            pos = Vector3.zero; yaw = 0f; inVehicle = false;
            if (!_node.IsConnected || !_remotePresent || !_buffer.HasData || Now - _lastRecvAt > 3.0 || _remoteSceneHash != _sceneHash) return false;
            RemoteSample s;
            if (!_buffer.TrySample(Now, out s)) return false;
            pos = new Vector3(s.Pos.X, s.Pos.Y, s.Pos.Z); yaw = s.Yaw; inVehicle = (s.Flags & MoveFlags.InVehicle) != 0;
            return true;
        }

        // W7.2 name tag / blip (PlayerLabels): the visible remote avatar only
        internal bool TryGetAvatarHead(out Vector3 worldPos)
        {
            worldPos = Vector3.zero;
            if (_avatar == null || !_avatar.Visible) return false;
            worldPos = _avatar.Position + Vector3.up * 2.05f;
            return true;
        }
        internal Transform AvatarTransform { get { return _avatar != null && _avatar.Visible ? RemoteGear.CurrentAvatar : null; } }

        public bool TryGetNameTag(out Vector3 worldPos, out string label)
        {
            worldPos = Vector3.zero; label = null;
            if (!_cfg.ShowNameTag || _avatar == null || !_avatar.Visible) return false;
            worldPos = _avatar.Position + Vector3.up * 2.05f;
            label = (_remoteSlot == 1 ? "Host " : "Player 2 ") + (_node.RemoteInstanceId ?? "");
            return true;
        }

        public void Dispose()
        {
            _node.MessageReceived -= OnMessage;
            _node.RemoteConnected -= OnRemoteConnected;
            _node.RemoteDisconnected -= OnRemoteDisconnected;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            DestroyAvatar("shutdown");
            DestroyDrone("shutdown");
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
