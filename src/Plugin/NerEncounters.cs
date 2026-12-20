// W11.3 (G1) encounter / pursuit generations of both players (rules + wire: src/Shared/Encounters.cs).
// Own player (authority = this PC): Life +1 when its caught / death episode begins (NerPolice.OnCaught, called by DeathSync at the
// first GotCaught of the episode); Pursuit +1 when the original pursuit opens (Activate_Chase postfix -> NerPolice.OnChase, and the
// 4 Hz poll of PlayerScript.isPoliceChase as a backstop for every other original path); Active / Stars from the original fields.
// Sent reliably on the entity channel on every change, on connect and every 5 s (7 bytes). The teammate's state is a monotonic book.
// Consumers: consequence stamps (NerWorld.SendConsequence) and their validation on the target PC (NerWorld.OnConsequence), police
// seat eligibility (VehicleSync), NPC encounter owners (NerResidents), the call gate (PursuitGuard), WANTED diagnostics.
using System;
using HarmonyLib;
using LiteNetLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class NerEncounters
    {
        readonly NerWorld W;
        readonly EncounterBook _book = new EncounterBook();
        EncounterState _own;
        bool _dirty = true; double _nextPoll, _nextBeat; bool _wasConnected;
        Func<object, object> _psPolice; Func<object, int> _pmStars; bool _resolved;
        long _sent, _recv, _lifeEnds, _pursuits;
        public const double PollSeconds = 0.25, BeatSeconds = 5.0;

        internal NerEncounters(NerWorld w) { W = w; _own.Life = 1; }

        internal ushort EndedLife { get; private set; }   // the own life that ended last (PursuitGuard.Arm binds the still engaged NPCs to it)
        internal EncounterState Own { get { _own.Slot = W.Me; return _own; } }
        internal EncounterState Of(byte slot) { return slot == W.Me ? Own : _book.Get(slot); }
        internal ushort LifeOf(byte slot) { return Of(slot).Life; }
        internal ushort PursuitOf(byte slot) { return Of(slot).Pursuit; }
        internal bool ActiveOf(byte slot) { return slot == W.Me ? LocalActive() : _book.Get(slot).Active; }

        void Resolve()
        {
            if (_resolved) return; _resolved = true;
            var ps = AccessTools.TypeByName("PlayerScript"); var pm = AccessTools.TypeByName("Police_Manager");
            if (ps != null) _psPolice = Fast.Getter<object>(ps, "PoliceManager");
            if (pm != null) _pmStars = Fast.Getter<int>(pm, "current_stars");
        }

        bool LocalActive() { return NerContext.Depth == 0 ? NerContext.LocalPursued(W) : _own.Active; }   // inside a remote context the PlayerScript bools are the teammate's

        // Seat reliability: this player's status from the ORIGINAL fields (Police_Manager.current_stars, PlayerScript.isPoliceChase).
        // Unknown while the original objects are not resolved or the caught screen runs; inside a remote context the PlayerScript
        // bools belong to the teammate, so the own book state is used.
        internal SeatWanted LocalSeat()
        {
            Resolve();
            if (DeathSync.LocalDown) return SeatWanted.Unknown;
            if (NerContext.Depth != 0) return SeatStatus.Of(true, _own.Stars, _own.Active);
            if (_psPolice == null || _pmStars == null) return SeatWanted.Unknown;
            var ps = NerContext.LocalPs(W);
            var pm = ps != null ? _psPolice(ps) : null;
            if (pm == null) return SeatWanted.Unknown;
            int stars; try { stars = _pmStars(pm); } catch { return SeatWanted.Unknown; }
            return SeatStatus.Of(true, stars, LocalActive());
        }

        // The teammate's reliable encounter report (Life 0 = nothing received since connect).
        internal bool TeammateReport(out EncounterState s) { s = _book.Get(W.Other); return s.Life != 0; }

        // Event-driven seat evaluation: raised on the original Activate_Chase (own) and on every applied teammate report.
        // ChangedAt = Stopwatch ticks of that notification (release timing diagnostics).
        internal event Action SeatStateChanged;
        internal long ChangedAt { get; private set; }
        void Notify()
        {
            ChangedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            var h = SeatStateChanged; if (h == null) return;
            try { h(); } catch (Exception ex) { W.Log.Warn("ENCOUNTER seat notification failed (" + ex.Message + ")"); }
        }

        int LocalStars()
        {
            Resolve(); var ps = NerContext.LocalPs(W); if (ps == null || _psPolice == null || _pmStars == null) return 0;
            try { var pm = _psPolice(ps); return pm != null ? _pmStars(pm) : 0; } catch { return 0; }
        }

        // ---- own transitions (original hooks) ----
        internal void PursuitOpened(string why)
        {
            if (_own.Active) return;
            _own.Active = true; _own.Pursuit = EncounterRules.Next(_own.Pursuit); _own.Stars = (byte)Mathf.Clamp(LocalStars(), 0, 3); _pursuits++; _dirty = true;
            W.Log.Info("ENCOUNTER P" + W.Me + " pursuit " + _own.Pursuit + " opened (" + why + ", life " + _own.Life + ", " + _own.Stars + " star(s))");
            NpcVis.Pursuit(W.Me, _own.Life, "pursuit " + _own.Pursuit + " opened (" + why + ", " + _own.Stars + " star(s))");   // NPCVIS
            Flush();    // at once (reliable): the host decides shared seats from this report
            Notify();
        }

        internal void LifeEnded(string why)
        {
            ushort was = _own.Life; EndedLife = was;
            _own.Life = EncounterRules.Next(_own.Life); _own.Active = false; _own.Stars = 0; _lifeEnds++; _dirty = true;
            W.Log.Info("ENCOUNTER P" + W.Me + " life " + was + " -> " + _own.Life + " (" + why + "): every alarm, delayed call, taser decision and pursuit step of life " + was + " is stale from now on");
            Flush();   // at once: the teammate's PC must stop deciding against the ended encounter
            NerResidents.PlayerLifeEnded(W.Me, was);   // NPCQA2: the NPCs this PC simulates forget the ended encounter
        }

        // ---- per frame (NerWorld.Update) ----
        internal void Update(double now)
        {
            bool conn = W.Connected;
            if (conn != _wasConnected) { _wasConnected = conn; if (conn) _dirty = true; else _book.Forget(W.Other); }
            if (now >= _nextPoll && NerContext.Depth == 0)
            {
                _nextPoll = now + PollSeconds;
                bool active = NerContext.LocalPursued(W); byte stars = (byte)Mathf.Clamp(LocalStars(), 0, 3);
                bool was = !SeatSafety.Clear(_own.Stars, _own.Active);
                if (active && !_own.Active && !DeathSync.LocalDown) { PursuitOpened("original pursuit flag"); was = true; }   // never during the caught screen (the flag clears at the respawn); PursuitOpened already notified
                else if (!active && _own.Active) { _own.Active = false; _dirty = true; }
                if (stars != _own.Stars) { _own.Stars = stars; _dirty = true; }
                if (was != !SeatSafety.Clear(_own.Stars, _own.Active)) { Flush(); Notify(); }   // star-only edges (no Activate_Chase) at the 4 Hz poll
            }
            if (conn && (_dirty || now >= _nextBeat)) Flush();
        }

        void Flush()
        {
            if (!W.Connected) return;
            _dirty = false; _nextBeat = Time.realtimeSinceStartup + BeatSeconds;
            if (W.SendReliable(w => EncounterCodec.Write(w, Own))) _sent++;
        }

        internal void OnMessage(EncounterState s)
        {
            _recv++;
            if (s.Slot == W.Me) return;
            var before = _book.Get(s.Slot);
            bool life, pursuit;
            if (!_book.Apply(s, out life, out pursuit)) return;
            if (life || pursuit || before.Active != s.Active) W.Log.Info("ENCOUNTER teammate " + s + (life ? " (life " + before.Life + " ended)" : "") + (pursuit ? " (pursuit " + before.Pursuit + " -> " + s.Pursuit + ")" : ""));
            if (life || pursuit || before.Active != s.Active || before.Stars != s.Stars || before.Life == 0) Notify();
            if (life && before.Life != 0) NerResidents.PlayerLifeEnded(s.Slot, before.Life);   // NPCQA2: the teammate's life ended - reset the NPCs simulated HERE
        }

        internal string Stats { get { return "encounters own " + Own + " | teammate " + _book.Get(W.Other) + " | sent " + _sent + " recv " + _recv + " ignored " + _book.Ignored + " lifeEnds " + _lifeEnds + " pursuitsOpened " + _pursuits; } }
    }
}
