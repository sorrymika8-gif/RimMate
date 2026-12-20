using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimMate.Core
{
    // Scribe resolves the stored defName before agents or pawn bindings exist.
    // Translate only missing legacy references, never register a duplicate xenotype.
    [HarmonyPatch(typeof(BackCompatibility), nameof(BackCompatibility.BackCompatibleDefName))]
    internal static class XenotypeSaveCompatibility
    {
        private const string LegacyName = "RimAgent_AI_Xenotype";
        internal const string CurrentName = "RimMate_AI_Xenotype";

        public static void Postfix(Type defType, string defName, bool forDefInjections, ref string __result)
        {
            if (defType != typeof(XenotypeDef) || forDefInjections ||
                defName != LegacyName || __result != LegacyName) return;
            if (DefDatabase<XenotypeDef>.GetNamedSilentFail(LegacyName) == null &&
                DefDatabase<XenotypeDef>.GetNamedSilentFail(CurrentName) != null)
                __result = CurrentName;
        }
    }
}
