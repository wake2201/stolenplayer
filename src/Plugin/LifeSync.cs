// W9 personal hearts, exactly-once death penalty on the SHARED cash (percentage of cash + bank), sequential regeneration,
// shared bank authority (rules / codecs / verified IL: src/Shared/Lives.cs header). Session only; single-player is the original.
//   Host: the durable ledger "lives-<profile>.dat" (both players) + the money journal. A death (Player 1: DeathSync episode
//     begin on this PC; Player 2: proposal "w9death" with a client-generated 64-bit event id) is ONE transaction: ledger
//     decision (heart / percentage from the count before, base = host moneyAm + SPrefs "BankBalance"), durable write (flushed
//     before any acknowledgement), then the cash (host PlayerScript.moneyAm -= min(penalty, cash); the bank is never
//     written), then the forced "wallet" publish (Player 2's mirror) and "w9life". The cash watermark "TS2MP_CashTxn" goes
//     into the save memory when the original writes "Money" (own SPrefs.SetInt prefix); after a load the cash penalties
//     the loaded save does not contain are replayed once per scene. A duplicate / retransmitted / replayed event id returns
//     the stored outcome (nothing charged twice). Concurrent deaths and bank operations are serialized by the host's single
//     main-thread proposal loop; a death waits (Busy / pending) until this scene's cash is bound (replay done, wallet bound).
//   Regeneration: host real time (Time.realtimeSinceStartup, never the scaled game clock), per player, counted only while
//     that player is eligible (LifeBits on the player snapshot: not down, not paused, no active pursuit, not loading /
//     sleeping; Player 2 also needs a live, fresh connection). One sequential timer per player; a death never resets it.
//   Hideout refill: a region change on that player's PC from another known region into PlayerHideout while alive, not via
//     the death-screen Home action (DeathSync.NoteHomeChoice); Player 2 asks with "w9home", the host checks the committed
//     region of slot 2 = hideout and that Player 2 is not down.
//   Bank: the host's BankBalance is the shared bank. Client Darkbank.DepositMoney / WithdrawMoney -> proposal "w9bankOp"
//     (exactly once per nonce) -> host validates against the CURRENT shared cash (host moneyAm) and bank, applies both, the
//     wallet publish carries the cash, "w9bank" the balance; the client mirrors BankBalance into its own save memory. The
//     host's own Darkbank first reloads its cached balance (ReloadValues) so an open UI never writes an old value back.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class LifeSync : IDisposable
    {
        internal static LifeSync Instance;
        static byte _bits = (byte)LifeBits.Busy;
        internal static byte LocalBits { get { return _bits; } }

        readonly SessionNode _node; readonly InstanceLog _log; readonly WorldSync _world; readonly PlayerSync _players; readonly bool _host;
        Harmony _h; bool _ok;
        Func<string, int> _getInt; Action<string, int> _setInt;
        Func<object, object> _gmPs; Func<object, bool> _gmLoaded, _psChase; Func<object, int> _money; Action<object, int> _setMoney;
        Type _dbT, _passT; Func<object, object> _dbDepSlider, _dbWdSlider; MethodInfo _dbReload; Func<object, bool> _passing;
        // host ledger
        LifeLedger _led; string _path; int _profile = int.MinValue; FleetWriter _writer; UnityEngine.Object _bankGm, _cashGm;
        uint _cashApplied;   // journal seq of the last cash penalty contained in the live moneyAm (watermark source)
        long _cashReplays;
        readonly List<DeathReport> _hostPending = new List<DeathReport>(2);
        readonly NonceSet _bankNonces = new NonceSet(64), _homeNonces = new NonceSet(16);
        uint _pub1, _pub2; double _nextPub, _nextBankPoll, _nextSave, _lastTick; int _acc1, _acc2; bool _count1, _count2, _dirty;
        BankView _bankPub; bool _bankPublished;
        // client
        ulong _pendDeath; byte _pendReason, _pendRegion = 255; uint _pendId;   // W9.3.2: _pendRegion = the death region (was sent as 255)
        double _pendAt; int _pendTries;
        uint _bankId; BankOp _bankOp; Component _bankUi; double _bankAt; bool _bankReload;
        uint _homeNonce, _homeId; double _homeUntil, _homeAt;
        bool _haveBank; BankView _bank; double _nextMirror;
        // local
        int _lastRegion = Regions.None; UnityEngine.Object _regionGm, _sceneGm; bool _viaMenu; object _pass;
        LifeView _view; bool _haveView; double _nextView; uint _viewRegRev;
        long _deaths, _jailDeaths, _replays, _restored, _refills, _refused, _bankOps, _bankRefused, _bankReplays, _writes;
        static double Now { get { return Time.realtimeSinceStartup; } }
        public bool Ready { get { return _ok; } }

        // Darkbank writes move to a host transaction: claimed before WalletSync installs its client policy (HostTxn entries).
        internal static void ClaimBank() { HostTxnHooks.Claim("Darkbank.DepositMoney"); HostTxnHooks.Claim("Darkbank.WithdrawMoney"); }

        public LifeSync(SessionNode node, InstanceLog log, WorldSync world, PlayerSync players)
        {
            _node = node; _log = log; _world = world; _players = players; _host = node.Role == Role.Host;
            try
            {
                var gm = AccessTools.TypeByName("GameManager"); var ps = AccessTools.TypeByName("PlayerScript"); var sp = AccessTools.TypeByName("SPrefs");
                _dbT = AccessTools.TypeByName("Darkbank"); _passT = AccessTools.TypeByName("PassTime");
                var gi = sp != null ? AccessTools.Method(sp, "GetInt", new[] { typeof(string) }) : null; var si = sp != null ? AccessTools.Method(sp, "SetInt", new[] { typeof(string), typeof(int) }) : null;
                if (gi != null) _getInt = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), gi);
                if (si != null) _setInt = (Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), si);
                _gmPs = Fast.Getter<object>(gm, "PS"); _gmLoaded = Fast.Getter<bool>(gm, "loadedMap"); _psChase = Fast.Getter<bool>(ps, "isPoliceChase");
                _money = Fast.Getter<int>(ps, "moneyAm"); _setMoney = Fast.Setter<int>(ps, "moneyAm");
                _dbDepSlider = Fast.Getter<object>(_dbT, "depositSlider"); _dbWdSlider = Fast.Getter<object>(_dbT, "withdrawSlider");
                _dbReload = _dbT != null ? AccessTools.Method(_dbT, "ReloadValues", Type.EmptyTypes) : null;
                _passing = Fast.Getter<bool>(_passT, "passingTime");
                if (_getInt == null || _setInt == null || _gmPs == null || _gmLoaded == null || _money == null || _setMoney == null)
                {
                    _log.Error("LIFE game API incomplete: hearts / death penalty / shared bank NOT installed");
                    return;
                }
                _h = new Harmony("com.ts2mp.multiplayer.life");
                var dep = _dbT != null ? AccessTools.Method(_dbT, "DepositMoney", Type.EmptyTypes) : null;
                var wd = _dbT != null ? AccessTools.Method(_dbT, "WithdrawMoney", Type.EmptyTypes) : null;
                bool bankOk = dep != null && wd != null && _dbDepSlider != null && _dbWdSlider != null && _dbReload != null;
                if (bankOk)
                {
                    _h.Patch(dep, new HarmonyMethod(AccessTools.Method(typeof(LifeSync), _host ? "HostBankPrefix" : "DepositPrefix")));
                    _h.Patch(wd, new HarmonyMethod(AccessTools.Method(typeof(LifeSync), _host ? "HostBankPrefix" : "WithdrawPrefix")));
                    ClaimBank();
                }
                else _log.Warn("LIFE Darkbank API incomplete: client bank operations stay refused (WalletSync policy), the death penalty still uses the host cash + bank");
                if (_host)
                {
                    // cash penalty watermark: written into the save memory together with the original "Money" key
                    _h.Patch(si, new HarmonyMethod(AccessTools.Method(typeof(LifeSync), "SetIntPrefix")));
                    if (world.Host != null) world.Host.W9Hook = HostProposal;
                }
                else world.ProposalResultHook14 = OnResult;
                _ok = true; Instance = this;
                _log.Info("LIFE hearts ready (" + (_host ? "host: durable ledger, exactly-once deaths, regeneration clock" : "client: deaths / bank / home via the host") + "): 2 hearts per player, death -"
                    + LifeRules.PctWithHeart + "% / -" + LifeRules.PctNoHeart + "% of shared wealth (cash + bank), charged to the shared cash only (never the bank), 1 heart per " + (LifeRules.RegenMs / 60000) + " eligible minutes, hideout refill; bank " + (bankOk ? "shared (host authority)" : "host only"));
            }
            catch (Exception ex) { _log.Error("LIFE init failed (hearts / death penalty disabled)", ex); _ok = false; if (_h != null) { _h.UnpatchSelf(); _h = null; } }
        }

        string CashNow() { try { var ps = Ps(); return ps != null ? _money(ps).ToString() : "-"; } catch { return "-"; } }
        object Ps() { var gm = _world.GameManagerObject; var ps = gm != null ? _gmPs(gm) : null; var u = ps as UnityEngine.Object; return u != null && u ? ps : null; }
        byte LocalSlot { get { return _host ? (byte)1 : (byte)2; } }

        // ======================================================================== events from DeathSync
        // One call per death episode (the first GotCaught of the episode; repeated original calls never reach here).
        internal static void OnLocalDeath(int reason, int region)
        {
            var i = Instance; if (i == null) return;
            try { i.LocalDeath(reason, region); } catch (Exception ex) { i._log.Error("LIFE death transaction failed to start", ex); }
        }

        internal static void NoteHomeChoice() { var i = Instance; if (i != null) i._viaMenu = true; }

        void LocalDeath(int reason, int region)
        {
            var d = new DeathReport { EventId = NewId(), Reason = (byte)Math.Max(0, Math.Min(16, reason)), Region = (byte)(region >= 0 && region < 256 ? region : 255) };
            if (_host) { _hostPending.Add(d); HostDrain(); return; }
            if (_pendDeath != 0) _log.Warn("LIFE P2 previous death " + _pendDeath.ToString("X16") + " still unacknowledged: kept and retried before the new one");
            _pendDeath = d.EventId; _pendReason = d.Reason; _pendRegion = d.Region; _pendId = 0; _pendAt = 0; _pendTries = 0;
            _deaths++;
            _log.Info("LIFE P2 death " + d.EventId.ToString("X16") + " (GotCaught " + reason + ", region " + d.Region + ") reported to the host (exactly once per event id)");
            ClientSendDeath();
        }

        static ulong NewId()
        {
            var g = Guid.NewGuid().ToByteArray();
            ulong v = BitConverter.ToUInt64(g, 0) ^ (ulong)DateTime.UtcNow.Ticks;
            return v == 0 ? 1UL : v;
        }

        // ======================================================================== host
        void HostBind()
        {
            var p2 = Player2Sync.Instance;
            if (p2 == null || !p2.HostBookReady) return;
            int profile = p2.HostHistoryId;
            if (profile != _profile)
            {
                if (_writer != null) _writer.Flush(2000);
                _profile = profile; _led = null; _bankGm = null; _cashGm = null; _cashApplied = 0;
                _path = Path.Combine(p2.DataDir, "lives-" + p2.HostProfile + ".dat");
                _writer = new FleetWriter(new FleetStore(_path));
                foreach (var path in new[] { _path, _path + ".bak" })
                {
                    if (!File.Exists(path)) continue;
                    LifeLedger l; string why;
                    if (LifeLedger.TryDecode(File.ReadAllBytes(path), profile, out l, out why)) { _led = l; _log.Info("LIFE ledger loaded from " + Path.GetFileName(path) + ": P1 " + l.P1 + " | P2 " + l.P2 + " (record " + l.P2RecId + "), bank journal " + l.Bank.Count + " (seq " + l.BankSeq + ")"); break; }
                    // never a silent reset to two hearts from a damaged file: the damaged file is kept and the backup tried first
                    string q = null; try { q = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"); File.Copy(path, q, true); } catch { }
                    _log.Warn("LIFE ledger " + Path.GetFileName(path) + " unusable (" + why + ")" + (q != null ? ", copy kept as " + Path.GetFileName(q) : ""));
                }
                if (_led == null)
                {
                    // a campaign without heart data starts at two hearts exactly once (the new file is written at once)
                    _led = LifeLedger.Fresh(profile);
                    bool hadFile = File.Exists(_path) || File.Exists(_path + ".bak");
                    if (hadFile) { _led.P1.Hearts = 0; _led.P2.Hearts = 0; _led.P1.RegenLeftMs = LifeRules.RegenMs; _led.P2.RegenLeftMs = LifeRules.RegenMs; }
                    _log.Info("LIFE ledger for profile " + profile + (hadFile ? ": the stored ledger is damaged -> recovery state 0 hearts (no free refill from a corrupt file), regeneration running" : ": none yet -> both players start with 2 hearts (migration from 0.33.x, once)"));
                    Persist(true);
                }
                _pub1 = _pub2 = 0;
            }
            var rec = p2.HostRecord;
            if (rec != null && _led.BindP2(rec.Id)) { _log.Info("LIFE Player-2 record changed to " + rec.Id + ": Player 2 starts with 2 hearts"); Persist(true); }
            else if (rec != null && _led.P2RecId == 0) { _led.P2RecId = rec.Id; Persist(false); }
            // bank journal replay once per loaded scene (the save memory may be older than the journal after an unsaved quit)
            var gm = _world.GameManagerObject;
            if (gm != null && !ReferenceEquals(gm, _bankGm) && _gmLoaded(gm))
            {
                _bankGm = gm;
                int mark = Math.Max(0, _getInt(LifeRules.BankMarkKey));
                var list = _led.Replay((uint)mark, false);   // bank entries of older ledgers (v1 bank penalties, kind 1..3)
                if (list.Count > 0)
                {
                    int bank = Math.Max(0, _getInt("BankBalance")), b0 = bank; uint top = (uint)mark;
                    foreach (var e in list) { bank = LifeRules.ApplyBank(bank, e.Delta); if (e.Seq > top) top = e.Seq; }
                    _setInt("BankBalance", bank); _setInt(LifeRules.BankMarkKey, (int)top); _bankReplays += list.Count;
                    _log.Info("LIFE bank journal replay: " + list.Count + " committed bank change(s) not contained in the loaded save (watermark " + mark + " -> " + top + "): bank " + b0 + " -> " + bank);
                }
            }
            // cash penalty replay once per loaded scene, after the original LoadGame (loadedMap) and the wallet bind (Player-2
            // deltas): the cash penalties above the "Money" watermark of the loaded save are applied again (clamped at 0)
            var ps = Ps(); var p2w = Player2Sync.Instance;
            if (gm != null && !ReferenceEquals(gm, _cashGm) && _gmLoaded(gm) && ps != null && p2w != null && p2w.HostWalletBound)
            {
                _cashGm = gm;
                int cmark = Math.Max(0, _getInt(LifeRules.CashMarkKey));
                var cl = _led.Replay((uint)cmark, true); uint ctop = (uint)cmark;
                if (cl.Count > 0)
                {
                    int cash = _money(ps), c0 = cash;
                    foreach (var e in cl) { cash = LifeRules.ApplyBank(cash, e.Delta); if (e.Seq > ctop) ctop = e.Seq; }
                    _setMoney(ps, cash); _cashReplays += cl.Count;
                    _log.Info("LIFE cash journal replay: " + cl.Count + " committed death penalt(ies) not contained in the loaded save (\"Money\" watermark " + cmark + " -> " + ctop + "): shared cash " + c0 + " -> " + cash + " (bank untouched)");
                    p2w.PublishWalletNow();
                }
                _cashApplied = ctop;
            }
        }

        bool HostReady { get { return _led != null && _writer != null; } }
        bool CashBound { get { var gm = _world.GameManagerObject; return gm != null && ReferenceEquals(gm, _cashGm) && Ps() != null; } }

        void HostDrain()
        {
            if (!HostReady) return;
            while (_hostPending.Count > 0)
            {
                DeathOutcome o;
                if (HostDeath(1, _hostPending[0], out o) == ProposalCode.Busy) return;   // cash not bound yet: kept, retried next frame
                _hostPending.RemoveAt(0);
            }
        }

        ProposalCode HostDeath(byte slot, DeathReport d, out DeathOutcome o)
        {
            o = default(DeathOutcome);
            if (!HostReady) return ProposalCode.Busy;
            if (_led.Known(slot, d.EventId, out o))
            {
                _led.Replays++; _replays++;
                _log.Info("LIFE " + o + " | reason " + DeathRules.ReasonKey(d.Reason));
                return ProposalCode.Unchanged;
            }
            if (!CashBound) return ProposalCode.Busy;   // the scene's cash replay / wallet bind has not run yet
            var ps = Ps();
            int cash = _money(ps), bank = Math.Max(0, _getInt("BankBalance"));
            int seen = _world.Host != null ? _world.Host.LastRegionOf(slot) : _world.LocalRegion;
            if (JailRules.PenaltyExempt(d.Region, seen))
            {
                o = _led.ExemptDeath(slot, d.EventId, cash, bank); _jailDeaths++;
                _log.Info("LIFE JAIL death of P" + slot + " (event " + d.EventId.ToString("X16") + ", reason " + DeathRules.ReasonKey(d.Reason) + ", host region " + Regions.Name(seen) + "): no money, no heart | P1 " + _led.P1 + " | P2 " + _led.P2 + " | shared cash " + cash);
                return ProposalCode.Accepted;
            }
            o = _led.Death(slot, d.EventId, cash, bank);
            // durable first (the journal entry), then the cash (never the bank), then the views
            if (!Persist(true)) _log.Warn("LIFE ledger write failed after a death: the transaction stays in memory and is written again at the next change");
            if (o.Penalty > 0) { _setMoney(ps, o.CashAfter); _cashApplied = o.Seq; }
            _deaths++;
            _log.Info("LIFE TRANSACTION " + o + " | campaign " + _profile + " reason " + DeathRules.ReasonKey(d.Reason) + " region " + d.Region + " | P1 " + _led.P1 + " | P2 " + _led.P2
                + " | shared cash (host moneyAm) now " + CashNow() + ", bank (SPrefs BankBalance) unchanged " + Math.Max(0, _getInt("BankBalance"))
                + (o.CashBefore == 0 ? " | NOTE: shared cash was 0, nothing charged (the bank is never charged)" : ""));
            var p2w = Player2Sync.Instance; if (p2w != null) p2w.PublishWalletNow();   // Player 2 sees the new cash at once
            PublishLife(true);
            return ProposalCode.Accepted;
        }

        // SPrefs.SetInt("Money", ...) prefix (host): the value written is moneyAm, which contains every cash penalty up to
        // _cashApplied -> the watermark goes into the same save memory (same FBPP write). Only once this scene is cash-bound
        // (before that the loaded watermark in memory still matches the loaded "Money").
        static void SetIntPrefix(string __0)
        {
            if (!string.Equals(__0, "Money", StringComparison.Ordinal)) return;
            var i = Instance; if (i == null || !i._host || !i.HostReady) return;
            try { if (i.CashBound) i._setInt(LifeRules.CashMarkKey, (int)i._cashApplied); } catch (Exception ex) { i._log.Error("LIFE cash watermark write failed", ex); }
        }

        bool Persist(bool flush)
        {
            if (_led == null || _writer == null) return false;
            try
            {
                _writer.Queue(_led.Encode()); _writes++; _dirty = false;
                if (flush && !_writer.Flush(2000)) return false;
                return _writer.Failures == 0 || _writer.LastError == null;
            }
            catch (Exception ex) { _log.Error("LIFE ledger write failed", ex); return false; }
        }

        ProposalCode HostProposal(byte slot, StateEntry p)
        {
            try
            {
                if (p.Key == WorldKeys.Death)
                {
                    DeathReport d; if (!DeathReport.TryParse(p.Value, out d)) return ProposalCode.Invalid;
                    DeathOutcome o; return HostDeath(slot, d, out o);
                }
                if (p.Key == WorldKeys.BankOp) return HostBankOp(slot, p.Value);
                if (p.Key == WorldKeys.Home) return HostHome(slot, p.Value);
                if (p.Key == WorldKeys.NpcHear) return ProposalCode.NotAuthorized;   // W11: the W9.1 resident reaction bridge is retired (perception of the other player is a NerAction to the region simulator)
                return ProposalCode.NotAuthorized;   // w9life / w9bank are host-committed only
            }
            catch (Exception ex) { _log.Error("LIFE proposal " + p.Key + " failed", ex); return ProposalCode.Busy; }
        }

        ProposalCode HostBankOp(byte slot, byte[] v)
        {
            BankOp op; if (!BankOp.TryParse(v, out op)) return ProposalCode.Invalid;
            bool acc; if (_bankNonces.TryGet(op.Nonce, out acc)) return acc ? ProposalCode.Unchanged : ProposalCode.Stale;
            var ps = Ps(); if (ps == null) return ProposalCode.Busy;
            int cash = _money(ps), bank = Math.Max(0, _getInt("BankBalance")), nc, nb; string why;
            if (!BankRules.Decide(op, cash, bank, out nc, out nb, out why))
            {
                _bankNonces.Add(op.Nonce, false); _bankRefused++;
                _log.Info("LIFE bank " + op.Kind + " " + op.Amount + " by P" + slot + " refused: " + why + " (nothing changed)");
                return ProposalCode.Stale;
            }
            _setMoney(ps, nc); _setInt("BankIncrease", 0); _setInt("BankBalance", nb);   // as Darkbank IL_0032..IL_0048
            _bankNonces.Add(op.Nonce, true); _bankOps++;
            _log.Info("LIFE bank " + op.Kind + " " + op.Amount + " by P" + slot + ": shared cash " + cash + " -> " + nc + ", bank " + bank + " -> " + nb);
            RefreshBankUis(); PublishBank(true);
            return ProposalCode.Accepted;
        }

        ProposalCode HostHome(byte slot, byte[] v)
        {
            if (v == null || v.Length != 4) return ProposalCode.Invalid;
            uint nonce = BitConverter.ToUInt32(v, 0); bool acc;
            if (nonce == 0) return ProposalCode.Invalid;
            if (_homeNonces.TryGet(nonce, out acc)) return ProposalCode.Unchanged;
            if (!HostReady) return ProposalCode.Busy;
            int region = RegionDirectory.RegionOf(_world.Registry, slot);
            if (region != HomeRules.Hideout) return ProposalCode.Busy;          // the region report may still be on its way
            if (_players != null && _players.RemoteDown) return ProposalCode.Stale;
            _homeNonces.Add(nonce, true);
            if (_led.Refill(slot)) { _refills++; Persist(false); _log.Info("LIFE P" + slot + " legitimate hideout arrival: hearts refilled -> " + _led.Rec(slot)); PublishLife(true); }
            return ProposalCode.Accepted;
        }

        void HostFrame()
        {
            HostBind();
            if (!HostReady) return;
            if (_hostPending.Count > 0) HostDrain();
            double now = Now;
            if (_lastTick <= 0) _lastTick = now;
            int step = RegenRules.Step(now - _lastTick); _lastTick = now;
            _count1 = RegenRules.Eligible((LifeBits)_bits, true, true);
            _count2 = _players != null && RegenRules.Eligible(_players.RemoteLifeBits, _node.IsConnected, _players.RemoteFresh);
            if (_count1) _acc1 += step;
            if (_count2) _acc2 += step;
            if (_acc1 >= 1000 || _acc2 >= 1000)
            {
                bool r1 = _acc1 > 0 && _led.Tick(1, _acc1), r2 = _acc2 > 0 && _led.Tick(2, _acc2);
                if (_acc1 > 0 || _acc2 > 0) _dirty |= _led.P1.Running || _led.P2.Running || r1 || r2;
                _acc1 = 0; _acc2 = 0;
                if (r1 || r2)
                {
                    _restored++;
                    if (r1) _log.Info("LIFE P1 heart regenerated after 20 eligible minutes -> " + _led.P1);
                    if (r2) _log.Info("LIFE P2 heart regenerated after 20 eligible minutes -> " + _led.P2);
                    Persist(false); PublishLife(true);
                }
            }
            if (_dirty && now >= _nextSave) { _nextSave = now + 30.0; Persist(false); }   // remaining time survives a crash / restart
            if (now >= _nextPub) { _nextPub = now + 2.0; PublishLife(false); }
            if (now >= _nextBankPoll) { _nextBankPoll = now + 0.5; PublishBank(false); }
        }

        void PublishLife(bool force)
        {
            if (_led == null || _world.Host == null) return;
            bool changed = false;
            if (force || _led.P1.Rev != _pub1 || _led.P1.Running) { _world.Host.CommitW9(1, WorldKeys.Life, LifeView.Of(_led.P1, _count1).ToBytes()); _pub1 = _led.P1.Rev; changed = true; }
            if (force || _led.P2.Rev != _pub2 || _led.P2.Running) { _world.Host.CommitW9(2, WorldKeys.Life, LifeView.Of(_led.P2, _count2).ToBytes()); _pub2 = _led.P2.Rev; changed = true; }
            if (changed) _world.FlushOutbox();
        }

        // BankBalance also changes through the original (host Darkbank, weekly interest): published on change (2 Hz poll).
        void PublishBank(bool force)
        {
            if (_world.Host == null) return;
            int bal = Math.Max(0, _getInt("BankBalance"));
            if (_bankPublished && !force && bal == _bankPub.Balance) return;
            _bankPub = new BankView { Balance = bal, Seq = _bankPub.Seq + 1 }; _bankPublished = true;
            _world.Host.CommitW9(0, WorldKeys.Bank, _bankPub.ToBytes()); _world.FlushOutbox();
        }

        // Host's own Darkbank: its cached balance (ReloadValues at OnEnable) may be older than a death penalty / a Player-2
        // operation committed while the UI was open -> reload first, then the original runs on the current values.
        static bool HostBankPrefix(object __instance)
        {
            var i = Instance; if (i == null) return true;
            try { i._dbReload.Invoke(__instance, null); } catch { }
            return true;
        }

        void RefreshBankUis()
        {
            if (_dbT == null || _dbReload == null) return;
            try { foreach (var o in UnityEngine.Object.FindObjectsOfType(_dbT)) { var c = o as Behaviour; if (c != null && c.isActiveAndEnabled) _dbReload.Invoke(o, null); } } catch { }
        }

        // ======================================================================== client
        static bool DepositPrefix(object __instance) { var i = Instance; if (i == null) return false; try { i.ClientBank(__instance, BankOpKind.Deposit); } catch (Exception ex) { i._log.Error("LIFE bank deposit request failed (nothing happens)", ex); } return false; }
        static bool WithdrawPrefix(object __instance) { var i = Instance; if (i == null) return false; try { i.ClientBank(__instance, BankOpKind.Withdraw); } catch (Exception ex) { i._log.Error("LIFE bank withdrawal request failed (nothing happens)", ex); } return false; }

        void ClientBank(object db, BankOpKind kind)
        {
            if (_bankId != 0 || !_node.IsConnected) return;   // one operation at a time; a refused click does nothing (original style)
            var slider = kind == BankOpKind.Deposit ? _dbDepSlider(db) : _dbWdSlider(db);
            int amount = slider != null ? Mathf.RoundToInt(SliderValue(slider)) : 0;   // Darkbank IL_0001..IL_000b
            if (amount <= 0) return;
            uint nonce = (uint)UnityEngine.Random.Range(1, int.MaxValue) ^ (uint)Environment.TickCount; if (nonce == 0) nonce = 1;
            _bankOp = new BankOp { Nonce = nonce, Kind = kind, Amount = Math.Min(amount, BankOp.MaxAmount) };
            _bankUi = db as Component; _bankAt = Now;
            _bankId = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.BankOp, Value = _bankOp.ToBytes() });
            _log.Info("LIFE bank " + kind + " " + _bankOp.Amount + " requested from the host (nonce " + nonce.ToString("X8") + ")");
        }

        static PropertyInfo _sliderValue;
        static float SliderValue(object slider)
        {
            if (_sliderValue == null || _sliderValue.DeclaringType != slider.GetType()) _sliderValue = slider.GetType().GetProperty("value");
            return _sliderValue != null ? Convert.ToSingle(_sliderValue.GetValue(slider, null)) : 0f;
        }

        void ClientSendDeath()
        {
            if (_pendDeath == 0 || _pendId != 0 || !_node.IsConnected || !_world.Synced) return;
            var d = new DeathReport { EventId = _pendDeath, Reason = _pendReason, Region = _pendRegion };
            _pendId = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.Death, Value = d.ToBytes() });
            _pendAt = Now; _pendTries++;
        }

        bool OnResult(uint id, ProposalCode code)
        {
            if (id == 0) return false;
            if (id == _pendId)
            {
                _pendId = 0;
                if (code == ProposalCode.Accepted || code == ProposalCode.Unchanged)
                {
                    _log.Info("LIFE P2 death " + _pendDeath.ToString("X16") + " committed by the host (" + code + ", attempt " + _pendTries + ")");
                    _pendDeath = 0;
                }
                else if (code == ProposalCode.Invalid || code == ProposalCode.NotAuthorized) { _refused++; _log.Warn("LIFE P2 death " + _pendDeath.ToString("X16") + " refused by the host: " + code); _pendDeath = 0; }
                else _pendAt = Now;   // Busy (host ledger not bound yet): retried
                return true;
            }
            if (id == _bankId)
            {
                _bankId = 0;
                if (code == ProposalCode.Accepted || code == ProposalCode.Unchanged) { _bankOps++; _bankReload = true; _log.Info("LIFE bank " + _bankOp.Kind + " " + _bankOp.Amount + " committed by the host"); }
                else { _bankRefused++; _log.Info("LIFE bank " + _bankOp.Kind + " " + _bankOp.Amount + " refused by the host: " + code + " (nothing happens)"); }
                return true;
            }
            if (id == _homeId)
            {
                _homeId = 0;
                if (code == ProposalCode.Accepted || code == ProposalCode.Unchanged) { _homeNonce = 0; _log.Info("LIFE P2 hideout arrival confirmed by the host (hearts refilled)"); }
                else if (code == ProposalCode.Busy && Now < _homeUntil) _homeAt = Now + 1.0;   // region report not committed yet
                else { _homeNonce = 0; _log.Info("LIFE P2 hideout arrival not confirmed (" + code + "): no refill"); }
                return true;
            }
            return false;
        }

        void ClientFrame()
        {
            double now = Now;
            if (_pendDeath != 0)
            {
                if (_pendId != 0 && now - _pendAt > 5.0) _pendId = 0;               // lost with a disconnect: same event id again
                if (_pendId == 0 && now - _pendAt > 2.0) ClientSendDeath();
            }
            if (_bankId != 0 && now - _bankAt > 10.0) { _bankId = 0; _log.Warn("LIFE bank operation unanswered within 10 s (the host decides exactly once; the mirror shows the result)"); }
            if (_homeNonce != 0 && _homeId == 0 && now >= _homeAt && _node.IsConnected)
            {
                if (now > _homeUntil) { _homeNonce = 0; _log.Info("LIFE P2 hideout arrival not confirmed within 15 s: no refill"); }
                else _homeId = _world.SendProposal(new StateEntry { Scope = StateScope.Session, ScopeArg = 2, Key = WorldKeys.Home, Value = BitConverter.GetBytes(_homeNonce) });
            }
            if (now >= _nextMirror)
            {
                _nextMirror = now + 0.5;
                var e = _world.Registry.Get(StateScope.Session, 0, WorldKeys.Bank);
                BankView b;
                if (e != null && BankView.TryParse(e.Value, out b))
                {
                    bool fresh = !_haveBank || b.Balance != _bank.Balance;
                    if (fresh) _log.Info("LIFE bank view applied on Player 2: shared bank " + (_haveBank ? _bank.Balance.ToString() : "-") + " -> " + b.Balance + " (SPrefs BankBalance mirrored" + (_bankUi != null && _bankUi && _bankUi.gameObject.activeInHierarchy ? ", open Darkbank UI reloaded" : ", Darkbank UI shows it on its next OnEnable / ReloadValues") + ")");
                    _bank = b; _haveBank = true;
                    if (_getInt("BankBalance") != b.Balance) _setInt("BankBalance", b.Balance);   // own interest / restore values never win
                    if ((fresh || _bankReload) && _bankUi != null) { _bankReload = false; try { if (_bankUi && _bankUi.gameObject.activeInHierarchy) _dbReload.Invoke(_bankUi, null); } catch { } }
                }
            }
        }

        internal static int ClientBankOr(int fallback) { var i = Instance; return i != null && !i._host && i._haveBank ? i._bank.Balance : fallback; }

        // ======================================================================== local (both roles)
        void LocalFrame()
        {
            var gm = _world.GameManagerObject; var ps = Ps();
            bool down = DeathSync.LocalDown;
            if (!ReferenceEquals(gm, _sceneGm)) { _sceneGm = gm; _pass = null; if (gm != null && _passT != null) { try { _pass = UnityEngine.Object.FindObjectOfType(_passT); } catch { } } }
            bool loaded = gm != null && _gmLoaded(gm) && ps != null && _world.LocalRegion != Regions.None;
            bool sleeping = SleepPresenter.Observing || (_pass != null && _passing != null && (_pass as UnityEngine.Object) && _passing(_pass));
            byte b = 0;
            if (down) b |= (byte)LifeBits.Down;
            if (!down && Time.timeScale <= 0f && !JailSync.Holding) b |= (byte)LifeBits.Paused;
            if (ps != null && _psChase != null && _psChase(ps)) b |= (byte)LifeBits.Pursuit;
            if (!loaded || sleeping) b |= (byte)LifeBits.Busy;
            _bits = b;
            // hideout arrival (region confirmed for this scene)
            if (loaded && !ReferenceEquals(gm, _regionGm))
            {
                _regionGm = gm; int region = _world.LocalRegion;
                if (HomeRules.Legit(_lastRegion, region, _viaMenu, !down))
                {
                    if (_host) { if (HostReady && _led.Refill(1)) { _refills++; Persist(false); _log.Info("LIFE P1 legitimate hideout arrival (from " + Regions.Name(_lastRegion) + "): hearts refilled -> " + _led.P1); PublishLife(true); } }
                    else { _homeNonce = (uint)UnityEngine.Random.Range(1, int.MaxValue) | 1u; _homeId = 0; _homeAt = Now; _homeUntil = Now + 15.0; }
                }
                else if (region == HomeRules.Hideout && _lastRegion != HomeRules.Hideout)
                    _log.Info("LIFE " + (_host ? "P1" : "P2") + " in the hideout without a refill (" + (_viaMenu ? "death-screen Home action" : _lastRegion == Regions.None ? "first scene of this session / reconnect" : down ? "down" : "same scene") + ")");
                _lastRegion = region; _viaMenu = false;
            }
        }

        // ======================================================================== HUD data
        internal bool TryView(out LifeView v)
        {
            v = default(LifeView);
            if (!_ok) return false;
            if (_host) { if (_led == null) return false; v = LifeView.Of(_led.P1, _count1); return true; }
            double now = Now;
            if (now >= _nextView || !_haveView)
            {
                _nextView = now + 0.25;
                var e = _world.Registry.Get(StateScope.Session, 2, WorldKeys.Life);
                LifeView lv;
                if (e != null && LifeView.TryParse(e.Value, out lv)) { _view = lv; _haveView = true; _viewRegRev = lv.Rev; }
            }
            v = _view; return _haveView;
        }

        // ======================================================================== frame
        public void Update()
        {
            if (!_ok) return;
            LocalFrame();
            if (_host) HostFrame(); else ClientFrame();
        }

        public string Stats
        {
            get
            {
                return "LIFE_STATS " + (_host && _led != null ? "P1 " + _led.P1 + " | P2 " + _led.P2 + " | counting " + _count1 + "/" + _count2 + " bankSeq " + _led.BankSeq + " " : "")
                    + "deaths " + _deaths + " jailDeaths " + _jailDeaths + " replays " + _replays + " restored " + _restored + " refills " + _refills + " refused " + _refused + " bankOps " + _bankOps + " bankRefused " + _bankRefused + " bankReplays " + _bankReplays + " cashReplays " + _cashReplays + " cashSeq " + _cashApplied + " writes " + _writes
                    + (_writer != null ? " (bg " + _writer.Writes + " fail " + _writer.Failures + ")" : "") + " bits " + _bits + (_pendDeath != 0 ? " pendingDeath " + _pendDeath.ToString("X16") : "");
            }
        }

        public void Dispose()
        {
            if (_host && _led != null) Persist(true);   // remaining regeneration time survives the session end
            if (_writer != null) { try { _writer.Flush(2000); } catch { } }
            if (_host && _world.Host != null && _world.Host.W9Hook == (Func<byte, StateEntry, ProposalCode>)HostProposal) _world.Host.W9Hook = null;
            if (!_host && _world.ProposalResultHook14 == (Func<uint, ProposalCode, bool>)OnResult) _world.ProposalResultHook14 = null;
            HostTxnHooks.Release("Darkbank.DepositMoney"); HostTxnHooks.Release("Darkbank.WithdrawMoney");
            if (ReferenceEquals(Instance, this)) Instance = null;
            _bits = (byte)LifeBits.Busy;
            if (_h != null) { _h.UnpatchSelf(); _h = null; }
        }
    }
}
