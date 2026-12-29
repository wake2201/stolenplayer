// 0.1.15 shared heist plans, the original side on each PC (rules: HeistPlans in src/Shared/Heists.cs, host decisions: Player2Sync).
//   Shop   Shop_Manager.Buy_Item has no ownership check of its own (SelectedNew hides the button once the plan is owned): a click on a page
//          that was opened before the other player got the plan is not started, the page is shown again (original SelectedNew: Sold_Out).
//   Board  HeistManager.SelectHeist evaluates the requirements only when a heist is selected: a plan that arrives while the board is open
//          selects the same heist again with the original method. EnableHeistUI does that itself whenever the board is opened.
// 4x per second: five int reads. No scene search, no allocation while nothing changes.
using System;
using System.Collections;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class HeistPlanSync : IDisposable
    {
        public static HeistPlanSync Instance;
        readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host; Harmony _h;
        readonly Func<object, object> _gmPs, _gmHeist, _psItems, _button, _buttonItem, _rightPanel; readonly Func<object, int> _id, _amt, _money, _selected; readonly Func<object, bool> _open;
        readonly System.Reflection.MethodInfo _itemPicked, _select, _selectedNew;
        readonly object[] _items = new object[HeistPlans.Ids.Length]; readonly int[] _seen = new int[HeistPlans.Ids.Length]; object _ps; double _next;
        UnityEngine.Object _shop;   // the shop page used last (OnEnable)
        public bool Ready { get; private set; }

        public HeistPlanSync(InstanceLog log, WorldSync world, bool host)
        {
            _log = log; _world = world; _host = host;
            var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var it = AccessTools.TypeByName("ItemID");
            var hm = AccessTools.TypeByName("HeistManager"); var sm = AccessTools.TypeByName("Shop_Manager"); var sb = AccessTools.TypeByName("Shop_Button");
            _gmPs = Fast.Getter<object>(gm, "PS"); _gmHeist = Fast.Getter<object>(gm, "HeistManager"); _psItems = Fast.Getter<object>(ps, "item_IDs"); _money = Fast.Getter<int>(ps, "moneyAm");
            _id = Fast.Getter<int>(it, "item_ID"); _amt = Fast.Getter<int>(it, "item_amount");
            _open = Fast.Getter<bool>(hm, "activatedUI"); _selected = Fast.Getter<int>(hm, "selectedHeist"); _rightPanel = Fast.Getter<object>(hm, "rightPanel");
            _button = Fast.Getter<object>(sm, "button_script_save"); _buttonItem = Fast.Getter<object>(sb, "assigned_itemID");
            _itemPicked = AccessTools.Method(it, "Item_Picked", new[] { typeof(string), typeof(float), typeof(bool), typeof(bool) });
            _select = AccessTools.Method(hm, "SelectHeist", new[] { typeof(int) }); _selectedNew = AccessTools.Method(sm, "SelectedNew", new[] { sb });
            var buy = AccessTools.Method(sm, "Buy_Item", Type.EmptyTypes); var enable = AccessTools.Method(sm, "OnEnable", Type.EmptyTypes);
            foreach (var f in GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic))
                if (f.IsInitOnly && f.GetValue(this) == null && f.Name != "_log" && f.Name != "_world") throw new Exception("original heist / shop member missing: " + f.Name);
            if (buy == null || enable == null) throw new Exception("original Shop_Manager.Buy_Item / OnEnable missing");
            _h = new Harmony("com.ts2mp.multiplayer.heistplan");
            _h.Patch(buy, new HarmonyMethod(AccessTools.Method(typeof(HeistPlanSync), "BuyPrefix")), new HarmonyMethod(AccessTools.Method(typeof(HeistPlanSync), "BuyPostfix")));
            _h.Patch(enable, null, new HarmonyMethod(AccessTools.Method(typeof(HeistPlanSync), "ShopPostfix")));
            Instance = this; Ready = true;
            if (host) Player2Sync.PlanToP1 = ToP1;
            if (_log != null) _log.Info("HEISTPLAN shared heist plans ready (" + (host ? "host decides" : "client follows the host") + ")");
        }

        object Ps() { var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) : null; var u = ps as UnityEngine.Object; return u != null && u ? ps : null; }

        void ToP1(object item, string name) { _itemPicked.Invoke(item, new object[] { name, 0f, true, false }); }

        public void Update()
        {
            double now = Time.realtimeSinceStartup;
            if (now < _next) return;
            _next = now + 0.25;
            var ps = Ps(); if (ps == null) { _ps = null; return; }
            bool first = !ReferenceEquals(ps, _ps);
            if (first)
            {
                var l = _psItems(ps) as IList; if (l == null || l.Count == 0) return;
                Array.Clear(_items, 0, _items.Length);
                foreach (var o in l) if (o != null) { int n = Array.IndexOf(HeistPlans.Ids, _id(o)); if (n >= 0 && _items[n] == null) _items[n] = o; }
                _ps = ps;
            }
            bool changed = false;
            for (int k = 0; k < _items.Length; k++)
            {
                int c = _items[k] != null ? _amt(_items[k]) : 0;
                if (c == _seen[k]) continue;
                if (!first && (c > 0) != (_seen[k] > 0)) { changed = true; _log.Info("HEISTPLAN plan " + HeistPlans.Ids[k] + (c > 0 ? " unlocked" : " no longer held") + " on this PC"); }
                _seen[k] = c;
            }
            if (changed) Refresh();
        }

        // Only pages that are open right now; the original refreshes a page by itself when it is opened.
        void Refresh()
        {
            var gm = _world.GameManagerObject; var hm = gm != null ? _gmHeist(gm) as Component : null;
            var panel = hm != null ? _rightPanel(hm) as GameObject : null;
            if (panel != null && _open(hm) && panel.activeInHierarchy) { _select.Invoke(hm, new object[] { _selected(hm) }); _log.Info("HEISTPLAN open heist board refreshed (original SelectHeist)"); }
            RefreshShop(_shop as Behaviour);
        }

        void RefreshShop(Behaviour shop)
        {
            if (shop == null || !shop.isActiveAndEnabled) return;
            var b = _button(shop) as UnityEngine.Object;
            if (b != null) _selectedNew.Invoke(shop, new object[] { b });
        }

        int PlanOf(object shop)
        {
            var b = _button(shop) as UnityEngine.Object; var item = b != null ? _buttonItem(b) as UnityEngine.Object : null;
            int id = item != null ? _id(item) : 0; return HeistPlans.Is(id) ? id : 0;
        }

        // __state = the balance before a purchase that Player 1 really starts, else int.MinValue
        static bool BuyPrefix(object __instance, out int __state)
        {
            __state = int.MinValue;
            var i = Instance; var p2 = Player2Sync.Instance; if (i == null || p2 == null) return true;
            try
            {
                int id = i.PlanOf(__instance); if (id == 0) return true;
                if (p2.PlanOwned(id)) { i.RefreshShop(__instance as Behaviour); return false; }
                var ps = i._host ? i.Ps() : null; if (ps != null) __state = i._money(ps);
            }
            catch (Exception ex) { i._log.Error("HEISTPLAN shop check failed", ex); }
            return true;
        }

        static void BuyPostfix(object __instance, int __state)
        {
            var i = Instance; var p2 = Player2Sync.Instance; if (__state == int.MinValue || i == null || p2 == null) return;
            try { int id = i.PlanOf(__instance); var ps = i.Ps(); if (id != 0 && ps != null) p2.HostPlanBought(id, __state - i._money(ps)); }
            catch (Exception ex) { i._log.Error("HEISTPLAN purchase hook failed", ex); }
        }

        static void ShopPostfix(object __instance) { var i = Instance; if (i != null) i._shop = __instance as UnityEngine.Object; }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) { Instance = null; Player2Sync.PlanToP1 = null; }
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
