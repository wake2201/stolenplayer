// W9.3.3 shared campaign knowledge on the ORIGINAL code: resident routines (habits) and RobTips.
// Routines - AI.DiscoverHabit(int) / DiscoverAllHabits() / DiscoverWhenNotHome() postfix on both PCs (IL: they write
//   AI.discoveredHabits[24] and SPrefs "<prefsHabitName>_<h>" = 1, "<name>_spot" = 1 with Inventory.spottedPeople++ once).
//   Host: merged into "w93h<bucket>"; Player 2: new bits proposed as "w93hab" (OR-merge, never removed, no reward twice: the host
//   counts spottedPeople only when ITS "_spot" key was still 0). Applied: SPrefs keys + the arrays of loaded residents.
// RobTips - BuyTip.BuyTipp (original page). Host / Player 1: the original purchase on the shared cash; the postfix publishes
//   "w93t". Player 2 (WalletPolicy HostTxn, claimed here): prefix -> "w93tip"; the host checks "never twice / original price /
//   shared cash", charges once and writes the original keys (TipPref, unlock_cameras); then the ORIGINAL BuyTipp runs on Player 2
//   with its own deduction netted out (sound, CheckTip, side info, habit learning coroutine -> shared routines). The other PC
//   follows "w93t": TipPref + camera keys, CheckTip on its loaded page. A tip already bought is refused before any request.
// Cost: hooks only at a discovery / purchase; client work only on a registry head change; host tip poll 1 Hz over the cached page.
using System;
using System.Collections.Generic;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed partial class KnowledgeSync : IDisposable
    {
        static KnowledgeSync _inst;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        Harmony _h; bool _ok;
        static Type _aiT, _tipT;
        static Func<object, string> _aiName; static Func<object, int[]> _aiHabits;
        static Func<object, object> _tipTxt, _tipSprite;   // W9.3.4: BuyTip.tipTxt / side_info_image (BuyTipp IL_0064..IL_0070, original "new_tip" card)
        static Func<object, string> _tipPref; static Func<object, int> _tipPrice; static Func<object, string[]> _tipCams; static Action<object> _checkTip;
        static Func<object, object> _gmPs, _psInv; static Func<object, int> _money, _spotted; static Action<object, int> _setMoney, _setSpotted;
        static Func<string, int> _getInt; static Action<string, int> _setInt;
        static bool _resume;

        readonly Dictionary<string, uint> _habits = new Dictionary<string, uint>(StringComparer.Ordinal);   // merged (host) / committed (client)
        readonly Dictionary<string, uint> _reported = new Dictionary<string, uint>(StringComparer.Ordinal); // client: last proposed
        readonly bool[] _bucketDirty = new bool[HabitBook.Buckets];
        readonly uint[] _bucketRev = new uint[HabitBook.Buckets];
        HashSet<uint> _tips = new HashSet<uint>(); byte[] _tipsPublished; uint _tipsRev;
        readonly Dictionary<uint, ProposalCode> _answered = new Dictionary<uint, ProposalCode>(); readonly Queue<uint> _answeredOrder = new Queue<uint>();
        sealed class TipPending { public uint Id; public TipBuyRequest Req; public object Tip; public double At; }
        readonly Dictionary<uint, TipPending> _tipPending = new Dictionary<uint, TipPending>();
        readonly Dictionary<uint, uint> _habitPending = new Dictionary<uint, uint>();
        uint _nonce, _head = uint.MaxValue, _epoch; double _nextPoll, _nextFlush;
        Func<object, object> _psHabit; Func<object, Animation> _habAnim; long _presented;   // W10.6: original discovery presentation
        // W11.2 (D1): original routines UI refresh (NPCHabits.<UpdateBehaviour>d__13 IL_004f..IL_009b body: Habit_Displayer_Box.Display on
        // every active display object with an assigned AI) + measured latency per stage
        Type _boxT; Func<object, GameObject[]> _nhDisplay; Func<object, object> _boxAI; Action<object> _boxDisplay;
        bool _passDone; long _uiRefreshes, _uiBoxes, _latSamples; double _latMaxApply, _latMaxUi, _latMaxRound, _latSumEnd;
        readonly Dictionary<string, long> _reportAt = new Dictionary<string, long>(StringComparer.Ordinal);
        static double Ms(long from, long to) { return (to - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; }
        static long Ts { get { return System.Diagnostics.Stopwatch.GetTimestamp(); } }
        long _habitReports, _habitMerged, _habitApplied, _spots, _tipBuys, _tipCharged, _tipRefused, _tipFollowed;

        public bool Ready { get { return _ok; } }
        static double Now { get { return Time.realtimeSinceStartup; } }

        public KnowledgeSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host;
            try
            {
                _aiT = AccessTools.TypeByName("AI"); _tipT = AccessTools.TypeByName("BuyTip");
                var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var inv = AccessTools.TypeByName("Inventory"); var sp = AccessTools.TypeByName("SPrefs");
                _aiName = Fast.Getter<string>(_aiT, "prefsHabitName"); _aiHabits = Fast.Getter<int[]>(_aiT, "discoveredHabits");
                _tipPref = Fast.Getter<string>(_tipT, "TipPref"); _tipPrice = Fast.Getter<int>(_tipT, "price"); _tipCams = Fast.Getter<string[]>(_tipT, "unlock_cameras"); _checkTip = Fast.Call0(_tipT, "CheckTip");
                _tipTxt = Fast.Getter<object>(_tipT, "tipTxt"); _tipSprite = Fast.Getter<object>(_tipT, "side_info_image"); OriginalNotify.Log = log;
                _gmPs = Fast.Getter<object>(gm, "PS"); _psInv = Fast.Getter<object>(ps, "invScript");
                var nh = AccessTools.TypeByName("NPCHabits"); _psHabit = Fast.Getter<object>(ps, "habitScript"); _habAnim = nh != null ? Fast.Getter<Animation>(nh, "DiscoverAnim") : null;
                _boxT = AccessTools.TypeByName("Habit_Displayer_Box");
                _nhDisplay = nh != null ? Fast.Getter<GameObject[]>(nh, "NPC_Display_Objects") : null;
                _boxAI = _boxT != null ? Fast.Getter<object>(_boxT, "assignedAI") : null; _boxDisplay = _boxT != null ? Fast.Call0(_boxT, "Display") : null;
                if (_nhDisplay == null || _boxAI == null || _boxDisplay == null) log.Warn("KNOW original routines UI (NPCHabits.NPC_Display_Objects / Habit_Displayer_Box.Display) not found: a shared routine shows at the next game hour");
                _money = Fast.Getter<int>(ps, "moneyAm"); _setMoney = Fast.Setter<int>(ps, "moneyAm");
                _spotted = Fast.Getter<int>(inv, "spottedPeople"); _setSpotted = Fast.Setter<int>(inv, "spottedPeople");
                var gi = sp != null ? AccessTools.Method(sp, "GetInt", new[] { typeof(string) }) : null;
                var si = sp != null ? AccessTools.Method(sp, "SetInt", new[] { typeof(string), typeof(int) }) : null;
                if (gi != null) _getInt = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), gi);
                if (si != null) _setInt = (Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), si);
                var dh = _aiT != null ? AccessTools.Method(_aiT, "DiscoverHabit", new[] { typeof(int) }) : null;
                var da = _aiT != null ? AccessTools.Method(_aiT, "DiscoverAllHabits", Type.EmptyTypes) : null;
                var dn = _aiT != null ? AccessTools.Method(_aiT, "DiscoverWhenNotHome", Type.EmptyTypes) : null;
                var buy = _tipT != null ? AccessTools.Method(_tipT, "BuyTipp", Type.EmptyTypes) : null;
                if (_aiName == null || _aiHabits == null || _tipPref == null || _tipPrice == null || _tipCams == null || _checkTip == null || _gmPs == null || _psInv == null
                    || _money == null || _setMoney == null || _spotted == null || _setSpotted == null || _getInt == null || _setInt == null || dh == null || da == null || dn == null || buy == null)
                { _log.Error("KNOW original habit / BuyTip API incomplete: routines and RobTips stay per PC" + (_host ? "" : " (Player 2's tip purchase refused by the wallet)")); return; }
                _h = new Harmony("com.ts2mp.multiplayer.knowledge");
                var post = new HarmonyMethod(AccessTools.Method(typeof(KnowledgeSync), "HabitPostfix"));
                _h.Patch(dh, postfix: post); _h.Patch(da, postfix: post); _h.Patch(dn, postfix: post);
                InitDiscovery();   // W9.3.4 cameras / stash icons / residences + hint bulbs (KnowledgeSync.Discovery.cs)
                if (_host) { _h.Patch(buy, postfix: new HarmonyMethod(AccessTools.Method(typeof(KnowledgeSync), "HostBuyPostfix"))); W933Router.Knowledge = HostProposal; }
                else
                {
                    HostTxnHooks.Claim("BuyTip.BuyTipp");                                      // WalletPolicy HostTxn: this host transaction owns it
                    _h.Patch(buy, new HarmonyMethod(AccessTools.Method(typeof(KnowledgeSync), "ClientBuyPrefix")));
                    W933Router.KnowledgeResult = OnResult;
                }
                W933Router.Install(world);
                _inst = this; _ok = true;
                _log.Info("KNOW shared resident routines (merged, rewards once) and RobTips (" + (_host ? "host: original purchase on the shared cash, Player-2 purchases charged once" : "client: purchases are host transactions") + ") ready");
            }
            catch (Exception ex) { _log.Error("KNOW init failed (routines / RobTips stay per PC)", ex); if (_h != null) { try { _h.UnpatchSelf(); } catch { } _h = null; } }
        }

        public void Dispose()
        {
            if (_h != null) { try { _h.UnpatchSelf(); } catch { } _h = null; }
            if (!_host) HostTxnHooks.Release("BuyTip.BuyTipp");
            if (W933Router.Knowledge == (Func<byte, StateEntry, ProposalCode>)HostProposal) W933Router.Knowledge = null;
            if (W933Router.KnowledgeResult == (Func<uint, ProposalCode, bool>)OnResult) W933Router.KnowledgeResult = null;
            if (_inst == this) _inst = null;
            _ok = false;
        }

        object Ps() { var gm = _world.GameManagerObject; return gm != null ? _gmPs(gm) : null; }

        static uint MaskOf(object ai)
        {
            var name = _aiName(ai); var a = _aiHabits(ai); uint m = 0;
            if (a != null) for (int h = 0; h < 24 && h < a.Length; h++) if (a[h] != 0) m |= 1u << h;
            if (!string.IsNullOrEmpty(name) && _getInt(name + "_spot") != 0) m |= HabitEntry.SpotBit;
            return m;
        }

        // ---------------------------------------------------------------- routines
        internal static long DiscoverCalls;   // W10 MarkDiag: original discoveries seen (any PC role)
        static void HabitPostfix(object __instance)
        {
            DiscoverCalls++;
            var i = _inst; if (i == null || _applying) return;
            try { i.OnDiscovered(__instance); } catch (Exception ex) { i._log.Error("KNOW habit postfix", ex); }
        }
        static bool _applying;

        void OnDiscovered(object ai)
        {
            var name = _aiName(ai); if (!HabitEntry.ValidName(name)) return;
            uint mask = MaskOf(ai), known; _habits.TryGetValue(name, out known);
            if (!HabitEntry.Adds(known, mask)) return;
            if (_host)
            {
                long h0 = Ts;
                _habits[name] = HabitEntry.Merge(known, mask); _bucketDirty[HabitBook.Bucket(name)] = true; _habitMerged++;
                FlushHabits(); _world.FlushOutbox();   // W11.2 (D1): committed and sent at once (0.38.1: next 0.5 s flush tick)
                _log.Info("KNOW host P1 routine " + new HabitEntry { Name = name, Mask = _habits[name] } + " (original discovery): shared, committed + sent in " + Ms(h0, Ts).ToString("0.00") + " ms");
                return;
            }
            uint sent; _reported.TryGetValue(name, out sent);
            if (!HabitEntry.Adds(HabitEntry.Merge(known, sent), mask) || !_node.IsConnected || !_world.Synced) return;
            _reported[name] = HabitEntry.Merge(sent, mask);
            var e = new HabitEntry { Name = name, Mask = HabitEntry.Merge(known, mask) };
            long c0 = Ts;
            uint id = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.HabitReport, Value = HabitBook.EncodeReport(e, ++_nonce) });   // sent at once
            _habitPending[id] = _nonce; _habitReports++; _reportAt[name] = Ts;
            _log.Info("KNOW Player-2 routine " + e + " (original discovery) reported #" + id + " (hook -> sent " + Ms(c0, Ts).ToString("0.00") + " ms)");
        }

        ProposalCode HostHabit(byte slot, StateEntry p)
        {
            HabitEntry e; uint nonce;
            if (!HabitBook.TryDecodeReport(p.Value, out e, out nonce)) return ProposalCode.Invalid;
            uint known; _habits.TryGetValue(e.Name, out known);
            if (!HabitEntry.Adds(known, e.Mask)) return ProposalCode.Unchanged;
            uint merged = HabitEntry.Merge(known, e.Mask);
            bool spotNew = e.Spot && _getInt(e.Name + "_spot") == 0;
            _habits[e.Name] = merged; _bucketDirty[HabitBook.Bucket(e.Name)] = true; _habitMerged++;
            long r0 = Ts;
            Apply(e.Name, merged);
            long r1 = Ts; int boxes = RefreshHabitUi(); long r2 = Ts;
            Present(e.Name);   // the teammate discovered it: same notification as the original discovery here
            Latency(e.Name, new DiscoveryLatency { HookToSend = -1, RoundTrip = -1, ReceiveToApply = Ms(r0, r1), ApplyToUi = boxes > 0 ? Ms(r1, r2) : -1 }, boxes);
            if (spotNew)
            {   // the original spot reward (Inventory.spottedPeople++) exactly once for the campaign
                var ps = Ps(); var inv = ps != null ? _psInv(ps) : null;
                if (inv != null) { _setSpotted(inv, _spotted(inv) + 1); _spots++; }
            }
            _log.Info("KNOW P" + slot + " routine " + new HabitEntry { Name = e.Name, Mask = merged } + " merged" + (spotNew ? ", resident spotted once (spottedPeople)" : ""));
            FlushHabits(); _world.FlushOutbox();
            return ProposalCode.Accepted;
        }

        // SPrefs keys of the original discovery + the arrays of loaded residents (no animation, no reward, no story step).
        void Apply(string name, uint mask)
        {
            for (int h = 0; h < 24; h++) if ((mask & (1u << h)) != 0 && _getInt(name + "_" + h) == 0) _setInt(name + "_" + h, 1);
            if ((mask & HabitEntry.SpotBit) != 0 && _getInt(name + "_spot") == 0) _setInt(name + "_spot", 1);
            _applying = true;
            try
            {
                foreach (var o in UnityEngine.Object.FindObjectsOfType(_aiT))
                {
                    if (!string.Equals(_aiName(o), name, StringComparison.Ordinal)) continue;
                    var a = _aiHabits(o); if (a == null) continue;
                    for (int h = 0; h < 24 && h < a.Length; h++) if ((mask & (1u << h)) != 0) a[h] = 1;
                }
            }
            finally { _applying = false; }
            _habitApplied++;
        }

        // W10.6: the original AI.DiscoverHabit notification (IL_009b..IL_00af: PS.habitScript.DiscoverAnim.Play("SideAnim")) for a
        // routine the teammate discovered - 0.37.5 updated the SPrefs / AI arrays silently, so the routines tab changed without
        // the game's own discovery notice on one PC. No reward, no story step (those run once on the discovering PC).
        void Present(string name)
        {
            if (_psHabit == null || _habAnim == null) return;
            try
            {
                var ps = Ps(); var hs = ps != null ? _psHabit(ps) : null; var an = hs != null ? _habAnim(hs) : null;
                if (an == null) return;
                an.Play("SideAnim"); _presented++;
                _log.Info("KNOW routine of '" + name + "' discovered by the teammate: original discovery notice played");
            }
            catch (Exception ex) { _log.Warn("KNOW discovery notice failed (" + ex.Message + ")"); }
        }

        // W11.2 (D1): the original routines panel refresh. NPCHabits.SHOW_HABITS -> <UpdateBehaviour>d__13 waits 0.1 s and then runs
        // IL_004f..IL_009b: for every NPC_Display_Objects[i] activeInHierarchy whose Habit_Displayer_Box.assignedAI != null -> Display().
        // The original starts it only on a game-hour change (NPCHabits.Update IL_0000..IL_0014) or Begin (possession / mark), which is
        // why a shared routine appeared 30..60 s late. The same loop runs here at once (without the 0.1 s wait). Returns the boxes
        // refreshed (0 = panel closed: Begin shows the arrays when it opens), -1 = UI members missing.
        int RefreshHabitUi()
        {
            if (_nhDisplay == null || _boxAI == null || _boxDisplay == null) return -1;
            try
            {
                var ps = Ps(); var hs = ps != null ? _psHabit(ps) as Component : null;
                if (hs == null || !hs.gameObject.activeInHierarchy) return 0;
                var arr = _nhDisplay(hs); if (arr == null) return 0;
                int n = 0;
                foreach (var go in arr)
                {
                    if (go == null || !go.activeInHierarchy) continue;
                    var box = go.GetComponent(_boxT); if (box == null || (_boxAI(box) as UnityEngine.Object) == null) continue;
                    _boxDisplay(box); n++;
                }
                if (n > 0) { _uiRefreshes++; _uiBoxes += n; }
                return n;
            }
            catch (Exception ex) { _log.Warn("KNOW routines UI refresh failed (" + ex.Message + ")"); return -1; }
        }

        void Latency(string name, DiscoveryLatency l, int boxes)
        {
            _latSamples++;
            if (l.ReceiveToApply > _latMaxApply) _latMaxApply = l.ReceiveToApply;
            if (l.ApplyToUi > _latMaxUi) _latMaxUi = l.ApplyToUi;
            if (l.RoundTrip > _latMaxRound) _latMaxRound = l.RoundTrip;
            double end = DiscoveryLatency.EndToEnd(l.HookToSend, l.RoundTrip > 0 ? l.RoundTrip : _node.LatencyMs * 2.0, l.ReceiveToApply, l.ApplyToUi);
            _latSumEnd += end;
            _log.Info("KNOW latency routine '" + name + "': " + l + " | routines panel " + (boxes > 0 ? boxes + " box(es) refreshed" : boxes == 0 ? "closed (shown when opened)" : "n/a")
                + " | one-way estimate " + end.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms (transport RTT " + _node.LatencyMs + " ms, target < " + DiscoveryLatency.TargetMs + " ms)");
        }

        void FlushHabits()
        {
            if (!_host || _world.Host == null) return;
            for (int b = 0; b < HabitBook.Buckets; b++)
            {
                if (!_bucketDirty[b]) continue;
                _bucketDirty[b] = false;
                var list = new List<HabitEntry>();
                foreach (var kv in _habits) if (HabitBook.Bucket(kv.Key) == b) list.Add(new HabitEntry { Name = kv.Key, Mask = kv.Value });
                list.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
                _world.Host.CommitW9(0, HabitBook.Key(b), HabitBook.Encode(list));
            }
        }

        // ---------------------------------------------------------------- RobTips
        static List<object> Tips()
        {
            var r = new List<object>();
            foreach (var o in Resources.FindObjectsOfTypeAll(_tipT))
            {
                var c = o as Component; if (c == null || !c.gameObject.scene.IsValid()) continue;   // scene objects only (inactive phone pages included)
                r.Add(o);
            }
            return r;
        }
        List<object> _tipCache; double _nextTipCache;
        List<object> TipCache(double now)
        {
            if (_tipCache != null && _tipCache.TrueForAll(o => (o as UnityEngine.Object) != null)) return _tipCache;
            if (now < _nextTipCache) return _tipCache ?? new List<object>();
            _nextTipCache = now + 5.0; _tipCache = Tips();
            return _tipCache;
        }
        object FindTip(uint id) { foreach (var t in TipCache(Now)) if (TipBook.Id(_tipPref(t)) == id) return t; return null; }

        static void HostBuyPostfix(object __instance)
        {
            var i = _inst; if (i == null) return;
            try
            {
                var pref = _tipPref(__instance);
                if (_getInt(pref) == 1 && i._tips.Add(TipBook.Id(pref))) { i._tipBuys++; i._log.Info("KNOW host P1 bought tip '" + pref + "' with the original purchase (shared cash): shared"); i.PublishTips(); i.RefreshMarkers(pref); }
            }
            catch (Exception ex) { i._log.Error("KNOW host tip postfix", ex); }
        }

        static bool ClientBuyPrefix(object __instance)
        {
            var i = _inst; if (i == null) return false;                                       // fail closed: never a second, local purchase
            if (_resume) return true;
            try { return i.ClientBuy(__instance); }
            catch (Exception ex) { i._log.Error("KNOW tip purchase gate failed (nothing bought)", ex); return false; }
        }

        bool ClientBuy(object tip)
        {
            var pref = _tipPref(tip); int price = _tipPrice(tip); var ps = Ps();
            if (ps == null) return false;
            if (_money(ps) < price) return true;                                             // the original does nothing below the price
            uint id = TipBook.Id(pref);
            if (_tips.Contains(id) || _getInt(pref) == 1) { _setInt(pref, 1); _checkTip(tip); _log.Info("KNOW tip '" + pref + "' already bought (shared): not bought twice"); return false; }
            foreach (var p in _tipPending.Values) if (p.Req.Tip == id) return false;
            if (!_node.IsConnected || !_world.Synced) { _log.Info("KNOW tip '" + pref + "' not bought: not connected"); return false; }
            var req = new TipBuyRequest { Tip = id, Price = price, Nonce = ++_nonce };
            var pend = new TipPending { Req = req, Tip = tip, At = Now };
            pend.Id = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.TipBuy, Value = req.ToBytes() });
            _tipPending[pend.Id] = pend; _tipBuys++;
            _log.Info("KNOW Player-2 buys tip '" + pref + "' (" + price + ") #" + pend.Id + ": the host charges the shared cash once");
            return false;
        }

        ProposalCode HostTip(byte slot, StateEntry p)
        {
            TipBuyRequest r;
            if (!TipBuyRequest.TryParse(p.Value, out r)) return ProposalCode.Invalid;
            ProposalCode prev; if (_answered.TryGetValue(r.Nonce, out prev)) return prev;
            var ps = Ps(); if (ps == null) return ProposalCode.Busy;
            var tip = FindTip(r.Tip); if (tip == null) { _tipRefused++; _log.Warn("KNOW P" + slot + " tip " + r.Tip.ToString("X8") + " refused: no such original tip on the host"); return Remember(r.Nonce, ProposalCode.Invalid); }
            var pref = _tipPref(tip); string why;
            var code = TipBook.Decide(_getInt(pref) == 1 || _tips.Contains(r.Tip), _tipPrice(tip), r.Price, _money(ps), out why);
            if (code != ProposalCode.Accepted) { _tipRefused++; _log.Info("KNOW P" + slot + " tip '" + pref + "' -> " + code + " (" + why + ")"); return Remember(r.Nonce, code); }
            int before = _money(ps);
            _setMoney(ps, before - _tipPrice(tip));                                           // BuyTipp IL_0034..0046 on the shared cash, once
            _setInt(pref, 1);                                                                 // IL_0016
            var cams = _tipCams(tip); if (cams != null) foreach (var c in cams) if (!string.IsNullOrEmpty(c)) _setInt(c, 1);   // IL_008f..00b7
            try { _checkTip(tip); } catch { }
            _tips.Add(r.Tip); _tipCharged++;
            _log.Info("KNOW P" + slot + " bought tip '" + pref + "': charged once (shared cash " + before + " -> " + _money(ps) + "), keys written; habit learning runs on Player 2 and is shared as routines");
            RefreshMarkers(pref);                          // W9.3.4: the loaded hint bulb of this tip lights up here
            NewTip(tip, "Player 2 bought tip " + pref);   // W9.3.4: the original "new_tip" card on the host too (nothing charged twice)
            PublishTips(); _world.FlushOutbox();
            return Remember(r.Nonce, ProposalCode.Accepted);
        }

        ProposalCode Remember(uint nonce, ProposalCode c)
        {
            _answered[nonce] = c; _answeredOrder.Enqueue(nonce);
            while (_answeredOrder.Count > 256) _answered.Remove(_answeredOrder.Dequeue());
            return c;
        }

        void PublishTips()
        {
            if (!_host || _world.Host == null) return;
            var b = TipBook.Encode(_tips);
            if (_tipsPublished != null && b.Length == _tipsPublished.Length && Same(b, _tipsPublished)) return;
            _world.Host.CommitW9(0, WorldKeys.TipPrefix, b); _tipsPublished = b;
            _log.Info("KNOW host published " + _tips.Count + " bought tip(s)");
        }
        static bool Same(byte[] a, byte[] b) { for (int k = 0; k < a.Length; k++) if (a[k] != b[k]) return false; return true; }

        ProposalCode HostProposal(byte slot, StateEntry p)
        {
            if (_world.GameManagerObject == null) return ProposalCode.Busy;
            if (p.Key == WorldKeys.DiscoveryReport) return HostDiscovery(slot, p);
            if (p.Key == WorldKeys.DigReport) return HostDig(slot, p);
            return p.Key == WorldKeys.TipBuy ? HostTip(slot, p) : HostHabit(slot, p);
        }

        bool OnResult(uint id, ProposalCode code)
        {
            if (OnDiscoveryResult(id, code) || OnDigResult(id, code)) return true;
            uint n; if (_habitPending.TryGetValue(id, out n)) { _habitPending.Remove(id); if (code != ProposalCode.Accepted && code != ProposalCode.Unchanged) _reported.Clear(); return true; }
            TipPending p; if (!_tipPending.TryGetValue(id, out p)) return false;
            _tipPending.Remove(id);
            if (code != ProposalCode.Accepted) { _tipRefused++; _log.Info("KNOW Player-2 tip #" + id + " -> " + code + ": nothing bought"); _head = uint.MaxValue; return true; }
            RunOriginalBuy(p);
            return true;
        }

        // The ORIGINAL BuyTipp on Player 2 after the host charged once: its own deduction is netted out (the shared cash mirror follows).
        void RunOriginalBuy(TipPending p)
        {
            var tip = p.Tip as Component; var ps = Ps();
            if (tip == null || ps == null) { _log.Info("KNOW Player-2 tip committed: page gone - shown from the shared book"); _head = uint.MaxValue; return; }
            int before = _money(ps), price = _tipPrice(tip);
            _setMoney(ps, before + price);
            _resume = true;
            try { AccessTools.Method(_tipT, "BuyTipp").Invoke(tip, null); }
            catch (Exception ex) { _log.Error("KNOW original BuyTipp after the commit failed", ex); }
            finally { _resume = false; if (_money(ps) != before) _setMoney(ps, before); }
            _tips.Add(p.Req.Tip); RefreshMarkers(_tipPref(tip));
            _log.Info("KNOW Player-2 tip '" + _tipPref(tip) + "' committed by the host: original purchase ran here (sound, page, side info, habit learning)");
        }

        // ---------------------------------------------------------------- per frame
        public void Update()
        {
            if (!_ok) return;
            double now = Now;
            OriginalNotify.Pump();
            ScenePass(now); DigFrame(now);
            if (_host)
            {
                if (now >= _nextFlush) { bool dd = false; foreach (var d in _discDirty) dd |= d; if (dd) { FlushDiscoveries(); _world.FlushOutbox(); } }
                if (now >= _nextFlush) { _nextFlush = now + 0.5; bool any = false; foreach (var d in _bucketDirty) any |= d; if (any) { FlushHabits(); _world.FlushOutbox(); } }
                if (now >= _nextPoll && _world.GameManagerObject != null)
                {   // host keys written outside BuyTipp (story / heist LearnAllHabits, checkpoint loads): tips from the loaded page
                    _nextPoll = now + 2.0;
                    bool changed = false;
                    foreach (var t in TipCache(now)) { var pref = _tipPref(t); if (_getInt(pref) == 1 && _tips.Add(TipBook.Id(pref))) changed = true; }
                    if (changed) { PublishTips(); _world.FlushOutbox(); }
                }
                return;
            }
            if (_tipPending.Count > 0 && !_node.IsConnected) { _tipPending.Clear(); _log.Info("KNOW pending tip purchase dropped (disconnected): nothing bought"); }
            var reg = _world.Registry;
            if (reg.HeadRev == _head && reg.Epoch == _epoch) return;
            if (_world.GameManagerObject == null) return;
            if (reg.Epoch != _epoch) _passDone = false;   // new session / campaign: the next pass is the join replay again
            _head = reg.HeadRev; _epoch = reg.Epoch;
            FollowDiscoveries(reg);
            long p0 = Ts; int habChanged = 0; string lastName = null; bool lastLive = false;
            for (int b = 0; b < HabitBook.Buckets; b++)
            {
                var e = reg.Get(StateScope.Session, 0, HabitBook.Key(b)); List<HabitEntry> list;
                if (e == null || e.Rev == _bucketRev[b] || !HabitBook.TryDecode(e.Value, out list)) continue;
                bool live = HabitEntry.LivePass(_passDone, _bucketRev[b]);   // W11.2 (D1): only the session's first pass is the silent join replay
                _bucketRev[b] = e.Rev;
                foreach (var h in list)
                {
                    uint known; _habits.TryGetValue(h.Name, out known);
                    if (known == h.Mask) continue;
                    uint mine; _reported.TryGetValue(h.Name, out mine);
                    _habits[h.Name] = h.Mask; Apply(h.Name, h.Mask); habChanged++; lastName = h.Name; lastLive = live;
                    if (live && HabitEntry.PresentShared(known, mine, h.Mask)) Present(h.Name);   // a routine only the host's player found
                    long at; if (_reportAt.TryGetValue(h.Name, out at) && (h.Mask & mine) == mine) { _reportAt.Remove(h.Name); _latMaxRound = Math.Max(_latMaxRound, Ms(at, p0)); _log.Info("KNOW routine '" + h.Name + "' merged by the host: report round trip " + Ms(at, p0).ToString("0.0") + " ms"); }
                }
            }
            if (habChanged > 0)
            {
                long p1 = Ts; int boxes = RefreshHabitUi(); long p2 = Ts;
                if (lastLive) Latency(habChanged == 1 ? lastName : habChanged + " routines", new DiscoveryLatency { HookToSend = -1, RoundTrip = -1, ReceiveToApply = Ms(p0, p1), ApplyToUi = boxes > 0 ? Ms(p1, p2) : -1 }, boxes);
            }
            if (_world.Synced) _passDone = true;
            var te = reg.Get(StateScope.Session, 0, WorldKeys.TipPrefix); HashSet<uint> tips;
            if (te != null && te.Rev != _tipsRev && TipBook.TryDecode(te.Value, out tips))
            {
                bool seen = _tipsRev != 0;                            // W9.3.4: the first decode after join / load is silent (no replay)
                _tipsRev = te.Rev; _tips = tips;
                foreach (var t in TipCache(now))
                {
                    var pref = _tipPref(t); if (!tips.Contains(TipBook.Id(pref)) || _getInt(pref) == 1) continue;
                    _setInt(pref, 1);
                    var cams = _tipCams(t); if (cams != null) foreach (var c in cams) if (!string.IsNullOrEmpty(c)) _setInt(c, 1);
                    try { _checkTip(t); } catch { }
                    RefreshMarkers(pref);
                    _tipFollowed++;
                    if (NotifyRules.NewTip(seen, false)) NewTip(t, "the host bought tip " + pref);
                    _log.Info("KNOW tip '" + pref + "' bought by the other player: shown as bought here (original keys + CheckTip)");
                }
            }
        }

        void NewTip(object tip, string what)
        {
            string body = null; object sprite = null;
            try { body = _tipTxt != null ? OriginalNotify.TextOf(_tipTxt(tip)) : null; sprite = _tipSprite != null ? _tipSprite(tip) : null; } catch { }
            OriginalNotify.SideInfo("new_tip", body, sprite, what);
        }

        public string Stats
        {
            get
            {
                return "KNOW_STATS residents=" + _habits.Count + " reports=" + _habitReports + " merged=" + _habitMerged + " applied=" + _habitApplied + " presented=" + _presented + " spots=" + _spots + " uiRefreshes=" + _uiRefreshes + " (" + _uiBoxes + " boxes) latency samples=" + _latSamples + " maxApply=" + _latMaxApply.ToString("0.00") + "ms maxUi=" + _latMaxUi.ToString("0.00") + "ms maxRoundTrip=" + _latMaxRound.ToString("0.0") + "ms meanOneWay=" + (_latSamples > 0 ? (_latSumEnd / _latSamples).ToString("0.0") : "-") + "ms"
                    + " tips=" + _tips.Count + " tipBuys=" + _tipBuys + " charged=" + _tipCharged + " refused=" + _tipRefused + " followed=" + _tipFollowed + DiscoveryStats + DigStats;
            }
        }
    }
}
