// W11.4 phase 5: the teammate's sleeping gas on this PC (rules + wire: src/Shared/Gas.cs).
// Sender: this PC's original SleepingGas (the player's valve tool) - is_released / ranOutOfGas / gas_position / gas_sensor.SensorRange
//   read once per frame (no allocation), sent at 5 Hz while released + once on stop; every original fog cloud (SleepGasCloud.Start
//   postfix of a cloud this PC did not create as a replica) is sent once, reliable.
// Receiver: the ORIGINAL Gas_Prefab particle (from this PC's own SleepingGas tool) at the teammate's tool pose, played / stopped like
//   SleepingGas.Release; the tool sensor effect of IL_00a8..IL_013c on the NPCs this PC simulates (never on an observed copy) and on
//   gas detectors (original TriggerAlarm); the ORIGINAL gas_fog_prefab Instantiated at the teammate's cloud position - its own
//   SleepGasCloud.Update gasses this PC's player (respirator_on of THIS player protects it, PlayerScript.Update IL_18b9), police
//   masks (PolicemanAI.WearMask) and NPCs / detectors.
// Cost: sender 1 field read per frame while the tool exists, 5 x 36 B/s while gassing, 23 B per cloud; receiver one OverlapSphere
//   per state (5 Hz) only while the teammate's gas is released in this region.
using System;
using System.Collections.Generic;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class GasSync : IDisposable
    {
        public static GasSync Instance;
        static Harmony _h;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world;
        readonly NetDataWriter _w = new NetDataWriter();
        bool _ok;

        static Type _gasT, _cloudT, _aiT, _detT;
        static Func<object, bool> _released, _ranOut;
        static Func<object, Transform> _gasPos;
        static Func<object, GameObject> _gasPrefab, _fogPrefab;
        static Func<object, object> _sensor;
        static Func<object, float> _sensorRange;
        static Action<object, bool> _setInhaling;
        static System.Reflection.MethodInfo _trigger;
        static Func<object, object> _gmPs; static Func<object, bool> _psInside, _psMask, _psInVehicle, _psCaught; static Func<object, float> _psInhaled; static Action<object, float> _setInhaled;
        bool _gasReleased, _gasInside, _inhaling; int _gasRegion; UnityEngine.Object _bodyOf; Collider _body; double _inhaledSeconds;

        Component _tool; double _nextFind;
        bool _wasReleased; double _nextSend, _lastOnAt; ushort _seq;
        // receiver
        GameObject _particle; Component _ps; bool _remoteOn;
        static Type _psT; static System.Reflection.MethodInfo _psPlay, _psStop;   // UnityEngine.ParticleSystem (module not referenced by the build): Play() / Stop() as SleepingGas.Release calls them
        ushort _lastSeq; bool _haveSeq; double _lastAt; Vector3 _remotePos; float _remoteRange;
        static readonly HashSet<int> _replicaClouds = new HashSet<int>();
        static readonly Collider[] _hits = new Collider[64];
        long _sent, _cloudsSent, _recv, _cloudsMade, _npcGassed, _detectors, _refused, _malformed;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _ok; } }

        public GasSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world;
            try
            {
                _gasT = AccessTools.TypeByName("SleepingGas"); _cloudT = AccessTools.TypeByName("SleepGasCloud"); _aiT = AccessTools.TypeByName("AI"); _detT = AccessTools.TypeByName("GasDetector");
                var rsT = AccessTools.TypeByName("SensorToolkit.RangeSensor");
                _psT = AccessTools.TypeByName("UnityEngine.ParticleSystem"); _psPlay = _psT != null ? AccessTools.Method(_psT, "Play", Type.EmptyTypes) : null; _psStop = _psT != null ? AccessTools.Method(_psT, "Stop", Type.EmptyTypes) : null;
                _released = Fast.Getter<bool>(_gasT, "is_released"); _ranOut = Fast.Getter<bool>(_gasT, "ranOutOfGas"); _gasPos = Fast.Getter<Transform>(_gasT, "gas_position");
                _gasPrefab = Fast.Getter<GameObject>(_gasT, "Gas_Prefab"); _fogPrefab = Fast.Getter<GameObject>(_gasT, "gas_fog_prefab"); _sensor = Fast.Getter<object>(_gasT, "gas_sensor");
                _sensorRange = Fast.Getter<float>(rsT, "SensorRange"); _setInhaling = Fast.Setter<bool>(_aiT, "is_inhaling_gas"); _trigger = AccessTools.Method(_detT, "TriggerAlarm");
                var cloudStart = AccessTools.Method(_cloudT, "Start");
                var psT = AccessTools.TypeByName("PlayerScript"); _gmPs = Fast.Getter<object>(AccessTools.TypeByName("GameManager"), "PS");
                _psInside = Fast.Getter<bool>(psT, "isInside"); _psMask = Fast.Getter<bool>(psT, "respirator_on"); _psInVehicle = Fast.Getter<bool>(psT, "is_in_vehicle"); _psCaught = Fast.Getter<bool>(psT, "caughtUp");
                _psInhaled = Fast.Getter<float>(psT, "inhaled_gas"); _setInhaled = Fast.Setter<float>(psT, "inhaled_gas");
                if (_gasT == null || _cloudT == null || _released == null || _ranOut == null || _gasPos == null || _gasPrefab == null || _fogPrefab == null || _sensor == null || _sensorRange == null || _setInhaling == null || _trigger == null || cloudStart == null || _psPlay == null || _psStop == null
                    || _gmPs == null || _psInside == null || _psMask == null || _psInVehicle == null || _psCaught == null || _psInhaled == null || _setInhaled == null)
                { _log.Error("GAS original SleepingGas / SleepGasCloud / AI / GasDetector members missing: the teammate's sleeping gas stays invisible on this PC"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.w114gas");
                _h.Patch(cloudStart, postfix: new HarmonyMethod(typeof(GasSync), "CloudStartPost"));
                _node.MessageReceived += OnMessage;
                _ok = true; Instance = this;
                _log.Info("GAS teammate sleeping gas shared (tool state 5 Hz + original fog clouds; each player's own respirator protects only that player)");
            }
            catch (Exception ex)
            {
                _log.Error("GAS init failed: shared sleeping gas disabled (rolled back)", ex);
                try { if (_h != null) _h.UnpatchSelf(); } catch { }
                _h = null; _ok = false;
            }
        }

        internal string ReadinessProblem() { return _ok ? null : "sleeping gas NOT READY (original members / hook)"; }

        Component Tool()
        {
            if (_tool != null) return _tool;
            if (Now < _nextFind) return null;
            _nextFind = Now + 5;
            // the player's own tool (child of the player rig; inactive while not held)
            foreach (var o in Resources.FindObjectsOfTypeAll(_gasT)) { var c = o as Component; if (c != null && c.gameObject.scene.IsValid()) { _tool = c; break; } }
            return _tool;
        }

        // ================================================================ sender
        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            int region = _world.LocalRegion;
            var tool = Tool();
            if (tool != null && _node.IsConnected && region != Regions.None)
            {
                bool on = tool.gameObject.activeInHierarchy && _released(tool) && !_ranOut(tool);
                if (on) _lastOnAt = now;
                if (on && now >= _nextSend || on != _wasReleased)
                {
                    _nextSend = now + 1.0 / GasRules.StateHz;
                    var p = _gasPos(tool); var pos = p != null ? p.position : tool.transform.position; var fwd = p != null ? p.forward : tool.transform.forward;
                    var s = _sensor(tool); float range = s != null ? _sensorRange(s) : 0f;
                    var m = new GasMessage { Kind = GasMessage.KindState, Slot = _world.LocalSlot, Flags = (byte)((on ? GasMessage.Released : 0) | (Inside() ? GasMessage.Inside : 0) | (_ranOut(tool) ? GasMessage.RanOut : 0)), Region = region, Seq = ++_seq, X = pos.x, Y = pos.y, Z = pos.z, Fx = fwd.x, Fy = fwd.y, Fz = fwd.z, Range = range };
                    _w.Reset(); m.Write(_w);
                    _node.Send(_w, on == _wasReleased ? DeliveryMethod.Unreliable : DeliveryMethod.ReliableOrdered, on == _wasReleased ? SessionNode.ChannelState : SessionNode.ChannelReliable);
                    _sent++;
                    if (on != _wasReleased) _log.Info("GAS local sleeping gas " + (on ? "released" : "closed") + " (sent to the teammate)");
                    _wasReleased = on;
                }
            }
            if (_gasReleased) InhaleTeammateGas(now, region);
            // receiver: the teammate's state goes stale (connection loss / region change) -> stop the particle
            if (_remoteOn && (now - _lastAt > GasRules.StaleSeconds || !_node.IsConnected)) { SetRemote(false); _log.Info("GAS teammate's gas stream stale: particle stopped"); }
        }

        UnityEngine.Object Ps() { var gm = _world.GameManagerObject; return gm != null ? _gmPs(gm) as UnityEngine.Object : null; }
        bool Inside() { var ps = Ps(); return ps != null && _psInside(ps); }

        // This PC's player in the teammate's released gas (GasRules.Inhale). Per frame only while that gas is released.
        void InhaleTeammateGas(double now, int region)
        {
            float add = 0f; var ps = Ps();
            if (now - _lastAt > GasRules.StaleSeconds || region != _gasRegion || !_node.IsConnected) _gasReleased = false;
            else if (ps != null)
            {
                if (!ReferenceEquals(_bodyOf, ps)) { _bodyOf = ps; _body = ((Component)ps).GetComponent<CharacterController>(); }
                float d = _body != null ? _body.bounds.SqrDistance(_remotePos) : (((Component)ps).transform.position - _remotePos).sqrMagnitude;
                add = GasRules.Inhale(true, now - _lastAt, d, _remoteRange, _gasInside, _psInside(ps), _psMask(ps), _psInVehicle(ps), DeathSync.LocalDown || _psCaught(ps), Time.deltaTime);
                if (add > 0f) { _setInhaled(ps, _psInhaled(ps) + add); _inhaledSeconds += Time.deltaTime; }
            }
            if (add > 0f != _inhaling) { _inhaling = add > 0f; _log.Info("GAS this player " + (_inhaling ? "inhales the teammate's gas (original rate, no respirator, range " + _remoteRange.ToString("0.0") + " m)" : "no longer inhales the teammate's gas")); }
        }

        static void CloudStartPost(object __instance)
        {
            var i = Instance; var c = __instance as Component; if (i == null || c == null) return;
            if (_replicaClouds.Remove(c.gameObject.GetInstanceID())) return;   // our copy of the teammate's cloud
            if (!i._wasReleased && Now - i._lastOnAt > 2.0) return;   // only clouds of this PC's own released tool (SleepingGas.Update IL_0201)
            try { i.SendCloud(c.transform.position); } catch (Exception ex) { i._log.Error("GAS cloud send failed", ex); }
        }

        void SendCloud(Vector3 pos)
        {
            int region = _world.LocalRegion;
            if (!_node.IsConnected || region == Regions.None) return;
            var m = new GasMessage { Kind = GasMessage.KindFog, Slot = _world.LocalSlot, Region = region, Seq = ++_seq, X = pos.x, Y = pos.y, Z = pos.z };
            _w.Reset(); m.Write(_w); _node.Send(_w, DeliveryMethod.ReliableOrdered, SessionNode.ChannelReliable);
            _cloudsSent++;
        }

        // ================================================================ receiver
        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (type != (byte)MsgType.PlayerGas || !_ok) return;
            _recv++;
            GasMessage m;
            if (!GasMessage.TryRead(r, out m)) { _malformed++; return; }
            if (!GasRules.Accept(m, _world.LocalSlot, _world.LocalRegion, _lastSeq, _haveSeq)) { _refused++; if (m.Kind == GasMessage.KindState && m.Region != _world.LocalRegion && _remoteOn) SetRemote(false); return; }
            try
            {
                if (m.Kind == GasMessage.KindState) OnState(m); else OnCloud(m);
            }
            catch (Exception ex) { _log.Error("GAS apply failed", ex); }
        }

        void OnState(GasMessage m)
        {
            _lastSeq = m.Seq; _haveSeq = true; _lastAt = Now;
            _remotePos = new Vector3(m.X, m.Y, m.Z); _remoteRange = GasRules.ClampRange(m.Range);
            bool on = m.IsReleased;
            _gasReleased = on; _gasInside = (m.Flags & GasMessage.Inside) != 0; _gasRegion = m.Region;
            if (!on && _inhaling) { _inhaling = false; _log.Info("GAS this player no longer inhales the teammate's gas"); }
            var tool = Tool();
            if (_particle == null && on && tool != null)
            {
                var prefab = _gasPrefab(tool);
                if (prefab != null) { _particle = UnityEngine.Object.Instantiate(prefab, _remotePos, Quaternion.LookRotation(new Vector3(m.Fx, m.Fy, m.Fz).sqrMagnitude > 0.01f ? new Vector3(m.Fx, m.Fy, m.Fz) : Vector3.forward)); _ps = _psT != null ? _particle.GetComponent(_psT) : null; _remoteOn = true; _log.Info("GAS teammate released sleeping gas: original Gas_Prefab shown"); }
            }
            if (_particle != null)
            {
                _particle.transform.position = _remotePos;
                var f = new Vector3(m.Fx, m.Fy, m.Fz); if (f.sqrMagnitude > 0.01f) _particle.transform.rotation = Quaternion.LookRotation(f);
                if (on != _remoteOn) SetRemote(on);
            }
            if (on) ToolSensor();
        }

        void SetRemote(bool on)
        {
            _remoteOn = on;
            if (_ps != null) { try { (on ? _psPlay : _psStop).Invoke(_ps, null); } catch (Exception ex) { _log.Error("GAS particle " + (on ? "Play" : "Stop") + " failed", ex); } }
        }

        // SleepingGas.Update IL_00a8..IL_013c with the teammate's tool pose and SensorRange
        void ToolSensor()
        {
            if (_remoteRange <= 0f) return;
            int n = Physics.OverlapSphereNonAlloc(_remotePos, _remoteRange, _hits, ~0, QueryTriggerInteraction.Collide);
            for (int k = 0; k < n; k++)
            {
                var col = _hits[k]; if (col == null) continue;
                var go = col.gameObject;
                if (go.CompareTag("NPC"))
                {
                    var ai = go.GetComponent(_aiT); if (ai == null) continue;
                    if (!GasRules.ToolAffectsNpc(NerWorld.IsObserved(ai), Vector3.Distance(go.transform.position, _remotePos), _remoteRange, true)) continue;
                    _setInhaling(ai, true); _npcGassed++;
                }
                else if (go.CompareTag("Gas_Detector"))
                {
                    var d = go.GetComponent(_detT); if (d == null) continue;
                    _trigger.Invoke(d, null); _detectors++;
                }
            }
        }

        void OnCloud(GasMessage m)
        {
            var pos = new Vector3(m.X, m.Y, m.Z);
            if (_haveSeq && Now - _lastAt < 10 && Vector3.Distance(pos, _remotePos) > GasRules.MaxFogDistance) { _refused++; return; }
            var tool = Tool(); var prefab = tool != null ? _fogPrefab(tool) : null;
            if (prefab == null) { _refused++; return; }
            var go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.identity);
            _replicaClouds.Add(go.GetInstanceID());
            _cloudsMade++;
        }

        internal string Stats { get { return "GAS_STATS sent " + _sent + " cloudsSent " + _cloudsSent + " recv " + _recv + " cloudsMade " + _cloudsMade + " npcGassed " + _npcGassed + " detectors " + _detectors + " inhaled " + _inhaledSeconds.ToString("0.0") + " s refused " + _refused + " malformed " + _malformed + (_tool == null ? " (own tool not found yet)" : ""); } }

        public void Dispose()
        {
            if (Instance == this) Instance = null;
            if (_ok) _node.MessageReceived -= OnMessage;
            try { if (_h != null) _h.UnpatchSelf(); } catch { }
            _h = null; _ok = false;
            if (_particle != null) UnityEngine.Object.Destroy(_particle);
            _replicaClouds.Clear();
        }
    }
}
