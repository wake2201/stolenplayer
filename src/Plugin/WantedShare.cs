// W9.1 (WP13) / W10.4 shared vehicle pursuit, Unity side (rules: src/Shared/VehiclePursuit.cs PursuitTracker, src/Shared/Wanted.cs).
//   Every PC reports a level in the player snapshot (life byte bits 5-6): its PERSONAL level (own original pursuit:
//   Police_Manager.current_stars while PlayerScript.isPoliceChase), or - on the holder of a merged pursuit - the vehicle level.
//   Every 0.25 s, when both players occupy one car (committed driver + passenger, same region):
//     holder PC (simulates the car; the original CarController.OnCollisionEnter ramming / tasing runs only there) runs ONE
//       original pursuit at max(personal levels): not chasing -> Police_Manager.Activate_Chase(stars, null, false), chasing ->
//       AddNewStar (below 2) / Activate_Chase(force) above;
//     other PC never raises; its own running pursuit is ended without escape credit (PoliceIncidents.EndWithoutCredit:
//       officers / cars / helicopter removed at once, original End_Chase with StoryManager.CheckPoliceEscaped and achievements
//       skipped); its personal level is kept and reported.
//   0.37.3 raised the passenger too (two Police_Managers chasing one car: duplicate police, duplicate collisions).
//   Separation: an innocent holder's borrowed pursuit ends without credit; a holder above its personal level restarts at it;
//   the other player resumes its own pursuit at its personal level. A vehicle escape (holder report > 0 -> 0, not caught)
//   clears the passenger's personal level. 2 s cooldown after every action (the snapshot needs a round trip).
using System;
using System.Reflection;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal sealed class WantedShare : IDisposable
    {
        internal static byte LocalStars;   // read by PlayerSync for every snapshot
        readonly InstanceLog _log; readonly WorldSync _world; readonly PlayerSync _players; readonly VehicleSync _vehicles;
        Func<object, object> _gmPS, _psPM, _pmStars; Func<object, bool> _psChase; Func<object, int> _pmCur;
        MethodInfo _activate, _addStar;
        double _next, _cooldown; long _raised, _checks;
        readonly PursuitTracker _track = new PursuitTracker();   // W10.4 (src/Shared/VehiclePursuit.cs)
        public bool Ready { get; private set; }
        static double Now { get { return Time.realtimeSinceStartup; } }

        public WantedShare(InstanceLog log, WorldSync world, PlayerSync players, VehicleSync vehicles)
        {
            _log = log; _world = world; _players = players; _vehicles = vehicles;
            var gmT = AccessTools.TypeByName("GameManager"); var psT = AccessTools.TypeByName("PlayerScript"); var pmT = AccessTools.TypeByName("Police_Manager"); var aiT = AccessTools.TypeByName("AI");
            _gmPS = Fast.Getter<object>(gmT, "PS"); _psPM = Fast.Getter<object>(psT, "PoliceManager"); _psChase = Fast.Getter<bool>(psT, "isPoliceChase");
            _pmCur = Fast.Getter<int>(pmT, "current_stars"); _pmStars = Fast.Getter<object>(pmT, "StarsPolice");
            _activate = pmT != null && aiT != null ? AccessTools.Method(pmT, "Activate_Chase", new[] { typeof(int), aiT, typeof(bool) }) : null;
            _addStar = pmT != null ? AccessTools.Method(pmT, "AddNewStar", Type.EmptyTypes) : null;
            Ready = _players != null && _vehicles != null && _gmPS != null && _psPM != null && _psChase != null && _pmCur != null && _pmStars != null && _activate != null && _addStar != null;
            _log.Info(Ready ? "WANTED shared vehicle wanted level ready: same car -> highest level of the occupants (original Activate_Chase / AddNewStar)"
                            : "WANTED original police API incomplete: wanted levels stay individual");
        }

        public void Update()
        {
            if (!Ready) return;
            var gm = _world.GameManagerObject; var ps = gm != null ? _gmPS(gm) : null; var pm = ps != null ? _psPM(ps) : null;
            if (pm == null || (object)pm == null || !(pm as UnityEngine.Object)) { LocalStars = 0; return; }
            int cur = _psChase(ps) ? _pmCur(pm) : 0;
            LocalStars = (byte)(_track.Merged ? _track.Report : Mathf.Clamp(cur, 0, WantedRules.WireMax));   // personal level, or the vehicle level on the holder of a merged pursuit
            double now = Now;
            if (now < _next) return;
            _next = now + 0.25;
            if (now < _cooldown || DeathSync.LocalDown) return;
            byte theirs; bool down; ushort car;
            bool fresh = _players.TryGetRemoteWanted(out theirs, out down);
            bool same = _vehicles.SharesCarWithTeammate(out car);   // committed seats; a stale snapshot only holds the merge (tracker)
            byte holder = same ? _vehicles.HolderOf(car) : (byte)0;
            bool chasing = _psChase(ps);
            var arr = _pmStars(pm) as Array; int max = arr != null ? arr.Length : WantedRules.WireMax;
            _checks++;
            int level; bool wasMerged = _track.Merged;
            var a = _track.Step(same && holder != 0, holder == _world.LocalSlot, chasing, cur, theirs, fresh, down, max, out level);
            LocalStars = (byte)_track.Report;
            if (_track.Merged != wasMerged) _log.Info("WANTED P" + _world.LocalSlot + (_track.Merged ? " merged vehicle pursuit in car " + car + " (holder P" + holder + (holder == _world.LocalSlot ? " = this PC simulates it" : ", this PC suppresses its own") + "), personal " + _track.Personal + ", teammate " + theirs : " left the merged vehicle pursuit, personal " + _track.Personal));
            if (a == PursuitAction.None) return;
            _cooldown = now + 2.0;
            var police = PoliceIncidents.Instance;
            string how = null;
            switch (a)
            {
                case PursuitAction.Raise: how = Raise(pm, ps, level); break;
                case PursuitAction.Resume: _activate.Invoke(pm, new object[] { level, null, false }); how = "own pursuit resumed at personal " + level + " (original Activate_Chase)"; break;
                case PursuitAction.Suppress:
                case PursuitAction.EndBorrowed:
                case PursuitAction.Restart:
                    bool ended = police != null && police.EndWithoutCredit(a == PursuitAction.Suppress ? "merged vehicle pursuit (holder simulates it)" : a == PursuitAction.EndBorrowed ? "borrowed vehicle pursuit ended (innocent holder left the shared car)" : "vehicle pursuit back to personal " + level);
                    if (!ended) { how = a + " refused (arrest pending / police hooks missing)"; break; }
                    if (a == PursuitAction.Restart && level > 0) _activate.Invoke(pm, new object[] { level, null, false });
                    how = a == PursuitAction.Suppress ? "own pursuit ended without credit (holder simulates the vehicle pursuit)" : a == PursuitAction.EndBorrowed ? "borrowed pursuit ended without credit (no personal stars)" : "pursuit restarted at personal " + level;
                    break;
            }
            _raised++;
            _log.Info("WANTED P" + _world.LocalSlot + " " + a + ": " + how + " (stars " + cur + " -> " + (_psChase(ps) ? _pmCur(pm) : 0) + ", personal " + _track.Personal + ", teammate reports " + theirs + ")");
        }

        string Raise(object pm, object ps, int target)
        {
            if (!_psChase(ps)) { _activate.Invoke(pm, new object[] { target, null, false }); return "vehicle pursuit at " + target + " (original Activate_Chase)"; }
            int guard = 0;
            while (_pmCur(pm) < target && _pmCur(pm) < 2 && guard++ < 3) _addStar.Invoke(pm, null);
            if (_pmCur(pm) < target) { _activate.Invoke(pm, new object[] { target, null, true }); return "vehicle pursuit raised to " + target + " (original AddNewStar + forced Activate_Chase)"; }
            return "vehicle pursuit raised to " + target + " (original AddNewStar)";
        }

        public string Stats { get { return "WANTED_STATS checks " + _checks + " actions " + _raised + " reported " + LocalStars + " personal " + _track.Personal + " merged " + _track.Merged; } }

        public void Dispose() { LocalStars = 0; _track.Reset(); }
    }
}
