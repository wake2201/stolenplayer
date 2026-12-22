// 0.1.4: installation of an approved, already verified update (self-contained: also compiled into the BepInEx preloader patcher
// TS2MP.Updater.dll, src/Updater/Updater.cs; no Unity, no LiteNetLib, no network, no process start, no elevation).
//
// When it runs: at the very start of the NEXT game launch, before BepInEx loads any plugin. The game process in which the player
// approved the update has ended by then and TS2MP.Plugin.dll is not loaded yet. If another game instance still uses the files,
// nothing is touched and the installation waits for a later start.
//
// What it may replace: files below BepInEx/plugins/TS2MP and the two quick-start text files. Everything loaded at that moment
// (winhttp.dll, Doorstop, BepInEx core, the updater itself) is never written; a release that changes one of those is refused earlier
// (UpdatePackage.Plan) and stays a manual download. Config files, saves, other plugins and patchers are outside the allowed paths.
//
// Work folder <game>/BepInEx/TS2MP-update:
//   approved.txt   the player approved this staged version (absent = nothing to do)
//   staged/...     new files + manifest.sha256, verified again here
//   backup/...     the replaced files; journal.txt = installation running (found at start = it was interrupted -> restore)
//   installed.txt  installed, not confirmed by the new plugin yet (found at a later start = the plugin never came up -> restore)
//   result.txt     outcome for the menu / log
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace TS2MP.Shared
{
    public static class UpdateFiles
    {
        public const string ModDir = "BepInEx/plugins/TS2MP/", Manifest = ModDir + "manifest.sha256", Plugin = ModDir + "TS2MP.Plugin.dll", Updater = "BepInEx/patchers/TS2MP/TS2MP.Updater.dll", CoreDir = "BepInEx/core/", WorkDir = "BepInEx/TS2MP-update";
        public const string GameAssembly = "Thief Simulator 2_Data/Managed/Assembly-CSharp.dll";
        static readonly string[] _texts = { "StolenPlayer-README.txt", "TS2-Multiplayer-LIESMICH.txt" }, _boot = { "winhttp.dll", "doorstop_config.ini", ".doorstop_version" };

        // Relative path with forward slashes, plain ASCII names only: no "..", drive, stream, device name, trailing dot or space.
        public static bool Safe(string rel)
        {
            if (string.IsNullOrEmpty(rel) || rel.Length > 160) return false;
            if (rel == ".doorstop_version") return true;
            foreach (var part in rel.Split('/'))
            {
                if (part.Length == 0 || part[0] == '.' || part[0] == ' ' || part[part.Length - 1] == '.' || part[part.Length - 1] == ' ') return false;
                foreach (char c in part) if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '.' || c == '-' || c == '_' || c == '+' || c == ' ')) return false;
                string stem = part.Split('.')[0].ToUpperInvariant();
                if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(stem[3])) return false;
            }
            return true;
        }

        // The only files an automatic update writes or removes.
        public static bool Replaceable(string rel)
        {
            if (!Safe(rel)) return false;
            if (Array.IndexOf(_texts, rel) >= 0) return true;
            if (!rel.StartsWith(ModDir, StringComparison.Ordinal)) return false;
            string e = Path.GetExtension(rel);
            return e == ".dll" || e == ".txt" || e == ".md" || rel == Manifest;
        }

        // Files of a release that are loaded while the installer runs: must be unchanged between the two releases.
        public static bool Fixed(string rel)
        {
            if (!Safe(rel)) return false;
            return Array.IndexOf(_boot, rel) >= 0 || rel == Updater || rel.StartsWith(CoreDir, StringComparison.Ordinal) && rel.IndexOf('/', CoreDir.Length) < 0 && rel.EndsWith(".dll", StringComparison.Ordinal);
        }

        public static string Sha(byte[] b) { using (var h = SHA256.Create()) return Hex(h.ComputeHash(b)); }
        public static string ShaFile(string path) { using (var h = SHA256.Create()) using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) return Hex(h.ComputeHash(f)); }
        static string Hex(byte[] b) { var s = new StringBuilder(b.Length * 2); foreach (byte x in b) s.Append(x.ToString("x2")); return s.ToString(); }
        public static bool IsSha(string s) { if (s == null || s.Length != 64) return false; foreach (char c in s) if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) return false; return true; }
        public static string At(string root, string rel) { return Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)); }
    }

    // manifest.sha256: "# StolenPlayer version=.. protocol=.. bepinex=.. game=.. files=.." + "<sha256>  <path>" lines (tools/package.ps1)
    public sealed class UpdateManifest
    {
        public readonly Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, string> _head = new Dictionary<string, string>();
        public string Head(string key) { string v; return _head.TryGetValue(key, out v) ? v : ""; }

        public static UpdateManifest Parse(string text, out string why)
        {
            why = null; var m = new UpdateManifest(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); bool first = true;
            foreach (var raw in (text ?? "").Split('\n'))
            {
                var l = raw.TrimEnd('\r');
                if (first) { first = false; if (!l.StartsWith("# StolenPlayer ", StringComparison.Ordinal)) { why = "no StolenPlayer manifest"; return null; } foreach (var p in l.Substring(15).Split(' ')) { int i = p.IndexOf('='); if (i > 0) m._head[p.Substring(0, i)] = p.Substring(i + 1); } continue; }
                if (l.Length == 0 || l[0] == '#') continue;
                if (l.Length < 67 || l[64] != ' ' || l[65] != ' ' || !UpdateFiles.IsSha(l.Substring(0, 64))) { why = "malformed manifest line"; return null; }
                string rel = l.Substring(66);
                if (!UpdateFiles.Replaceable(rel) && !UpdateFiles.Fixed(rel) || rel == UpdateFiles.Manifest) { why = "path not allowed: " + rel; return null; }
                if (!seen.Add(rel)) { why = "duplicate path: " + rel; return null; }
                m.Files[rel] = l.Substring(0, 64);
            }
            if (m.Files.Count == 0 || m.Head("files") != m.Files.Count.ToString()) { why = "manifest file count"; return null; }
            return m;
        }
    }

    public sealed class UpdateInstall
    {
        public enum Outcome { Nothing, Installed, Deferred, Refused, RolledBack }

        readonly string _game, _work; readonly Action<string> _log;
        public Action<string> StepHook;   // tests: fault injection between two file operations
        public UpdateInstall(string gameDir, Action<string> log) { _game = gameDir; _work = UpdateFiles.At(gameDir, UpdateFiles.WorkDir); _log = log ?? delegate { }; }

        string W(string name) { return UpdateFiles.At(_work, name); }
        public string Approved { get { return W("approved.txt"); } }
        public string Journal { get { return W("journal.txt"); } }
        public string Installed { get { return W("installed.txt"); } }
        public string Result { get { return W("result.txt"); } }
        public string Staged { get { return W("staged"); } }
        public string Backup { get { return W("backup"); } }
        void Step(string what) { if (StepHook != null) StepHook(what); }

        static void Write(string path, string text)
        {
            using (var f = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)) { var b = new UTF8Encoding(false).GetBytes(text); f.Write(b, 0, b.Length); f.Flush(true); }
        }
        public static Dictionary<string, string> ReadKeys(string path)
        {
            var d = new Dictionary<string, string>();
            foreach (var l in File.ReadAllLines(path)) { int i = l.IndexOf('='); if (i > 0) d[l.Substring(0, i)] = l.Substring(i + 1); }
            return d;
        }
        static string K(Dictionary<string, string> d, string k) { string v; return d.TryGetValue(k, out v) ? v : ""; }
        static void DeleteTree(string dir) { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

        public static string GameStamp(string gameDir) { var f = new FileInfo(UpdateFiles.At(gameDir, UpdateFiles.GameAssembly)); return f.Exists ? f.Length + ":" + f.LastWriteTimeUtc.Ticks : "-"; }

        // Plugin side, after the player's approval and after every staged file was verified.
        public void Approve(string version, string from)
        {
            Write(Approved, "version=" + version + "\nfrom=" + from + "\nmanifest=" + UpdateFiles.ShaFile(UpdateFiles.At(Staged, UpdateFiles.Manifest)) + "\ngame=" + GameStamp(_game) + "\n");
        }
        // The player changed their mind (or a new download starts). Never while an installation is running or unconfirmed.
        public void Discard() { if (File.Exists(Approved)) File.Delete(Approved); DeleteTree(Staged); }
        // The new plugin is running: the installation is final. The backup of the last version stays for a manual restore.
        public string Confirm()
        {
            if (!File.Exists(Installed)) return null;
            string v = K(ReadKeys(Installed), "version"); File.Delete(Installed); return v;
        }

        // Free for writing right now = no other game process has the file loaded.
        static bool Free(string path)
        {
            if (!File.Exists(path)) return true;
            try { using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return true; } catch (IOException) { return false; }
        }
        static bool LinkedDir(string game)
        {
            foreach (var d in new[] { "BepInEx", "BepInEx/plugins", "BepInEx/plugins/TS2MP" }) { var i = new DirectoryInfo(UpdateFiles.At(game, d)); if (i.Exists && (i.Attributes & FileAttributes.ReparsePoint) != 0) return true; }
            return false;
        }
        public static string Unsupported(string game) { return LinkedDir(game) ? "the mod folder is a link managed by another program" : null; }

        Outcome Done(Outcome o, string version, string why)
        {
            try { Write(Result, "outcome=" + o + "\nversion=" + version + "\nwhy=" + why.Replace('\n', ' ') + "\n"); } catch (Exception ex) { _log("result not written: " + ex.Message); }
            _log(o + " " + version + ": " + why); return o;
        }

        // Start of the game, before plugins load. Never throws.
        public Outcome Run()
        {
            string version = "?";
            try
            {
                if (File.Exists(Journal)) return Restore(Journal, "an interrupted installation was undone");
                if (File.Exists(Installed)) return Restore(Installed, "the new version did not start; the previous version was restored");
                if (!File.Exists(Approved)) return Outcome.Nothing;
                var a = ReadKeys(Approved); version = K(a, "version");
                string why; var m = VerifyStaged(a, out why);
                if (m == null) { Discard(); return Done(Outcome.Refused, version, why); }
                return Install(m, version);
            }
            catch (Exception ex)
            {
                if (File.Exists(Journal)) { try { return Restore(Journal, "installation failed (" + ex.Message + "); the previous version was restored"); } catch (Exception e2) { return Done(Outcome.Deferred, version, "restore will be repeated at the next start: " + e2.Message); } }
                return Done(Outcome.Deferred, version, ex.GetType().Name + ": " + ex.Message);
            }
        }

        UpdateManifest VerifyStaged(Dictionary<string, string> a, out string why)
        {
            string mf = UpdateFiles.At(Staged, UpdateFiles.Manifest);
            why = Unsupported(_game); if (why != null) return null;
            if (!File.Exists(mf) || UpdateFiles.ShaFile(mf) != K(a, "manifest")) { why = "staged files do not match the approval"; return null; }
            if (GameStamp(_game) != K(a, "game")) { why = "the game itself was updated since the approval"; return null; }
            var m = UpdateManifest.Parse(File.ReadAllText(mf), out why); if (m == null) return null;
            if (m.Head("version") != K(a, "version")) { why = "staged version differs"; return null; }
            foreach (var kv in m.Files)
                if (UpdateFiles.Replaceable(kv.Key)) { string p = UpdateFiles.At(Staged, kv.Key); if (!File.Exists(p) || UpdateFiles.ShaFile(p) != kv.Value) { why = "staged file damaged: " + kv.Key; return null; } }
            return m;
        }

        Outcome Install(UpdateManifest m, string version)
        {
            string why; UpdateManifest old = null; string oldFile = UpdateFiles.At(_game, UpdateFiles.Manifest);
            if (File.Exists(oldFile)) old = UpdateManifest.Parse(File.ReadAllText(oldFile), out why);
            var put = new List<string>(); foreach (var k in m.Files.Keys) if (UpdateFiles.Replaceable(k)) put.Add(k);
            put.Sort(StringComparer.Ordinal); put.Add(UpdateFiles.Manifest);
            var drop = new List<string>();   // files of the previous release that the new one no longer has, only when unmodified
            if (old != null) foreach (var kv in old.Files) if (UpdateFiles.Replaceable(kv.Key) && !m.Files.ContainsKey(kv.Key)) { string p = UpdateFiles.At(_game, kv.Key); if (File.Exists(p) && UpdateFiles.ShaFile(p) == kv.Value) drop.Add(kv.Key); }
            foreach (var rel in put) if (!Free(UpdateFiles.At(_game, rel))) return Done(Outcome.Deferred, version, "another game instance is using " + rel);

            DeleteTree(Backup); var j = new StringBuilder("version=" + version + "\n");
            foreach (var rel in new List<string>(put).Concat2(drop))
            {
                string p = UpdateFiles.At(_game, rel);
                if (!File.Exists(p)) { j.Append("N=").Append(rel).Append('\n'); continue; }
                string b = UpdateFiles.At(Backup, rel); Directory.CreateDirectory(Path.GetDirectoryName(b)); File.Copy(p, b, true);
                string h = UpdateFiles.ShaFile(b); if (h != UpdateFiles.ShaFile(p)) throw new IOException("backup of " + rel);
                j.Append("R=").Append(h).Append(' ').Append(rel).Append('\n');
            }
            Step("backup"); Write(Journal, j.ToString());
            foreach (var rel in put)
            {
                Step(rel); string p = UpdateFiles.At(_game, rel), t = p + ".new"; Directory.CreateDirectory(Path.GetDirectoryName(p));
                File.Copy(UpdateFiles.At(Staged, rel), t, true);
                if (File.Exists(p)) File.Delete(p); File.Move(t, p);
            }
            foreach (var rel in drop) { Step(rel); File.Delete(UpdateFiles.At(_game, rel)); }
            foreach (var kv in m.Files) if (UpdateFiles.Replaceable(kv.Key) && UpdateFiles.ShaFile(UpdateFiles.At(_game, kv.Key)) != kv.Value) throw new IOException("verification of " + kv.Key);
            Step("commit"); if (File.Exists(Installed)) File.Delete(Installed);
            File.Delete(Approved); File.Move(Journal, Installed);
            try { DeleteTree(Staged); } catch (Exception ex) { _log("staging folder not removed: " + ex.Message); }
            return Done(Outcome.Installed, version, put.Count + " files installed, " + drop.Count + " removed");
        }

        // Idempotent: may be interrupted and repeated any number of times.
        Outcome Restore(string journal, string why)
        {
            string version = K(ReadKeys(journal), "version"); var put = new List<KeyValuePair<string, string>>(); var gone = new List<string>();
            foreach (var l in File.ReadAllLines(journal))
            {
                if (l.StartsWith("R=", StringComparison.Ordinal) && l.Length > 67 && UpdateFiles.Replaceable(l.Substring(67))) put.Add(new KeyValuePair<string, string>(l.Substring(67), l.Substring(2, 64)));
                else if (l.StartsWith("N=", StringComparison.Ordinal) && UpdateFiles.Replaceable(l.Substring(2))) gone.Add(l.Substring(2));
            }
            foreach (var kv in put) if (!Free(UpdateFiles.At(_game, kv.Key))) return Done(Outcome.Deferred, version, "another game instance is using " + kv.Key);
            foreach (var kv in put) { string b = UpdateFiles.At(Backup, kv.Key); if (!File.Exists(b) || UpdateFiles.ShaFile(b) != kv.Value) throw new IOException("backup of " + kv.Key + " is missing or damaged"); }
            foreach (var kv in put)
            {
                string p = UpdateFiles.At(_game, kv.Key), t = p + ".new"; if (File.Exists(t)) File.Delete(t);
                if (File.Exists(p) && UpdateFiles.ShaFile(p) == kv.Value) continue;
                Step("restore " + kv.Key); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.Copy(UpdateFiles.At(Backup, kv.Key), t, true); if (File.Exists(p)) File.Delete(p); File.Move(t, p);
            }
            foreach (var rel in gone) { string p = UpdateFiles.At(_game, rel); if (File.Exists(p + ".new")) File.Delete(p + ".new"); if (File.Exists(p)) File.Delete(p); }
            if (File.Exists(Approved)) File.Delete(Approved);   // never retried by itself: the player decides again
            File.Delete(journal); try { DeleteTree(Staged); } catch (Exception ex) { _log("staging folder not removed: " + ex.Message); }
            return Done(Outcome.RolledBack, version, why);
        }
    }

    static class UpdateListExtensions { internal static List<string> Concat2(this List<string> a, List<string> b) { a.AddRange(b); return a; } }
}
