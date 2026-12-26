// What's New screen - pure logic (offline-tested): the changelog section of one version, and the version whose notes the player has closed.
// The notes are CHANGELOG.md itself, embedded into TS2MP.Plugin.dll at build time (tools/build.ps1): they always belong to the running
// build and need no request. Drawing: src/Plugin/MultiplayerMenu.WhatsNew.cs. Newer releases on GitHub are UpdateRules / UpdateService.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TS2MP.Shared
{
    public enum NoteKind : byte { Lead, Heading, Bullet, Text }

    public struct Note
    {
        public NoteKind Kind; public string Text;   // Unity rich text: only <b> tags, everything else is literal
        public Note(NoteKind kind, string text) { Kind = kind; Text = text; }
    }

    public static class ReleaseNotes
    {
        public const string Resource = "TS2MP.CHANGELOG.md";
        static readonly Regex _version = new Regex(@"^##\s+\[?[vV]?(\d+\.\d+\.\d+[0-9A-Za-z.\-]*)", RegexOptions.CultureInvariant);

        // The section "## v<version>" up to the next version. Empty list = no notes for this version (never null, never an exception).
        public static List<Note> For(string changelog, string version)
        {
            var res = new List<Note>(); SemVer want, have;
            if (string.IsNullOrEmpty(changelog) || !SemVer.TryParse(version, out want)) return res;
            bool inside = false; var sb = new StringBuilder(); bool bullet = false;
            foreach (var raw in changelog.Split('\n'))
            {
                string l = raw.TrimEnd(), t = l.TrimStart(); var m = _version.Match(l);
                if (m.Success || l.StartsWith("## ", StringComparison.Ordinal) || l.StartsWith("# ", StringComparison.Ordinal))
                {
                    if (inside) break;
                    inside = m.Success && SemVer.TryParse(m.Groups[1].Value, out have) && have.CompareTo(want) == 0; continue;
                }
                if (!inside) continue;
                bool item = t.StartsWith("- ", StringComparison.Ordinal) || t.StartsWith("* ", StringComparison.Ordinal), head = t.StartsWith("###", StringComparison.Ordinal);
                if (t.Length == 0 || item || head) { Flush(res, sb, bullet); bullet = false; }
                if (t.Length == 0) continue;
                if (head) { res.Add(new Note(NoteKind.Heading, Rich(t.TrimStart('#').Trim()))); continue; }
                if (item) { bullet = true; t = t.Substring(2).TrimStart(); }
                if (sb.Length > 0) sb.Append(' '); sb.Append(t);   // a wrapped line continues its paragraph or bullet
            }
            Flush(res, sb, bullet); return res;
        }

        static void Flush(List<Note> res, StringBuilder sb, bool bullet)
        {
            if (sb.Length == 0) return;
            res.Add(new Note(bullet ? NoteKind.Bullet : res.Count == 0 ? NoteKind.Lead : NoteKind.Text, Rich(sb.ToString()))); sb.Length = 0;
        }

        // Inline Markdown of the changelog -> Unity rich text. A literal '<' becomes a look-alike, so it can never open a tag.
        public static string Rich(string md)
        {
            string s = (md ?? "").Replace('<', '\u2039');
            s = Regex.Replace(s, @"!?\[([^\]]*)\]\([^)]*\)", "$1");
            s = Regex.Replace(s, @"\*\*(.+?)\*\*", "<b>$1</b>");
            return s.Replace("`", "");
        }
    }

    // <data>\whats-new.txt, "seen=<version>". Its own file: the update check keeps its answer in update-check.txt and never reads this one.
    public sealed class WhatsNewRecord
    {
        public const string FileName = "whats-new.txt";
        readonly string _dir, _installed;
        public string Seen { get; private set; }    // "" = never closed on this PC (fresh installation)
        public string Error { get; private set; }   // last read / write problem, for the log

        public WhatsNewRecord(string dir, string installed)
        {
            _dir = dir; _installed = installed; Seen = "";
            try
            {
                string v, f = Path.Combine(dir, FileName); SemVer p;
                if (File.Exists(f) && UpdateInstall.ReadKeys(f).TryGetValue("seen", out v) && SemVer.TryParse(v, out p)) Seen = v.Trim();
            }
            catch (Exception ex) { Error = "not read: " + ex.Message; }
        }

        public bool Due { get { return Seen != _installed; } }

        // The older version this PC showed last; null after a fresh installation, a downgrade or a repeated start.
        public string UpdatedFrom
        {
            get { SemVer a, b; return SemVer.TryParse(Seen, out a) && SemVer.TryParse(_installed, out b) && a.CompareTo(b) < 0 ? Seen : null; }
        }

        // Closed by the player. A failed write only means that the next game launch shows the screen again.
        public bool Acknowledge()
        {
            if (!Due) return true;
            Seen = _installed; Error = null;
            try { Directory.CreateDirectory(_dir); File.WriteAllText(Path.Combine(_dir, FileName), "seen=" + _installed + "\n"); return true; }
            catch (Exception ex) { Error = "not written: " + ex.Message; return false; }
        }
    }

    public static class WhatsNewRules
    {
        public const float SettleSeconds = 1.5f;   // after the scene load
        // menuPage = the original main page is on screen (company logos over, no options / profile page open).
        public static bool AutoOpen(bool due, GameContext ctx, bool menuPage, bool windowOpen, bool sessionActive, double sinceSceneLoad)
        {
            return due && MenuRules.MenuOpens(ctx) && menuPage && !windowOpen && !sessionActive && sinceSceneLoad > SettleSeconds;
        }
    }
}
