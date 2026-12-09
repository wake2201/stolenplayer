// W9.3.1 (WP1.7 / WP2.1): the process load gate + lifecycle markers (rules: src/Shared/LoadLifecycle.cs).
//   Original hook: MainMenu.LoadNewSceneAsync(string) prefix = the ONE original entry of every main-menu world load (Continue,
//   StartNewGame; IL: LoadSceneAsync(SceneName, Single), activation allowed). Installed only while a multiplayer session is
//   attached (single player stays unpatched), removed with the session.
//   While Loading (async loader integrating MainScene on Unity worker threads) NetRunner runs only transport, menu and the
//   campaign bootstrap; every gameplay subsystem Update / LateUpdate / FixedUpdate and the HUD OnGUI are skipped. 2026-12-08
//   crash evidence (docs/milestones/W9.3.1_EXECUTION_PLAN.md §0): the client died on a Unity worker thread during that load.
//   Markers: CLIENT_* lines (plugin.log, flushed per line) + <logdir>\lifecycle.log (last 48 stages, rewritten only on a
//   stage change: a crash leaves the last completed stage on disk).
using System;
using System.IO;
using HarmonyLib;
using TS2MP.Shared;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TS2MP.Plugin
{
    internal static class LoadGate
    {
        static readonly LoadLifecycle _lc = new LoadLifecycle();
        static readonly Breadcrumbs _crumbs = new Breadcrumbs();
        static InstanceLog _log; static string _file; static Harmony _h; static bool _client;
        static Type _gmT; static Func<object, bool> _gmLoaded; static Func<object, object> _gmPs;
        static double _nextPoll; static bool _slowLogged;
        static readonly System.Collections.Generic.HashSet<string> _once = new System.Collections.Generic.HashSet<string>();

        internal static bool Suspended { get { return _h != null && _lc.Suspended; } }
        internal static bool Ready { get { return _h == null || _lc.GameplayReady; } }   // no session: original behaviour
        internal static LoadPhase Phase { get { return _lc.Phase; } }
        static double Now { get { return Time.realtimeSinceStartup; } }

        internal static void Init(InstanceLog log, string logDir)
        {
            _log = log;
            try { if (!string.IsNullOrEmpty(logDir)) _file = Path.Combine(logDir, "lifecycle.log"); } catch { _file = null; }
        }

        internal static void Attach(bool client)
        {
            _client = client; _once.Clear();
            if (_h != null) return;
            try
            {
                var mm = AccessTools.TypeByName("MainMenu");
                var m = mm != null ? AccessTools.Method(mm, "LoadNewSceneAsync", new[] { typeof(string) }) : null;
                _gmT = AccessTools.TypeByName("GameManager");
                _gmLoaded = Fast.Getter<bool>(_gmT, "loadedMap"); _gmPs = Fast.Getter<object>(_gmT, "PS");
                if (m == null) { Mark("LOAD_GATE", "MainMenu.LoadNewSceneAsync(string) not found: no load gate (subsystems run during loading as before)"); return; }
                _h = new Harmony("com.ts2mp.multiplayer.loadgate");
                _h.Patch(m, prefix: new HarmonyMethod(AccessTools.Method(typeof(LoadGate), "LoadPrefix")));
                SceneManager.sceneLoaded += OnSceneLoaded;
                // a session attached inside a loaded world (F8 host after loading) starts as SceneLoaded
                var active = SceneManager.GetActiveScene();
                bool world = false;
                for (int i = 0; i < SceneManager.sceneCount; i++) if (SceneManager.GetSceneAt(i).name == LoadLifecycle.WorldScene) world = true;
                _lc.OnSceneLoaded(world ? LoadLifecycle.WorldScene : LoadLifecycle.MenuScene);   // re-attach after a detached scene change: phase from the scenes present
                Mark("LOAD_GATE", "installed (" + (client ? "Player 2" : "host") + ", phase " + _lc.Phase + ", active scene " + active.name + ")");
            }
            catch (Exception ex) { if (_log != null) _log.Error("LOAD_GATE install failed (subsystems run during loading as before)", ex); Detach(); }
        }

        internal static void Detach()
        {
            if (_h != null) { try { _h.UnpatchSelf(); } catch { } _h = null; SceneManager.sceneLoaded -= OnSceneLoaded; }
        }

        static void LoadPrefix(string SceneName)
        {
            if (_lc.OnLoadBegin(Now)) { _slowLogged = false; Mark(LifecycleMarkers.LoadBegin, "original MainMenu.LoadNewSceneAsync(\"" + SceneName + "\") - gameplay subsystems paused until the scene is loaded (load #" + _lc.Loads + ")"); }
        }

        static void OnSceneLoaded(Scene s, LoadSceneMode mode)
        {
            if (_lc.OnSceneLoaded(s.name))
                Mark(_lc.Phase == LoadPhase.SceneLoaded ? LifecycleMarkers.SceneLoaded : "CLIENT_MENU", s.name + " (" + mode + ")" + (_lc.Phase == LoadPhase.SceneLoaded ? ", subsystems resume; vehicle mesh state waits for the gameplay world" : ""));
        }

        // Once per frame from NetRunner (cheap: a time compare; reflection reads <= 4 Hz while SceneLoaded / Ready).
        internal static void Tick(UnityEngine.Object gm)
        {
            if (_h == null) return;
            double now = Now;
            if (_lc.Phase == LoadPhase.Loading) { if (!_slowLogged && _lc.SlowLoad(now)) { _slowLogged = true; Mark("CLIENT_LOAD_SLOW", "still loading after " + (now - _lc.LoadingSince).ToString("0") + " s (original loader; nothing forced)"); } return; }
            if (now < _nextPoll) return;
            _nextPoll = now + 0.25;
            if (_lc.Phase == LoadPhase.SceneLoaded)
            {
                bool loaded = gm != null && gm && _gmLoaded != null && _gmLoaded(gm);
                var ps = loaded && _gmPs != null ? _gmPs(gm) as UnityEngine.Object : null;
                if (loaded && ps != null && ps) Once(LifecycleMarkers.PlayerReady, "original GameManager.loadedMap + PlayerScript present");
                if (_lc.OnWorld(loaded, ps != null && ps)) Mark(LifecycleMarkers.WorldReady, "gameplay world ready (" + (now - _lc.EpisodeSince).ToString("0.0") + " s after " + (_lc.EpisodeSince > _lc.LoadingSince ? "the world was lost" : "the load began") + ", episode #" + _lc.Episodes + ")");
            }
            else if (_lc.Phase == LoadPhase.Ready && (gm == null || !gm))
            { if (_lc.OnWorldLost(now)) Mark("CLIENT_WORLD_LOST", "GameManager gone without a menu scene (new timing episode #" + _lc.Episodes + ")"); }
        }

        // A stage marker of another system, logged once per session attach (e.g. first vehicle bind).
        internal static void Once(string marker, string detail) { if (_once.Add(marker)) Mark(marker, detail); }

        internal static void Mark(string marker, string detail)
        {
            string line = DateTime.UtcNow.ToString("HH:mm:ss.fff") + " " + marker + " " + detail;
            if (_log != null) _log.Info(marker + " " + detail + (_client ? "" : " [host]"));
            _crumbs.Add(line);
            if (_file == null) return;
            try { File.WriteAllLines(_file, _crumbs.Lines()); } catch { }   // <= 48 short lines, only on a stage change
        }
    }
}
