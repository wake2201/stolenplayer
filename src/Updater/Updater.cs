// 0.1.4: BepInEx preloader patcher that finishes an update the player approved in the menu (rules: src/Shared/UpdateInstall.cs).
// It patches no game assembly (TargetDLLs is empty), has no network access, starts no process and asks for no rights. Without an
// approved or interrupted update it does three File.Exists tests.
using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;
using TS2MP.Shared;

namespace TS2MP.Updater
{
    public static class UpdatePatcher
    {
        static readonly BepInEx.Logging.ManualLogSource Log = BepInEx.Logging.Logger.CreateLogSource("TS2MP Updater");
        public static IEnumerable<string> TargetDLLs { get { return new string[0]; } }
        public static void Patch(AssemblyDefinition assembly) { }

        public static void Initialize()
        {
            try
            {
                var outcome = new UpdateInstall(BepInEx.Paths.GameRootPath, delegate(string m) { Log.LogInfo(m); }).Run();
                AppDomain.CurrentDomain.SetData("TS2MP.Updater", outcome.ToString());   // tells the plugin that automatic installation is available
            }
            catch (Exception ex) { Log.LogError("update step skipped: " + ex); }
        }
    }
}
