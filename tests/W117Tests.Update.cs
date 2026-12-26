// 0.1.4 update check, package verification, installation and rollback. Works in a temporary folder with a synthetic game; the last package
// case opens the real test package of this build when tools\package.ps1 has written one.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using TS2MP.Shared;

static partial class W117Tests
{
    static partial void RegisterUpdate()
    {
        _tmp = Path.Combine(Path.GetTempPath(), "ts2mp-w117-" + Guid.NewGuid().ToString("N"));
        try
        {
            Run("U1.01 semantic version order, published tag spelling alpha6 = alpha.6, malformed versions refused", Versions);
            Run("U1.02 release list: drafts, QA / internal builds, incomplete or foreign packages are never offered", Feed);
            Run("U1.03 selection: newest newer version; pre-releases only for pre-release players or on request; never a downgrade", Selection);
            Run("U1.04 protocol compatibility text, trusted download hosts, fixed project links, no credentials or player data in requests", Texts);
            Run("U1.05 malformed / truncated / hostile answers throw, never offer", BadJson);
            Run("U1.06 project address: only wakeyet/stolenplayer is accepted; the old account, similar names and foreign addresses are refused; the list uses the repository number", ProjectAddress);
            Run("U2.01 path rules: only the mod folder and two text files are replaceable; traversal, drives, streams, device names refused", PathRules);
            Run("U2.02 package: interrupted download, wrong checksum, damaged data, foreign paths, duplicates, missing files refused", PackageRules);
            Run("U2.03 package: other game version, changed loader / updater -> manual download", ManualCases);
            Run("U2.04 inflate equals the .NET compressor on 60 inputs; truncated data throws", InflateCases);
            Run("U3.01 installation replaces only the mod files: config, saves, other mods, loader and modified extra files stay byte-identical", InstallKeeps);
            Run("U3.02 a failure at every single step restores the previous version completely", FailEverywhere);
            Run("U3.03 process killed at every single step: the next start restores (or finishes), also when killed again while restoring", KillEverywhere);
            Run("U3.04 the new plugin never confirms: the start after that restores the previous version; confirmed = final", Confirmation);
            Run("U3.05 files in use by another game instance: nothing touched, installed at a later start", InUse);
            Run("U3.06 staged files changed after the approval / game updated meanwhile: refused, nothing touched, no retry loop", TamperedStage);
            Run("U3.07 without an approval nothing happens; discard removes the staged files", NoApproval);
            Run("U4.01 glue: no silent update, restart only on click, installer starts no process, no elevation, runs only in the main menu, bounded", UpdateGlue);
            Run("U4.02 the real package of this build passes the same checks", RealPackage);
        }
        finally { try { Directory.Delete(_tmp, true); } catch { } }
    }
    static string _tmp;
    static SemVer V(string s) { SemVer v; Expect(SemVer.TryParse(s, out v), "version " + s); return v; }

    static void Versions()
    {
        var order = new[] { "0.1.0-alpha.1", "0.1.0-alpha.5", "v0.1.0-alpha6", "0.1.0-alpha.10", "0.1.0-beta.1", "0.1.0-rc.1", "0.1.0", "0.1.1", "0.1.3", "0.1.10", "0.2.0", "1.0.0" };
        for (int i = 0; i < order.Length; i++) for (int j = 0; j < order.Length; j++) Expect(Math.Sign(V(order[i]).CompareTo(V(order[j]))) == Math.Sign(i.CompareTo(j)), order[i] + " / " + order[j]);
        SemVer v; foreach (var bad in new[] { "", null, "1", "1.2", "1.2.3.4", "latest", "1.2.x", "999999.1.1", "1.2.3-" }) Expect(!SemVer.TryParse(bad, out v), "accepted " + bad);
        Expect(V("v0.1.4-QA").IsPublic == false && V("0.1.4-alpha.2").IsPublic && V("0.1.4+build").ToString() == "0.1.4", "public");
    }

    static readonly string Digest = new string('a', 64);
    static string Rel(string tag, string extra = "", string asset = null, string body = "", string state = "uploaded", string digest = null, string url = null)
    {
        asset = asset ?? "StolenPlayer-" + tag + ".zip";
        return "{\"tag_name\":\"" + tag + "\",\"name\":\"" + tag + "\",\"draft\":false,\"prerelease\":false" + extra + ",\"assets\":[{\"name\":\"" + asset + ".sha256\",\"state\":\"uploaded\"},{\"name\":\"" + asset + "\",\"state\":\"" + state + "\",\"size\":1467074,\"digest\":\"sha256:" + (digest ?? Digest) + "\",\"browser_download_url\":\"" + (url ?? UpdateRules.AssetPrefix + tag + "/" + asset) + "\"}],\"body\":\"" + body + "\"}";
    }
    static List<ReleaseInfo> F(params string[] r) { return UpdateRules.Parse("[" + string.Join(",", r) + "]"); }

