// W11.2 (T2) remote context shared by the NER adapters whose original AI binds ONE PlayerScript (residents / dogs / guards: AI;
// phase 4: SidewalkAI, PolicemanAI, CopCar). While the simulating PC runs an original method of an NPC for the OTHER player (the
// NPC's selected target, NerTargets), the adapter swaps the player inputs (AI.player = the teammate's avatar, PlayerScript
// perception bools from the teammate's snapshot) and queues player-side calls as NerConsequences. 0.38.1 left the reads
// `ldfld X::PS ; callvirt Component::get_transform` untouched - the original measured / looked at / remembered the position of
// the simulating PC's own player inside the remote context (AI.Update IL_1050 / IL_108e playerAbove, IL_12da ray_look_at.ToLook,
// IL_14df heardPos, IL_27cf / IL_2a73 RotateTowardsCaught; HeardSound IL_00d5; EscapeHomeAndCallCops IL_00cf). The transpiler
// replaces exactly that call with PsTransform(PS): inside a context the teammate's avatar transform, outside identical to the
// original (ps.transform).
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TS2MP.Plugin
{
    internal static class NerContext
    {
        internal static int Depth;           // > 0 while an original method runs for the remote target
        internal static byte Actor;          // that target's player slot
        internal static ulong Key;           // the NER entity
        internal static Transform Avatar;    // the target's avatar on this PC
        internal static long Redirects;
        static int _sites;

        internal static Transform PsTransform(Component ps)
        {
            if (Depth > 0 && Avatar != null) { Redirects++; return Avatar; }
            return ps.transform;
        }

        static readonly MethodInfo _getTransform = AccessTools.PropertyGetter(typeof(Component), "transform");
        static readonly MethodInfo _redirect = AccessTools.Method(typeof(NerContext), "PsTransform");

        static IEnumerable<CodeInstruction> PsTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);
            for (int i = 1; i < list.Count; i++)
            {
                var m = list[i].operand as MethodInfo; var f = list[i - 1].operand as FieldInfo;
                if (m == null || f == null || list[i].opcode != OpCodes.Callvirt || m != _getTransform || list[i - 1].opcode != OpCodes.Ldfld || f.Name != "PS") continue;
                list[i].opcode = OpCodes.Call; list[i].operand = _redirect; _sites++;   // labels / blocks of the instruction are kept
            }
            return list;
        }

        // Patches the named methods of t; returns the number of PS.transform reads redirected (IL-verified counts are logged).
        internal static int Patch(Harmony h, Type t, params string[] methods)
        {
            int before = _sites;
            var tr = new HarmonyMethod(AccessTools.Method(typeof(NerContext), "PsTranspiler"));
            foreach (var n in methods)
            {
                var mi = AccessTools.Method(t, n, Type.EmptyTypes);
                if (mi != null) h.Patch(mi, transpiler: tr);
            }
            return _sites - before;
        }
    }
}
