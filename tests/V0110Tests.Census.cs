// 0.1.10 item 2: the single pass gives the same components in the same order as one search per kind, on the installed scene files.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using TS2MP.Shared;

static partial class V0110Tests
{
    static partial void RegisterCensus()
    {
        Run("C.01 kinds: every census type is a MonoBehaviour in the original assembly (nothing the single pass could miss)", CensusTypes);
        Run("C.02 order, subclasses, several kinds on one type, missing scripts; every kind of difference is found", CensusOrder);
        Run("C.03 all 14 census scenes: identical component sequence, identities, collisions, duplicates and digest (single pass = per kind = scene catalogue)", CensusScenes);
        Run("C.04 gate: unknown -> compared -> proven; a difference or a changed digest refuses for the session", CensusGateRules);
        Run("C.05 wiring: first load compared with the old search, late census old search, digest change repeats with the old search", CensusWiring);
    }

    static void CensusTypes()
    {
        foreach (var k in ObjectKinds.All)
        {
            Mono.Cecil.TypeDefinition t; Expect(Types().TryGetValue(k.TypeName, out t), k.TypeName);
            bool mono = false; for (Mono.Cecil.TypeReference b = t.BaseType; b != null && !mono;) { mono = b.FullName == "UnityEngine.MonoBehaviour"; Mono.Cecil.TypeDefinition d; b = !mono && Types().TryGetValue(b.FullName, out d) ? d.BaseType : null; }
            Expect(mono, k.TypeName + " is no MonoBehaviour");
        }
    }

    class A1 { } class A2 : A1 { } class B1 { } class C1 { }
    static void CensusOrder()
    {
        var kinds = new[] { typeof(B1), typeof(A1), null, typeof(A2) }; var p = new CensusPass(kinds);
        var all = new object[] { new A1(), null, new C1(), new A2(), new B1(), new A1(), new B1(), new A2() };
        for (int round = 0; round < 2; round++)
        {
            p.Clear(); foreach (var o in all) p.Add(o);
            Expect(p.Seen == 7 && p.Of(2).Count == 0 && p.Of(1).SequenceEqual(all.Where(o => o is A1)) && p.Of(0).SequenceEqual(all.Where(o => o is B1)) && p.Of(3).SequenceEqual(all.Where(o => o is A2)), "sequence round " + round);
        }
        Func<List<object>[]> good = () => kinds.Select(k => k == null ? null : all.Where(o => o != null && k.IsInstanceOfType(o)).ToList()).ToArray();
        Expect(p.Difference(good()) == null, "identical");
        var r = good(); r[1].RemoveAt(0); Expect(p.Difference(r) != null, "missing one"); r = good(); r[0].Reverse(); Expect(p.Difference(r) != null, "order"); r = good(); r[3][0] = new A2(); Expect(p.Difference(r) != null, "other object");
    }