    static void Feed()
    {
        var ok = F(Rel("v0.1.5", "", null, "Notes \\u2013\\r\\n- Network protocol: 74\\r\\n")); Expect(ok.Count == 1 && ok[0].Protocol == 74 && ok[0].Verifiable && ok[0].PageUrl == UpdateRules.ReleasesPage + "/tag/v0.1.5", "public release");
        Expect(F(Rel("v0.1.0-alpha6"))[0].Version.ToString() == "0.1.0-alpha.6", "published alpha tag");
        Expect(F(Rel("v0.1.5").Replace("\"draft\":false", "\"draft\":true")).Count == 0, "draft"); Expect(F(Rel("v0.1.5-QA")).Count == 0 && F(Rel("v0.1.5-DEVQA.1")).Count == 0, "QA tag");
        Expect(F(Rel("v0.1.5").Replace("\"name\":\"v0.1.5\"", "\"name\":\"v0.1.5 QA build\"")).Count == 0, "QA name"); Expect(F(Rel("v0.1.5", "", "StolenPlayer-v0.1.5-QA.zip")).Count == 0, "QA package");
        Expect(F(Rel("v0.1.5", "", null, "", "starter")).Count == 0, "upload not finished"); Expect(F(Rel("v0.1.5", "", null, "", "uploaded", null, "https://example.com/StolenPlayer-v0.1.5.zip")).Count == 0, "foreign address");
        Expect(F(Rel("nightly")).Count == 0, "no version"); Expect(!F(Rel("v0.1.5", "", null, "", "uploaded", "x"))[0].Verifiable, "no digest = manual only"); Expect(F(Rel("v0.1.5").Replace("\"prerelease\":false", "\"prerelease\":true"))[0].Pre, "flagged pre-release");
        Expect(F(Rel("v0.1.5", "", null, "**Network protocol:** 74"))[0].Protocol == 74 && F(Rel("v0.1.5", "", null, "needs (protocol 75)"))[0].Protocol == 75 && F(Rel("v0.1.5", "", null, "no number"))[0].Protocol == 0, "protocol in the notes");
    }

    static void Selection()
    {
        var all = F(Rel("v0.1.3"), Rel("v0.1.5"), Rel("v0.1.4"), Rel("v0.2.0-alpha.1"), Rel("v0.1.0-alpha6")); Expect(UpdateRules.Select(all, V("0.1.4"), false).Tag == "v0.1.5", "newest stable"); Expect(UpdateRules.Select(all, V("0.1.4"), true).Tag == "v0.2.0-alpha.1", "on request");
        Expect(UpdateRules.Select(all, V("0.2.0-alpha.0"), false).Tag == "v0.2.0-alpha.1", "pre-release player"); Expect(UpdateRules.Select(all, V("0.1.5"), false) == null && UpdateRules.Select(all, V("0.3.0"), true) == null, "no downgrade"); Expect(UpdateRules.Select(F(), V("0.1.0"), true) == null, "empty");
    }

    static void Texts()
    {
        var r = F(Rel("v0.1.5", "", null, "protocol 74"))[0]; Expect(UpdateRules.Compatibility(r, 73).Contains("73 to 74") && UpdateRules.Compatibility(r, 74).StartsWith("Same") && UpdateRules.Compatibility(F(Rel("v0.1.5"))[0], 73).StartsWith("Both players"), "texts");
        Expect(UpdateRules.TrustedHost("https://release-assets.githubusercontent.com/x?y=1") && UpdateRules.TrustedHost(r.ZipUrl), "GitHub"); foreach (var bad in new[] { "http://github.com/x", "https://github.com.evil.com/x", "https://evilgithubusercontent.com/x", "https://github.com:8443/x", "https://a@github.com/x", "file:///c:/x", "" }) Expect(!UpdateRules.TrustedHost(bad), bad);
        Expect(UpdateRules.Project == "https://github.com/wakeyet/stolenplayer" && UpdateRules.Nexus == "https://www.nexusmods.com/thiefsimulator2/mods/10" && UpdateRules.MaxTries <= 3, "links and pacing");
        var s = Src("src", "Plugin", "UpdateService.cs"); Expect(!s.Contains("Authorization") && !s.Contains("token") && !s.Contains("UserName") && !s.Contains("InstanceId"), "request content");
    }

