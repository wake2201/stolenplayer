// 0.1.3 campaign counters and thief contracts, Unity side (facts and rules: src/Shared/Contracts.cs).
//   ContractUIObj.ClaimReward              Player 2: proposed; the original runs once after the host committed the contract (its money
//                                          is paid by the host into the shared cash, WalletSync reverts the local copy).
//   Inventory.FindHeavyInShopAndDestroy    Player 2: reports a counted heavy item, valid once per heavy sale granted by the host.
// Cost: once per second a handful of field reads and compares; a registry entry only when a counter changed.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class CountSync : IDisposable
    {
        static CountSync _inst;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host, _ok; readonly Harmony _h;
        static Type _mgrT; static MethodInfo _claim, _cancel; static Func<object, object> _gmPs, _psInv, _list, _uiContract, _item;
        static readonly string[] InvFields = { "moneyMade", "stolenBigItemsNr", "contractsComplete" }, MgrFields = { "currentRep", "currentLevel", "nextLevelRep" };
        static readonly Func<object, int>[] _get = new Func<object, int>[6]; static readonly Action<object, int>[] _set = new Action<object, int>[6];
        static Func<object, int> _reqLevel, _addMoney, _addRep, _itemId, _itemAmount, _money; static Action<object, int> _setMoney; static Func<object, bool> _infinite; static Func<object, string> _pref, _uiPref, _current;
        static Func<string, int> _getInt; static Action<string, int> _setInt;
        object _gm; UnityEngine.Object _mgr; CampaignCounts _pub; bool _havePub, _resume; double _next; uint _nonce = (uint)Environment.TickCount, _doneShown;
        sealed class Pending { public CountRequest Req; public object Ui; public double At; }
        readonly Dictionary<uint, Pending> _pending = new Dictionary<uint, Pending>(); readonly Dictionary<uint, ProposalCode> _answered = new Dictionary<uint, ProposalCode>();
        long _claims, _heavy, _refused, _income;

        public bool Ready { get { return _ok; } }
        static double Now { get { return Time.realtimeSinceStartup; } }

        public CountSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host; _h = new Harmony("ts2mp.counts");
            _mgrT = AccessTools.TypeByName("ContractManager"); var ui = AccessTools.TypeByName("ContractUIObj"); var inv = AccessTools.TypeByName("Inventory"); var ps = AccessTools.TypeByName("PlayerScript"); var gm = AccessTools.TypeByName("GameManager"); var item = AccessTools.TypeByName("ItemID"); var sp = AccessTools.TypeByName("SPrefs");
            if (_mgrT == null || ui == null || inv == null || ps == null || gm == null || item == null || sp == null) { _log.Warn("COUNT original types not found: campaign counters stay per PC"); return; }
            var lf = AccessTools.Field(_mgrT, "contracts"); var ct = lf != null && lf.FieldType.IsGenericType ? lf.FieldType.GetGenericArguments()[0] : null; if (ct == null) { _log.Warn("COUNT contract list not found: campaign counters stay per PC"); return; }
            _gmPs = Fast.Getter<object>(gm, "PS"); _psInv = Fast.Getter<object>(ps, "invScript"); _money = Fast.Getter<int>(ps, "moneyAm"); _setMoney = Fast.Setter<int>(ps, "moneyAm");
            for (int i = 0; i < 3; i++) { _get[i] = Fast.Getter<int>(inv, InvFields[i]); _set[i] = Fast.Setter<int>(inv, InvFields[i]); _get[i + 3] = Fast.Getter<int>(_mgrT, MgrFields[i]); _set[i + 3] = Fast.Setter<int>(_mgrT, MgrFields[i]); }
            _list = Fast.Getter<object>(_mgrT, "contracts"); _current = Fast.Getter<string>(_mgrT, "currentContract"); _cancel = AccessTools.Method(_mgrT, "CancelContract", Type.EmptyTypes); _claim = AccessTools.Method(ui, "ClaimReward", Type.EmptyTypes);
            _uiContract = Fast.Getter<object>(ui, "assignedContract"); _uiPref = Fast.Getter<string>(ui, "contractPref");
            _pref = Fast.Getter<string>(ct, "contractPref"); _infinite = Fast.Getter<bool>(ct, "isInfinite"); _reqLevel = Fast.Getter<int>(ct, "requiredRepLevel"); _addMoney = Fast.Getter<int>(ct, "addMoney"); _addRep = Fast.Getter<int>(ct, "addRep"); _item = Fast.Getter<object>(ct, "requiredItem");
            _itemId = Fast.Getter<int>(item, "item_ID"); _itemAmount = Fast.Getter<int>(item, "item_amount");
            var heavy = AccessTools.Method(inv, "FindHeavyInShopAndDestroy", Type.EmptyTypes); var g = AccessTools.Method(sp, "GetInt", new[] { typeof(string) }); var s = AccessTools.Method(sp, "SetInt", new[] { typeof(string), typeof(int) });
            foreach (var o in new object[] { _gmPs, _psInv, _money, _setMoney, _get[0], _get[1], _get[2], _get[3], _get[4], _get[5], _set[0], _set[1], _set[2], _set[3], _set[4], _set[5], _list, _current, _cancel, _claim, _uiContract, _uiPref, _pref, _infinite, _reqLevel, _addMoney, _addRep, _item, _itemId, _itemAmount, heavy, g, s })
                if (o == null) { _log.Warn("COUNT original members not found: campaign counters stay per PC"); return; }
            _getInt = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), g); _setInt = (Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), s);
            _inst = this;
            if (_host) W933Router.Counts = HostProposal;
            else
            {
                W933Router.CountsResult = OnResult;
                _h.Patch(_claim, prefix: new HarmonyMethod(typeof(CountSync), "ClaimPre"));
                _h.Patch(heavy, prefix: new HarmonyMethod(typeof(CountSync), "HeavyPre"), postfix: new HarmonyMethod(typeof(CountSync), "HeavyPost"));
            }
            _ok = true; _log.Info("COUNT shared: contracts, stolen heavy items and money made count for the campaign from both players");
        }

        public void Dispose() { if (_inst == this) { _inst = null; W933Router.Counts = null; W933Router.CountsResult = null; } _h.UnpatchSelf(); }

        // ---------------- Player 2 ----------------
        void Ask(CountOp op, int contract, object ui)
        {
            var q = new CountRequest { Op = op, Contract = (byte)contract, Nonce = ++_nonce };
            uint id = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.CountReport, Value = q.ToBytes() });
            _pending[id] = new Pending { Req = q, Ui = ui, At = Now }; _log.Info("COUNT Player-2 " + op + (contract > 0 ? " " + ContractRules.Pref(contract) : "") + ": proposed #" + id);
        }

        static bool ClaimPre(object __instance)
        {
            var i = _inst; if (i == null || i._resume) return true;
            try
            {
                int n = ContractRules.Number(_uiPref(__instance)); if (n == 0) return true;                 // endless contract: original, personal
                var c = _uiContract(__instance); var it = c != null ? _item(c) as UnityEngine.Object : null; if (it == null || _itemAmount(it) < 1 || !i._node.IsConnected || !i._world.Synced) return false;
                foreach (var p in i._pending.Values) if (p.Req.Contract == n) return false;
                i.Ask(CountOp.Contract, n, __instance); return false;
            }
            catch (Exception ex) { i._log.Error("COUNT contract hook failed (nothing claimed)", ex); return false; }
        }
        static void HeavyPre(object __instance, ref int __state) { __state = _get[1](__instance); }
        static void HeavyPost(object __instance, int __state)
        {
            var i = _inst; if (i == null || _get[1](__instance) <= __state) return;
            try { if (i._node.IsConnected && i._world.Synced) i.Ask(CountOp.HeavySold, 0, null); } catch (Exception ex) { i._log.Error("COUNT heavy item report failed", ex); }
        }

        bool OnResult(uint id, ProposalCode code)
        {
            Pending p; if (!_pending.TryGetValue(id, out p)) return false; _pending.Remove(id);
            _log.Info("COUNT Player-2 " + p.Req.Op + " #" + id + " -> " + code); if (code != ProposalCode.Accepted) { _refused++; return true; }
            if (p.Req.Op == CountOp.HeavySold) { _heavy++; return true; }
            _claims++; _doneShown |= 1u << (p.Req.Contract - 1);
            if ((UnityEngine.Object)p.Ui == null) return true;                                             // scene left: committed and paid by the host
            _resume = true; try { _claim.Invoke(p.Ui, null); } finally { _resume = false; } return true;
        }

        // ---------------- host ----------------
        ProposalCode HostProposal(byte slot, StateEntry e)
        {
            CountRequest q; if (!CountRequest.TryParse(e.Value, out q)) return ProposalCode.Invalid;
            ProposalCode prev; if (_answered.TryGetValue(q.Nonce, out prev)) return prev;
            object ps, inv; if (!Bind(out ps, out inv)) return ProposalCode.Busy;
            string why = null; ProposalCode code;
            if (q.Op == CountOp.HeavySold)
            {
                if (_world.Host.HeavySaleCredits > 0) { _world.Host.HeavySaleCredits--; _set[1](inv, _get[1](inv) + 1); _heavy++; code = ProposalCode.Accepted; } else { code = ProposalCode.NotAuthorized; why = "no granted heavy sale left to count"; }
            }
            else
            {
                object c = null; foreach (var o in (IEnumerable)_list(_mgr)) if (o != null && _pref(o) == ContractRules.Pref(q.Contract)) c = o;
                var it = c != null ? _item(c) as UnityEngine.Object : null; var p2 = Player2Sync.Instance; var now = Read(inv);
                if (it == null || _infinite(c)) { code = ProposalCode.Invalid; why = "no such contract"; }
                else if (p2 == null) { code = ProposalCode.Busy; why = "Player-2 book inactive"; }
                else code = ContractRules.Decide(now, q.Contract, _reqLevel(c), p2.P2Count(_itemId(it)), out why);
                if (code == ProposalCode.Accepted) code = p2.HostKeyTake(0, out why, new LootTake { Ns = IdentityNamespace.MainScene, ItemId = -1, Name = LootKeys.RawPrefix + ContractRules.DoneKey(q.Contract), Day = 1 });
                if (code == ProposalCode.Accepted)
                {
                    var n = ContractRules.Complete(now, q.Contract, _addMoney(c), _addRep(c)); Write(inv, n); int before = _money(ps); _setMoney(ps, before + _addMoney(c)); p2.PublishWalletNow(); _claims++;
                    _log.Info("COUNT Player " + slot + " completed " + ContractRules.Pref(q.Contract) + ": shared cash " + before + " -> " + _money(ps) + ", " + n);
                    if (_current(_mgr) == ContractRules.Pref(q.Contract)) _cancel.Invoke(_mgr, null);          // Player 1 had accepted the same one: free for another
                }
            }
            if (code != ProposalCode.Accepted) { _refused++; _log.Info("COUNT P" + slot + " " + q.Op + " -> " + code + " (" + why + ")"); if (code == ProposalCode.Busy) return code; }
            if (_answered.Count >= 256) _answered.Clear(); _answered[q.Nonce] = code; Publish(inv); return code;
        }

        // Player 2's booked income (sales). The skill points for it stay with Player 2's own original AddMoneyMade.
        internal static void HostIncome(int amount)
        {
            var i = _inst; if (i == null || !i._host || amount <= 0) return; object ps, inv; if (!i.Bind(out ps, out inv)) return;
            _set[0](inv, _get[0](inv) + amount); i._income += amount;
        }

        // ---------------- both PCs ----------------
        bool Bind(out object ps, out object inv)
        {
            ps = inv = null; var gm = _world.GameManagerObject; if (gm == null) return false;
            if (!ReferenceEquals(gm, _gm)) { _gm = gm; _mgr = null; _havePub = false; _doneShown = 0; }
            ps = _gmPs(gm); if ((UnityEngine.Object)ps == null) return false; inv = _psInv(ps); if ((UnityEngine.Object)inv == null) return false;
            if (_mgr == null) _mgr = UnityEngine.Object.FindObjectOfType(_mgrT); return _mgr != null;
        }
        CampaignCounts Read(object inv)
        {
            var c = new CampaignCounts { Money = _get[0](inv), Heavy = _get[1](inv), Contracts = _get[2](inv), Rep = _get[3](_mgr), Level = _get[4](_mgr), NextRep = _get[5](_mgr) };
            for (int i = 1; i <= ContractRules.Count; i++) if (_getInt(DoneKeys[i - 1]) == 1) c.Done |= 1u << (i - 1); return c;
        }
        static readonly string[] DoneKeys = MakeKeys(); static string[] MakeKeys() { var k = new string[ContractRules.Count]; for (int i = 0; i < k.Length; i++) k[i] = ContractRules.DoneKey(i + 1); return k; }
        static void Put(int i, object o, int v) { if (_get[i](o) != v) _set[i](o, v); }
        void Write(object inv, CampaignCounts c) { Put(0, inv, c.Money); Put(1, inv, c.Heavy); Put(2, inv, c.Contracts); Put(3, _mgr, c.Rep); Put(4, _mgr, c.Level); Put(5, _mgr, c.NextRep); }
        void Publish(object inv)
        {
            var c = Read(inv); if (_havePub && c.Same(_pub)) return;
            _pub = c; _havePub = true; _world.Host.CommitW9(0, WorldKeys.CountKey, c.ToBytes()); _world.FlushOutbox();
        }

        public void Update()
        {
            double now = Now; if (!_ok || now < _next) return; _next = now + 1;
            object ps, inv; if (!Bind(out ps, out inv)) return;
            if (_host) { if (_world.Host != null) Publish(inv); return; }
            foreach (var kv in _pending) if (!_node.IsConnected || now - kv.Value.At > 15) { _log.Warn("COUNT Player-2 " + kv.Value.Req.Op + " #" + kv.Key + " unanswered: the shared counters decide"); _pending.Remove(kv.Key); break; }
            if (_pending.Count > 0 || !_world.Synced || _world.Registry == null) return;
            var e = _world.Registry.Get(StateScope.Session, 0, WorldKeys.CountKey); CampaignCounts c; if (e == null || !CampaignCounts.TryParse(e.Value, out c)) return;
            Write(inv, c); uint fresh = c.Done & ~_doneShown; if (fresh == 0) return; _doneShown |= c.Done;
            for (int i = 1; i <= ContractRules.Count; i++)
                if ((fresh & (1u << (i - 1))) != 0) { if (_getInt(DoneKeys[i - 1]) != 1) _setInt(DoneKeys[i - 1], 1); if (_current(_mgr) == ContractRules.Pref(i)) _cancel.Invoke(_mgr, null); }   // completed by Player 1: free for another
        }

        public string Stats { get { return "COUNT claims " + _claims + " heavy " + _heavy + " income " + _income + " refused " + _refused + " | " + _pub; } }
    }
}
