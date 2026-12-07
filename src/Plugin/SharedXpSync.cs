// W9.1 (WP3) shared cooperative XP (rules, sources and IL facts: src/Shared/SharedXp.cs).
//   Capture (both roles): prefix + postfix around each verified original XP writer; delta = currentXPPoints after - before
//     (outermost call only). The original amount is never invented.
//   Host (Player 1): own reward -> XpLedger.Decide(1): Granted -> queued for Player 2; Duplicate (one-time object already
//     rewarded, e.g. a note Player 2 read first) -> the own delta is taken back. Player-2 report "w9xp" -> Decide(2):
//     Granted -> P1 gets it through the original GameManager.AddXP (original "+N XP" text) and it is queued for Player 2.
//   Player 2: own delta taken back in the same frame, report kept in "sharedxp-p2-<record>.dat" until the host answers;
//     committed queue "w9xpQ" entries with seq > applied are applied exactly once (teammate rewards through the original
//     AddXP, own rewards silently: the original already showed "+N XP"), the watermark is written, then "w9xpAck".
//   Host ledger "sharedxp-<profile>.dat" (FleetWriter, flushed before the queue is published).
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class SharedXpSync : IDisposable
    {
        internal static SharedXpSync Instance;
        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly bool _host;
        Harmony _h; bool _ok;
        Func<object, object> _gmPs; Func<object, float> _xp; Action<object, float> _setXp; MethodInfo _refresh, _addXp;
        static int _depth; static bool _applying;
        // host
        XpLedger _led; FleetWriter _writer; int _profile = int.MinValue; string _path; bool _pubDirty = true;
        // client
        XpClientState _cs; string _csPath; int _csRecord; uint _repId; ulong _repFor; double _repAt, _nextAck, _nextApply; uint _ackSent;
        long _captured, _granted, _dups, _applied, _reverted, _reports;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _ok; } }

        static readonly KeyValuePair<string, XpSource>[] Hooks =
        {
            new KeyValuePair<string, XpSource>("ItemID.Item_Picked", XpSource.Pickup),
            new KeyValuePair<string, XpSource>("ReadNote.BeginRead", XpSource.Note),
            new KeyValuePair<string, XpSource>("Mission_Item.MissionComplete1", XpSource.Mission),
            new KeyValuePair<string, XpSource>("ContractUIObj.ClaimReward", XpSource.Contract),
            new KeyValuePair<string, XpSource>("JobOffer.ClaimRewards", XpSource.Job),
            new KeyValuePair<string, XpSource>("ATM_Minigame_Manager.Victory", XpSource.Hack),
            new KeyValuePair<string, XpSource>("Payphone.Success", XpSource.Hack),
            new KeyValuePair<string, XpSource>("BlackBay_Object.SellIt", XpSource.Sale),
            new KeyValuePair<string, XpSource>("CarController.HeavyItemPlaced", XpSource.Heavy),
            new KeyValuePair<string, XpSource>("VanHeavyItems.SaveXPForItems", XpSource.Heavy),
            new KeyValuePair<string, XpSource>("Inventory.FindHeavyInShopAndDestroy", XpSource.Heavy),
            new KeyValuePair<string, XpSource>("PlayerScript.OpenTownSelectionNoDelay", XpSource.CarTheft),
        };
        static readonly Dictionary<MethodBase, XpSource> _src = new Dictionary<MethodBase, XpSource>();

        public SharedXpSync(SessionNode node, InstanceLog log, WorldSync world)
        {
            _node = node; _log = log; _world = world; _host = node.Role == Role.Host;
            try
            {
                var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript");
                _gmPs = Fast.Getter<object>(gm, "PS"); _xp = Fast.Getter<float>(ps, "currentXPPoints"); _setXp = Fast.Setter<float>(ps, "currentXPPoints");
                _refresh = ps != null ? AccessTools.Method(ps, "RefreshXP", Type.EmptyTypes) : null;
                _addXp = gm != null ? AccessTools.Method(gm, "AddXP", new[] { typeof(int) }) : null;
                if (_gmPs == null || _xp == null || _setXp == null || _refresh == null || _addXp == null) { _log.Error("XP game API incomplete: shared XP NOT installed (XP stays personal)"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.sharedxp");
                var pre = new HarmonyMethod(AccessTools.Method(typeof(SharedXpSync), "Pre")); var post = new HarmonyMethod(AccessTools.Method(typeof(SharedXpSync), "Post"));
                int n = 0; var miss = new List<string>();
                _src.Clear();
                foreach (var kv in Hooks)
                {
                    int dot = kv.Key.IndexOf('.');
                    var t = AccessTools.TypeByName(kv.Key.Substring(0, dot));
                    MethodInfo m = null;
                    if (t != null) foreach (var mi in AccessTools.GetDeclaredMethods(t)) if (mi.Name == kv.Key.Substring(dot + 1) && !mi.IsStatic) { m = mi; break; }
                    if (m == null) { miss.Add(kv.Key); continue; }
                    _src[m] = kv.Value; _h.Patch(m, pre, post); n++;
                }
                Instance = this; _ok = true;
                if (_host) { if (world.Host != null) world.Host.XpHook = HostProposal; }
                else world.ProposalResultHook15 = OnResult;
                _log.Info("XP shared cooperative rewards ready (" + (_host ? "host: durable ledger, P2 queue" : "client: reports to the host, applies the committed queue once") + "): " + n + "/" + Hooks.Length + " original XP sources hooked"
                    + (miss.Count > 0 ? " (missing: " + string.Join(", ", miss.ToArray()) + ")" : "") + "; personal: weekly cat reward, skill spending");
            }
            catch (Exception ex) { _log.Error("XP init failed (XP stays personal)", ex); if (_h != null) { _h.UnpatchSelf(); _h = null; } _ok = false; }
        }

        object Ps() { var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) : null; var u = ps as UnityEngine.Object; return u != null && u ? ps : null; }

        // ---- capture ----
        static void Pre(object __instance, out float __state)
        {
            __state = float.NaN;
            var i = Instance; if (i == null || _applying) return;
            _depth++;
            if (_depth != 1) return;
            var ps = i.Ps(); if (ps != null) __state = i._xp(ps);
        }

        static void Post(object __instance, MethodBase __originalMethod, float __state)
        {
            var i = Instance; if (i == null || _applying) return;
            _depth = Math.Max(0, _depth - 1);
            if (float.IsNaN(__state) || _depth != 0) return;
            try
            {
                var ps = i.Ps(); if (ps == null) return;
                float d = i._xp(ps) - __state;
                int amount = (int)Math.Round(d);
                if (amount <= 0) return;
                XpSource s; if (!_src.TryGetValue(__originalMethod, out s)) return;
                uint key = s == XpSource.Note ? XpRules.Key("note:" + Identity(__instance)) : 0;
                i.Captured(ps, amount, s, key, __originalMethod.DeclaringType.Name + "." + __originalMethod.Name);
            }
            catch (Exception ex) { i._log.Warn("XP capture failed (" + ex.Message + "): this reward stays personal"); }
        }

        static string Identity(object inst)
        {
            var c = inst as Component; if (c == null) return null;
            var t = c.transform; string p = t.name;
            for (var q = t.parent; q != null; q = q.parent) p = q.name + "/" + p;
            return c.gameObject.scene.name + "/" + p;
        }

        void Captured(object ps, int amount, XpSource s, uint key, string where)
        {
            _captured++;
            if (_host)
            {
                if (!HostBound()) { _log.Info("XP P1 +" + amount + " (" + where + ") before the shared ledger is bound: personal only"); return; }
                XpGrant g; var dec = _led.Decide(1, NewId(), amount, s, key, out g);
                if (dec == XpDecision.Duplicate) { Revert(ps, amount); _dups++; _log.Info("XP P1 +" + amount + " " + XpRules.SourceName(s) + " (" + where + ") REVOKED: this one-time object was already rewarded to both players"); Persist(); return; }
                if (dec != XpDecision.Granted) return;
                _granted++; Persist(); _pubDirty = true;
                _log.Info("XP SHARED P1 -> both: +" + amount + " " + XpRules.SourceName(s) + " (" + where + "), P1 kept the original grant, Player 2 queued seq " + g.Seq + " | totals toP1 " + _led.ToP1 + " toP2 " + _led.ToP2);
                return;
            }
            // Player 2: the host decides; the XP comes back through the queue (own delta taken back now: no double count)
            if (!ClientBound()) { _log.Info("XP P2 +" + amount + " (" + where + ") before the delivery state is bound: personal only"); return; }
            Revert(ps, amount);
            var r = new XpReport { Id = NewId(), Amount = amount, Source = s, Key = key };
            _cs.Unsent.Add(r); PersistClient();
            _log.Info("XP P2 +" + amount + " " + XpRules.SourceName(s) + " (" + where + ") reported to the host as " + r.Id.ToString("X16") + " (applied back through the shared queue, exactly once)");
            _repAt = 0;
        }

        void Revert(object ps, int amount)
        {
            _setXp(ps, _xp(ps) - amount); _reverted++;
            try { _refresh.Invoke(ps, null); } catch { }
        }

        void Give(int amount, bool showText)
        {
            var ps = Ps(); if (ps == null) return;
            _applying = true;
            try
            {
                if (showText) _addXp.Invoke(_world.GameManagerObject, new object[] { amount });   // original: += amount, RefreshXP, "+N XP"
                else { _setXp(ps, _xp(ps) + amount); _refresh.Invoke(ps, null); }
            }
            finally { _applying = false; }
        }

        static ulong NewId()
        {
            var g = Guid.NewGuid().ToByteArray();
            ulong v = BitConverter.ToUInt64(g, 0) ^ (ulong)DateTime.UtcNow.Ticks;
            return v == 0 ? 1UL : v;
        }

        // ---- host ----
        bool HostBound()
        {
            var p2 = Player2Sync.Instance;
            if (p2 == null || !p2.HostBookReady) return _led != null;
            int profile = p2.HostHistoryId;
            if (profile == _profile && _led != null) return true;
            if (_writer != null) _writer.Flush(2000);
            _profile = profile; _led = null;
            _path = Path.Combine(p2.DataDir, "sharedxp-" + p2.HostProfile + ".dat");
            _writer = new FleetWriter(new FleetStore(_path));
            foreach (var path in new[] { _path, _path + ".bak" })
            {
                if (!File.Exists(path)) continue;
                XpLedger l; string why;
                if (XpLedger.TryDecode(File.ReadAllBytes(path), profile, out l, out why)) { _led = l; break; }
                _log.Warn("XP ledger " + Path.GetFileName(path) + " unusable (" + why + ")");
            }
            if (_led == null) { _led = XpLedger.Fresh(profile); Persist(); }
            _log.Info("XP ledger bound (profile " + profile + "): P2 seq " + _led.P2Seq + " acked " + _led.P2Acked + ", pending " + _led.Pending.Count + ", one-time keys " + _led.KeyCount + ", totals toP1 " + _led.ToP1 + " toP2 " + _led.ToP2);
            _pubDirty = true;
            return true;
        }

        void Persist()
        {
            if (_led == null || _writer == null) return;
            try { _writer.Queue(_led.Encode()); _writer.Flush(2000); } catch (Exception ex) { _log.Error("XP ledger write failed", ex); }
        }

        ProposalCode HostProposal(byte slot, StateEntry p)
        {
            if (slot != 2) return ProposalCode.NotAuthorized;
            if (!HostBound()) return ProposalCode.Busy;
            if (p.Key == WorldKeys.Xp)
            {
                XpReport r; if (!XpReport.TryParse(p.Value, out r)) return ProposalCode.Invalid;
                XpGrant g; var dec = _led.Decide(2, r.Id, r.Amount, r.Source, r.Key, out g);
                if (dec == XpDecision.Granted)
                {
                    Persist(); _granted++; _pubDirty = true;
                    var ps = Ps();
                    if (ps != null) Give(r.Amount, true);
                    else _log.Warn("XP P2 reward +" + r.Amount + " granted while Player 1 has no loaded world: P1 part not applied (no scene)");
                    _log.Info("XP SHARED P2 -> both: +" + r.Amount + " " + XpRules.SourceName(r.Source) + " (" + r.Id.ToString("X16") + "), P1 via original AddXP, Player 2 queued seq " + g.Seq + " | totals toP1 " + _led.ToP1 + " toP2 " + _led.ToP2);
                    return ProposalCode.Accepted;
                }
                if (dec == XpDecision.Duplicate) { _dups++; Persist(); _log.Info("XP P2 +" + r.Amount + " " + XpRules.SourceName(r.Source) + " (" + r.Id.ToString("X16") + ") refused: one-time object already rewarded to both players"); return ProposalCode.Unchanged; }
                if (dec == XpDecision.Replayed) return ProposalCode.Unchanged;
                return ProposalCode.Invalid;
            }
            if (p.Key == WorldKeys.XpAck)
            {
                if (p.Value == null || p.Value.Length != 4) return ProposalCode.Invalid;
                uint seq = BitConverter.ToUInt32(p.Value, 0);
                if (_led.Ack(seq)) { Persist(); _pubDirty = true; return ProposalCode.Accepted; }
                return ProposalCode.Unchanged;
            }
            return ProposalCode.NotAuthorized;
        }

        void HostFrame()
        {
            if (!HostBound() || !_pubDirty) return;
            _pubDirty = false;
            _world.Host.CommitW9(2, WorldKeys.XpQueue, _led.Window().ToBytes()); _world.FlushOutbox();
        }

        // ---- client ----
        bool ClientBound()
        {
            var p2 = Player2Sync.Instance;
            int rec = p2 != null ? p2.ClientRecordId : 0;
            if (rec == 0) return _cs != null;
            if (_cs != null && rec == _csRecord) return true;
            _csRecord = rec; _cs = null;
            _csPath = Path.Combine(p2.DataDir, "sharedxp-p2-" + rec + ".dat");
            if (File.Exists(_csPath))
            {
                XpClientState s; string why;
                if (XpClientState.TryDecode(File.ReadAllBytes(_csPath), (uint)rec, out s, out why)) _cs = s;
                else _log.Warn("XP delivery state unusable (" + why + "): starting from the committed queue");
            }
            if (_cs == null) { _cs = new XpClientState { Record = (uint)rec }; PersistClient(); }
            _log.Info("XP delivery state bound (record " + rec + "): applied seq " + _cs.Applied + ", unsent reports " + _cs.Unsent.Count);
            return true;
        }

        void PersistClient()
        {
            if (_cs == null || _csPath == null) return;
            try { var tmp = _csPath + ".tmp"; File.WriteAllBytes(tmp, _cs.Encode()); if (File.Exists(_csPath)) File.Replace(tmp, _csPath, null); else File.Move(tmp, _csPath); }
            catch (Exception ex) { _log.Error("XP delivery state write failed", ex); }
        }

        bool OnResult(uint id, ProposalCode code)
        {
            if (id == 0 || id != _repId) return false;
            _repId = 0;
            if (code == ProposalCode.Busy || code == ProposalCode.Stale) { _repAt = Now + 2; return true; }
            _cs.Unsent.RemoveAll(u => u.Id == _repFor); PersistClient();
            _log.Info("XP P2 report " + _repFor.ToString("X16") + " answered by the host: " + code + (code == ProposalCode.Unchanged ? " (already rewarded: nothing applied twice)" : ""));
            return true;
        }

        void ClientFrame()
        {
            if (!_node.IsConnected || !ClientBound()) return;
            var p2 = Player2Sync.Instance; var pss = PersonalSaveSync.Instance;
            if (p2 == null || !p2.Restored || (pss != null && !pss.XpBaseApplied)) return;   // host-owned XP of this connection first
            double now = Now;
            if (_repId == 0 && _cs.Unsent.Count > 0 && now >= _repAt)
            {
                var r = _cs.Unsent[0];
                _repId = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.Xp, Value = r.ToBytes() });
                if (_repId != 0) { _repFor = r.Id; _reports++; _repAt = now + 5; } else _repAt = now + 1;
            }
            else if (_repId != 0 && now >= _repAt) { _repId = 0; _repAt = now; }   // lost answer: the host replays its stored decision
            if (now < _nextApply || Ps() == null) return;
            _nextApply = now + 0.25;
            var e = _world.Registry.Get(StateScope.Session, 2, WorldKeys.XpQueue);
            XpQueue q; if (e == null || !XpQueue.TryParse(e.Value, out q)) return;
            var todo = _cs.ToApply(q);
            foreach (var g in todo)
            {
                Give(g.Amount, g.Origin != 2);
                _cs.Applied = g.Seq; _applied++;
                _log.Info("XP SHARED applied on Player 2: +" + g.Amount + " " + XpRules.SourceName(g.Source) + " (seq " + g.Seq + ", earned by P" + g.Origin + ")");
            }
            if (todo.Count > 0) { PersistClient(); if (pss != null) pss.ReportXpSoon(); }
            uint top = 0; foreach (var g in q.Items) if (g.Seq <= _cs.Applied && g.Seq > top) top = g.Seq;
            if (top != 0 && (top != _ackSent || now >= _nextAck))
            {
                _nextAck = now + 3; _ackSent = top;
                _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.XpAck, Value = BitConverter.GetBytes(top) });
            }
        }

        public void Update()
        {
            if (!_ok) return;
            if (_host) HostFrame(); else ClientFrame();
        }

        public string Stats { get { return "XP_STATS captured " + _captured + " granted " + _granted + " dups " + _dups + " reverted " + _reverted + " applied " + _applied + " reports " + _reports + (_led != null ? " | ledger seq " + _led.P2Seq + " acked " + _led.P2Acked + " pending " + _led.Pending.Count + " toP1 " + _led.ToP1 + " toP2 " + _led.ToP2 : "") + (_cs != null ? " | applied " + _cs.Applied + " unsent " + _cs.Unsent.Count : ""); } }

        public void Dispose()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            if (_writer != null) { try { _writer.Flush(2000); } catch { } }
            if (_host && _world.Host != null && _world.Host.XpHook == (Func<byte, StateEntry, ProposalCode>)HostProposal) _world.Host.XpHook = null;
            if (!_host && _world.ProposalResultHook15 == (Func<uint, ProposalCode, bool>)OnResult) _world.ProposalResultHook15 = null;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
            _depth = 0; _applying = false;
        }
    }
}