    // Addresses are written out here on purpose: a wrong constant in UpdateRules must not make its own test pass.
    static void ProjectAddress()
    {
        const string file = "/releases/download/v0.1.15/StolenPlayer-v0.1.15.zip", good = "https://github.com/wakeyet/stolenplayer" + file;
        Expect(UpdateRules.Api == "https://api.github.com/repositories/1453557089/releases?per_page=20", "list by repository number"); Expect(UpdateRules.AssetPrefix == "https://github.com/wakeyet/stolenplayer/releases/download/" && UpdateRules.ReleasesPage == "https://github.com/wakeyet/stolenplayer/releases", "links");
        var ok = F(Rel("v0.1.15", "", null, "", "uploaded", null, good)); Expect(ok.Count == 1 && ok[0].ZipUrl == good && ok[0].Verifiable, "wakeyet accepted");
        foreach (var bad in new[] { "https://github.com/wake2201/stolenplayer" + file, "https://github.com/wakeyet1/stolenplayer" + file, "https://github.com/wakeye/stolenplayer" + file, "https://github.com/wake-yet/stolenplayer" + file, "https://github.com/xwakeyet/stolenplayer" + file, "https://github.com/WakeYet/stolenplayer" + file,
            "https://github.com/wakeyet/stolenplayer2" + file, "https://github.com/wakeyet/stolen-player" + file, "https://github.com/wakeyet/other" + file, "https://github.com/other/wakeyet/stolenplayer" + file, "https://github.com/wakeyet/stolenplayer/../../wake2201/stolenplayer" + file,
            "http://github.com/wakeyet/stolenplayer" + file, "https://github.com.evil.com/wakeyet/stolenplayer" + file, "https://evil.com/wakeyet/stolenplayer" + file, "https://evil.com/?u=" + good, "https://github.com@evil.com/wakeyet/stolenplayer" + file, "https://github.com:8443/wakeyet/stolenplayer" + file,
            "https://api.github.com/repositories/1453557089" + file, good + "?x=1", good + ".exe", " " + good, good.Replace("download/v0.1.15", "download/v0.1.14"), "https://github.com/wakeyet/stolenplayer/archive/refs/tags/v0.1.15.zip", "" }) Expect(F(Rel("v0.1.15", "", null, "", "uploaded", null, bad)).Count == 0, "accepted " + bad);
        var mixed = F(Rel("v0.1.16", "", null, "", "uploaded", null, "https://github.com/wake2201/stolenplayer/releases/download/v0.1.16/StolenPlayer-v0.1.16.zip"), Rel("v0.1.15", "", null, "", "uploaded", null, good)); Expect(UpdateRules.Select(mixed, V("0.1.14"), false).ZipUrl == good, "a newer package of the old account is never offered");
        foreach (var f in Directory.GetFiles(Path.Combine(RepoRoot(), "src"), "*.cs", SearchOption.AllDirectories)) Expect(File.ReadAllText(f).IndexOf("wake2201", StringComparison.OrdinalIgnoreCase) < 0, "old account in " + Path.GetFileName(f));
    }

    static void BadJson()
    {
        string good = "[" + Rel("v0.1.5") + "]"; for (int i = 0; i < good.Length; i += 7) { bool threw = false; try { UpdateRules.Parse(good.Substring(0, i)); } catch (FormatException) { threw = true; } Expect(threw, "truncated at " + i); }
        foreach (var bad in new[] { "{\"message\":\"API rate limit exceeded\"}", "<html>", "[" + new string('[', 5000), "[1,]", "[{\"a\":\"\\u12\"}]", "[] x" }) { bool threw = false; try { UpdateRules.Parse(bad); } catch (FormatException) { threw = true; } Expect(threw, "accepted " + bad.Substring(0, Math.Min(20, bad.Length))); }
        Expect(UpdateRules.Parse("[null,1,\"x\",{},{\"tag_name\":5}]").Count == 0, "odd entries");
    }

