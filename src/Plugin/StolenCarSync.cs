// 0.1.3 stolen campaign cars, Unity side (facts, catalog, rules: src/Shared/StolenCars.cs).
//   PlayerScript.OpenTownSelectionNoDelay  prefix / postfix: delivery
//   Inventory.Sell_Item_NewSystem          prefix / postfix: sale of an ItemID.isCar entry
//   CMS_Part.PartDisabled(true)            prefix / postfix: a part taken off on the lift
// Player 1: the original runs, the host book follows. Player 2: proposed, then the original runs once after the commit (delivery, sale);
// a removed part goes to the shared locker on the host and disappears on both PCs through the original CMS_Part.AssignPrefs.
// 0.1.8: the theft (TheftSync) and the drive in the region (VehicleSync.Stolen) are shared too.
// Cost: one registry head compare per frame; scene searches only after a committed change; 0 allocations otherwise.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class StolenCarSync : IDisposable
    {
        static StolenCarSync _inst;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host; readonly Harmony _h; readonly bool _ok;
        static Func<object, object> _gmPs, _gmCars, _carList, _curVeh, _button, _btnItem, _screws, _partItem, _parts, _lift; static Func<object, bool> _garage, _opened, _caught, _playerCar, _followed, _noGarage, _isCar, _selling, _shop, _removed, _junk;
        static Func<object, string> _carName, _soldName, _itemName, _homeName, _cmsKey, _pref; static Func<object, GameObject> _homeObj; static Func<object, int> _itemId; static Action<object, bool> _setSold;
        static Type _carT, _homeT, _cmsT, _liftT; static MethodInfo _deliver, _assign, _total; static Action<object, bool> _sell; static Func<string, int> _getInt; static Action<string, int> _setInt;
        StolenCarBook _book = new StolenCarBook(), _shown; uint _head = uint.MaxValue, _epoch, _nonce = (uint)Environment.TickCount; object _gm; double _readAt = -1, _retryAt = -1; bool _resume, _haveBook;
        sealed class Pending { public StolenCarRequest Req; public object Vehicle, Inv, Button; public double At; public bool Dead; }
        readonly Dictionary<uint, Pending> _pending = new Dictionary<uint, Pending>(); readonly Dictionary<uint, ProposalCode> _answered = new Dictionary<uint, ProposalCode>();
        readonly Dictionary<int, int> _taken = new Dictionary<int, int>(); int _lastSale2 = -1;
        long _deliveries, _sales, _partsOff, _refused;
        public const double Timeout = 15.0;

        public bool Ready { get { return _ok; } }
        static double Now { get { return Time.realtimeSinceStartup; } }

        internal StolenCarBook Book { get { return _book; } }
        internal int Campaign { get; private set; }   // counts the host's campaign reads (0 = none yet)
        readonly VehicleSync _veh;   // 0.1.8: the stealable cars are shared vehicles of their region until the delivery

        public StolenCarSync(SessionNode node, InstanceLog log, WorldSync world, VehicleSync veh)
        {
            _veh = veh; _node = node; _log = log; _world = world; _host = node.Role == Role.Host; _h = new Harmony("ts2mp.stolencars");
            var ps = AccessTools.TypeByName("PlayerScript"); var gm = AccessTools.TypeByName("GameManager"); var inv = AccessTools.TypeByName("Inventory"); var btn = AccessTools.TypeByName("Item_Button"); var item = AccessTools.TypeByName("ItemID");
            var scm = AccessTools.TypeByName("StolenCarsManager"); var part = AccessTools.TypeByName("CMS_Part"); var sp = AccessTools.TypeByName("SPrefs");
            _carT = AccessTools.TypeByName("CarController"); _homeT = AccessTools.TypeByName("StolenCarHideout"); _cmsT = AccessTools.TypeByName("CMS_Car"); _liftT = AccessTools.TypeByName("CMS_Manager");
            if (ps == null || gm == null || inv == null || btn == null || item == null || scm == null || part == null || sp == null || _carT == null || _homeT == null || _cmsT == null || _liftT == null) { _log.Warn("CARS original types not found: stolen cars stay per PC"); return; }
            var list = AccessTools.Field(scm, "stolen_cars"); var entry = list != null && list.FieldType.IsGenericType ? list.FieldType.GetGenericArguments()[0] : null;
            _gmPs = Fast.Getter<object>(gm, "PS"); _gmCars = Fast.Getter<object>(gm, "stolenCarsScript"); _garage = Fast.Getter<bool>(gm, "boughtGarage"); _carList = Fast.Getter<object>(scm, "stolen_cars");
            if (entry != null) { _soldName = Fast.Getter<string>(entry, "car_name"); _setSold = Fast.Setter<bool>(entry, "wasSold"); }
            _curVeh = Fast.Getter<object>(ps, "current_vehicle"); _opened = Fast.Getter<bool>(ps, "openedTownSelection"); _caught = Fast.Getter<bool>(ps, "caughtUp"); _followed = Fast.Getter<bool>(ps, "isActivelyFollowedByCops");
            _playerCar = Fast.Getter<bool>(_carT, "is_player_car"); _noGarage = Fast.Getter<bool>(_carT, "canBeStolenWithoutGarage"); _carName = Fast.Getter<string>(_carT, "car_name");
            _button = Fast.Getter<object>(inv, "current_item_button"); _selling = Fast.Getter<bool>(inv, "sellingItems"); _shop = Fast.Getter<bool>(inv, "isShop"); _btnItem = Fast.Getter<object>(btn, "itemScript");
            _isCar = Fast.Getter<bool>(item, "isCar"); _itemName = Fast.Getter<string>(item, "item_name"); _itemId = Fast.Getter<int>(item, "item_ID");
            _homeName = Fast.Getter<string>(_homeT, "car_name"); _homeObj = Fast.Getter<GameObject>(_homeT, "obj_to_activate"); _cmsKey = Fast.Getter<string>(_cmsT, "carName_forPref"); _parts = Fast.Getter<object>(_cmsT, "all_parts"); _lift = Fast.Getter<object>(_liftT, "assignedCar");
            _pref = Fast.Getter<string>(part, "assigned_pref"); _removed = Fast.Getter<bool>(part, "is_removed"); _junk = Fast.Getter<bool>(part, "is_junk"); _screws = Fast.Getter<object>(part, "screws"); _partItem = Fast.Getter<object>(part, "assignedItemScript");
            _deliver = AccessTools.Method(ps, "OpenTownSelectionNoDelay", Type.EmptyTypes); var sell = AccessTools.Method(inv, "Sell_Item_NewSystem", new[] { typeof(bool) }); _sell = Fast.Call<bool>(inv, "Sell_Item_NewSystem");
            var off = AccessTools.Method(part, "PartDisabled", new[] { typeof(bool) }); _assign = AccessTools.Method(part, "AssignPrefs", new[] { typeof(string) }); _total = AccessTools.Method(_liftT, "CalculateTotalValue", Type.EmptyTypes);
            var g = AccessTools.Method(sp, "GetInt", new[] { typeof(string) }); var s = AccessTools.Method(sp, "SetInt", new[] { typeof(string), typeof(int) });
            foreach (var o in new object[] { _gmPs, _gmCars, _garage, _carList, _soldName, _setSold, _curVeh, _opened, _caught, _followed, _playerCar, _noGarage, _carName, _button, _selling, _shop, _btnItem, _isCar, _itemName, _itemId, _homeName, _homeObj, _cmsKey, _parts, _lift, _pref, _removed, _junk, _screws, _partItem, _deliver, sell, _sell, off, _assign, _total, g, s })
                if (o == null) { _log.Warn("CARS original members not found: stolen cars stay per PC"); return; }
            _getInt = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), g); _setInt = (Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), s);
            _inst = this;
            _h.Patch(_deliver, prefix: new HarmonyMethod(typeof(StolenCarSync), "DeliverPre"), postfix: new HarmonyMethod(typeof(StolenCarSync), "DeliverPost"));
            _h.Patch(sell, prefix: new HarmonyMethod(typeof(StolenCarSync), "SellPre"), postfix: new HarmonyMethod(typeof(StolenCarSync), "SellPost"));
            _h.Patch(off, prefix: new HarmonyMethod(typeof(StolenCarSync), "PartPre"), postfix: new HarmonyMethod(typeof(StolenCarSync), "PartPost"));
            if (_host) W933Router.Cars = HostProposal; else W933Router.CarsResult = OnResult;
            _ok = true; _log.Info("CARS shared: stolen car delivery, sale and dismantling (" + StolenCarCatalog.All.Count + " original cars, host-committed)");
        }

        public void Dispose() { if (_inst == this) { _inst = null; W933Router.Cars = null; W933Router.CarsResult = null; } _h.UnpatchSelf(); }

        bool Live { get { return _node.IsConnected && _world.Synced; } }
        bool Asked(StolenCarOp op, int car, int part) { foreach (var p in _pending.Values) if (!p.Dead && p.Req.Op == op && p.Req.Car == car && p.Req.Part == part) return true; return false; }
        Pending Ask(StolenCarOp op, int car, int part, int item)
        {
            var p = new Pending { Req = new StolenCarRequest { Op = op, Car = (byte)car, Part = (byte)part, Item = item, Nonce = ++_nonce }, At = Now };
            uint id = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.StolenCarReport, Value = p.Req.ToBytes() });
            _pending[id] = p; _log.Info("CARS Player-2 " + p.Req + ": proposed #" + id); return p;
        }

        // ---------------- original hooks (__state = car index + 1 when the original ran and the host has to follow) ----------------
        static bool DeliverPre(object __instance, ref int __state)
        {
            __state = 0; var i = _inst; if (i == null || i._resume) return true;
            try { return i.AllowDeliver(__instance, ref __state); } catch (Exception ex) { i._log.Error("CARS delivery hook failed (nothing delivered)", ex); return false; }
        }
        static void DeliverPost(int __state) { Follow(__state, StolenCarState.Delivered); }
        static bool SellPre(object __instance, bool chainSell, ref int __state)
        {
            __state = 0; var i = _inst; if (i == null || i._resume) return true;
            try { return i.AllowSell(__instance, chainSell, ref __state); } catch (Exception ex) { i._log.Error("CARS sale hook failed (nothing sold)", ex); return false; }
        }
        static void SellPost(int __state) { Follow(__state, StolenCarState.Sold); }
        static void Follow(int state, StolenCarState to)
        {
            var i = _inst; if (i == null || state <= 0) return;
            try
            {
                i._book.State[state - 1] = to; if (to == StolenCarState.Sold) { i._lastSale2 = -1; i._sales++; } else i._deliveries++;
                i._log.Info("CARS Player 1: " + StolenCarCatalog.All[state - 1].Name + " " + to); i.Publish();
            }
            catch (Exception ex) { i._log.Error("CARS commit of Player 1's step failed", ex); }
        }

        bool AllowDeliver(object ps, ref int state)
        {
            if (_opened(ps) || _caught(ps)) return true;                                                   // the original does nothing (IL_0000..IL_0013)
            var car = _curVeh(ps); if ((UnityEngine.Object)car == null || _playerCar(car) || _followed(ps)) return true;   // ordinary travel (IL_0027..IL_0066)
            var gm = _world.GameManagerObject; if (gm == null || (!_garage(gm) && !_noGarage(car))) return true;           // the original's "you_need_garage"
            var c = StolenCarCatalog.Find(_carName(car)); if (c == null) return true;
            if (_book.State[c.Index] != StolenCarState.InRegion) { if (_refused++ < 20) _log.Info("CARS delivery of " + c.Name + " refused: already delivered by the other player"); return false; }
            if (_host) { state = c.Index + 1; if (_veh != null) _veh.StolenDelivered(c.Index); return true; }   // 0.1.8: seats end before the original trip home starts
            if (!Live || Asked(StolenCarOp.Deliver, c.Index, 0)) return false;
            Ask(StolenCarOp.Deliver, c.Index, 0, 0).Vehicle = car; return false;
        }

        bool AllowSell(object inv, bool chain, ref int state)
        {
            if (_selling(inv) && !chain) return true;
            var btn = _button(inv) as UnityEngine.Object; if (btn == null) return true;
            var item = _btnItem(btn) as UnityEngine.Object; if (item == null || !_isCar(item)) return true;
            var c = StolenCarCatalog.Find(_itemName(item)); if (c == null) return true;
            if (_book.State[c.Index] == StolenCarState.Sold) { if (_refused++ < 20) _log.Info("CARS sale of " + c.Name + " refused: already sold (no second payment)"); return false; }
            if (_host) { state = c.Index + 1; return true; }
            if (!Live || Asked(StolenCarOp.Sell, c.Index, 0)) return false;
            var p = Ask(StolenCarOp.Sell, c.Index, 0, 0); p.Inv = inv; p.Button = btn; return false;
        }

        static bool PartPre(object __instance, bool add_to_locker, ref int __state)
        {
            __state = 0; var i = _inst; if (i == null || !add_to_locker) return true;                      // false = the original's own load path (AssignPrefs)
            try { return i.AllowPart(__instance, ref __state); } catch (Exception ex) { i._log.Error("CARS part hook failed (the part stays)", ex); return false; }
        }
        bool AllowPart(object part, ref int state)
        {
            var screws = _screws(part) as ICollection; if (screws != null && screws.Count > 0) return true;   // one screw (IL_00a1), local progress
            int n; var c = StolenCarCatalog.FindPart(_pref(part), out n); if (c == null) return true;
            if (_removed(part)) return false;
            if (_book.Removed(c.Index, n)) { ShowPart(part); return false; }
            var it = _partItem(part); int item = _junk(part) || (UnityEngine.Object)it == null ? 0 : _itemId(it);
            if (_host) { state = 1 + n + c.Index * 256; Count(c.Index, item); return true; }
            if (Live && !Asked(StolenCarOp.Part, c.Index, n)) Ask(StolenCarOp.Part, c.Index, n, item);
            return false;
        }
        static void PartPost(int __state)
        {
            var i = _inst; if (i == null || __state <= 0) return; int k = __state - 1;
            try { i._book.Remove(k / 256, k % 256); i._partsOff++; i.Publish(); } catch (Exception ex) { i._log.Error("CARS commit of Player 1's part failed", ex); }
        }
        void Count(int car, int item) { int k = car * 100000 + item, n; _taken.TryGetValue(k, out n); _taken[k] = n + 1; }

        // ---------------- host ----------------
        ProposalCode HostProposal(byte slot, StateEntry p)
        {
            StolenCarRequest q; if (!StolenCarRequest.TryParse(p.Value, out q)) return ProposalCode.Invalid;
            ProposalCode prev; if (_answered.TryGetValue(q.Nonce, out prev)) return prev;
            var gm = _world.GameManagerObject; if (gm == null || !_haveBook) return ProposalCode.Busy;
            var c = StolenCarCatalog.All[q.Car]; string why; int taken; _taken.TryGetValue(q.Car * 100000 + q.Item, out taken);
            var code = StolenCarRules.Decide(_book, q, _world.Host.RegionOf(slot), _garage(gm), taken, _lastSale2 == q.Car, out why);
            if (code == ProposalCode.Accepted)
            {
                var p2 = Player2Sync.Instance; if (p2 == null) { code = ProposalCode.Busy; why = "Player-2 book inactive"; }
                else if (q.Op == StolenCarOp.Deliver) code = p2.HostKeyTake(0, out why, Raw(c.ItemKey, 1), Raw(c.Name, 1));
                else if (q.Op == StolenCarOp.Part) code = p2.HostKeyTake(q.Item, out why, Raw(c.PartPref(q.Part), 1));
                else code = p2.HostKeyTake(0, out why, Raw(c.Name, q.Op == StolenCarOp.Sell ? 2 : 1));
            }
            _log.Info("CARS P" + slot + " " + q + " -> " + code + (why != null ? " (" + why + ")" : ""));
            if (code == ProposalCode.Accepted)
            {
                if (q.Op == StolenCarOp.Part) { _book.Remove(q.Car, q.Part); Count(q.Car, q.Item); _partsOff++; }
                else if (q.Op == StolenCarOp.Deliver) { _book.State[q.Car] = StolenCarState.Delivered; _deliveries++; }
                else { bool sold = q.Op == StolenCarOp.Sell; _book.State[q.Car] = sold ? StolenCarState.Sold : StolenCarState.Delivered; _lastSale2 = sold ? q.Car : -1; _sales += sold ? 1 : -1; }
                Publish();
            }
            else _refused++;
            if (code == ProposalCode.Busy) return code;                                                    // nothing decided: may be asked again
            if (_answered.Count >= 256) _answered.Clear(); _answered[q.Nonce] = code; return code;
        }
        static LootTake Raw(string key, int value) { return new LootTake { Ns = IdentityNamespace.MainScene, ItemId = -1, Name = LootKeys.RawPrefix + key, Day = value }; }

        void Publish() { if (_world.Host == null) return; _world.Host.CommitW9(0, WorldKeys.StolenCarBookKey, _book.ToBytes()); if (_veh != null) _veh.StolenBook(_book); _world.FlushOutbox(); Apply(); }

        // ---------------- Player 2 ----------------
        bool OnResult(uint id, ProposalCode code)
        {
            Pending p; if (!_pending.TryGetValue(id, out p)) return false; _pending.Remove(id); var q = p.Req;
            _log.Info("CARS Player-2 " + q + " #" + id + " -> " + code); if (code != ProposalCode.Accepted) { _refused++; return true; }
            if (q.Op == StolenCarOp.Part) { _book.Remove(q.Car, q.Part); _partsOff++; }
            else if (q.Op == StolenCarOp.Deliver) { _book.State[q.Car] = StolenCarState.Delivered; _deliveries++; Run(p); }
            else if (q.Op == StolenCarOp.Sell) { _book.State[q.Car] = StolenCarState.Sold; _sales++; if (!Run(p)) { _book.State[q.Car] = StolenCarState.Delivered; _sales--; Ask(StolenCarOp.Unsell, q.Car, 0, 0); } }
            else _book.State[q.Car] = StolenCarState.Delivered;
            Apply(); return true;
        }

        // The original step, once, on the PC that did it. false = it cannot run any more (menu closed, car left).
        bool Run(Pending p)
        {
            var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) : null; if ((UnityEngine.Object)ps == null) return false;
            if (p.Req.Op == StolenCarOp.Deliver)
            {
                if (_opened(ps) || _caught(ps) || _followed(ps) || (UnityEngine.Object)p.Vehicle == null || !ReferenceEquals(_curVeh(ps), p.Vehicle)) { _log.Info("CARS delivery committed; Player 2 left the car meanwhile: no trip home"); return false; }
                _resume = true; try { _deliver.Invoke(ps, null); } finally { _resume = false; } return true;
            }
            if (p.Dead || (UnityEngine.Object)p.Inv == null || !_shop(p.Inv) || !ReferenceEquals(_button(p.Inv), p.Button) || (UnityEngine.Object)p.Button == null || !((Component)p.Button).gameObject.activeInHierarchy) { _log.Info("CARS granted sale no longer possible (shop closed / other item): returned to the host, no money"); return false; }
            _resume = true; try { _sell(p.Inv, true); } finally { _resume = false; }
            if (WalletSync.Instance != null) WalletSync.Instance.CountNow("stolen car sale"); return true;
        }

        // ---------------- both PCs ----------------
        public void Update()
        {
            if (!_ok) return; var gm = _world.GameManagerObject; double now = Now;
            if (!ReferenceEquals(gm, _gm)) { _gm = gm; _readAt = gm != null ? now + 2 : -1; _shown = null; }
            if (gm == null) return;
            if (_host)
            {   // the campaign keys are complete once Player-2's journal was replayed into them (Player2Sync.HostBind)
                var p2 = Player2Sync.Instance;
                if (_readAt >= 0 && now >= _readAt && p2 != null && p2.HostBookReady) { _readAt = -1; _haveBook = true; _book = StolenCarBook.FromKeys(_getInt); Campaign++; _lastSale2 = -1; _taken.Clear(); _log.Info("CARS campaign: " + _book); Publish(); }
            }
            else Follow();
            if (_retryAt >= 0 && now >= _retryAt) { _retryAt = -1; HideDriven(); }
            if (_pending.Count == 0) return;
            foreach (var kv in _pending) if (!kv.Value.Dead && (!_node.IsConnected || now - kv.Value.At > Timeout)) { kv.Value.Dead = true; _log.Warn("CARS Player-2 " + kv.Value.Req + " #" + kv.Key + " unanswered: the shared book decides"); }
            if (!_node.IsConnected) _pending.Clear();
        }

        void Follow()
        {
            var reg = _world.Registry; if (reg == null || !_world.Synced || (reg.HeadRev == _head && reg.Epoch == _epoch && _shown != null)) return;
            _head = reg.HeadRev; _epoch = reg.Epoch;
            var e = reg.Get(StateScope.Session, 0, WorldKeys.StolenCarBookKey); StolenCarBook b; if (e == null || !StolenCarBook.TryParse(e.Value, out b)) return;
            _book = b; Apply();
        }

        // Keys first (every original Start reads them), then the objects of the loaded scenes that already read the old value.
        void Apply()
        {
            var gm = _world.GameManagerObject; if (gm == null) return; bool first = _shown == null; bool cars = false, parts = false;
            foreach (var c in StolenCarCatalog.All)
            {
                var s = _book.State[c.Index]; bool ch = first ? s != StolenCarState.InRegion : _shown.State[c.Index] != s;
                if (ch) { cars = true; if (!_host) { _setInt(c.ItemKey, s == StolenCarState.InRegion ? 0 : 1); _setInt(c.Name, (int)s); } }
                for (int p = 0; p < c.Parts; p++) if (_book.Removed(c.Index, p) && (first || !_shown.Removed(c.Index, p))) { parts = true; if (!_host) _setInt(c.PartPref(p), 1); }
            }
            StolenCarBook copy; StolenCarBook.TryParse(_book.ToBytes(), out copy); _shown = copy;
            if (cars) { MarkSold(gm); HideDriven(); ShowHome(); }
            if (parts) ShowParts();
        }

        void MarkSold(object gm)
        {
            var m = _gmCars(gm); var l = (UnityEngine.Object)m != null ? _carList(m) as IEnumerable : null; if (l == null) return;
            foreach (var o in l) { var c = o != null ? StolenCarCatalog.Find(_soldName(o)) : null; if (c != null) _setSold(o, _book.State[c.Index] == StolenCarState.Sold); }
        }

        // CarController.Start's result for a delivered car. The car this player is sitting in stays until the player got out.
        void HideDriven()
        {
            var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) : null; if ((UnityEngine.Object)ps == null) return; var mine = _curVeh(ps);
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_carT))
            {
                if (_playerCar(o)) continue; var c = StolenCarCatalog.Find(_carName(o)); if (c == null || _book.State[c.Index] == StolenCarState.InRegion) continue;
                if (ReferenceEquals(o, mine)) { _retryAt = Now + 1; continue; }
                ((Component)o).gameObject.SetActive(false); _log.Info("CARS " + c.Name + " left this region (" + _book.State[c.Index] + ")");
            }
        }

        void ShowHome()
        {
            var lift = UnityEngine.Object.FindObjectOfType(_liftT); var on = lift != null ? _lift(lift) as Component : null;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_homeT))
            {
                var c = StolenCarCatalog.Find(_homeName(o)); var go = _homeObj(o); if (c == null || go == null) continue;
                bool show = _book.State[c.Index] == StolenCarState.Delivered; if (go.activeSelf == show) continue;
                if (!show && on != null && on.transform.IsChildOf(go.transform)) continue;                  // on this player's lift: gone with the next scene load
                go.SetActive(show);
            }
        }

        void ShowParts()
        {
            int n = 0;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(_cmsT))
            {
                var all = _parts(o) as Array; if (all == null) continue;                                    // not started yet: Start reads the keys
                for (int i = 0; i < all.Length; i++) { var part = all.GetValue(i); if ((UnityEngine.Object)part == null || _removed(part)) continue; int k; var c = StolenCarCatalog.FindPart(_pref(part), out k); if (c != null && _book.Removed(c.Index, k)) { ShowPart(part); n++; } }
            }
            var lift = n > 0 ? UnityEngine.Object.FindObjectOfType(_liftT) : null; if (lift != null && _lift(lift) as UnityEngine.Object != null) _total.Invoke(lift, null);
        }
        // CMS_Part.AssignPrefs with key 1: screws off, PartDisabled(false) (no locker item).
        void ShowPart(object part) { var pref = _pref(part); if (_getInt(pref) < 1) _setInt(pref, 1); _assign.Invoke(part, new object[] { pref }); }

        public string Stats { get { return "CARS " + _book + " | deliveries " + _deliveries + " sales " + _sales + " parts " + _partsOff + " refused " + _refused + " pending " + _pending.Count; } }
    }
}
