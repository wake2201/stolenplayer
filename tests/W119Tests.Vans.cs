// 0.1.9 F: one parked robbable van per town for both players.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W119Tests
{
    static partial void RegisterVans()
    {
        Run("F.01 IL: the original selection (roll 0..12 at the travel; 7-9, 10, 11, 12) and its item keys", VanIl);
        Run("F.02 the shared selection equals RandomVan.Start for every roll and every stolen item, both towns", VanSelect);
        Run("F.03 the item tables are the arrays in the real scene files", VanFiles);
        Run("F.04 two separate rolls differ in most cases (0.1.8), one published choice never does; other epoch / malformed ignored", VanShared);
        Run("F.05 source: Start waits only in a session, falls back to the original, only the original objects are switched", VanSource);
        Run("F.06 real scenes: the main item of every parked van is shared world loot", VanContents);
    }
    static void VanIl()
    {
        var s = M("RandomVan", "Start"); var ints = s.Body.Instructions.Select(i => i.OpCode == OpCodes.Ldc_I4_7 ? 7 : i.OpCode == OpCodes.Ldc_I4_S ? (sbyte)i.Operand : -1).Where(x => x >= 0).ToArray();
        Expect(string.Join(",", ints.Select(x => x.ToString()).ToArray()) == "7,10,10,11,12" && HasText(s, "RandomVan") && HasText(s, "Item_"), "constants " + string.Join(",", ints.Select(x => x.ToString()).ToArray()));
        foreach (var m in new[] { "SelectTestMap", "SelectHillville" }) Expect(HasText(M("GameManager", m), "RandomVan") && M("GameManager", m).Body.Instructions.Any(i => i.OpCode == OpCodes.Ldc_I4_S && (sbyte)i.Operand == 13), m);
        Expect(!AllMethods().Any(m => m.DeclaringType.Name != "GameManager" && m.DeclaringType.Name != "RandomVan" && HasText(m, "RandomVan")), "no other user");
    }
    // literal transcription of RandomVan.Start: index of the active van, -1 = none
    static int OriginalVan(int roll, string[] items, HashSet<string> stolen)
    {
        int r = -1; Func<int, bool> free = i => !stolen.Contains("Item_" + items[i]);
        if (roll >= 7 && roll < 10 && free(0)) r = 0; if (roll == 10 && free(1)) r = 1; if (roll == 11 && free(2)) r = 2; if (roll == 12 && free(3)) r = 3; return r;
    }
    static void VanSelect()
    {
        foreach (int region in VanRules.Regions) for (int roll = -1; roll < 15; roll++) for (int mask = 0; mask < 16; mask++)
        {
            var items = VanRules.Items(region); var stolen = new HashSet<string>(); for (int i = 0; i < 4; i++) if ((mask & (1 << i)) != 0) stolen.Add("Item_" + items[i]);
            Expect(VanRules.Select(roll, region, stolen.Contains) == OriginalVan(roll, items, stolen), region + " roll " + roll + " mask " + mask);
        }
        Expect(VanRules.Select(7, 0, k => false) == -1, "no vans elsewhere");
    }
    static void VanFiles()
    {
        string data = Path.GetDirectoryName(_managed.TrimEnd('\\', '/')); var order = SceneCatalogBuilder.BuildScenes(data);
        foreach (int region in VanRules.Regions)
        {
            var w = new MemoryStream(); var b = new BinaryWriter(w); b.Write(4);
            foreach (var s in VanRules.Items(region)) { var x = Encoding.UTF8.GetBytes(s); b.Write(x.Length); b.Write(x); while (w.Length % 4 != 0) b.Write((byte)0); }
            var file = File.ReadAllBytes(Path.Combine(data, "level" + order.IndexOf(region == 99 ? "MadisonSt" : "Hillville"))); var want = w.ToArray();
            int hits = 0; for (int i = 0; i + want.Length <= file.Length; i += 4) if (file[i] == 4 && file[i + 4] == want[4] && file[i + 8] == want[8]) { int k = 0; while (k < want.Length && file[i + k] == want[k]) k++; if (k == want.Length) hits++; }
            Expect(hits == 1, region + ": itemPrefs array found " + hits + " times");
        }
    }
    static void VanShared()
    {
        int differ = 0; for (int a = 0; a < 13; a++) for (int b = 0; b < 13; b++) if (VanRules.Select(a, 99, k => false) != VanRules.Select(b, 99, k => false)) differ++;
        Expect(differ > 169 / 2, "0.1.8: different vans in " + differ + " of 169 roll pairs");
        var h = new WorldHost(7) { FallbackHours = 12f }; Expect(h.CommitVan(99, new VanChoice { Epoch = 6, Van = 2 }) && h.Outbox.Count == 1, "commit");
        VanChoice c; Expect(VanRules.TryRead(h.Reg.Get(StateScope.Region, 99, VanRules.Key).Value, out c) && c.Epoch == 6 && c.Van == 2, "every PC and every late joiner reads the same");
        Expect(VanRules.TryRead(VanRules.Write(new VanChoice { Epoch = 1, Van = -1 }), out c) && c.Van == -1, "none"); Expect(!VanRules.TryRead(new byte[] { 1, 0, 0, 4 }, out c) && !VanRules.TryRead(new byte[] { 1, 0, 0 }, out c) && !VanRules.TryRead(null, out c), "malformed");
    }
    static void VanSource()
    {
        var src = Source("src/Plugin/VanSync.cs");
        Expect(Body(src, "static bool StartPre(").Contains("i._resume || !i._host && !i._node.IsConnected) return true"), "single player / disconnected: original");
        Expect(src.Contains("c.Epoch == epoch") && Body(src, "void Choose(").Contains("c.Epoch == r.Epoch) continue"), "one choice per epoch");
        Expect(Body(src, "public void Update()").Contains("_start.Invoke(_scene, null)") && !src.Contains("Instantiate"), "original fallback, no created vehicles");
    }
    static void VanContents()
    {
        string data = Path.GetDirectoryName(_managed.TrimEnd('\\', '/'));
        foreach (var name in new[] { "MadisonSt", "Hillville" })
        {
            var s = SceneCatalogs(data).First(x => x.Scene == name); int ns = name == "MadisonSt" ? 99 : 97;
            foreach (var item in VanRules.Items(ns).Distinct()) Expect(s.Loot.Entries.Count(e => e.Name == item) == 1, name + " " + item + " in the loot catalog once");
        }
    }
}