    static void PathRules()
    {
        foreach (var ok in new[] { "BepInEx/plugins/TS2MP/TS2MP.Plugin.dll", "BepInEx/plugins/TS2MP/licenses/MonoMod-LICENSE.txt", "StolenPlayer-README.txt", UpdateFiles.Manifest }) Expect(UpdateFiles.Replaceable(ok) && !UpdateFiles.Fixed(ok), ok);
        foreach (var f in new[] { "winhttp.dll", "doorstop_config.ini", ".doorstop_version", "BepInEx/core/BepInEx.dll", UpdateFiles.Updater }) Expect(UpdateFiles.Fixed(f) && !UpdateFiles.Replaceable(f), f);
        foreach (var bad in new[] { "BepInEx/config/BepInEx.cfg", "BepInEx/plugins/Other/x.dll", "BepInEx/plugins/TS2MP/../Other/x.dll", "BepInEx/plugins/TS2MP/../../config/a.txt", "BepInEx\\plugins\\TS2MP\\x.dll", "/BepInEx/plugins/TS2MP/x.dll", "C:/x.dll", "BepInEx/plugins/TS2MP/x.dll:stream", "BepInEx/plugins/TS2MP/NUL.txt",
            "BepInEx/plugins/TS2MP/x.dll.", "BepInEx/plugins/TS2MP/x.exe", "BepInEx/plugins/TS2MP/x.ps1", "BepInEx/plugins/TS2MP/x.cmd", "BepInEx/plugins/ts2mp/x.dll", "BepInEx/plugins/TS2MP//x.dll", "Thief Simulator 2.exe", "Thief Simulator 2_Data/Managed/Assembly-CSharp.dll", "BepInEx/core/sub/x.dll", "BepInEx/patchers/x.dll", "BepInEx/plugins/TS2MP/\u00e4.txt", "" }) Expect(!UpdateFiles.Replaceable(bad) && !UpdateFiles.Fixed(bad), "accepted " + bad);
    }

    // ---- synthetic packages ----
    static byte[] B(string s) { return Encoding.UTF8.GetBytes(s); }
    static Dictionary<string, byte[]> Content(string ver, bool extra)
    {
        var d = new Dictionary<string, byte[]> { { "winhttp.dll", B("loader") }, { "doorstop_config.ini", B("ini") }, { ".doorstop_version", B("4") }, { "BepInEx/core/BepInEx.dll", B("core") }, { UpdateFiles.Updater, B("updater") }, { UpdateFiles.Plugin, B("plugin " + ver + new string('x', 5000)) }, { UpdateFiles.ModDir + "LiteNetLib.dll", B("net") }, { "StolenPlayer-README.txt", B("readme " + ver) } };
        d[UpdateFiles.ModDir + (extra ? "New.dll" : "Old.txt")] = B("only " + ver); return d;
    }
    static void Seal(Dictionary<string, byte[]> d, string ver, string game = "1.27c", string proto = "74") { d.Remove(UpdateFiles.Manifest); d[UpdateFiles.Manifest] = B("# StolenPlayer version=" + ver + " protocol=" + proto + " bepinex=5.4.23.5 game=" + game + " files=" + d.Count + "\n# x\n" + string.Join("", d.Where(k => k.Key != UpdateFiles.Manifest).Select(k => UpdateFiles.Sha(k.Value) + "  " + k.Key + "\n").ToArray())); }
    static void P(Stream s, int n, long v) { for (int i = 0; i < n; i++) s.WriteByte((byte)(v >> 8 * i)); }
    static byte[] Deflate(byte[] b) { var m = new MemoryStream(); using (var z = new DeflateStream(m, CompressionMode.Compress, true)) z.Write(b, 0, b.Length); return m.ToArray(); }
    static byte[] Zip(IEnumerable<KeyValuePair<string, byte[]>> files)
    {
        var m = new MemoryStream(); var dir = new MemoryStream(); int n = 0;
        foreach (var kv in files)
        {
            var name = B(kv.Key); bool store = n % 3 == 0; var c = store ? kv.Value : Deflate(kv.Value); long at = m.Position; int meth = store ? 0 : 8; n++;
            P(m, 4, 0x04034b50); P(m, 2, 20); P(m, 2, 0); P(m, 2, meth); P(m, 4, 0x5C210001); P(m, 4, 0); P(m, 4, c.Length); P(m, 4, kv.Value.Length); P(m, 2, name.Length); P(m, 2, 0); m.Write(name, 0, name.Length); m.Write(c, 0, c.Length);
            P(dir, 4, 0x02014b50); P(dir, 2, 20); P(dir, 2, 20); P(dir, 2, 0); P(dir, 2, meth); P(dir, 4, 0x5C210001); P(dir, 4, 0); P(dir, 4, c.Length); P(dir, 4, kv.Value.Length); P(dir, 2, name.Length); P(dir, 8, 0); P(dir, 4, 0); P(dir, 4, at); dir.Write(name, 0, name.Length);
        }
        long start = m.Position; m.Write(dir.ToArray(), 0, (int)dir.Length); P(m, 4, 0x06054b50); P(m, 4, 0); P(m, 2, n); P(m, 2, n); P(m, 4, dir.Length); P(m, 4, start); P(m, 2, 0); return m.ToArray();
    }
    static ReleaseInfo Info(byte[] z, string ver = "0.1.5", int proto = 74) { return new ReleaseInfo { Tag = "v" + ver, Version = V(ver), Protocol = proto, ZipSize = z.Length, ZipSha = UpdateFiles.Sha(z) }; }
    static string Refused(IEnumerable<KeyValuePair<string, byte[]>> files) { var z = Zip(files); string why; return UpdatePackage.Open(z, Info(z), out why) == null ? why : null; }

