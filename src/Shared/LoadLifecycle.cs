// W9.3.1 (WP1.7 / WP2.1): one load lifecycle per process, the readiness gate of every gameplay subsystem.
//   Menu        - main menu, no world.
//   Loading     - the ORIGINAL MainMenu.LoadNewSceneAsync runs (Continue / StartNewGame; IL: LoadSceneAsync("MainScene",
//                 Single), activation allowed, loading screen + LoadMinigame). The async loader integrates the new scene on
//                 Unity worker threads: the mod runs ONLY transport, menu and campaign bootstrap (packets are still received
//                 and cached by their handlers); no subsystem searches scenes, binds or writes original objects.
//   SceneLoaded - MainScene's sceneLoaded (after its Awake / OnEnable): subsystems run and bind as before, but state that
//                 writes into original vehicle meshes waits for Ready.
//   Ready       - the original GameManager reports loadedMap and the local PlayerScript exists (gameplay world).
// Region scenes are additive (MainScene stays): travel never re-enters Loading. Back in MainMenuNew -> Menu.
// Breadcrumbs: the last stages in a small ring (written to <logdir>\lifecycle.log only when a stage changes).
using System;
using System.Collections.Generic;

namespace TS2MP.Shared
{
    public enum LoadPhase : byte { Menu, Loading, SceneLoaded, Ready }

    public sealed class LoadLifecycle
    {
        public const string MenuScene = "MainMenuNew", WorldScene = "MainScene";
        public LoadPhase Phase { get; private set; }
        public double LoadingSince { get; private set; }
        public int Loads { get; private set; }
        // W9.3.2: start of the current timing episode (a load, or a world loss without a new load: death / jail / hideout
        // transitions recreate the GameManager). CLIENT_WORLD_READY durations are measured from here, never accumulated
        // from the first load of the process.
        public double EpisodeSince { get; private set; }
        public int Episodes { get; private set; }

        // Gameplay subsystems skip their per-frame work.
        public bool Suspended { get { return Phase == LoadPhase.Loading; } }
        public bool GameplayReady { get { return Phase == LoadPhase.Ready; } }

        // The original async load started (MainMenu.LoadNewSceneAsync prefix). true = phase changed.
        public bool OnLoadBegin(double now)
        {
            if (Phase == LoadPhase.Loading) return false;
            Phase = LoadPhase.Loading; LoadingSince = now; Loads++; EpisodeSince = now; Episodes++;
            return true;
        }

        public bool OnSceneLoaded(string scene)
        {
            if (scene == MenuScene) { if (Phase == LoadPhase.Menu) return false; Phase = LoadPhase.Menu; return true; }
            if (scene == WorldScene && (Phase == LoadPhase.Loading || Phase == LoadPhase.Menu)) { Phase = LoadPhase.SceneLoaded; return true; }
            return false;
        }

        // Polled while SceneLoaded (cheap: two reference checks by the caller).
        public bool OnWorld(bool gameManagerLoaded, bool localPlayer)
        {
            if (Phase != LoadPhase.SceneLoaded || !gameManagerLoaded || !localPlayer) return false;
            Phase = LoadPhase.Ready;
            return true;
        }

        // A world object vanished (scene destroyed without a menu scene, e.g. quit to menu mid-load): back to SceneLoaded.
        public bool OnWorldLost() { return OnWorldLost(EpisodeSince); }
        public bool OnWorldLost(double now)
        {
            if (Phase != LoadPhase.Ready) return false;
            Phase = LoadPhase.SceneLoaded; EpisodeSince = now; Episodes++;
            return true;
        }

        // Loading longer than this is reported once (no automatic action: the original loader owns the load).
        public const double SlowLoadSeconds = 90;
        public bool SlowLoad(double now) { return Phase == LoadPhase.Loading && now - LoadingSince > SlowLoadSeconds; }
    }

    // Bounded record of the last lifecycle stages (crash investigation). No per-frame use.
    public sealed class Breadcrumbs
    {
        public const int Capacity = 48;
        readonly Queue<string> _q = new Queue<string>();
        public int Count { get { return _q.Count; } }
        public void Add(string line)
        {
            if (line == null) return;
            if (line.Length > 300) line = line.Substring(0, 300);
            _q.Enqueue(line);
            while (_q.Count > Capacity) _q.Dequeue();
        }
        public string[] Lines() { return _q.ToArray(); }
    }

    // W9.3.1 lifecycle marker names (log + breadcrumbs). One marker per stage change, never per frame.
    public static class LifecycleMarkers
    {
        public const string CampaignReceived = "CLIENT_CAMPAIGN_RECEIVED", SaveVerified = "CLIENT_SAVE_VERIFIED", LoadBegin = "CLIENT_LOAD_BEGIN",
            SceneLoaded = "CLIENT_SCENE_LOADED", PlayerReady = "CLIENT_PLAYER_READY", VehicleBind = "CLIENT_VEHICLE_BIND", DamageReady = "CLIENT_DAMAGE_READY",
            ProgressionReady = "CLIENT_PROGRESSION_READY", WorldReady = "CLIENT_WORLD_READY";
        public static readonly string[] All = { CampaignReceived, SaveVerified, LoadBegin, SceneLoaded, PlayerReady, VehicleBind, DamageReady, ProgressionReady, WorldReady };
    }
}
