// "Restart Now" for a staged update: starts the game again after this process has ended. No Unity, offline-tested.
//
// Why a waiting helper: the installer (TS2MP.Updater.dll) runs at the very start of the new process and defers while another game
// process still has the mod files loaded, so the new game may only start after the old one is gone. The helper is Windows' own
// PowerShell with one fixed command; paths and arguments travel in environment variables, never inside the command text. It never ends
// the game: if the process is still there after WaitSeconds, it gives up and the update simply waits for the next normal start.
//
// The new game inherits the environment (Steam's variables: SteamManager.Awake IL_006b RestartAppIfNecessary) except DOORSTOP_*:
// winhttp.dll skips the mod loader in a process that inherits DOORSTOP_INITIALIZED.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace TS2MP.Shared
{
    public static class GameRestart
    {
        public const int WaitSeconds = 60;
        const string Command = "$ErrorActionPreference='Stop'; $e=$env:TS2MP_RESTART_EXE; $a=$env:TS2MP_RESTART_ARGS; $id=[int]$env:TS2MP_RESTART_PID; "
            + "Get-ChildItem Env: | Where-Object { $_.Name -like 'DOORSTOP_*' -or $_.Name -like 'TS2MP_RESTART_*' } | ForEach-Object { [Environment]::SetEnvironmentVariable($_.Name, $null) }; "
            + "Wait-Process -Id $id -Timeout 60 -ErrorAction SilentlyContinue; if (Get-Process -Id $id -ErrorAction SilentlyContinue) { exit 2 }; Start-Sleep -Milliseconds 500; "
            + "$s=New-Object Diagnostics.ProcessStartInfo $e; $s.Arguments=$a; $s.UseShellExecute=$false; $s.WorkingDirectory=[IO.Path]::GetDirectoryName($e); [void][Diagnostics.Process]::Start($s)";

        // Starts the helper for the running game; the caller quits the game afterwards. Throws if it cannot be started.
        public static Process Begin(string gameExe, string[] commandLine)
        {
            string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(gameExe)) throw new FileNotFoundException("game program not found"); if (!File.Exists(shell)) throw new FileNotFoundException("Windows PowerShell not found");
            var i = new ProcessStartInfo(shell, "-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -Command \"" + Command + "\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
            i.EnvironmentVariables["TS2MP_RESTART_EXE"] = Path.GetFullPath(gameExe); i.EnvironmentVariables["TS2MP_RESTART_ARGS"] = Arguments(commandLine);
            using (var me = Process.GetCurrentProcess()) i.EnvironmentVariables["TS2MP_RESTART_PID"] = me.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var p = Process.Start(i); if (p == null) throw new InvalidOperationException("restart helper not started"); return p;
        }

        // The arguments this process was started with (Steam launch options), quoted by the Windows rules; element 0 is the program.
        public static string Arguments(string[] commandLine)
        {
            var s = new StringBuilder();
            for (int n = 1; commandLine != null && n < commandLine.Length; n++)
            {
                string a = commandLine[n]; if (s.Length > 0) s.Append(' ');
                if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) { s.Append(a); continue; }
                s.Append('"'); int slashes = 0;
                foreach (char c in a)
                {
                    if (c == '\\') { slashes++; continue; }
                    s.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c); slashes = 0;
                }
                s.Append('\\', slashes * 2).Append('"');
            }
            return s.ToString();
        }
    }
}