    static void PackageRules()
    {
        var d = Content("0.1.5", true); Seal(d, "0.1.5"); var z = Zip(d); string why; var p = UpdatePackage.Open(z, Info(z), out why); Expect(p != null && p.Files.Count == d.Count && p.Files.All(k => k.Value.SequenceEqual(d[k.Key])), "good package: " + why);
        foreach (int cut in new[] { 0, 1, 100, z.Length / 2, z.Length - 1 }) Expect(UpdatePackage.Open(z.Take(cut).ToArray(), Info(z), out why) == null && why.Contains("incomplete"), "interrupted at " + cut); Expect(UpdatePackage.Open(null, Info(z), out why) == null, "no data");
        var bad = (byte[])z.Clone(); bad[z.Length / 3] ^= 1; Expect(UpdatePackage.Open(bad, Info(z), out why) == null && why.Contains("checksum"), "one changed bit");
        var rnd = new Random(5); for (int i = 0; i < 300; i++) { bad = (byte[])z.Clone(); int at = rnd.Next(z.Length); byte was = bad[at]; bad[at] = (byte)rnd.Next(256); if (bad[at] == was) continue; var q = UpdatePackage.Open(bad, Info(bad), out why); Expect(q == null || q.Files.All(k => k.Key == UpdateFiles.Manifest || q.Manifest.Files[k.Key] == UpdateFiles.Sha(k.Value)), "damaged data passed"); }
        foreach (var evil in new[] { "../evil.dll", "BepInEx/plugins/Other/evil.dll", "BepInEx/config/BepInEx.cfg", "BepInEx/plugins/TS2MP/run.ps1", "setup.exe" }) { var e = Content("0.1.5", true); e[evil] = B("x"); Seal(e, "0.1.5"); Expect(Refused(e) != null, "accepted " + evil); }
        var l = d.ToList(); l.Add(new KeyValuePair<string, byte[]>("BepInEx/plugins/TS2MP/new.dll", B("only 0.1.5"))); Expect(Refused(l).Contains("duplicate"), "same path, other case"); Expect(Refused(d.Where(k => k.Key != UpdateFiles.ModDir + "LiteNetLib.dll")).Contains("missing"), "missing file"); Expect(Refused(d.Where(k => k.Key != UpdateFiles.Manifest)) == "no manifest", "manifest");
        var w = Content("0.1.5", true); Seal(w, "0.1.5"); w[UpdateFiles.Plugin] = B("other"); Expect(Refused(w).Contains("does not match"), "file differs"); Expect(UpdatePackage.Open(z, Info(z, "0.1.6"), out why) == null && why.Contains("version"), "other version inside"); Expect(UpdatePackage.Open(z, Info(z, "0.1.5", 75), out why) == null && why.Contains("protocol"), "other protocol inside");
    }

    static UpdatePackage Pack(Dictionary<string, byte[]> d) { var z = Zip(d); string why; var p = UpdatePackage.Open(z, Info(z), out why); Expect(p != null, "package: " + why); return p; }
    static UpdateManifest Man(Dictionary<string, byte[]> d) { string why; var m = UpdateManifest.Parse(Encoding.UTF8.GetString(d[UpdateFiles.Manifest]), out why); Expect(m != null, why); return m; }

