// W9.1 (WP13) GTA-style shared vehicle wanted level, Unity side (rules: src/Shared/Wanted.cs WantedRules).
//   Every PC reports its own original wanted level in the player snapshot (Police_Manager.current_stars while
//   PlayerScript.isPoliceChase; life byte bits 5-6). Every 0.25 s: when this player and the teammate occupy the same car
//   (committed driver + passenger of one fleet record in this region, same loaded scene) and the teammate's level is higher,
//   this player is raised to it with the ORIGINAL code: not chasing -> Police_Manager.Activate_Chase(stars, null, false)
//   (the same call PlayerScript.StartPoliceChase IL_00bf..IL_00c8 makes: chase UI, music, SpawnPoliceSimple -> real police
//   response); already chasing -> Police_Manager.AddNewStar (original escalation, IL_0000: below 2 stars), above that
//   Activate_Chase(stars, null, force: true) (SpawnPoliceSimple sets current_stars). Never lowered, never added, capped at
//   StarsPolice.Length; a caught teammate is ignored; 2 s cooldown after every raise (the snapshot needs a round trip).
//   Police stay per PC (WP12 incomplete): the inheriting player's own PC spawns its own original police response.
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
            LocalStars = (byte)Mathf.Clamp(cur, 0, WantedRules.WireMax);
            double now = Now;
            if (now < _next) return;
            _next = now + 0.25;
            if (now < _cooldown || DeathSync.LocalDown) return;
            byte theirs; bool down; ushort car;
            if (!_players.TryGetRemoteWanted(out theirs, out down) || theirs == 0) return;
            bool same = _vehicles.SharesCarWithTeammate(out car);
            _checks++;
            var arr = _pmStars(pm) as Array; int max = arr != null ? arr.Length : WantedRules.WireMax;
            byte target = WantedRules.RaiseTo(same, true, true, down, LocalStars, theirs, max);
            if (target == 0) return;
            _cooldown = now + 2.0;
            bool chasing = _psChase(ps);
            string how;
            if (!chasing) { _activate.Invoke(pm, new object[] { (int)target, null, false }); how = "original Activate_Chase (new pursuit)"; }
            else
            {
                int guard = 0;
                while (_pmCur(pm) < target && _pmCur(pm) < 2 && guard++ < 3) _addStar.Invoke(pm, null);
                how = "original AddNewStar";
                if (_pmCur(pm) < target) { _activate.Invoke(pm, new object[] { (int)target, null, true }); how = "original Activate_Chase (forced, above 2 stars)"; }
            }
            _raised++;
            _log.Info("WANTED P" + _world.LocalSlot + " shares car " + car + " with the teammate (" + theirs + " star(s)): raised from " + cur + " to " + _pmCur(pm) + " via " + how + "; never lowered by leaving the car");
        }

        public string Stats { get { return "WANTED_STATS checks " + _checks + " raised " + _raised + " local " + LocalStars; } }

        public void Dispose() { LocalStars = 0; }
    }
}
