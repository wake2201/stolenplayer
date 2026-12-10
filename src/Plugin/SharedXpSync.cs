// W9.1 (WP3) / W9.2 (WP1) shared XP rewards into ONE shared progression (rules: src/Shared/SharedXp.cs, Progression.cs).
//   Capture (both roles): prefix + postfix around each verified original XP writer (12 + CatAI.TouchCat); delta =
//     currentXPPoints after - before (outermost call only). The original amount is never invented.
//   Host (Player 1): own reward -> XpLedger.Decide(1): Granted -> it already is in the shared total (the host's
//     PlayerScript); Duplicate (one-time object already rewarded, e.g. a note Player 2 read first) -> taken back.
//     Player-2 report "w9xp" -> Decide(2) (only while the host has a loaded world, else Busy = sent again later):
//     Granted -> the original GameManager.AddXP adds it ONCE to the shared total; Player 2 sees it via "w9prog".
//   Player 2: own delta taken back in the same frame (the shared total comes back in "w9prog"), report kept in
//     "sharedxp-p2-<record>.dat" until the host answers (a replayed id gets the stored answer: never counted twice).
//   W9.1 queue "w9xpQ" / ack "w9xpAck" retired in W9.2 (there is no second account to deliver to).
//   Host ledger "sharedxp-<profile>.dat" (FleetWriter).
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
        // W9.3.4 Player 2: a level-up the original RefreshXP / CheckLevelUp performs on the provisional local XP (taken back in the
        // same frame) is not a shared event - its sound (levelupSource) and popup flag (GameManager.play_next_level_when_can) are
        // undone; the shared revision presents the level-up exactly once (PersonalSaveSync.PresentLevelUp).
        Func<object, int> _lvl; Func<object, AudioSource> _lvlSound; Func<object, bool> _gmFlag; Action<object, bool> _setGmFlag;
        static int _preLvl = int.MinValue; static bool _preFlag; long _localLevelUpsUndone;
        // host
        XpLedger _led; FleetWriter _writer; int _profile = int.MinValue; string _path;
        // client
        XpClientState _cs; string _csPath; int _csRecord; uint _repId; ulong _repFor; double _repAt;
        long _captured, _granted, _dups, _reverted, _reports;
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
            new KeyValuePair<string, XpSource>("CatAI.TouchCat", XpSource.Cat),   // W9.2: own weekly eligibility, shared total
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
                _lvl = Fast.Getter<int>(ps, "currentLvl"); _lvlSound = Fast.Getter<AudioSource>(ps, "levelupSource");
                _gmFlag = Fast.Getter<bool>(gm, "play_next_level_when_can"); _setGmFlag = Fast.Setter<bool>(gm, "play_next_level_when_can");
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
                _log.Info("XP shared cooperative rewards ready (" + (_host ? "host: durable ledger, Player 2 reports added once to the shared total" : "client: own delta taken back, reported to the host, shared total arrives in w9prog") + "): " + n + "/" + Hooks.Length + " original XP sources hooked"
                    + (miss.Count > 0 ? " (missing: " + string.Join(", ", miss.ToArray()) + ")" : "") + "; one shared progression (cat reward: own weekly eligibility, shared total; skill spending = host transactions w9skill)");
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
            _preLvl = int.MinValue;
            if (!i._host && ps != null && i._lvl != null) { try { _preLvl = i._lvl(ps); var gm = i._world.GameManagerObject; _preFlag = gm != null && i._gmFlag != null && i._gmFlag(gm); } catch { _preLvl = int.MinValue; } }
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
                _led.Ack(_led.P2Seq);   // W9.2: no second account - nothing is queued for Player 2 (it mirrors "w9prog")
                _granted++; Persist(); PublishSoon();
                _log.Info("XP SHARED P1 +" + amount + " " + XpRules.SourceName(s) + " (" + where + ") -> shared total (original grant on the host, Player 2 mirrors it) | shared rewards " + _granted);
                return;
            }
            // Player 2: the host decides; the XP comes back in the shared progression (own delta taken back now: no double count)
            if (!ClientBound()) { _log.Info("XP P2 +" + amount + " (" + where + ") before the delivery state is bound: personal only"); return; }
            Revert(ps, amount);
            UndoLocalLevelUp(ps, where);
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

        void UndoLocalLevelUp(object ps, string where)
        {
            if (_preLvl == int.MinValue || _lvl == null) return;
            int now; try { now = _lvl(ps); } catch { return; }
            if (now <= _preLvl) return;
            try
            {
                var src = _lvlSound != null ? _lvlSound(ps) : null; if (src != null && src.isPlaying) src.Stop();
                var gm = _world.GameManagerObject; if (gm != null && _setGmFlag != null && !_preFlag) _setGmFlag(gm, false);
                _localLevelUpsUndone++;
                _log.Info("XP P2 provisional local level-up " + _preLvl + " -> " + now + " (" + where + ") not presented: the shared revision shows it once");
            }
            catch (Exception ex) { _log.Warn("XP P2 local level-up undo failed (" + ex.Message + ")"); }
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
            if (p.Key == WorldKeys.SkillOp) return SkillHook != null ? SkillHook(slot, p.Value) : ProposalCode.NotAuthorized;   // W9.2 (ProgressionSync)
            if (!HostBound()) return ProposalCode.Busy;
            if (p.Key == WorldKeys.Xp)
            {
                XpReport r; if (!XpReport.TryParse(p.Value, out r)) return ProposalCode.Invalid;
                // W9.2: the shared total lives in the host's loaded PlayerScript - without it the report waits (Busy: Player 2
                // keeps it in its durable unsent list and sends it again), it is never decided and then lost.
                if (Ps() == null) return ProposalCode.Busy;
                XpGrant g; var dec = _led.Decide(2, r.Id, r.Amount, r.Source, r.Key, out g);
                if (dec == XpDecision.Granted)
                {
                    _led.Ack(_led.P2Seq);
                    Persist(); _granted++;
                    Give(r.Amount, true);   // original GameManager.AddXP on the shared total ("+N XP" on the host)
                    PublishSoon();
                    _log.Info("XP SHARED P2 +" + r.Amount + " " + XpRules.SourceName(r.Source) + " (" + r.Id.ToString("X16") + ") -> shared total via the original AddXP on the host | shared rewards " + _granted);
                    return ProposalCode.Accepted;
                }
                if (dec == XpDecision.Duplicate) { _dups++; Persist(); _log.Info("XP P2 +" + r.Amount + " " + XpRules.SourceName(r.Source) + " (" + r.Id.ToString("X16") + ") refused: one-time object already rewarded to both players"); return ProposalCode.Unchanged; }
                if (dec == XpDecision.Replayed) return ProposalCode.Unchanged;
                return ProposalCode.Invalid;
            }
            if (p.Key == WorldKeys.XpAck) return ProposalCode.Unchanged;   // W9.1 queue retired (W9.2)
            return ProposalCode.NotAuthorized;
        }

        internal static Func<byte, byte[], ProposalCode> SkillHook;   // W9.2 ProgressionSync host handler (same w9 XP dispatch)

        static void PublishSoon() { var pss = PersonalSaveSync.Instance; if (pss != null) pss.PublishSoon(); }

        void HostFrame() { HostBound(); }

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
        }

        public void Update()
        {
            if (!_ok) return;
            if (_host) HostFrame(); else ClientFrame();
        }

        public string Stats { get { return "XP_STATS captured " + _captured + " granted " + _granted + " dups " + _dups + " reverted " + _reverted + " reports " + _reports + (_led != null ? " | ledger rewards " + _led.P2Seq + " oneTimeKeys " + _led.KeyCount : "") + (_cs != null ? " | unsent " + _cs.Unsent.Count : ""); } }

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