    static void ManualCases()
    {
        var old = Content("0.1.4", false); Seal(old, "0.1.4"); var d = Content("0.1.5", true); Seal(d, "0.1.5"); Expect(Pack(d).Plan(Man(old), "1.27c") == null, "automatic"); Expect(Pack(d).Plan(Man(old), "1.28").Contains("1.27c"), "other game version");
        Seal(d, "0.1.5", ""); Expect(Pack(d).Plan(Man(old), "1.27c") != null, "no game version"); foreach (var f in new[] { UpdateFiles.Updater, "BepInEx/core/BepInEx.dll", "winhttp.dll", "doorstop_config.ini" }) { var x = Content("0.1.5", true); x[f] = B("changed"); Seal(x, "0.1.5"); Expect(Pack(x).Plan(Man(old), "1.27c").Contains(f), f); }
        var y = Content("0.1.5", true); y["BepInEx/core/New.dll"] = B("n"); Seal(y, "0.1.5"); Expect(Pack(y).Plan(Man(old), "1.27c") != null, "new loader file"); y = Content("0.1.5", true); y.Remove(".doorstop_version"); Seal(y, "0.1.5"); Expect(Pack(y).Plan(Man(old), "1.27c") != null, "removed loader file");
    }

    static void InflateCases()
    {
        var r = new Random(3); for (int i = 0; i < 60; i++) { var b = new byte[i < 5 ? i : r.Next(1, 120000)]; int kind = i % 4; for (int k = 0; k < b.Length; k++) b[k] = (byte)(kind == 0 ? r.Next(256) : kind == 1 ? 7 : kind == 2 ? "the quick brown fox "[k % 20] + (r.Next(50) == 0 ? 1 : 0) : r.Next(4)); var c = Deflate(b); Expect(b.Length == 0 && c.Length == 0 || Inflate.Run(c, 0, c.Length, b.Length).SequenceEqual(b), "case " + i); if (c.Length > 3) { bool threw = false; try { Inflate.Run(c, 0, c.Length - 2, b.Length); } catch (FormatException) { threw = true; } Expect(threw, "truncated " + i); } }
    }

    // ---- installation ----
    static int _games;
    static void Put(string root, string rel, byte[] b) { var f = UpdateFiles.At(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllBytes(f, b); }
    static string NewGame(bool approve = true)
    {
        string g = Path.Combine(_tmp, "g" + ++_games); var old = Content("0.1.4", false); Seal(old, "0.1.4", "1.27c", "73"); foreach (var kv in old) Put(g, kv.Key, kv.Value);
        Put(g, UpdateFiles.GameAssembly, B("game")); Put(g, "BepInEx/config/BepInEx.cfg", B("user")); Put(g, "BepInEx/config/ts2mp.cfg", B("user2")); Put(g, "BepInEx/plugins/Other/Other.dll", B("other")); Put(g, "BepInEx/patchers/Other.dll", B("op")); Put(g, "BepInEx/plugins/TS2MP/notes.txt", B("my notes")); Put(g, "Saves/a.thief", B("save"));
        var d = Content("0.1.5", true); Seal(d, "0.1.5"); var i = new UpdateInstall(g, null); Pack(d).Stage(i.Staged); if (approve) i.Approve("0.1.5", "0.1.4"); return g;
    }
    static Dictionary<string, string> Snap(string g) { return Directory.GetFiles(g, "*", SearchOption.AllDirectories).Where(f => !f.Contains("TS2MP-update")).ToDictionary(f => f.Substring(g.Length + 1).Replace('\\', '/'), f => UpdateFiles.ShaFile(f)); }
    static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) { return a.Count == b.Count && a.All(k => b.ContainsKey(k.Key) && b[k.Key] == k.Value); }
    static void Copy(string a, string b) { foreach (var f in Directory.GetFiles(a, "*", SearchOption.AllDirectories)) { var t = b + f.Substring(a.Length); Directory.CreateDirectory(Path.GetDirectoryName(t)); File.Copy(f, t); File.SetLastWriteTimeUtc(t, File.GetLastWriteTimeUtc(f)); } }
    static void IsNew(string g, Dictionary<string, string> before) { var now = Snap(g); Expect(now[UpdateFiles.Plugin] == UpdateFiles.Sha(Content("0.1.5", true)[UpdateFiles.Plugin]) && now.ContainsKey(UpdateFiles.ModDir + "New.dll") && !now.ContainsKey(UpdateFiles.ModDir + "Old.txt"), "new version complete"); foreach (var kv in before) if (!UpdateFiles.Replaceable(kv.Key) || kv.Key.EndsWith("notes.txt")) Expect(now[kv.Key] == kv.Value, "changed " + kv.Key); Expect(!now.Keys.Any(k => k.EndsWith(".new")), "leftovers"); }

