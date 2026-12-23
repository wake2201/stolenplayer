// W11.4 phase 7: host-authoritative shop purchases on the ORIGINAL methods (rules / record: src/Shared/Shop.cs).
// Player 2 (WalletPolicy HostTxn rows claimed here): the prefix of the original purchase builds a ShopRequest from the original page
//   (pref, level / colour / amount, the page's price) and returns false; the host decides on ITS original objects, charges / credits
//   the shared cash once, writes the original keys + live components and publishes "w114shop". Accepted -> the ORIGINAL method runs
//   on Player 2 with its own money change netted out (sound, page refresh, the drone item into Player 2's inventory); the published
//   values are applied to Player 2's original components (idempotent). Refused -> nothing bought (paint reverts to the saved colour).
// Host / Player 1: the original runs on the shared cash; postfixes publish the new values.
// Market: StockCompany values are random per PC (SetNewValue) - the host publishes its "<company>_value" keys, the client's own
//   StockManager.RefreshStock is skipped during a session and the published values are applied.
// Cost: hooks only on purchases; host market poll every 2 s over the cached StockCompany list; client apply on registry head change.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class ShopSync : IDisposable
    {
        public static ShopSync Instance;
        static readonly string[] Claimed = { "Whiplist.UpgradeEngine", "Whiplist.UpgradeTraction", "Whiplist.UpgradeBrakes", "Whiplist.DeductColorPrice", "UpgradeIt.BuyUpgrade", "DroneUpgradePanel.BuyUpgrade", "DroneTech.RestoreDrone", "StockManager.BuyShares", "StockManager.SellShares" };
        static Harmony _h; static bool _resume;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        bool _ok;

        static Type _whipT, _cuT, _paintT, _upItT, _upItemT, _dPanelT, _dUpT, _dTechT, _dShopT, _stockT, _compT;
        static Func<object, object> _dShopUps, _gmPs, _whipUs, _whipPaint, _upItems, _dPanelUp, _dTechList;
        static Func<object, int> _money, _whipEngineCost, _whipTractionCost, _whipBrakeCost, _whipDeduct, _cuEngine, _cuTraction, _cuBrake, _cuMaxE, _cuMaxT, _cuMaxB, _cuPriceE, _cuPriceT, _cuPriceB,
            _paintSave, _upCurrent, _itemCur, _itemAmount, _dUpCost, _dTechNr, _dShopCost, _stockBuy, _stockSell, _stockValue, _compValue;
        static Action<object, int> _setMoney, _setWhipDeduct, _setCuEngine, _setCuTraction, _setCuBrake, _setPaintSave, _setItemCur, _setCompValue;
        static Func<object, string> _cuPrefE, _cuPrefT, _cuPrefB, _paintPref, _itemPref, _dUpPref, _stockPref, _compName;
        static Func<object, bool> _itemColor, _dUpAdvance; static Func<object, string> _dUpStory;
        static Func<object, System.Collections.IList> _itemCosts;
        static Func<string, int> _getInt; static Action<string, int> _setInt;
        static MethodInfo _refreshOnCar, _setColorRenderer, _setPricesZero; static Func<object, object> _cuController;

        sealed class Pending { public ShopRequest Req; public object Instance; public MethodInfo Method; public double At; }
        readonly Dictionary<uint, Pending> _pend = new Dictionary<uint, Pending>();
        readonly HashSet<string> _pendPrefs = new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<uint, ProposalCode> _answered = new Dictionary<uint, ProposalCode>(); readonly Queue<uint> _answeredOrder = new Queue<uint>();
        readonly ShopBook _book = new ShopBook(), _rx = new ShopBook();
        readonly byte[][] _pubPages = new byte[ShopBook.MaxPages][];
        static bool Same(byte[] a, byte[] b) { if (a.Length != b.Length) return false; for (int k = 0; k < a.Length; k++) if (a[k] != b[k]) return false; return true; }
        uint _nonce; double _nextMarket, _retryAt = -1; string _failed;
        readonly ShopGate _gate = new ShopGate(); bool _force = true; Func<int, uint> _pageRev; long _passes, _passTicks, _passMax; uint _epoch;
        long _requests, _accepted, _refused, _charged, _applied, _published;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _ok; } }

        public ShopSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world;
            var pageKeys = new string[ShopBook.MaxPages]; for (int p = 0; p < pageKeys.Length; p++) pageKeys[p] = ShopBook.PageKey(p);
            _pageRev = p => { var e = _world.Registry.Get(StateScope.Session, 0, pageKeys[p]); return e != null ? e.Rev : 0; }; _host = node.Role == Role.Host;
            try
            {
                if (!Bind()) return;
                _h = new Harmony("com.ts2mp.multiplayer.w114shop");
                if (_host)
                {
                    foreach (var m in new[] { "UpgradeEngine", "UpgradeTraction", "UpgradeBrakes" }) _h.Patch(AccessTools.Method(_whipT, m), postfix: new HarmonyMethod(typeof(ShopSync), "HostCarPost"));
                    _h.Patch(AccessTools.Method(_whipT, "DeductColorPrice"), prefix: new HarmonyMethod(typeof(ShopSync), "HostPaintPre"));
                    _h.Patch(AccessTools.Method(_upItT, "BuyUpgrade"), prefix: new HarmonyMethod(typeof(ShopSync), "HostToolPre"), postfix: new HarmonyMethod(typeof(ShopSync), "HostToolPost"));
                    _h.Patch(AccessTools.Method(_dPanelT, "BuyUpgrade"), postfix: new HarmonyMethod(typeof(ShopSync), "HostDronePost"));
                    foreach (var m in new[] { "BuyShares", "SellShares" }) _h.Patch(AccessTools.Method(_stockT, m), postfix: new HarmonyMethod(typeof(ShopSync), "HostSharesPost"));
                    if (world.Host == null) throw new Exception("no host book");
                    world.Host.ShopHook = HostProposal;
                }
                else
                {
                    var pre = new HarmonyMethod(typeof(ShopSync), "ClientPrefix");
                    foreach (var c in Claimed) { var p = c.Split('.'); var m = AccessTools.Method(AccessTools.TypeByName(p[0]), p[1], Type.EmptyTypes); if (m == null) throw new Exception(c + " missing"); _h.Patch(m, prefix: pre); }
                    _h.Patch(AccessTools.Method(_stockT, "RefreshStock"), prefix: new HarmonyMethod(typeof(ShopSync), "ClientMarketPrefix"));
                    foreach (var c in Claimed) HostTxnHooks.Claim(c);   // WalletPolicy HostTxn: this host transaction owns them (WalletSync is built after)
                    world.ProposalResultHook19 = OnResult;
                }
                _ok = true; Instance = this;
                _log.Info("SHOP host transactions ready: car engine / traction / brakes / paint, tool upgrades, drone upgrades + restore, shares (" + (_host ? "host decides on its original objects" : "Player 2 proposes, the original runs after the host's charge") + ")");
            }
            catch (Exception ex)
            {
                _log.Error("SHOP init failed: those purchases stay refused on Player 2 (rolled back)", ex);
                foreach (var c in Claimed) HostTxnHooks.Release(c);
                try { if (_h != null) _h.UnpatchSelf(); } catch { }
                _h = null; _ok = false;
            }
        }

        bool Bind()
        {
            var gmT = AccessTools.TypeByName("GameManager"); var psT = AccessTools.TypeByName("PlayerScript"); var sp = AccessTools.TypeByName("SPrefs");
            _whipT = AccessTools.TypeByName("Whiplist"); _cuT = AccessTools.TypeByName("CarUpgrades"); _paintT = AccessTools.TypeByName("CarPaint"); _upItT = AccessTools.TypeByName("UpgradeIt"); _upItemT = AccessTools.TypeByName("UpgradeItem");
            _dPanelT = AccessTools.TypeByName("DroneUpgradePanel"); _dUpT = AccessTools.TypeByName("DroneUpgrade"); _dTechT = AccessTools.TypeByName("DroneTech"); _dShopT = AccessTools.TypeByName("DroneShopScript");
            _stockT = AccessTools.TypeByName("StockManager"); _compT = AccessTools.TypeByName("StockCompany");
            _gmPs = Fast.Getter<object>(gmT, "PS"); _money = Fast.Getter<int>(psT, "moneyAm"); _setMoney = Fast.Setter<int>(psT, "moneyAm");
            var gi = sp != null ? AccessTools.Method(sp, "GetInt", new[] { typeof(string) }) : null; var si = sp != null ? AccessTools.Method(sp, "SetInt", new[] { typeof(string), typeof(int) }) : null;
            if (gi != null) _getInt = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), gi);
            if (si != null) _setInt = (Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), si);
            _whipUs = Fast.Getter<object>(_whipT, "upgradesScript"); _whipPaint = Fast.Getter<object>(_whipT, "paintScript");
            _whipEngineCost = Fast.Getter<int>(_whipT, "engineUpgradeCost"); _whipTractionCost = Fast.Getter<int>(_whipT, "tractionUpgradeCost"); _whipBrakeCost = Fast.Getter<int>(_whipT, "brakeUpgradeCost");
            _whipDeduct = Fast.Getter<int>(_whipT, "deductAmountColor"); _setWhipDeduct = Fast.Setter<int>(_whipT, "deductAmountColor");
            _cuEngine = Fast.Getter<int>(_cuT, "currentEngineUpgrade"); _cuTraction = Fast.Getter<int>(_cuT, "currentTractionUpgrade"); _cuBrake = Fast.Getter<int>(_cuT, "currentBrakeUpgrade");
            _setCuEngine = Fast.Setter<int>(_cuT, "currentEngineUpgrade"); _setCuTraction = Fast.Setter<int>(_cuT, "currentTractionUpgrade"); _setCuBrake = Fast.Setter<int>(_cuT, "currentBrakeUpgrade");
            _cuMaxE = Fast.Getter<int>(_cuT, "maxEngineUpgrades"); _cuMaxT = Fast.Getter<int>(_cuT, "maxTractionUpgrades"); _cuMaxB = Fast.Getter<int>(_cuT, "maxBrakeUpgrades");
            _cuPriceE = Fast.Getter<int>(_cuT, "engineUpgradePrice"); _cuPriceT = Fast.Getter<int>(_cuT, "tractionUpgradePrice"); _cuPriceB = Fast.Getter<int>(_cuT, "brakeUpgradePrice");
            _cuPrefE = Fast.Getter<string>(_cuT, "engineUpgradePref"); _cuPrefT = Fast.Getter<string>(_cuT, "tractionUpgradePref"); _cuPrefB = Fast.Getter<string>(_cuT, "brakeUpgradePref");
            _refreshOnCar = AccessTools.Method(_cuT, "RefreshUpgradesOnCar"); _cuController = Fast.Getter<object>(_cuT, "carController");
            _paintPref = Fast.Getter<string>(_paintT, "colorPref"); _paintSave = Fast.Getter<int>(_paintT, "saveColorPref"); _setPaintSave = Fast.Setter<int>(_paintT, "saveColorPref"); _setColorRenderer = AccessTools.Method(_paintT, "SetColorRenderer", new[] { typeof(int) });
            _upItems = Fast.Getter<object>(_upItT, "upgradeItems"); _upCurrent = Fast.Getter<int>(_upItT, "current");
            _itemCur = Fast.Getter<int>(_upItemT, "currentUpgrade"); _setItemCur = Fast.Setter<int>(_upItemT, "currentUpgrade"); _itemAmount = Fast.Getter<int>(_upItemT, "upgradesAmount");
            _itemPref = Fast.Getter<string>(_upItemT, "upgradePref"); _itemColor = Fast.Getter<bool>(_upItemT, "changeColor"); var ic = Fast.Getter<object>(_upItemT, "upgradesCosts"); if (ic != null) _itemCosts = o => ic(o) as System.Collections.IList;
            _setPricesZero = AccessTools.Method(_upItemT, "SetPricesToZero");
            _dPanelUp = Fast.Getter<object>(_dPanelT, "upgradeScriptSave"); _dUpCost = Fast.Getter<int>(_dUpT, "upgrade_cost"); _dUpPref = Fast.Getter<string>(_dUpT, "drone_upgrade_pref");
            _dTechList = Fast.Getter<object>(_dTechT, "drone_scripts"); _dTechNr = Fast.Getter<int>(_dTechT, "currentDroneNr"); _dShopCost = Fast.Getter<int>(_dShopT, "restore_cost");
            _dShopUps = Fast.Getter<object>(_dShopT, "drone_upgrades"); _dUpAdvance = Fast.Getter<bool>(_dUpT, "advanceStory"); _dUpStory = Fast.Getter<string>(_dUpT, "storyName");
            _stockBuy = Fast.Getter<int>(_stockT, "buyAmount"); _stockSell = Fast.Getter<int>(_stockT, "sellAmount"); _stockValue = Fast.Getter<int>(_stockT, "stockValuee"); _stockPref = Fast.Getter<string>(_stockT, "playersharespref");
            _compName = Fast.Getter<string>(_compT, "companyName"); _compValue = Fast.Getter<int>(_compT, "shareValue"); _setCompValue = Fast.Setter<int>(_compT, "shareValue");
            var miss = new List<string>();
            if (_gmPs == null || _money == null || _setMoney == null || _getInt == null || _setInt == null) miss.Add("PlayerScript / SPrefs");
            if (_whipUs == null || _whipPaint == null || _whipEngineCost == null || _whipTractionCost == null || _whipBrakeCost == null || _whipDeduct == null || _setWhipDeduct == null) miss.Add("Whiplist");
            if (_cuEngine == null || _cuTraction == null || _cuBrake == null || _setCuEngine == null || _setCuTraction == null || _setCuBrake == null || _cuMaxE == null || _cuMaxT == null || _cuMaxB == null || _cuPriceE == null || _cuPriceT == null || _cuPriceB == null || _cuPrefE == null || _cuPrefT == null || _cuPrefB == null || _refreshOnCar == null || _cuController == null) miss.Add("CarUpgrades");
            if (_paintPref == null || _paintSave == null || _setPaintSave == null || _setColorRenderer == null) miss.Add("CarPaint");
            if (_upItems == null || _upCurrent == null || _itemCur == null || _setItemCur == null || _itemAmount == null || _itemPref == null || _itemColor == null || _itemCosts == null || _setPricesZero == null) miss.Add("UpgradeIt / UpgradeItem");
            if (_dPanelUp == null || _dUpCost == null || _dUpPref == null || _dTechList == null || _dTechNr == null || _dShopCost == null || _dShopUps == null || _dUpAdvance == null || _dUpStory == null) miss.Add("drone shop");
            if (_stockBuy == null || _stockSell == null || _stockValue == null || _stockPref == null || _compName == null || _compValue == null || _setCompValue == null) miss.Add("StockManager / StockCompany");
            if (miss.Count > 0) { _log.Error("SHOP original members missing (" + string.Join(", ", miss.ToArray()) + "): those purchases stay refused on Player 2"); return false; }
            return true;
        }

        internal string ReadinessProblem() { return _ok ? null : "shop transactions NOT READY (original members / hooks)"; }

        object Ps() { var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) : null; var u = ps as UnityEngine.Object; return u != null && u ? ps : null; }
        // 0.1.3: only for Unity component types. DroneUpgrade / UpgradeItem are plain serializable classes: FindObjectsOfTypeAll returns null
        // for them (host NullReferenceException on every drone / tool upgrade of Player 2, no answer, Player 2 timed out). They are read from
        // the original components that own them: DroneTech.drone_scripts[].drone_upgrades and UpgradeIt.upgradeItems.
        static IEnumerable<object> DroneUpgrades()
        {
            foreach (var tech in All(_dTechT))
            {
                var drones = _dTechList(tech) as System.Collections.IList; if (drones == null) continue;
                foreach (var d in drones) { var ups = d != null ? _dShopUps(d) as System.Collections.IList : null; if (ups != null) foreach (var u in ups) if (u != null) yield return u; }
            }
        }
        static IEnumerable<object> ToolItems()
        {
            foreach (var page in All(_upItT)) { var l = _upItems(page) as System.Collections.IList; if (l != null) foreach (var it in l) if (it != null) yield return it; }
        }
        // Resources.FindObjectsOfTypeAll walks every loaded object: within one pass each type is searched once
        static readonly Dictionary<Type, List<Component>> _pass = new Dictionary<Type, List<Component>>(); static bool _inPass; static long _searches;
        static IEnumerable<Component> All(Type t)
        {
            if (!_inPass) return Search(t);
            List<Component> l; if (!_pass.TryGetValue(t, out l)) _pass[t] = l = new List<Component>(Search(t));
            return l;
        }
        static IEnumerable<Component> Search(Type t) { _searches++; var all = Resources.FindObjectsOfTypeAll(t); if (all != null) foreach (var o in all) { var c = o as Component; if (c != null && c.gameObject.scene.IsValid()) yield return c; } }

        // ================================================================ client: build the request from the original page
        static bool ClientPrefix(object __instance, MethodBase __originalMethod)
        {
            var i = Instance; if (i == null) return false;           // fail closed: never a local, unshared purchase
            if (_resume) return true;
            try { return i.ClientBuy(__instance, __originalMethod); }
            catch (Exception ex) { i._log.Error("SHOP purchase gate failed (nothing bought)", ex); return false; }
        }

        bool ClientBuy(object inst, MethodBase m)
        {
            var ps = Ps(); if (ps == null) return false;
            ShopRequest r; string name = m.DeclaringType.Name + "." + m.Name;
            if (!Build(inst, name, ps, out r)) return r.Kind == 0;   // Kind 0 = the original would do nothing / not a purchase: let it run
            if (_pendPrefs.Contains(r.Pref)) return false;
            if (ShopRules.CashDelta(r) < 0 && _money(ps) < r.Price) return false;    // the original pages never sell below the price
            if (!_node.IsConnected || !_world.Synced) { _log.Info("SHOP " + r + " not bought: not connected"); return false; }
            r.Nonce = ++_nonce;
            uint id = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.ShopBuy, Value = r.ToBytes() });
            _pend[id] = new Pending { Req = r, Instance = inst, Method = (MethodInfo)m, At = Now }; _pendPrefs.Add(r.Pref); _requests++;
            _log.Info("SHOP Player-2 " + r + " proposed #" + id + ": the host charges the shared cash once");
            if (r.Kind == ShopKind.CarPaint) _setWhipDeduct(inst, 0);   // DeductColorPrice IL_002e: the page's pending paint price is consumed
            return false;
        }

        // false + Kind 0 = not a purchase (run the original); false + Kind != 0 = cannot build (refused)
        bool Build(object inst, string name, object ps, out ShopRequest r)
        {
            r = default(ShopRequest);
            switch (name)
            {
                case "Whiplist.UpgradeEngine": case "Whiplist.UpgradeTraction": case "Whiplist.UpgradeBrakes":
                {
                    var cu = _whipUs(inst); if (cu == null) { r.Kind = ShopKind.CarEngine; return false; }
                    if (name.EndsWith("Engine")) { r.Kind = ShopKind.CarEngine; r.Pref = _cuPrefE(cu); r.Value = _cuEngine(cu) + 1; r.Price = _whipEngineCost(inst); }
                    else if (name.EndsWith("Traction")) { r.Kind = ShopKind.CarTraction; r.Pref = _cuPrefT(cu); r.Value = _cuTraction(cu) + 1; r.Price = _whipTractionCost(inst); }
                    else { r.Kind = ShopKind.CarBrakes; r.Pref = _cuPrefB(cu); r.Value = _cuBrake(cu) + 1; r.Price = _whipBrakeCost(inst); }
                    return !string.IsNullOrEmpty(r.Pref);
                }
                case "Whiplist.DeductColorPrice":
                {
                    int price = _whipDeduct(inst); if (price <= 0) return false;               // IL_0001..IL_0008: nothing to charge -> original
                    var paint = _whipPaint(inst); if (paint == null) { r.Kind = ShopKind.CarPaint; return false; }
                    r.Kind = ShopKind.CarPaint; r.Pref = _paintPref(paint); r.Value = _paintSave(paint); r.Price = price;
                    return !string.IsNullOrEmpty(r.Pref);
                }
                case "UpgradeIt.BuyUpgrade":
                {
                    var item = CurrentItem(inst); if (item == null) { r.Kind = ShopKind.ToolUpgrade; return false; }
                    int cur = _itemCur(item); var costs = _itemCosts(item);
                    r.Kind = ShopKind.ToolUpgrade; r.Pref = _itemPref(item); r.Value = ShopRules.ToolNext(cur, _itemAmount(item), _itemColor(item));
                    r.Price = costs != null && cur >= 0 && cur < costs.Count ? (int)costs[cur] : -1;
                    return r.Price >= 0 && !string.IsNullOrEmpty(r.Pref);
                }
                case "DroneUpgradePanel.BuyUpgrade":
                {
                    var up = _dPanelUp(inst); if (up == null) { r.Kind = ShopKind.DroneUpgrade; return false; }
                    r.Kind = ShopKind.DroneUpgrade; r.Pref = _dUpPref(up); r.Value = 1; r.Price = _dUpCost(up);
                    return !string.IsNullOrEmpty(r.Pref);
                }
                case "DroneTech.RestoreDrone":
                {
                    var shop = CurrentDrone(inst); if (shop == null) { r.Kind = ShopKind.DroneRestore; return false; }
                    r.Kind = ShopKind.DroneRestore; r.Pref = "drone" + _dTechNr(inst); r.Value = _dTechNr(inst); r.Price = _dShopCost(shop);
                    return true;
                }
                case "StockManager.BuyShares": case "StockManager.SellShares":
                {
                    bool buy = name.EndsWith("BuyShares"); int amount = buy ? _stockBuy(inst) : _stockSell(inst);
                    if (amount <= 0) return false;                                            // IL_0001: nothing selected -> original no-op
                    r.Kind = buy ? ShopKind.SharesBuy : ShopKind.SharesSell; r.Pref = _stockPref(inst); r.Amount = amount; r.Price = _stockValue(inst) * amount;
                    return !string.IsNullOrEmpty(r.Pref);
                }
            }
            return false;
        }

        object CurrentItem(object upgradeIt) { var l = _upItems(upgradeIt) as System.Collections.IList; int c = _upCurrent(upgradeIt); return l != null && c >= 0 && c < l.Count ? l[c] : null; }
        object CurrentDrone(object tech) { var l = _dTechList(tech) as System.Collections.IList; int c = _dTechNr(tech); return l != null && c >= 0 && c < l.Count ? l[c] : null; }

        internal bool OnResult(uint id, ProposalCode code)
        {
            Pending p; if (!_pend.TryGetValue(id, out p)) return false;
            _pend.Remove(id); _pendPrefs.Remove(p.Req.Pref);
            if (code != ProposalCode.Accepted) { _refused++; _log.Info("SHOP Player-2 " + p.Req + " #" + id + " -> " + code + ": nothing bought"); if (p.Req.Kind == ShopKind.CarPaint) RevertPaint(p.Req.Pref); _force = true; return true; }
            _accepted++;
            if (p.Req.Kind != ShopKind.CarPaint) RunOriginal(p);
            _force = true;   // apply the published values (idempotent) after the original
            return true;
        }

        // The ORIGINAL purchase on Player 2 after the host charged once: its own money change is netted out.
        void RunOriginal(Pending p)
        {
            var ps = Ps(); var c = p.Instance as Component;
            if (ps == null || c == null) { _log.Info("SHOP " + p.Req + " committed: page gone - applied from the published values"); return; }
            int before = _money(ps);
            if (ShopRules.CashDelta(p.Req) < 0) _setMoney(ps, (int)Math.Min(int.MaxValue, (long)before + p.Req.Price));   // the original checks moneyAm >= price (DroneUpgradePanel IL_0001, RestoreDrone IL_004a)
            _resume = true;
            try { p.Method.Invoke(p.Instance, null); }
            catch (Exception ex) { _log.Error("SHOP original " + p.Method.Name + " after the commit failed", ex); }
            finally { _resume = false; if (_money(ps) != before) _setMoney(ps, before); }
            _log.Info("SHOP Player-2 " + p.Req + " committed by the host: original " + p.Method.DeclaringType.Name + "." + p.Method.Name + " ran here (money netted out)");
        }

        void RevertPaint(string pref)
        {
            int v; bool pub = _rx.TryGet(pref, out v); if (!pub) v = _getInt(pref);
            foreach (var paint in All(_paintT)) if (_paintPref(paint) == pref) { _setPaintSave(paint, v); try { _setColorRenderer.Invoke(paint, new object[] { v }); } catch { } }
            _log.Info("SHOP paint '" + pref + "' reverted to colour " + v + " (purchase refused)");
        }

        static bool ClientMarketPrefix() { var i = Instance; return i == null || !i._node.IsConnected; }   // the host's market only

        // ================================================================ host
        ProposalCode HostProposal(byte slot, StateEntry p)
        {
            ShopRequest r; if (!ShopRequest.TryParse(p.Value, out r)) return ProposalCode.Invalid;
            ProposalCode prev; if (_answered.TryGetValue(r.Nonce, out prev)) return prev;
            var ps = Ps(); if (ps == null) return ProposalCode.Busy;
            object target; var f = Facts(r, ps, out target); string why;
            var code = ShopRules.Decide(r, f, out why);
            if (code != ProposalCode.Accepted) { _refused++; _log.Info("SHOP P" + slot + " " + r + " -> " + code + " (" + why + ")"); return Remember(r.Nonce, code); }
            int before = _money(ps);
            _setMoney(ps, (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, before + ShopRules.CashDelta(r))));
            try { Deliver(r, f, target); }
            catch (Exception ex) { _setMoney(ps, before); _refused++; _log.Error("SHOP delivery of " + r + " failed: nothing charged", ex); return Remember(r.Nonce, ProposalCode.Invalid); }
            _charged++;
            _log.Info("SHOP P" + slot + " " + r + " accepted: shared cash " + before + " -> " + _money(ps) + ", original keys / components written once");
            return Remember(r.Nonce, ProposalCode.Accepted);
        }

        ProposalCode Remember(uint n, ProposalCode c) { _answered[n] = c; _answeredOrder.Enqueue(n); while (_answeredOrder.Count > 256) _answered.Remove(_answeredOrder.Dequeue()); return c; }

        ShopFacts Facts(ShopRequest r, object ps, out object target)
        {
            target = null; var f = new ShopFacts { Cash = _money(ps) };
            switch (r.Kind)
            {
                case ShopKind.CarEngine: case ShopKind.CarTraction: case ShopKind.CarBrakes:
                    bool reward = _getInt("reward_car_service") == 1;
                    foreach (var cu in All(_cuT))
                    {
                        string pref = r.Kind == ShopKind.CarEngine ? _cuPrefE(cu) : r.Kind == ShopKind.CarTraction ? _cuPrefT(cu) : _cuPrefB(cu);
                        if (pref != r.Pref) continue;
                        target = cu; f.Found = true;
                        if (r.Kind == ShopKind.CarEngine) { f.Current = _cuEngine(cu); f.Max = _cuMaxE(cu); f.HostPrice = ShopRules.CarUpgradeCost(_cuPriceE(cu), f.Current, reward); }
                        else if (r.Kind == ShopKind.CarTraction) { f.Current = _cuTraction(cu); f.Max = _cuMaxT(cu); f.HostPrice = ShopRules.CarUpgradeCost(_cuPriceT(cu), f.Current, reward); }
                        else { f.Current = _cuBrake(cu); f.Max = _cuMaxB(cu); f.HostPrice = ShopRules.CarUpgradeCost(_cuPriceB(cu), f.Current, reward); }
                        break;
                    }
                    break;
                case ShopKind.CarPaint:
                    foreach (var paint in All(_paintT)) if (_paintPref(paint) == r.Pref) { target = paint; f.Found = true; var list = Fast.Getter<object>(_paintT, "color_list")(paint) as System.Collections.ICollection; f.Max = list != null ? list.Count : 0; f.HostPrice = ShopRules.PaintPriceBound; break; }
                    break;
                case ShopKind.ToolUpgrade:
                    foreach (var it in ToolItems()) if (_itemPref(it) == r.Pref)
                    {
                        target = it; f.Found = true; f.Current = _itemCur(it); f.Max = _itemAmount(it); f.ChangeColor = _itemColor(it);
                        var costs = _itemCosts(it); f.HostPrice = costs != null && f.Current >= 0 && f.Current < costs.Count ? (int)costs[f.Current] : int.MaxValue; break;
                    }
                    break;
                case ShopKind.DroneUpgrade:
                    foreach (var up in DroneUpgrades()) if (_dUpPref(up) == r.Pref) { target = up; f.Found = true; f.Current = _getInt(r.Pref); f.HostPrice = _dUpCost(up); break; }
                    break;
                case ShopKind.DroneRestore:
                    foreach (var tech in All(_dTechT)) { var l = _dTechList(tech) as System.Collections.IList; if (l != null && r.Value >= 0 && r.Value < l.Count) { target = l[r.Value]; f.Found = true; f.HostPrice = _dShopCost(l[r.Value]); break; } }
                    break;
                case ShopKind.SharesBuy: case ShopKind.SharesSell:
                    if (r.Pref.EndsWith("_playershares", StringComparison.Ordinal))
                    {
                        string company = r.Pref.Substring(0, r.Pref.Length - "_playershares".Length);
                        f.Found = true; f.Held = _getInt(r.Pref); f.HostPrice = _getInt(company + "_value");
                    }
                    break;
            }
            return f;
        }

        // The original state change on the host's objects (the original method's non-UI effect), then the published record.
        void Deliver(ShopRequest r, ShopFacts f, object target)
        {
            int v = ShopRules.NewValue(r, f);
            switch (r.Kind)
            {
                case ShopKind.CarEngine: case ShopKind.CarTraction: case ShopKind.CarBrakes:
                    ApplyCar(target, r.Kind, v); break;
                case ShopKind.CarPaint:
                    _setPaintSave(target, v); _setColorRenderer.Invoke(target, new object[] { v }); _setInt(r.Pref, v); break;
                case ShopKind.ToolUpgrade:
                    ApplyTool(target, r.Pref, v, f.ChangeColor && v == 0 && f.Current >= f.Max); break;
                case ShopKind.DroneUpgrade:
                    _setInt(r.Pref, 1);
                    // DroneUpgradePanel.BuyUpgrade IL_00c5..IL_0103 (story12 "flyby_upgrade3"): the host's own AdvanceStory, only at that stage
                    if (_dUpAdvance(target) && StorySync.Instance != null) _log.Info("SHOP drone upgrade '" + r.Pref + "': " + StorySync.Instance.AdvanceIfStage(_dUpStory(target)));
                    break;
                case ShopKind.SharesBuy: case ShopKind.SharesSell:
                    _setInt(r.Pref, v); break;
                case ShopKind.DroneRestore:
                    break;   // the item goes into Player 2's inventory (original RestoreDrone on Player 2)
            }
            if (ShopRules.Publishes(r.Kind)) Publish(r.Kind, r.Pref, v);
        }

        void ApplyCar(object cu, ShopKind k, int v)
        {
            if (k == ShopKind.CarEngine) { _setCuEngine(cu, v); _setInt(_cuPrefE(cu), v); }
            else if (k == ShopKind.CarTraction) { _setCuTraction(cu, v); _setInt(_cuPrefT(cu), v); }
            else { _setCuBrake(cu, v); _setInt(_cuPrefB(cu), v); }
            // 0.1.9: CarUpgrades.Start assigns carController and the unmodified drive force / friction / brakes, then reads these keys and refreshes
            // itself. Before that (inactive car, scene still loading) the refresh dereferences null, and there is nothing to refresh yet.
            if (_cuController(cu) as UnityEngine.Object != null) _refreshOnCar.Invoke(cu, null);   // EVP drive force / friction / brakes from the levels
            else _log.Info("SHOP " + k + " = " + v + " stored for a car that has not started yet (its original Start applies it)");
        }

        void ApplyTool(object item, string pref, int v, bool wrapped)
        {
            _setItemCur(item, v); _setInt(pref, v);
            if (wrapped) { _setInt(pref + "_cost", 1); try { _setPricesZero.Invoke(item, null); } catch { } }   // BuyUpgrade IL_014a..IL_0170
        }

        void Publish(ShopKind k, string pref, int v)
        {
            if (!_book.Set(k, pref, v)) return;
            var wh = _world.Host; if (wh == null) return;
            var pages = _book.EncodePages(StateEntry.MaxValueBytes);
            if (pages == null) { _log.Error("SHOP published record exceeds " + ShopBook.MaxPages + " pages (" + _book.Count + " entries): not published"); return; }
            for (int p = 0; p < pages.Count; p++)
            {
                if (_pubPages[p] != null && Same(_pubPages[p], pages[p])) continue;
                wh.CommitShop(p, pages[p]); _pubPages[p] = pages[p];
            }
            _world.FlushOutbox(); _published++;
        }

        // host's own purchases (original ran on the shared cash): publish the new values
        static void HostCarPost(object __instance, MethodBase __originalMethod)
        {
            var i = Instance; if (i == null) return;
            try
            {
                var cu = _whipUs(__instance); if (cu == null) return;
                if (__originalMethod.Name == "UpgradeEngine") i.Publish(ShopKind.CarEngine, _cuPrefE(cu), _cuEngine(cu));
                else if (__originalMethod.Name == "UpgradeTraction") i.Publish(ShopKind.CarTraction, _cuPrefT(cu), _cuTraction(cu));
                else i.Publish(ShopKind.CarBrakes, _cuPrefB(cu), _cuBrake(cu));
            }
            catch (Exception ex) { i._log.Error("SHOP host car publish", ex); }
        }
        static void HostPaintPre(object __instance)
        {
            var i = Instance; if (i == null) return;
            try { if (_whipDeduct(__instance) <= 0) return; var paint = _whipPaint(__instance); if (paint != null) i.Publish(ShopKind.CarPaint, _paintPref(paint), _paintSave(paint)); }
            catch (Exception ex) { i._log.Error("SHOP host paint publish", ex); }
        }
        static object _toolItem;
        static void HostToolPre(object __instance) { var i = Instance; _toolItem = i != null ? i.CurrentItem(__instance) : null; }
        static void HostToolPost()
        {
            var i = Instance; var it = _toolItem; _toolItem = null; if (i == null || it == null) return;
            try { i.Publish(ShopKind.ToolUpgrade, _itemPref(it), _itemCur(it)); } catch (Exception ex) { i._log.Error("SHOP host tool publish", ex); }
        }
        static void HostDronePost(object __instance)
        {
            var i = Instance; if (i == null) return;
            try { var up = _dPanelUp(__instance); if (up != null && _getInt(_dUpPref(up)) == 1) i.Publish(ShopKind.DroneUpgrade, _dUpPref(up), 1); } catch (Exception ex) { i._log.Error("SHOP host drone publish", ex); }
        }
        static void HostSharesPost(object __instance)
        {
            var i = Instance; if (i == null) return;
            try { var pref = _stockPref(__instance); if (!string.IsNullOrEmpty(pref)) i.Publish(ShopKind.SharesBuy, pref, _getInt(pref)); } catch (Exception ex) { i._log.Error("SHOP host shares publish", ex); }
        }

        // host market values (StockCompany.SetNewValue is random per PC): publish "<company>_value"
        readonly List<Component> _market = new List<Component>(); object _marketScene; double _nextMarketFind;
        void HostMarket()
        {
            // the companies are fixed objects of the loaded scene (values change, objects do not)
            var gm = _world.GameManagerObject; bool find = !ReferenceEquals(gm, _marketScene) || _market.Count == 0 && Now >= _nextMarketFind;
            foreach (var c in _market) if (c == null) find = true;
            if (find) { _marketScene = gm; _nextMarketFind = Now + 10; _market.Clear(); _market.AddRange(All(_compT)); }
            foreach (var comp in _market)
            {
                var name = _compName(comp); if (string.IsNullOrEmpty(name)) continue;
                int v = _getInt(name + "_value"); if (v > 0) Publish(ShopKind.StockValue, name + "_value", v);
            }
        }

        // ================================================================ per frame
        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            if (_host) { if (now >= _nextMarket && _node.IsConnected) { _nextMarket = now + 2.0; try { HostMarket(); } catch (Exception ex) { _log.Error("SHOP market poll", ex); _nextMarket = now + 30; } } return; }
            foreach (var kv in _pend) if (now - kv.Value.At > 10) { _log.Info("SHOP " + kv.Value.Req + " #" + kv.Key + " timed out: nothing bought"); _pendPrefs.Remove(kv.Value.Req.Pref); if (kv.Value.Req.Kind == ShopKind.CarPaint) RevertPaint(kv.Value.Req.Pref); _pend.Remove(kv.Key); break; }
            var reg = _world.Registry;
            if (reg.Epoch != _epoch) { _epoch = reg.Epoch; _force = true; }   // another host session: page revisions start again
            bool force = _force || _retryAt >= 0 && now >= _retryAt; object scene = _world.GameManagerObject; int region = _world.LocalRegion;
            if (!_gate.Due(reg.HeadRev, _pageRev, region, scene, force, now)) return;
            _force = false; _retryAt = -1;
            _rx.Clear();
            for (int p = 0; p < ShopBook.MaxPages; p++)
            {
                var e = reg.Get(StateScope.Session, 0, ShopBook.PageKey(p));
                if (e != null && !ShopBook.TryDecodeAppend(e.Value, _rx)) { _log.Warn("SHOP published page " + p + " malformed: ignored"); return; }
            }
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); _passes++; _pass.Clear(); _inPass = true;
            try { ApplyPass(now); }
            finally { _inPass = false; _pass.Clear(); long dt = System.Diagnostics.Stopwatch.GetTimestamp() - t0; _passTicks += dt; if (dt > _passMax) _passMax = dt; }
        }

        void ApplyPass(double now)
        {
            foreach (var x in _rx.Entries)
            {
                if (_pendPrefs.Contains(x.Pref)) continue;
                try { ApplyClient(x); }   // one object that is not ready must not stop the other entries or the shop itself
                catch (Exception ex) { _retryAt = now + 2; if (_failed != x.Pref) { _failed = x.Pref; _log.Error("SHOP " + x.Kind + " '" + x.Pref + "' = " + x.Value + " could not be applied yet: retried", ex); } }
            }
        }

        // Player 2: the published value on the original key + live components (never a money change)
        void ApplyClient(ShopBook.Entry x)
        {
            if (_getInt(x.Pref) != x.Value) { _setInt(x.Pref, x.Value); _applied++; }
            switch (x.Kind)
            {
                case ShopKind.CarEngine: case ShopKind.CarTraction: case ShopKind.CarBrakes:
                    foreach (var cu in All(_cuT))
                    {
                        int cur = x.Kind == ShopKind.CarEngine ? (_cuPrefE(cu) == x.Pref ? _cuEngine(cu) : -1) : x.Kind == ShopKind.CarTraction ? (_cuPrefT(cu) == x.Pref ? _cuTraction(cu) : -1) : (_cuPrefB(cu) == x.Pref ? _cuBrake(cu) : -1);
                        if (cur >= 0 && cur != x.Value) { ApplyCar(cu, x.Kind, x.Value); _log.Info("SHOP applied " + x.Kind + " '" + x.Pref + "' = " + x.Value + " (original RefreshUpgradesOnCar)"); }
                    }
                    break;
                case ShopKind.CarPaint:
                    foreach (var paint in All(_paintT)) if (_paintPref(paint) == x.Pref && _paintSave(paint) != x.Value) { _setPaintSave(paint, x.Value); _setColorRenderer.Invoke(paint, new object[] { x.Value }); _log.Info("SHOP applied paint '" + x.Pref + "' = " + x.Value + " (original SetColorRenderer)"); }
                    break;
                case ShopKind.ToolUpgrade:
                    foreach (var it in ToolItems()) if (_itemPref(it) == x.Pref && _itemCur(it) != x.Value) { ApplyTool(it, x.Pref, x.Value, x.Value == 0 && _itemColor(it)); _log.Info("SHOP applied tool upgrade '" + x.Pref + "' = " + x.Value); }
                    break;
                case ShopKind.StockValue:
                    foreach (var comp in All(_compT)) if (_compName(comp) + "_value" == x.Pref && _compValue(comp) != x.Value) _setCompValue(comp, x.Value);
                    break;
            }
        }

        internal string Stats { get { return "SHOP_STATS passes " + _passes + " avg " + (_passes > 0 ? (_passTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _passes).ToString("0.00") : "-") + " ms max " + (_passMax * 1000.0 / System.Diagnostics.Stopwatch.Frequency).ToString("0.00") + " ms searches " + _searches + " requests " + _requests + " accepted " + _accepted + " refused " + _refused + " charged " + _charged + " applied " + _applied + " published " + _published + " book " + (_host ? _book.Count : _rx.Count); } }

        public void Dispose()
        {
            if (Instance == this) Instance = null;
            if (_ok)
            {
                if (_host) { if (_world.Host != null && _world.Host.ShopHook == (Func<byte, StateEntry, ProposalCode>)HostProposal) _world.Host.ShopHook = null; }
                else { foreach (var c in Claimed) HostTxnHooks.Release(c); if (_world.ProposalResultHook19 == (Func<uint, ProposalCode, bool>)OnResult) _world.ProposalResultHook19 = null; }
            }
            try { if (_h != null) _h.UnpatchSelf(); } catch { }
            _h = null; _ok = false;
        }
    }
}