    sealed class Comp { public long Tr; public string Path; }
    // Component stream of one scene file in GetComponentsInChildren order (roots, pre-order, component order): (script type, census path).
    static List<KeyValuePair<Type, Comp>> Stream(string level, string data, Func<string, Type> types, List<int> rootEnds, out int transforms)
    {
        var list = new List<KeyValuePair<Type, Comp>>(); var files = new Dictionary<string, Dictionary<long, Type>>(StringComparer.OrdinalIgnoreCase);
        using (var f = new SerializedAssetFile(level))
        {
            var name = new Dictionary<long, string>(); var comps = new Dictionary<long, List<PPtr>>(); var goOf = new Dictionary<long, long>(); var kids = new Dictionary<long, List<long>>(); var roots = new List<long>(); var type = new Dictionary<long, Type>();
            foreach (var o in f.Objects)
            {
                if (o.ClassId == 1) { var r = f.At(o); int n = r.ReadInt32(); var l = new List<PPtr>(); for (int i = 0; i < n; i++) l.Add(AssetRead.Ptr(r)); r.ReadUInt32(); comps[o.PathId] = l; name[o.PathId] = AssetRead.Str(r); }
                else if (o.ClassId == 4 || o.ClassId == 224)
                {
                    var r = f.At(o); goOf[o.PathId] = AssetRead.Ptr(r).PathId; r.BaseStream.Position += 40; int n = r.ReadInt32(); var l = new List<long>(); for (int i = 0; i < n; i++) l.Add(AssetRead.Ptr(r).PathId);
                    kids[o.PathId] = l; if (AssetRead.Ptr(r).PathId == 0) roots.Add(o.PathId);
                }
                else if (o.ClassId == 114) { var r = f.At(o); AssetRead.Ptr(r); r.ReadByte(); AssetRead.Align4(r); var t = SceneCatalogBuilder.ScriptType(f, AssetRead.Ptr(r), files, data, types); if (t != null) type[o.PathId] = t; }
            }
            transforms = goOf.Count;
            Func<long, string> nameOf = t => { string s; return name.TryGetValue(goOf[t], out s) ? s : ""; };
            Action<long, string> visit = null;
            visit = (t, path) =>
            {
                List<PPtr> cs; Type ct; if (comps.TryGetValue(goOf[t], out cs)) foreach (var c in cs) if (c.FileId == 0 && type.TryGetValue(c.PathId, out ct)) list.Add(new KeyValuePair<Type, Comp>(ct, new Comp { Tr = t, Path = path }));
                var names = new SiblingNames(); foreach (var k in kids[t]) if (goOf.ContainsKey(k)) names.Add(nameOf(k));
                for (int i = 0; i < kids[t].Count; i++) { long k = kids[t][i]; if (goOf.ContainsKey(k)) visit(k, IdentityPath.Join(path, IdentityPath.Segment(nameOf(k), i, names.Shared(nameOf(k))))); }
            };
            var rn = new SiblingNames(); foreach (var t in roots) rn.Add(nameOf(t));
            for (int i = 0; i < roots.Count; i++) { visit(roots[i], IdentityPath.Segment(nameOf(roots[i]), i, rn.Shared(nameOf(roots[i])))); rootEnds.Add(list.Count); }
        }
        return list;
    }

    // The census loop of WorldCensus.Run on a component list per kind (instances are created without a constructor: no Unity needed).
    static IdentityTable Table(string scene, int ns, Func<int, List<object>> of, Dictionary<object, Comp> where, List<string> rows)
    {
        var table = new IdentityTable(ns); var occ = new Dictionary<string, int>();
        for (int k = 0; k < ObjectKinds.All.Length; k++) foreach (var o in of(k))
        {
            var c = where[o]; var info = ObjectKinds.All[k]; string key = c.Tr + ":" + k; int n; occ.TryGetValue(key, out n); occ[key] = n + 1;
            string path = IdentityPath.WithOccurrence(c.Path, n); uint h = IdentityHash.ForObject(scene, path, info.Kind); rows.Add(h.ToString("X8") + " " + info.Kind + " " + table.Add(h, path, info.Kind, info.Category, o) + " " + path);
        }
        table.Seal(); return table;
    }

