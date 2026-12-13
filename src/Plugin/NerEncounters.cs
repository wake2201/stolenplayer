// W11.3 (G1) encounter / pursuit generations of both players (rules + wire: src/Shared/Encounters.cs).
// Own player (authority = this PC): Life +1 when its caught / death episode begins (NerPolice.OnCaught, called by DeathSync at the
// first GotCaught of the episode); Pursuit +1 when the original pursuit opens (Activate_Chase postfix -> NerPolice.OnChase, and the
// 4 Hz poll of PlayerScript.isPoliceChase as a backstop for every other original path); Active / Stars from the original fields.
// Sent reliably on the entity channel on every change, on connect and every 5 s (7 bytes). The teammate's state is a monotonic book.
// Consumers: consequence stamps (NerWorld.SendConsequence) and their validation on the target PC (NerWorld.OnConsequence), police
// eligibility (NerActors), NPC encounter owners (NerResidents), the call gate (PursuitGuard), WANTED diagnostics.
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
        internal event Action<byte> RemoteLifeEnded, RemotePursuitChanged;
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
        }

        internal void LifeEnded(string why)
        {
            ushort was = _own.Life; EndedLife = was;
            _own.Life = EncounterRules.Next(_own.Life); _own.Active = false; _own.Stars = 0; _lifeEnds++; _dirty = true;
            W.Log.Info("ENCOUNTER P" + W.Me + " life " + was + " -> " + _own.Life + " (" + why + "): every alarm, delayed call, taser decision and pursuit step of life " + was + " is stale from now on");
            Flush();   // at once: the teammate's PC must stop deciding against the ended encounter
        }

        // ---- per frame (NerWorld.Update) ----
        internal void Update(double now)
        {
            bool conn = W.Connected;
            if (conn != _wasConnected) { _wasConnected = conn; if (conn) _dirty = true; else _book.Forget(W.Other); }
            if (now >= _nextPoll && NerContext.Depth == 0)
            {
                _nextPoll = now + PollSeconds;
                bool active = NerContext.LocalPursued(W); byte stars = (byte)Mathf.Clamp(active ? LocalStars() : 0, 0, 3);
                if (active && !_own.Active && !DeathSync.LocalDown) PursuitOpened("original pursuit flag");   // never during the caught screen (the flag clears at the respawn)
                else if (!active && _own.Active) { _own.Active = false; _dirty = true; }
                if (stars != _own.Stars) { _own.Stars = stars; _dirty = true; }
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
            if (life && RemoteLifeEnded != null) { try { RemoteLifeEnded(s.Slot); } catch (Exception ex) { W.Log.Warn("ENCOUNTER life-end cleanup failed (" + ex.Message + ")"); } }
            if ((pursuit || before.Active != s.Active) && RemotePursuitChanged != null) { try { RemotePursuitChanged(s.Slot); } catch (Exception ex) { W.Log.Warn("ENCOUNTER pursuit cleanup failed (" + ex.Message + ")"); } }
        }

        internal string Stats { get { return "encounters own " + Own + " | teammate " + _book.Get(W.Other) + " | sent " + _sent + " recv " + _recv + " ignored " + _book.Ignored + " lifeEnds " + _lifeEnds + " pursuitsOpened " + _pursuits; } }
    }
}