    static void InstallKeeps()
    {
        string g = NewGame(); var a = Snap(g); var i = new UpdateInstall(g, null); Expect(i.Run() == UpdateInstall.Outcome.Installed, "installed"); IsNew(g, a);
        Expect(File.GetLastWriteTime(UpdateFiles.At(g, UpdateFiles.Plugin)).Year == 2026, "archive time kept (BepInEx cache)"); Expect(UpdateInstall.ReadKeys(i.Result)["outcome"] == "Installed" && !Directory.Exists(i.Staged) && !File.Exists(i.Approved), "state");
    }

    static void FailEverywhere()
    {
        int steps = 0; string g = NewGame(); new UpdateInstall(g, null) { StepHook = delegate { steps++; } }.Run(); Expect(steps >= 8, "steps " + steps);
        for (int k = 1; k <= steps; k++)
        {
            g = NewGame(); var a = Snap(g); int n = 0; var i = new UpdateInstall(g, null) { StepHook = delegate(string s) { if (++n == k) throw new IOException("disk full"); } }; var o = i.Run();
            Expect((o == UpdateInstall.Outcome.RolledBack || k == 1 && o == UpdateInstall.Outcome.Deferred) && Same(a, Snap(g)), "failure at step " + k + ": " + o); Expect(k == 1 || new UpdateInstall(g, null).Run() == UpdateInstall.Outcome.Nothing, "no retry loop");
        }
    }

    static void KillEverywhere()
    {
        string g = NewGame(); var a = Snap(g); var states = new List<string>(); new UpdateInstall(g, null) { StepHook = delegate { string c = Path.Combine(_tmp, "k" + states.Count); Copy(g, c); states.Add(c); } }.Run();
        foreach (var c in states)
        {
            var again = new List<string>(); var o = new UpdateInstall(c, null) { StepHook = delegate { string e = c + "r" + again.Count; Copy(c, e); again.Add(e); } }.Run();
            if (o == UpdateInstall.Outcome.Installed) IsNew(c, a); else Expect(o == UpdateInstall.Outcome.RolledBack && Same(a, Snap(c)), "killed at " + c + ": " + o);
            foreach (var e in again) { var q = new UpdateInstall(e, null).Run(); if (q == UpdateInstall.Outcome.Installed) IsNew(e, a); else Expect(q == UpdateInstall.Outcome.RolledBack && Same(a, Snap(e)), "killed twice: " + q); }
        }
    }

    static void Confirmation()
    {
        string g = NewGame(); var a = Snap(g); new UpdateInstall(g, null).Run(); Expect(new UpdateInstall(g, null).Run() == UpdateInstall.Outcome.RolledBack && Same(a, Snap(g)), "never confirmed");
        g = NewGame(); new UpdateInstall(g, null).Run(); Expect(new UpdateInstall(g, null).Confirm() == "0.1.5" && new UpdateInstall(g, null).Confirm() == null, "confirmed"); Expect(new UpdateInstall(g, null).Run() == UpdateInstall.Outcome.Nothing, "final"); IsNew(g, a);
        g = NewGame(); a = Snap(g); var i = new UpdateInstall(g, null); i.Run(); File.WriteAllText(UpdateFiles.At(i.Backup, UpdateFiles.Plugin), "damaged"); var now = Snap(g); Expect(i.Run() == UpdateInstall.Outcome.Deferred && Same(now, Snap(g)), "a damaged backup is never restored");
    }

    static void InUse()
    {
        string g = NewGame(); var a = Snap(g); using (new FileStream(UpdateFiles.At(g, UpdateFiles.Plugin), FileMode.Open, FileAccess.Read, FileShare.Read)) Expect(new UpdateInstall(g, null).Run() == UpdateInstall.Outcome.Deferred, "in use"); Expect(Same(a, Snap(g)), "untouched"); Expect(new UpdateInstall(g, null).Run() == UpdateInstall.Outcome.Installed, "later");
    }

