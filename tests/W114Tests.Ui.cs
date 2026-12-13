// W11.4 phase 7 tests: exactly one gamertag renderer projected from the gameplay camera; shop / Blackbay money catalog audit.
// 0.38.3 run: "LABELS name tag camera: 'Exclamation Markers Camera' / 'Lock Camera' / 'Lockpick Modern' / 'Panel Camera' /
// 'Safe Camera' / 'Window Camera'" (overlay cameras) and a second debug-overlay tag from Camera.main (Plugin.OnGUI).
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TS2MP.Shared;

static partial class W114Tests
{
    static void Phase7()
    {
        Run("P7.01 camera pick: perspective full-screen camera that renders the teammate's layer wins; marker / lock / panel overlays (other layer, orthographic or partial viewport) never; a full-screen opaque minigame view without the teammate hides the tag; drone camera still picked; 0.38.3 picked any overlay (negative control)", CameraRules);
        Run("P7.02 production: one renderer (PlayerLabels.TryTag), the debug overlay draws no second tag, RenderCamera uses CameraPick with the avatar's layer", TagProductionScan);
        Run("P7.03 money catalog audit (Cecil): every original writer of PlayerScript.moneyAm is classified in WalletPolicy (count / purchase / host transaction / refuse / exclude / load); host transactions name their proposal", MoneyCatalogAudit);
    }

    static void CameraRules()
    {
        int avatar = 1 << 0, markers = 1 << 12, ui = 1 << 5;
        // world camera (Cam, perspective, everything) vs 'Exclamation Markers Camera' (depth 5, only the marker layer)
        Expect(CameraPick.World(false, false, ~0, avatar, 1f, 1f), "player camera");
        Expect(!CameraPick.World(false, false, markers, avatar, 1f, 1f), "Exclamation Markers Camera (marker layer only) never");
        Expect(CameraPick.World0383(false, markers), "NEGATIVE CONTROL 0.38.3: the marker overlay was a candidate (and won by depth)");
        Expect(!CameraPick.World(false, true, ~0, avatar, 1f, 1f), "orthographic UI camera never");
        Expect(!CameraPick.World(false, false, ~0, avatar, 0.3f, 0.3f), "partial viewport (lock / panel picture-in-picture) never");
        Expect(!CameraPick.World(true, false, ~0, avatar, 1f, 1f), "render-texture camera (minimap / drone screen) never");
        Expect(CameraPick.World(false, false, avatar | ui, avatar, 1f, 1f), "drone camera rendering the world");
        // minigame views above the world camera
        Expect(CameraPick.Covered(true, false, true, ui, avatar, 1f, 1f), "full-screen opaque minigame view (Safe / Lock Camera with a solid clear) hides the tag");
        Expect(!CameraPick.Covered(true, false, false, ui, avatar, 1f, 1f), "depth-only overlay (markers, lockpick drawn over the world) keeps the tag");
        Expect(!CameraPick.Covered(true, false, true, ui, avatar, 0.4f, 0.4f), "partial opaque viewport keeps the tag");
        Expect(!CameraPick.Covered(false, false, true, ui, avatar, 1f, 1f), "a camera below never covers");
        Expect(!CameraPick.Covered(true, false, true, ~0, avatar, 1f, 1f), "a camera that renders the teammate is not a cover (it would have been picked)");
    }

    static void TagProductionScan()
    {
        var p = Src("Plugin", "Plugin.cs");
        Expect(!p.Contains("TryGetNameTag(") && !p.Contains("_tagStyle"), "debug overlay draws no second tag");
        int tags = 0, i = 0; while ((i = p.IndexOf("TryTag(", i, StringComparison.Ordinal)) >= 0) { tags++; i++; }
        Expect(tags == 1, "exactly one tag renderer in OnGUI (" + tags + ")");
        var l = Src("Plugin", "PlayerLabels.cs");
        Expect(l.Contains("RenderCamera(av != null ? av.gameObject.layer : 0)") && l.Contains("CameraPick.World(") && l.Contains("CameraPick.Covered("), "camera pick by the teammate's layer");
        Expect(!System.IO.Directory.GetFiles(System.IO.Path.Combine(Root(), "src", "Plugin"), "*.cs").Any(f => f.EndsWith("PlayerLabels.cs") == false && System.IO.File.ReadAllText(f).Contains("WorldToScreenPoint(") && System.IO.File.ReadAllText(f).Contains("GUI.Label(") && System.IO.File.ReadAllText(f).Contains("NameTag")), "no other name tag projection in the plugin");
    }

    static void MoneyCatalogAudit()
    {
        var writers = new SortedSet<string>();
        foreach (var t in Types().Values)
            foreach (var m in t.Methods)
            {
                if (!m.HasBody) continue;
                foreach (var ins in m.Body.Instructions)
                {
                    var f = ins.Operand as FieldReference;
                    if (ins.OpCode == OpCodes.Stfld && f != null && f.Name == "moneyAm" && f.DeclaringType.Name == "PlayerScript") { writers.Add(t.FullName + "." + m.Name); break; }
                }
            }
        var known = new HashSet<string>(WalletPolicy.Writers.Select(w => w.Type + "." + w.Method));
        var missing = writers.Where(w => !known.Contains(w)).ToList();
        Info("original moneyAm writers " + writers.Count + ", classified " + known.Count + (missing.Count > 0 ? ", UNCLASSIFIED: " + string.Join(", ", missing) : ""));
        Expect(writers.Count >= 30, "scan found the writers (" + writers.Count + ")");
        Expect(missing.Count == 0, "every original money writer classified: " + string.Join(", ", missing));
        var stale = known.Where(k => !writers.Contains(k) && k != "SaveGame.LoadGame").ToList();
        Info("policy rows without a stfld writer (indirect / plumbing): " + (stale.Count == 0 ? "none" : string.Join(", ", stale)));
        foreach (var w in WalletPolicy.With(MoneyPolicy.Refuse)) Info("REFUSED on Player 2 (not shared): " + w.Type + "." + w.Method + " - " + w.Reason);
        foreach (var w in WalletPolicy.With(MoneyPolicy.HostTxn)) Expect(w.Reason.Contains("host transaction") || w.Reason.Contains("hbuy") || w.Reason.Contains("vbuy"), w.Type + "." + w.Method + " names its host transaction");
    }
}