    static void CensusScenes()
    {
        Expect(_managed != null && File.Exists(Path.Combine(_managed, "Assembly-CSharp.dll")), "game Managed folder required");
        string m = _managed, data = Path.GetDirectoryName(m.TrimEnd('\\', '/'));
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => { var p = Path.Combine(m, new AssemblyName(e.Name).Name + ".dll"); return File.Exists(p) ? Assembly.LoadFrom(p) : null; };
        var asm = Assembly.LoadFrom(Path.Combine(m, "Assembly-CSharp.dll")); Func<string, Type> types = n => asm.GetType(n, false);
        var kinds = ObjectKinds.All.Select(k => types(k.TypeName)).ToArray(); Expect(kinds.All(k => k != null), "30 kinds");
        var build = SceneCatalogBuilder.BuildScenes(data); int scenes = 0;
        foreach (var cat in SceneCatalogBuilder.BuildAll(data, types, null))
        {
            var ends = new List<int>(); int transforms; var stream = Stream(Path.Combine(data, "level" + build.IndexOf(cat.Scene)), data, types, ends, out transforms); var where = new Dictionary<object, Comp>(); var objs = new List<object>();
            foreach (var kv in stream) { var o = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(kv.Key); GC.SuppressFinalize(o); objs.Add(o); where.Add(o, kv.Value); }
            // old search: for each kind, for each root, filter the hierarchy
            var reference = new List<object>[kinds.Length];
            for (int k = 0; k < kinds.Length; k++) { var l = reference[k] = new List<object>(); int a = 0; foreach (int end in ends) { for (; a < end; a++) if (kinds[k].IsInstanceOfType(objs[a])) l.Add(objs[a]); } }
            var pass = new CensusPass(kinds); foreach (var o in objs) pass.Add(o);
            Expect(pass.Difference(reference) == null, cat.Scene + ": " + pass.Difference(reference));
            var r1 = new List<string>(); var r2 = new List<string>(); var t1 = Table(cat.Scene, cat.Namespace, k => reference[k], where, r1); var t2 = Table(cat.Scene, cat.Namespace, pass.Of, where, r2);
            Expect(r1.SequenceEqual(r2) && t1.Digest == t2.Digest && t1.DuplicatePaths == t2.DuplicatePaths && t1.HashCollisions == t2.HashCollisions && t1.Ambiguous == t2.Ambiguous && t1.Diagnostics.SequenceEqual(t2.Diagnostics), cat.Scene + ": tables differ");
            Expect(t2.Digest == cat.Table.Digest && t2.Count == cat.Table.Count, cat.Scene + ": digest " + t2.Digest.ToString("X8") + "/" + t2.Count + ", scene catalogue " + cat.Table.Digest.ToString("X8") + "/" + cat.Table.Count);
            foreach (var k in ObjectKinds.All) Expect(t2.CountOf(k.Kind) == cat.Table.CountOf(k.Kind), cat.Scene + " " + k.Kind);
            Console.WriteLine("      " + cat.Scene.PadRight(20) + " digest " + t2.Digest.ToString("X8") + " objects " + t2.Count.ToString().PadLeft(5) + " scripts " + objs.Count.ToString().PadLeft(6) + " transforms " + transforms.ToString().PadLeft(6)); scenes++;
        }
        Expect(scenes == 14, "14 scenes, was " + scenes);
    }

    static void CensusGateRules()
    {
        var g = new CensusProof(); Expect(g.Unknown(97) && !g.Proven(97), "unknown: old search");
        g.Compared(97, true); Expect(!g.Unknown(97) && g.Proven(97) && g.Unknown(99), "proven for this scene only");
        g.Refuse(97); Expect(!g.Proven(97) && !g.Unknown(97), "digest change"); g.Compared(97, true); Expect(!g.Proven(97), "stays refused");
        g.Compared(99, false); Expect(!g.Proven(99) && !g.Unknown(99), "difference");
    }

    static void CensusWiring()
    {
        var c = Src(@"Plugin\WorldCensus.cs"); var run = Member(c, "void Run(Scene scene, int ns, bool late)");
        Expect(run.Contains("bool single = !late && _proof.Proven(ns);") && run.Contains("if (single) comps = _pass.Of(k); else") && run.Contains("comps = Search(type)"), "proof decides");
        int refuse = run.IndexOf("if (single && stable == false)"), finish = run.IndexOf("FinishObjects("); Expect(refuse > 0 && refuse < finish && run.IndexOf("Run(scene, ns, late); return;", refuse) < finish, "repeated before anything is published");
        Expect(run.Contains("_proof.Compared(ns, diff == null)") && Member(c, "List<object> Search(Type type)").Contains("GetComponentsInChildren(type, true)") && Member(c, "double SinglePass()").Contains("GetComponentsInChildren<MonoBehaviour>(true, _scripts)"), "both include inactive objects");
    }
}