    static void TamperedStage()
    {
        foreach (int how in new[] { 0, 1, 2, 3 })
        {
            string g = NewGame(); var i = new UpdateInstall(g, null); if (how == 0) File.WriteAllText(UpdateFiles.At(i.Staged, UpdateFiles.Plugin), "evil"); else if (how == 1) File.AppendAllText(UpdateFiles.At(i.Staged, UpdateFiles.Manifest), "\n"); else if (how == 2) File.Delete(UpdateFiles.At(i.Staged, UpdateFiles.ModDir + "New.dll")); else File.WriteAllText(UpdateFiles.At(g, UpdateFiles.GameAssembly), "patched game");
            var a = Snap(g); Expect(i.Run() == UpdateInstall.Outcome.Refused && Same(a, Snap(g)) && i.Run() == UpdateInstall.Outcome.Nothing, "case " + how);
        }
    }

    static void NoApproval() { string g = NewGame(false); var a = Snap(g); var i = new UpdateInstall(g, null); Expect(i.Run() == UpdateInstall.Outcome.Nothing && Same(a, Snap(g)), "nothing"); i.Discard(); Expect(!Directory.Exists(i.Staged), "discarded"); }

    static void UpdateGlue()
    {
        string s = Src("src", "Plugin", "UpdateService.cs"), m = Src("src", "Plugin", "MultiplayerMenu.Update.cs"), u = Src("src", "Updater", "Updater.cs"), i = Src("src", "Shared", "UpdateInstall.cs");
        foreach (var x in new[] { s, m, u, i }) Expect(!x.Contains("Process.Start") && !x.Contains("runas") && !x.Contains("Assembly.Load") && !x.Contains("cmd.exe") && !x.Contains("ServerCertificate") && !x.Contains("certificateHandler"), "no process, elevation or TLS override");
        Expect(System.Text.RegularExpressions.Regex.Matches(m, @"u\.Approve\(\)").Count == 1 && m.Contains("GUILayout.Button(\"Download and install\"") && !s.Contains(" Approve();"), "only the player's click starts a download");
        Expect(!s.Contains("CacheBody") && !s.Contains("ETag") && !s.Contains("If-None-Match") && !s.Contains("cached answer") && !s.Contains("checked=") && !Src("src", "Shared", "Updates.cs").Contains("CacheSeconds") && s.Contains("\"no-cache\""), "a fresh check at every launch, no stored time or answer");
        Expect(System.Text.RegularExpressions.Regex.Matches(m, @"u\.RestartNow\(\)").Count == 1 && m.Contains("GUILayout.Button(\"Restart Now\"") && m.Contains("GUILayout.Button(\"Later\"") && System.Text.RegularExpressions.Regex.Matches(s, @"Application\.Quit\(\)").Count == 1, "only the player's click restarts");
        string r = Src("src", "Shared", "GameRestart.cs"); Expect(r.Contains("'DOORSTOP_*'") && r.Contains("-Timeout " + GameRestart.WaitSeconds + " ") && !r.Contains("runas") && !r.Contains(".Kill("), "restart helper: loader variables removed, never ends the game");
        Expect(GameRestart.Arguments(null) == "" && GameRestart.Arguments(new[] { "g.exe" }) == "" && GameRestart.Arguments(new[] { "g.exe", "-w", "a b", "", "q\"x", @"c:\d e\" }) == "-w \"a b\" \"\" \"q\\\"x\" " + @"""c:\d e\\""", "argument quoting");
        Expect(m.Contains("if (!_menuSceneLoaded || _worldSceneLoaded || _lc.Busy()) { u.Suspend(); return; }"), "main menu only"); Expect(s.Contains("_req.timeout = UpdateRules.RequestTimeout"), "bounded"); Expect(u.Contains("return new string[0]"), "patches nothing");
        foreach (var label in new[] { "New Update Available", "Installed version", "Available version", "Release notes", "GitHub", "Nexus Mods", "\"Update\"", "\"Download\"" }) Expect(m.Contains(label), label);
    }

    static void RealPackage()
    {
        string f = Path.Combine(RepoRoot(), "build", "test-release", "StolenPlayer-v" + ProtocolInfo.ModVersion + ".zip"); if (!File.Exists(f)) { Console.WriteLine("      (no test package of this version yet: run tools\\package.ps1 first)"); return; }
        var z = File.ReadAllBytes(f); string why; long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); var p = UpdatePackage.Open(z, Info(z, ProtocolInfo.ModVersion, 0), out why); double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        Expect(p != null, "refused: " + why); Expect(p.Plan(p.Manifest, ReleaseVersion.Game) == null, "plan"); Console.WriteLine("      real package: " + p.Files.Count + " files, " + z.Length + " bytes, verified in " + ms.ToString("0") + " ms (pool thread)");
    }
}
