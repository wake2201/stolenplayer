// 0.1.3: one associate for both players, Unity side (rules / codec: src/Shared/Associate.cs).
// Original types: CodenameAI (MainScene "Codename", PlayerScript.codenameAI), ActivateAssociateJail (Jail), PlayerScript.InviteThief.
// Owner PC: original Update unchanged, ~15 state messages/s (30 B, unreliable) while the teammate is in the same region.
// Other PC: the same original object is active, its Update / OnTriggerEnter / SendOff do not run, RichAI is off, tag "Untagged"
// (the original menu belongs to the owner); position, facing and the original clips follow the owner's state.
// The record ends when the owner's object goes inactive (original SendOff / leaving), the owner leaves the region or disconnects.
// Cost: one registry read per registry revision; no scene search; nothing is allocated per frame.
using System;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class AssociateSync : IDisposable
    {
        static AssociateSync _inst;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly VehicleSync _vehicles; readonly bool _host; readonly Harmony _h;
        Func<object, object> _gmPs, _psAssoc, _anim, _rich, _curVeh, _mask, _foot, _clips, _sneakClips; Func<object, bool> _inCar, _sneak; Func<object, Transform> _seat; Action<object, bool> _setInCar, _setFollowing;
        readonly Func<object, string>[] _clip = new Func<object, string>[AssociateState.AnimFields.Length]; readonly string[] _names = new string[AssociateState.AnimFields.Length];
        readonly NetDataWriter _w = new NetDataWriter();
        object _jail; bool _fresh; Func<object, bool> _activated; Action<object, bool> _setActivated, _setVoice; Func<object, Transform> _bail;
        object _ps; Component _c; Animation _an; Behaviour _ra; Transform _maskT; AudioSource _footSrc; AudioClip[] _fc, _sc;
        AssociateMode _mode = AssociateMode.Local; AssociateRecord _rec; int _region = Regions.None; uint _head = uint.MaxValue, _seq, _rxSeq; bool _hasRx, _ok, _applying, _freeCtx;
        double _claimAt = -1, _claimTry, _nextSend, _goneAt = -1, _rxAt; AssociateOp _claimOp; AssociateState _rx; int _shown = -1; float _step;
        long _sent, _recv, _dropped, _claims;

        public bool Ready { get { return _ok; } }
        static double Now { get { return Time.realtimeSinceStartup; } }

        public AssociateSync(SessionNode node, InstanceLog log, WorldSync world, VehicleSync vehicles)
        {
            _node = node; _log = log; _world = world; _vehicles = vehicles; _host = node.Role == Role.Host; _h = new Harmony("ts2mp.associate");
            var t = AccessTools.TypeByName("CodenameAI"); var ps = AccessTools.TypeByName("PlayerScript"); var car = AccessTools.TypeByName("CarController"); var jail = AccessTools.TypeByName("ActivateAssociateJail");
            if (t == null || ps == null || car == null || jail == null) { _log.Warn("ASSOCIATE original types not found: the associate stays per PC"); return; }
            var gmT = AccessTools.TypeByName("GameManager"); _gmPs = gmT != null ? Fast.Getter<object>(gmT, "PS") : null;
            _psAssoc = Fast.Getter<object>(ps, "codenameAI"); _curVeh = Fast.Getter<object>(ps, "current_vehicle"); _seat = Fast.Getter<Transform>(car, "associateSitPos");
            _anim = Fast.Getter<object>(t, "thisAnim"); _rich = Fast.Getter<object>(t, "richAI"); _mask = Fast.Getter<object>(t, "mask"); _foot = Fast.Getter<object>(t, "footstepSource");
            _clips = Fast.Getter<object>(t, "footClips"); _sneakClips = Fast.Getter<object>(t, "sneakClips");
            _inCar = Fast.Getter<bool>(t, "isInCar"); _sneak = Fast.Getter<bool>(t, "isSneaking"); _setInCar = Fast.Setter<bool>(t, "isInCar"); _setFollowing = Fast.Setter<bool>(t, "following");
            bool clips = true; for (int i = 0; i < _clip.Length; i++) { _clip[i] = Fast.Getter<string>(t, AssociateState.AnimFields[i]); clips &= _clip[i] != null; }
            _activated = Fast.Getter<bool>(jail, "activatedHer"); _setActivated = Fast.Setter<bool>(jail, "activatedHer"); _setVoice = Fast.Setter<bool>(jail, "playVoice"); _bail = Fast.Getter<Transform>(jail, "bailCellObject");
            var upd = AccessTools.Method(t, "Update", Type.EmptyTypes); var en = AccessTools.Method(t, "OnEnable", Type.EmptyTypes); var trig = AccessTools.Method(t, "OnTriggerEnter"); var off = AccessTools.Method(t, "SendOff", Type.EmptyTypes);
            var enter = AccessTools.Method(t, "EnterCar", Type.EmptyTypes); var ju = AccessTools.Method(jail, "Update", Type.EmptyTypes);
            if (!clips || _gmPs == null || _psAssoc == null || _curVeh == null || _seat == null || _anim == null || _rich == null || _inCar == null || _sneak == null || _setInCar == null || _setFollowing == null || upd == null || en == null || trig == null || off == null || enter == null || ju == null)
            { _log.Warn("ASSOCIATE original members not found: the associate stays per PC"); return; }
            _inst = this;
            HarmonyMethod gate = new HarmonyMethod(typeof(AssociateSync), "OwnRun");
            _h.Patch(upd, prefix: gate); _h.Patch(trig, prefix: gate); _h.Patch(off, prefix: gate);
            _h.Patch(enter, prefix: new HarmonyMethod(typeof(AssociateSync), "EnterPre")); _h.Patch(en, postfix: new HarmonyMethod(typeof(AssociateSync), "EnablePost"));
            _h.Patch(ju, prefix: new HarmonyMethod(typeof(AssociateSync), "JailPre"), finalizer: new HarmonyMethod(typeof(AssociateSync), "JailFin"));
            if (_host) _world.Host.AssociateOpener = () => { var c = WorldCensus.Instance; return c != null ? c.AssociateOpener(_world.Host) : (byte)0; };
            _node.MessageReceived += OnMessage; _ok = true;
            _log.Info("ASSOCIATE shared: one owner per region (host-committed), the original CodenameAI runs only on the owner's PC");
        }

        public void Dispose()
        {
            if (_ok) _node.MessageReceived -= OnMessage;
            _ok = false; if (_inst == this) _inst = null;
            if (_host && _world.Host != null) _world.Host.AssociateOpener = null;
            if (_mode == AssociateMode.Replica || _mode == AssociateMode.Hold) Leave();
            _h.UnpatchSelf();
        }

        // ---------------- original hooks ----------------
        static bool Mine(object c) { var i = _inst; return i != null && i._ok && ReferenceEquals(i._c, c); }
        static bool OwnRun(object __instance) { return !Mine(__instance) || _inst._mode == AssociateMode.Local || _inst._mode == AssociateMode.Owner; }
        // CodenameAI.Update IL_0b82..IL_0bc5: she takes associateSitPos; a human passenger is already sitting there
        static bool EnterPre(object __instance) { return !Mine(__instance) || AssociateRules.MayTakeSeat(_inst.HumanPassenger()); }
        static void JailPre(object __instance) { var i = _inst; if (i != null) { i._freeCtx = true; i._jail = __instance; } }
        static Exception JailFin(Exception __exception) { if (_inst != null) _inst._freeCtx = false; return __exception; }
        static void EnablePost(object __instance)
        {
            var i = _inst; if (i == null || !i._ok || i._applying) return;
            try { i.Activated(__instance as Component); } catch (Exception ex) { i._log.Error("ASSOCIATE activation hook failed", ex); }
        }

        void Activated(Component c)
        {
            if (c == null) return;
            Bind(c); _claimOp = _freeCtx ? AssociateOp.Freed : AssociateOp.Invited; _claimAt = Now; _claimTry = 0; _head = uint.MaxValue;
            _log.Info("ASSOCIATE " + (_freeCtx ? "freed from her cell" : "invited") + " on this PC in " + Regions.Name(_world.LocalRegion));
            if (_world.Synced && _node.IsConnected) { Refresh(); SetMode(Decide()); }
        }

        void Bind(Component c)
        {
            if (ReferenceEquals(_c, c)) return;
            _c = c; _an = _anim(c) as Animation; _ra = _rich(c) as Behaviour; var m = _mask != null ? _mask(c) as Component : null; _maskT = m != null ? m.transform : null;
            _footSrc = _foot != null ? _foot(c) as AudioSource : null; _fc = _clips != null ? _clips(c) as AudioClip[] : null; _sc = _sneakClips != null ? _sneakClips(c) as AudioClip[] : null;
            for (int i = 0; i < _clip.Length; i++) _names[i] = _clip[i](c);
            _mode = AssociateMode.Local; _shown = -1;
        }

        // ---------------- frame ----------------
        bool Live { get { return _node.IsConnected && _world.Synced; } }
        bool Active { get { return _c != null && _c.gameObject.activeInHierarchy; } }
        AssociateMode Decide() { return AssociateRules.Mode(Live, _rec.Owner, _world.LocalSlot, Active, _claimAt < 0 ? -1 : Now - _claimAt); }

        void Refresh()
        {
            var reg = _world.Registry; int region = _world.LocalRegion;
            bool entered = region != _region;
            if (entered) { _region = region; _head = uint.MaxValue; _hasRx = false; _jail = null; }
            if (reg == null || region == Regions.None) { _rec = default(AssociateRecord); return; }
            if (reg.HeadRev == _head) return;
            _head = reg.HeadRev; var e = reg.Get(StateScope.Region, region, WorldKeys.Associate); AssociateRecord r;
            if (e == null || !AssociateRecord.TryParse(e.Value, out r)) r = default(AssociateRecord);
            if (r.Owner != _rec.Owner || r.Gen != _rec.Gen) { _hasRx = false; _fresh = !entered && r.Owner != 0; _log.Info("ASSOCIATE " + Regions.Name(region) + ": " + (r.Owner == 0 ? "nobody's" : "with P" + r.Owner) + " (generation " + r.Gen + ")"); }
            _rec = r;
        }

        public void Update()
        {
            if (!_ok) return;
            var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) as UnityEngine.Object : null;
            if (!ReferenceEquals(ps, _ps)) { _ps = ps; _region = Regions.None; _c = null; _mode = AssociateMode.Local; _claimAt = -1; _goneAt = -1; _hasRx = false; }
            if (ps == null) return;
            if (_c == null) { var c = _psAssoc(ps) as Component; if (c == null) return; Bind(c); }
            Refresh(); double now = Now;
            bool active = Active;
            if (Live && _region != Regions.None)
            {
                if (_mode != AssociateMode.Replica && active && _rec.Owner == 0 && _claimAt < 0) { _claimAt = now; _claimOp = AssociateOp.Invited; }   // she was here before the session / the record ended
                if (_claimAt >= 0 && _rec.Owner != 0) _claimAt = -1;
                if (_claimAt >= 0 && active && now >= _claimTry) { _claimTry = now + AssociateRules.RetrySeconds; Send(_claimOp); }
                if (_rec.Owner == _world.LocalSlot && !active) { if (_goneAt < 0) _goneAt = now; else if (now - _goneAt > AssociateRules.GoneSeconds) { _goneAt = now; Send(AssociateOp.Gone); } }
                else _goneAt = -1;
            }
            SetMode(Decide());
            if (_mode == AssociateMode.Owner && active)
            {
                if (_inCar(_c) && !AssociateRules.MayTakeSeat(HumanPassenger())) LeaveSeat();
                if (now >= _nextSend) { _nextSend = now + AssociateRules.SendSeconds; SendState(); }
            }
            else if (_mode == AssociateMode.Replica) Show(now);
        }

        void Send(AssociateOp op)
        {
            var q = new AssociateRequest { Op = op, Region = _region }; _claims++;
            if (_host) { string why; var code = _world.Host.AssociateClaim(_world.LocalSlot, q, out why); _world.FlushOutbox(); _log.Info("ASSOCIATE host " + op + " -> " + code + " (" + why + ")"); _head = uint.MaxValue; Refresh(); return; }
            _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 0, Key = WorldKeys.AssociateClaim, Value = q.ToBytes() });
        }

        void SetMode(AssociateMode m)
        {
            if (m == _mode) return;
            var old = _mode; _mode = m;
            _log.Info("ASSOCIATE " + old + " -> " + m + " in " + Regions.Name(_region));
            if (m == AssociateMode.Replica)
            {
                _hasRx = false; _shown = -1; _rxAt = Now;
                if (_ra != null) _ra.enabled = false;
                _c.transform.tag = "Untagged";
            }
            else if (old == AssociateMode.Replica) Leave();
        }

        // Replica ends: the owner's companion is gone here too (own companion: the object is simply inactive as in the original scene).
        void Leave()
        {
            if (_c == null) return;
            if (_ra != null) _ra.enabled = true;
            _setInCar(_c, false); _setFollowing(_c, true);
            if (_c.gameObject.activeSelf && _mode != AssociateMode.Owner) _c.gameObject.SetActive(false);
            else if (_mode == AssociateMode.Owner) _c.transform.tag = "Codename";
        }

        void LeaveSeat()   // original CodenameAI.ExitCar
        {
            _setInCar(_c, false); _setFollowing(_c, true); _c.transform.tag = "Codename"; if (_ra != null) _ra.enabled = true;
            _log.Info("ASSOCIATE leaves the passenger seat to the teammate and follows on foot");
        }

        byte HumanPassenger()
        {
            var car = _ps != null ? _curVeh(_ps) as Component : null; if (car == null || _vehicles == null) return 0;
            return _vehicles.PassengerOf(car);
        }

        // ---------------- owner -> other PC ----------------
        void SendState()
        {
            var p = _c.transform.position; int best = 0; float w = -1f;
            if (_an != null && _an.gameObject.activeInHierarchy)
                for (int i = 0; i < _names.Length; i++) { var st = _names[i] != null ? _an[_names[i]] : null; if (st != null && st.enabled && st.weight > w) { w = st.weight; best = i; } }
            var s = new AssociateState { Region = _region, Gen = _rec.Gen, Seq = ++_seq, Pos = new Vec3(p.x, p.y, p.z), Yaw = _c.transform.eulerAngles.y, Anim = (byte)best, InCar = _inCar(_c), Sneak = _sneak(_c), Mask = _maskT != null && _maskT.gameObject.activeSelf };
            _w.Reset(); s.Write(_w); _node.Send(_w, DeliveryMethod.Unreliable, SessionNode.ChannelState); _sent++;
        }

        void OnMessage(NetPeer peer, byte type, NetPacketReader r)
        {
            if (type != (byte)MsgType.Associate || !_ok) return;
            AssociateState s; if (!AssociateState.TryRead(r, out s)) { _dropped++; return; }
            if (_mode != AssociateMode.Replica || s.Region != _region || s.Gen != _rec.Gen || (_hasRx && !SnapshotValidation.IsNewer(s.Seq, _rxSeq))) { _dropped++; return; }
            bool first = !_hasRx; _rx = s; _rxSeq = s.Seq; _hasRx = true; _rxAt = Now; _recv++;
            if (first && _fresh) FreedHere();
            if (first) _c.transform.SetPositionAndRotation(new Vector3(s.Pos.X, s.Pos.Y, s.Pos.Z), Quaternion.Euler(0f, s.Yaw, 0f));
        }

        // Player 2 opened her cell and the shared story step arrived here before this PC's ActivateAssociateJail.Update saw the open door:
        // its remaining original effects (IL_0054, IL_0070, IL_00d5: bail bed no longer usable, her voice line) without a second step.
        void FreedHere()
        {
            _fresh = false; var j = _jail as Component; if (j == null || _region != JailRules.JailRegion || _activated == null || _setActivated == null || _setVoice == null || _activated(j)) return;
            _setActivated(j, true); _setVoice(j, true); var b = _bail != null ? _bail(j) : null; if (b != null) b.tag = "Untagged";
        }

        void Show(double now)
        {
            if (!_hasRx) return;
            if (!_c.gameObject.activeSelf) { _applying = true; try { _c.gameObject.SetActive(true); } finally { _applying = false; } if (_ra != null) _ra.enabled = false; _c.transform.tag = "Untagged"; }
            var t = _c.transform; Transform seat = _rx.InCar && _vehicles != null ? _vehicles.RemoteDrivenSeat(_seat) : null;
            if (seat != null) { t.position = seat.position; t.rotation = seat.rotation; }
            else
            {
                var goal = new Vector3(_rx.Pos.X, _rx.Pos.Y, _rx.Pos.Z); float d = Vector3.Distance(t.position, goal), k = 1f - Mathf.Exp(-12f * Time.deltaTime);
                t.position = d > AssociateRules.SnapDistance ? goal : Vector3.Lerp(t.position, goal, k);
                t.rotation = Quaternion.Slerp(t.rotation, Quaternion.Euler(0f, _rx.Yaw, 0f), k);
            }
            if (_an != null)
            {
                if (!_an.gameObject.activeSelf) { _an.gameObject.SetActive(true); _shown = -1; }
                if (_shown != _rx.Anim) { _shown = _rx.Anim; if (!string.IsNullOrEmpty(_names[_shown])) _an.CrossFade(_names[_shown], 0.3f); }
            }
            if (_maskT != null && _maskT.gameObject.activeSelf != _rx.Mask) _maskT.gameObject.SetActive(_rx.Mask);
            // original foot timer: walking / sneaking / carrying 1x, running 2x, one clip per 0.5 (IL_0a63, IL_0b6f, IL_086a..IL_08cc)
            if (_rx.InCar || _shown < 1 || _shown == 4 || _shown == 6 || _footSrc == null) { _step = 0f; return; }
            _step += Time.deltaTime * (_shown == 2 ? 2f : 1f); if (_step <= 0.5f) return;
            _step = 0f; var set = _rx.Sneak ? _sc : _fc; _footSrc.volume = _rx.Sneak ? 0.1f : 0.3f;
            if (set != null && set.Length > 0) _footSrc.PlayOneShot(set[UnityEngine.Random.Range(0, set.Length)]);
        }

        public string Stats { get { return "ASSOCIATE_STATS mode " + _mode + " owner P" + _rec.Owner + " gen " + _rec.Gen + " claims " + _claims + " sent " + _sent + " recv " + _recv + " dropped " + _dropped; } }
    }
}
