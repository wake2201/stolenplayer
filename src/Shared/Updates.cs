// 0.1.4: update check - pure logic (offline-tested): semantic versions, the public GitHub release list, which release is offered,
// request pacing, and the verification of a downloaded release package. HTTP and menu: src/Plugin/UpdateService.cs / MultiplayerMenu.Update.cs.
// Trust: HTTPS to api.github.com / github.com, and the SHA-256 GitHub publishes for the asset. That proves an intact, unmodified copy of
// the file in the project's release; there is no separate code signature (a compromised GitHub account is out of scope and documented).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TS2MP.Shared
{
    // Semantic version 2.0 order; "alpha6" (one published tag) reads as "alpha.6". Only alpha / beta / rc are public pre-releases.
    public struct SemVer : IComparable<SemVer>
    {
        public int Major, Minor, Patch; public string Pre;
        static readonly Regex _rx = new Regex(@"^[vV]?(\d{1,5})\.(\d{1,5})\.(\d{1,5})(?:-([0-9A-Za-z.\-]{1,40}))?(?:\+[0-9A-Za-z.\-]+)?$", RegexOptions.CultureInvariant);
        public bool IsPre { get { return !string.IsNullOrEmpty(Pre); } }
        public bool IsPublic { get { return !IsPre || Regex.IsMatch(Pre, @"^(alpha|beta|rc)(\.\d+)*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); } }
        public static bool TryParse(string s, out SemVer v)
        {
            v = default(SemVer); var m = _rx.Match((s ?? "").Trim()); if (!m.Success) return false;
            v.Major = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); v.Minor = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture); v.Patch = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            v.Pre = Regex.Replace(m.Groups[4].Value, @"^([A-Za-z]+)(\d+)$", "$1.$2"); return true;
        }
        public int CompareTo(SemVer o)
        {
            int c = Major.CompareTo(o.Major); if (c == 0) c = Minor.CompareTo(o.Minor); if (c == 0) c = Patch.CompareTo(o.Patch); if (c != 0) return c;
            if (!IsPre || !o.IsPre) return (IsPre ? 0 : 1) - (o.IsPre ? 0 : 1);
            var a = Pre.Split('.'); var b = o.Pre.Split('.');
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                int x, y; bool nx = int.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out x), ny = int.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out y);
                c = nx && ny ? x.CompareTo(y) : nx ? -1 : ny ? 1 : string.CompareOrdinal(a[i], b[i]); if (c != 0) return c;
            }
            return a.Length.CompareTo(b.Length);
        }
        public override string ToString() { return Major + "." + Minor + "." + Patch + (IsPre ? "-" + Pre : ""); }
    }

    // Minimal JSON reader (objects, arrays, strings, numbers, literals); bounded depth, throws FormatException on malformed text.
    public sealed class MiniJson
    {
        readonly string _s; int _p; MiniJson(string s) { _s = s; }
        public static object Parse(string s) { var j = new MiniJson(s ?? ""); var v = j.Value(0); j.Ws(); if (j._p != j._s.Length) throw new FormatException("trailing text"); return v; }
        void Ws() { while (_p < _s.Length && (_s[_p] == ' ' || _s[_p] == '\n' || _s[_p] == '\r' || _s[_p] == '\t')) _p++; }
        char Peek() { Ws(); if (_p >= _s.Length) throw new FormatException("end of text"); return _s[_p]; }
        void Eat(char c) { if (Peek() != c) throw new FormatException("expected " + c + " at " + _p); _p++; }
        object Value(int depth)
        {
            if (depth > 24) throw new FormatException("too deep"); char c = Peek();
            if (c == '{')
            {
                var d = new Dictionary<string, object>(); _p++; if (Peek() == '}') { _p++; return d; }
                while (true) { Peek(); string k = Str(); Eat(':'); d[k] = Value(depth + 1); if (Peek() == ',') { _p++; continue; } Eat('}'); return d; }
            }
            if (c == '[')
            {
                var l = new List<object>(); _p++; if (Peek() == ']') { _p++; return l; }
                while (true) { l.Add(Value(depth + 1)); if (Peek() == ',') { _p++; continue; } Eat(']'); return l; }
            }
            if (c == '"') return Str();
            int b = _p; while (_p < _s.Length && ",]} \r\n\t".IndexOf(_s[_p]) < 0) _p++;
            string t = _s.Substring(b, _p - b); if (t == "true") return true; if (t == "false") return false; if (t == "null") return null;
            double n; if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return n; throw new FormatException("bad value at " + b);
        }
        string Str()
        {
            if (_s[_p] != '"') throw new FormatException("expected string at " + _p); _p++; var sb = new StringBuilder();
            while (true)
            {
                if (_p >= _s.Length) throw new FormatException("open string"); char c = _s[_p++]; if (c == '"') return sb.ToString(); if (c != '\\') { sb.Append(c); continue; }
                if (_p >= _s.Length) throw new FormatException("open escape"); c = _s[_p++];
                if (c == 'u') { int u; if (_p + 4 > _s.Length || !int.TryParse(_s.Substring(_p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out u)) throw new FormatException("bad escape"); sb.Append((char)u); _p += 4; }
                else sb.Append(c == 'n' ? '\n' : c == 'r' ? '\r' : c == 't' ? '\t' : c == 'b' ? '\b' : c == 'f' ? '\f' : c);
            }
        }
    }

    public sealed class ReleaseInfo
    {
        public string Tag, PageUrl, ZipName, ZipUrl, ZipSha; public SemVer Version; public bool Pre; public int Protocol; public long ZipSize;   // Protocol 0 = not stated in the notes
        public bool Verifiable { get { return UpdateFiles.IsSha(ZipSha) && ZipSize > 0 && ZipSize <= UpdateRules.MaxDownload; } }
    }

    public static class UpdateRules
    {
        public const string Project = "https://github.com/wakeyet/stolenplayer", ReleasesPage = Project + "/releases", Nexus = "https://www.nexusmods.com/thiefsimulator2/mods/10";
        // The list is asked for by the fixed repository number: it stays valid when the account or the project is renamed. Downloads are accepted from Project only.
        public const string Api = "https://api.github.com/repositories/1453557089/releases?per_page=20", AssetPrefix = Project + "/releases/download/";
        public const string UserAgent = "StolenPlayer-UpdateCheck";   // the program name only: no version, player, PC or account data is sent
        public const long MaxDownload = 64L << 20; public const int MaxList = 4 << 20, MaxTries = 3, RequestTimeout = 15;
        public static double RetryDelay(int failures) { return failures <= 1 ? 20 : 90; }

        // Published, complete releases only: no draft, no internal label (QA, DEVQA, test ...), and the player package is attached.
        public static List<ReleaseInfo> Parse(string json)
        {
            var res = new List<ReleaseInfo>(); var list = MiniJson.Parse(json) as List<object>; if (list == null) throw new FormatException("not a release list");
            foreach (var o in list)
            {
                var d = o as Dictionary<string, object>; SemVer v; if (d == null || Is(d, "draft") || !SemVer.TryParse(Text(d, "tag_name"), out v) || !v.IsPublic) continue;
                if (Regex.IsMatch(Text(d, "name"), @"(^|[^A-Za-z])(DEV)?QA([^A-Za-z]|$)|\binternal\b", RegexOptions.IgnoreCase)) continue;
                var r = new ReleaseInfo { Tag = Text(d, "tag_name"), Version = v, Pre = v.IsPre || Is(d, "prerelease") }; r.PageUrl = ReleasesPage + "/tag/" + Uri.EscapeDataString(r.Tag);
                object raw; var assets = d.TryGetValue("assets", out raw) ? raw as List<object> : null; if (assets == null) continue;
                foreach (var x in assets)
                {
                    var a = x as Dictionary<string, object>; if (a == null || Text(a, "state") != "uploaded") continue; string n = Text(a, "name");
                    if (n != "StolenPlayer-v" + v + ".zip" && n != "StolenPlayer-" + r.Tag + ".zip") continue;
                    if (Text(a, "browser_download_url") != AssetPrefix + r.Tag + "/" + n) continue;
                    object size; r.ZipName = n; r.ZipUrl = AssetPrefix + r.Tag + "/" + n; r.ZipSize = a.TryGetValue("size", out size) && size is double ? (long)(double)size : 0;
                    string g = Text(a, "digest"); r.ZipSha = g.StartsWith("sha256:", StringComparison.Ordinal) ? g.Substring(7).ToLowerInvariant() : null;
                }
                if (r.ZipUrl == null) continue;
                var m = Regex.Match(Text(d, "body"), @"\bprotocol\b[\s:*`(]*(?:version[\s:*`]*)?(\d{2,4})\b", RegexOptions.IgnoreCase); if (m.Success) r.Protocol = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                res.Add(r);
            }
            return res;
        }
        static string Text(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v as string ?? "" : ""; }
        static bool Is(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v is bool && (bool)v; }

        // Newest release above the installed one. Pre-releases only for players who run one (or asked for them in the config).
        public static ReleaseInfo Select(List<ReleaseInfo> all, SemVer installed, bool wantPre)
        {
            ReleaseInfo best = null;
            foreach (var r in all) if ((!r.Pre || wantPre || installed.IsPre) && r.Version.CompareTo(installed) > 0 && (best == null || r.Version.CompareTo(best.Version) > 0)) best = r;
            return best;
        }

        public static string Compatibility(ReleaseInfo r, int protocol)
        {
            return r.Protocol == 0 ? "Both players need the same version." : r.Protocol != protocol ? "New network protocol (" + protocol + " to " + r.Protocol + "): both players must update to play together."
                : "Same network protocol (" + protocol + "). Both players should still use the same version.";
        }

        // Where a finished download may have come from (GitHub answers a release download with a redirect to its file host).
        public static bool TrustedHost(string url)
        {
            Uri u; if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme != "https" || !u.IsDefaultPort || u.UserInfo.Length != 0) return false;
            return u.Host == "github.com" || u.Host == "api.github.com" || u.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);
        }
    }

    // A downloaded release package: strict ZIP reading (own reader: no path of the archive ever reaches the file system unchecked).
    public sealed class UpdatePackage
    {
        public const int MaxEntries = 300, MaxUnpacked = 128 << 20;
        public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>(StringComparer.Ordinal); readonly Dictionary<string, DateTime> _time = new Dictionary<string, DateTime>();
        public UpdateManifest Manifest;

        static int U16(byte[] b, int p) { return b[p] | b[p + 1] << 8; }
        static long U32(byte[] b, int p) { return (uint)(b[p] | b[p + 1] << 8 | b[p + 2] << 16 | b[p + 3] << 24); }

        // Everything about the package: size, hash, archive structure, paths, manifest, version. null + why = refused.
        public static UpdatePackage Open(byte[] zip, ReleaseInfo r, out string why)
        {
            why = null;
            if (zip == null || zip.LongLength != r.ZipSize) { why = "download incomplete (" + (zip == null ? 0 : zip.LongLength) + " of " + r.ZipSize + " bytes)"; return null; }
            if (UpdateFiles.Sha(zip) != r.ZipSha) { why = "checksum does not match the GitHub release"; return null; }
            try { return Read(zip, r, out why); }
            catch (Exception ex) { why = "damaged archive (" + ex.Message + ")"; return null; }
        }

        static UpdatePackage Read(byte[] z, ReleaseInfo r, out string why)
        {
            var p = new UpdatePackage(); int end = -1; why = null;
            for (int i = z.Length - 22; i >= Math.Max(0, z.Length - 22 - 65535); i--) if (U32(z, i) == 0x06054b50) { end = i; break; }
            if (end < 0) { why = "no ZIP archive"; return null; }
            int count = U16(z, end + 10); long at = U32(z, end + 16), total = 0; if (count == 0 || count > MaxEntries) { why = "entry count " + count; return null; }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int n = 0; n < count; n++)
            {
                int c = checked((int)at); if (U32(z, c) != 0x02014b50) { why = "archive directory"; return null; }
                int flags = U16(z, c + 8), method = U16(z, c + 10), time = U16(z, c + 12), date = U16(z, c + 14), nameLen = U16(z, c + 28); long packed = U32(z, c + 20), size = U32(z, c + 24), local = U32(z, c + 42), attr = U32(z, c + 38);
                string rel = Encoding.UTF8.GetString(z, c + 46, nameLen); at += 46 + nameLen + U16(z, c + 30) + U16(z, c + 32);
                if ((flags & 1) != 0 || method != 0 && method != 8) { why = "unsupported entry " + rel; return null; }
                if (!UpdateFiles.Replaceable(rel) && !UpdateFiles.Fixed(rel) || (attr >> 16 & 0xF000) == 0xA000) { why = "path not allowed: " + rel; return null; }
                if (!seen.Add(rel)) { why = "duplicate path: " + rel; return null; }
                total += size; if (total > MaxUnpacked) { why = "archive too large"; return null; }
                int h = checked((int)local); if (U32(z, h) != 0x04034b50) { why = "entry header"; return null; }
                int body = h + 30 + U16(z, h + 26) + U16(z, h + 28); if (body + packed > z.Length) { why = "entry outside the archive"; return null; }
                byte[] data; if (method == 0) { if (packed != size) { why = "entry size"; return null; } data = new byte[size]; Buffer.BlockCopy(z, body, data, 0, (int)size); } else data = Inflate.Run(z, body, (int)packed, (int)size);
                p.Files[rel] = data; DateTime t; try { t = new DateTime(1980 + (date >> 9), date >> 5 & 15, date & 31, time >> 11, time >> 5 & 63, (time & 31) * 2, DateTimeKind.Local); } catch (ArgumentException) { why = "entry time"; return null; }
                p._time[rel] = t;
            }
            byte[] mf; if (!p.Files.TryGetValue(UpdateFiles.Manifest, out mf)) { why = "no manifest"; return null; }
            p.Manifest = UpdateManifest.Parse(Encoding.UTF8.GetString(mf), out why); if (p.Manifest == null) return null;
            foreach (var kv in p.Files) { string s; if (kv.Key != UpdateFiles.Manifest && (!p.Manifest.Files.TryGetValue(kv.Key, out s) || s != UpdateFiles.Sha(kv.Value))) { why = "file does not match the manifest: " + kv.Key; return null; } }
            if (p.Files.Count != p.Manifest.Files.Count + 1) { why = "files missing"; return null; }
            foreach (var need in new[] { UpdateFiles.Plugin, UpdateFiles.ModDir + "LiteNetLib.dll", UpdateFiles.Updater }) if (!p.Files.ContainsKey(need)) { why = "no " + need; return null; }
            SemVer v; if (!SemVer.TryParse(p.Manifest.Head("version"), out v) || v.CompareTo(r.Version) != 0) { why = "package version " + p.Manifest.Head("version") + " is not " + r.Version; return null; }
            int proto; if (!int.TryParse(p.Manifest.Head("protocol"), out proto) || r.Protocol != 0 && proto != r.Protocol) { why = "package protocol " + p.Manifest.Head("protocol"); return null; }
            return p;
        }

        // May this package be installed automatically over the installed release? null = yes, else the reason (manual download stays).
        public string Plan(UpdateManifest installed, string gameVersion)
        {
            string g = Manifest.Head("game"); if (g.Length == 0) return "the release does not name its game version";
            if (g != gameVersion) return "the release is made for game version " + g + ", installed is " + gameVersion;
            foreach (var kv in Manifest.Files) { string h; if (UpdateFiles.Fixed(kv.Key) && (!installed.Files.TryGetValue(kv.Key, out h) || h != kv.Value)) return "the release also changes " + kv.Key; }
            foreach (var kv in installed.Files) if (UpdateFiles.Fixed(kv.Key) && !Manifest.Files.ContainsKey(kv.Key)) return "the release removes " + kv.Key;
            return null;
        }

        // Only the replaceable files, with their archive time (BepInEx caches plugin metadata by file time).
        public void Stage(string dir)
        {
            foreach (var kv in Files)
            {
                if (!UpdateFiles.Replaceable(kv.Key)) continue;
                string f = UpdateFiles.At(dir, kv.Key); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllBytes(f, kv.Value); File.SetLastWriteTime(f, _time[kv.Key]);
                if (UpdateFiles.ShaFile(f) != UpdateFiles.Sha(kv.Value)) throw new IOException("staging " + kv.Key);
            }
        }
    }

    // RFC 1951, known output size (independent of the native zlib helper of the game's Mono runtime).
    public static class Inflate
    {
        static readonly int[] LenBase = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 }, LenExtra = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
        static readonly int[] DistBase = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577 }, DistExtra = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
        static readonly int[] Order = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };
        sealed class Huff
        {
            readonly int[] _count = new int[16], _sym;
            public Huff(byte[] len, int from, int n) { _sym = new int[n]; for (int i = 0; i < n; i++) _count[len[from + i]]++; _count[0] = 0; var o = new int[16]; for (int i = 1; i < 16; i++) o[i] = o[i - 1] + _count[i - 1]; for (int i = 0; i < n; i++) if (len[from + i] != 0) _sym[o[len[from + i]]++] = i; }
            public int Read(Bits b) { int code = 0, first = 0, index = 0; for (int l = 1; l < 16; l++) { code |= b.Get(1); int c = _count[l]; if (code - c < first) return _sym[index + code - first]; index += c; first = first + c << 1; code <<= 1; } throw new FormatException("bad code"); }
        }
        sealed class Bits
        {
            readonly byte[] _b; int _p; readonly int _end; int _buf, _n; public Bits(byte[] b, int p, int len) { _b = b; _p = p; _end = p + len; }
            public int Get(int n) { while (_n < n) { if (_p >= _end) throw new FormatException("data ends early"); _buf |= _b[_p++] << _n; _n += 8; } int v = _buf & (1 << n) - 1; _buf >>= n; _n -= n; return v; }
            public void Stored(byte[] o, ref int at) { _buf = _n = 0; if (_p + 4 > _end) throw new FormatException("stored"); int len = _b[_p] | _b[_p + 1] << 8, inv = _b[_p + 2] | _b[_p + 3] << 8; _p += 4; if ((len ^ 0xFFFF) != inv || _p + len > _end || at + len > o.Length) throw new FormatException("stored"); Buffer.BlockCopy(_b, _p, o, at, len); _p += len; at += len; }
        }
        public static byte[] Run(byte[] src, int offset, int length, int size)
        {
            var o = new byte[size]; int at = 0; var b = new Bits(src, offset, length); bool last;
            do
            {
                last = b.Get(1) == 1; int type = b.Get(2); if (type == 0) { b.Stored(o, ref at); continue; } if (type == 3) throw new FormatException("block type");
                var len = new byte[320]; int nl = 288, nd = 30;
                if (type == 1) { for (int i = 0; i < 288; i++) len[i] = (byte)(i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8); for (int i = 0; i < 30; i++) len[288 + i] = 5; }
                else
                {
                    nl = b.Get(5) + 257; nd = b.Get(5) + 1; int nc = b.Get(4) + 4; if (nl > 286 || nd > 30) throw new FormatException("table size"); var cl = new byte[19]; for (int i = 0; i < nc; i++) cl[Order[i]] = (byte)b.Get(3); var ch = new Huff(cl, 0, 19);
                    for (int i = 0; i < nl + nd;) { int s = ch.Read(b); if (s < 16) { len[i++] = (byte)s; continue; } byte v = 0; int rep; if (s == 16) { if (i == 0) throw new FormatException("repeat"); v = len[i - 1]; rep = 3 + b.Get(2); } else rep = s == 17 ? 3 + b.Get(3) : 11 + b.Get(7); if (i + rep > nl + nd) throw new FormatException("repeat"); while (rep-- > 0) len[i++] = v; }
                }
                var lit = new Huff(len, 0, nl); var dist = new Huff(len, nl, nd);
                while (true)
                {
                    int s = lit.Read(b); if (s == 256) break; if (s < 256) { if (at >= size) throw new FormatException("too long"); o[at++] = (byte)s; continue; }
                    s -= 257; if (s >= 29) throw new FormatException("length"); int l = LenBase[s] + b.Get(LenExtra[s]), d = dist.Read(b); if (d >= 30) throw new FormatException("distance"); int back = DistBase[d] + b.Get(DistExtra[d]);
                    if (back > at || at + l > size) throw new FormatException("distance"); for (int i = 0; i < l; i++, at++) o[at] = o[at - back];
                }
            } while (!last);
            if (at != size) throw new FormatException("size"); return o;
        }
    }
}
