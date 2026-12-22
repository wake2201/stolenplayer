// 0.1.8 shared garage lift, Unity side (facts, rules, record: src/Shared/Workshop.cs).
//   CMS_Car.Use(true), Moveliftcar.Interact      prefix: host-committed first; the PC that asked runs the original (camera sequence, sound)
//   CMS_Manager.StartMinigame / MinigameOff      postfix: this player is dismantling / finished
//   CMS_Manager.CalculateTotalValue              postfix: the original's CarCompleted_<car> becomes shared
// The other PC runs the same originals: CMS_Car.Use(false) (the game's own load path, no camera sequence) and Moveliftcar.Interact.
// Cost: one registry head compare per frame; the two garage objects are searched once per hideout load; a 2 Hz check only at the hideout.
using System;
using System.Collections.Generic;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class LiftSync : IDisposable
    {
        static LiftSync _inst; static bool _applying;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly StolenCarSync _cars; readonly bool _host; readonly Harmony _h; readonly bool _ok;
        static Type _carT, _mgrT; static Func<object, string> _key; static Func<object, object> _carMgr, _edits, _assigned, _lift; static Func<object, bool> _onLift, _up, _goingUp, _goingDown, _minigame;
        static Action<object, bool> _use; static Action<object> _interact, _off; static Func<string, int> _getInt; static Action<string, int> _setInt; static Func<string, string> _getStr; static Action<string, string> _setStr;
        LiftBook _book = new LiftBook(); int _campaign = -1; uint _head = uint.MaxValue, _epoch, _rev = uint.MaxValue; object _gm; UnityEngine.Object _mgr; readonly List<UnityEngine.Object> _models = new List<UnityEngine.Object>(); double _next; bool _working; long _shown, _refused;
        sealed class Ask { public uint Id; public LiftRequest Req; public object Target; public double At; }
        Ask _ask;

        public bool Ready { get { return _ok; } }
        static double Now { get { return Time.realtimeSinceStartup; } }
        bool Live { get { return _node.IsConnected && _world.Synced; } }

        public LiftSync(SessionNode node, InstanceLog log, WorldSync world, StolenCarSync cars)
        {
            _node = node; _log = log; _world = world; _cars = cars; _host = node.Role == Role.Host; _h = new Harmony("ts2mp.lift");
            _carT = AccessTools.TypeByName("CMS_Car"); _mgrT = AccessTools.TypeByName("CMS_Manager"); var lift = AccessTools.TypeByName("Moveliftcar"); var sp = AccessTools.TypeByName("SPrefs");
            if (cars == null || _carT == null || _mgrT == null || lift == null || sp == null) { _log.Warn("LIFT original types not found: the garage lift stays per PC"); return; }
            _key = Fast.Getter<string>(_carT, "carName_forPref"); _carMgr = Fast.Getter<object>(_carT, "CMS"); _edits = Fast.Getter<object>(_carT, "all_edit_scripts"); _onLift = Fast.Getter<bool>(_carT, "isOnLift"); _use = Fast.Call<bool>(_carT, "Use");
            _assigned = Fast.Getter<object>(_mgrT, "assignedCar"); _lift = Fast.Getter<object>(_mgrT, "liftScript"); _minigame = Fast.Getter<bool>(_mgrT, "minigameOn"); _off = Fast.Call0(_mgrT, "MinigameOff");
            _up = Fast.Getter<bool>(lift, "isLifted"); _goingUp = Fast.Getter<bool>(lift, "goingUp"); _goingDown = Fast.Getter<bool>(lift, "goingDown"); _interact = Fast.Call0(lift, "Interact");
            var gi = AccessTools.Method(sp, "GetInt", new[] { typeof(string) }); var si = AccessTools.Method(sp, "SetInt", new[] { typeof(string), typeof(int) }); var gs = AccessTools.Method(sp, "GetString", new[] { typeof(string) }); var ss = AccessTools.Method(sp, "SetString", new[] { typeof(string), typeof(string) });
            foreach (var o in new object[] { _key, _carMgr, _edits, _onLift, _use, _assigned, _lift, _minigame, _off, _up, _goingUp, _goingDown, _interact, gi, si, gs, ss }) if (o == null) { _log.Warn("LIFT original members not found: the garage lift stays per PC"); return; }
            _getInt = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), gi); _setInt = (Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), si);
            _getStr = (Func<string, string>)Delegate.CreateDelegate(typeof(Func<string, string>), gs); _setStr = (Action<string, string>)Delegate.CreateDelegate(typeof(Action<string, string>), ss);
            _inst = this;
            P(_carT, "Use", "UsePre", null); P(lift, "Interact", "MovePre", null); P(_mgrT, "StartMinigame", null, "WorkPost"); P(_mgrT, "MinigameOff", null, "WorkPost"); P(_mgrT, "CalculateTotalValue", null, "ValuePost");
            if (_host) W933Router.Lift = HostProposal; else W933Router.LiftResult = OnResult;
            _ok = true; _log.Info("LIFT shared: car on the lift, lift position and finished cars (host-committed)");
        }

        void P(Type t, string m, string pre, string post)
        {
            var o = AccessTools.Method(t, m); if (o == null) throw new MissingMethodException(t.Name, m);
            _h.Patch(o, pre != null ? new HarmonyMethod(typeof(LiftSync), pre) : null, post != null ? new HarmonyMethod(typeof(LiftSync), post) : null);
        }

        public void Dispose() { if (_inst == this) { _inst = null; W933Router.Lift = null; W933Router.LiftResult = null; } _h.UnpatchSelf(); }

        static int IndexOf(object model) { if ((UnityEngine.Object)model == null) return -1; string k = _key(model); foreach (var c in StolenCarCatalog.All) if (c.PartKey != null && c.PartKey == k) return c.Index; return -1; }

        // ---------------- original hooks ----------------
        static bool UsePre(object __instance, bool playSeq)
        {
            var i = _inst; if (i == null || _applying) return true;
            try
            {
                if (_onLift(__instance)) return false;                              // already there: a second Use would overwrite the car's own place (savePos)
                int c = IndexOf(__instance); if (!playSeq || c < 0) return true;    // the original's load path
                return i.Try(new LiftRequest { Op = LiftOp.Place, Car = (byte)c }, __instance);
            }
            catch (Exception ex) { i._log.Error("LIFT place hook failed (original runs)", ex); return true; }
        }
        static bool MovePre(object __instance)
        {
            var i = _inst; if (i == null || _applying || _goingUp(__instance) || _goingDown(__instance)) return true;
            try
            {
                int c = i._mgr != null ? IndexOf(_assigned(i._mgr)) : -1; if (c < 0) return true;
                return i.Try(new LiftRequest { Op = LiftOp.Move, Car = (byte)c, Value = (byte)(_up(__instance) ? 0 : 1) }, __instance);
            }
            catch (Exception ex) { i._log.Error("LIFT move hook failed (original runs)", ex); return true; }
        }
        static void WorkPost(object __instance)
        {
            var i = _inst; if (i == null) return; bool on = _minigame(__instance); if (on == i._working) return; i._working = on;
            int c = IndexOf(_assigned(__instance)); if (c >= 0) i.Send(new LiftRequest { Op = LiftOp.Work, Car = (byte)c, Value = (byte)(on ? 1 : 0) });
        }
        static void ValuePost(object __instance)
        {
            var i = _inst; if (i == null) return; int c = IndexOf(_assigned(__instance));
            if (c >= 0 && (i._book.Completed & (1 << c)) == 0 && _getInt(LiftBook.CompletedKey(StolenCarCatalog.All[c])) == 1) i.Send(new LiftRequest { Op = LiftOp.Completed, Car = (byte)c });
        }

        // true = the original runs now
        bool Try(LiftRequest q, object target)
        {
            if (_host) { if (_campaign < 0) return true; var code = Step(1, q); return code == ProposalCode.Accepted || code == ProposalCode.Unchanged; }
            if (!Live || _ask != null) return false;
            _ask = new Ask { Req = q, Target = target, At = Now }; _ask.Id = Propose(q); return false;
        }
        void Send(LiftRequest q) { if (_host) { if (_campaign >= 0) Step(1, q); } else if (Live) Propose(q); }
        uint Propose(LiftRequest q) { return _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.LiftReport, Value = q.ToBytes() }); }

        // ---------------- host ----------------
        ProposalCode Step(byte slot, LiftRequest q)
        {
            string why; var code = _book.Apply(q, slot, _cars.Book, _world.Host.RegionOf(slot) == TravelRules.Hideout, out why);
            if (code == ProposalCode.Accepted) Publish(); else if (code != ProposalCode.Unchanged) _refused++;
            if (q.Op != LiftOp.Work || why != null) _log.Info("LIFT P" + slot + " " + q + " -> " + code + (why != null ? " (" + why + ")" : "")); return code;
        }
        ProposalCode HostProposal(byte slot, StateEntry p)
        {
            LiftRequest q; if (!LiftRequest.TryParse(p.Value, out q)) return ProposalCode.Invalid; if (_campaign < 0) return ProposalCode.Busy;
            var code = Step(slot, q); if (code == ProposalCode.Accepted) { Keys(); _next = 0; } return code;
        }
        void Publish() { _world.Host.CommitW9(0, WorldKeys.LiftKey, _book.ToBytes()); _world.FlushOutbox(); }

        // ---------------- Player 2 ----------------
        bool OnResult(uint id, ProposalCode code)
        {
            var a = _ask; if (a == null || a.Id != id) return false; _ask = null; _next = 0;
            if (code != ProposalCode.Accepted && code != ProposalCode.Unchanged) { _refused++; _log.Info("LIFT " + a.Req + " not possible: " + code); return true; }
            if ((UnityEngine.Object)a.Target == null || !((Component)a.Target).gameObject.activeInHierarchy) return true;   // the check below shows the committed state
            _applying = true;
            try
            {
                if (a.Req.Op == LiftOp.Place) { if (!_onLift(a.Target)) _use(a.Target, true); }
                else if (_up(a.Target) != (a.Req.Value != 0)) _interact(a.Target);
            }
            finally { _applying = false; }
            return true;
        }

        // ---------------- both PCs ----------------
        public void Update()
        {
            if (!_ok) return; var gm = _world.GameManagerObject; double now = Now;
            if (!ReferenceEquals(gm, _gm)) { _gm = gm; _mgr = null; _models.Clear(); _next = now + 1; if (_working) { _working = false; if (_host && _book.Leave(false, true)) Publish(); } }
            if (gm == null) return;
            if (_host)
            {
                if (_cars.Campaign != _campaign) { _campaign = _cars.Campaign; var w = _book.Working; _book = LiftBook.FromKeys(_getStr("CurrentCarOnLift"), _getInt, _cars.Book); _book.Working = w; _log.Info("LIFT campaign: " + _book); Publish(); }
            }
            else
            {
                var reg = _world.Registry; if (reg == null || !_world.Synced) return;
                if (_ask != null && now - _ask.At > 3.0) _ask = null;
                if (reg.HeadRev != _head || reg.Epoch != _epoch)
                {
                    _head = reg.HeadRev; _epoch = reg.Epoch; var e = reg.Get(StateScope.Session, 0, WorldKeys.LiftKey); LiftBook b;
                    if (e != null && e.Rev != _rev && LiftBook.TryParse(e.Value, out b)) { _rev = e.Rev; _book = b; Keys(); _next = 0; }
                }
            }
            if (now < _next) return; _next = now + 0.5;
            if (_host && _campaign >= 0 && _book.Leave(_world.Host.RegionOf(1) == TravelRules.Hideout, _world.Host.RegionOf(2) == TravelRules.Hideout)) Publish();
            if (_world.LocalRegion == TravelRules.Hideout && (_campaign >= 0 || _rev != uint.MaxValue)) Show();
        }

        // The keys every original Start reads.
        void Keys()
        {
            string on = _book.Car >= 0 ? StolenCarCatalog.All[_book.Car].PartKey : ""; if (_getStr("CurrentCarOnLift") != on && _book.Car >= 0) _setStr("CurrentCarOnLift", on);
            foreach (var c in StolenCarCatalog.All) if ((_book.Completed & (1 << c.Index)) != 0 && _getInt(LiftBook.CompletedKey(c)) != 1) _setInt(LiftBook.CompletedKey(c), 1);
        }

        void Show()
        {
            if (_mgr == null)
            {
                _mgr = UnityEngine.Object.FindObjectOfType(_mgrT); if (_mgr == null) { _next = Now + 5; return; }   // garage not bought / not active
                _models.Clear(); _models.AddRange(UnityEngine.Object.FindObjectsOfType(_carT, true));
            }
            if (_ask != null || _book.Car < 0) return;
            var on = _assigned(_mgr);
            if (IndexOf(on) != _book.Car)
            {
                foreach (var m in _models)
                {
                    if (m == null || IndexOf(m) != _book.Car || !((Component)m).gameObject.activeInHierarchy || (UnityEngine.Object)_carMgr(m) == null || _edits(m) == null) continue;   // not started yet: tried again
                    _applying = true; try { if (_minigame(_mgr)) _off(_mgr); _use(m, false); } finally { _applying = false; }
                    _shown++; _log.Info("LIFT " + StolenCarCatalog.All[_book.Car].Name + " put on the lift (other player)"); break;
                }
                return;
            }
            var lift = _lift(_mgr); if ((UnityEngine.Object)lift == null || _goingUp(lift) || _goingDown(lift) || _up(lift) == _book.Up) return;
            _applying = true; try { _interact(lift); } finally { _applying = false; } _shown++;
        }

        public string Stats { get { return "LIFT " + _book + " | shown " + _shown + " refused " + _refused; } }
    }
}
