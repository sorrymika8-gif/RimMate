using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimAgent.Actions
{
    // GetOptions probes work givers before the caller has selected any option.
    // Only protect that synchronous probe, never normal menus or chosen callbacks.
    internal static class MenuCandidates
    {
        [ThreadStatic] private static Dictionary<Bill_Production, bool> pauseStates;

        internal static List<FloatMenuOption> Read(Pawn pawn, IntVec3 cell)
        {
            var previous = pauseStates;
            pauseStates = new Dictionary<Bill_Production, bool>();
            try
            {
                return FloatMenuMakerMap.GetOptions(new List<Pawn> { pawn }, cell.ToVector3Shifted(), out _);
            }
            finally
            {
                var changes = pauseStates;
                pauseStates = previous;
                foreach (var entry in changes) entry.Key.paused = entry.Value;
            }
        }

        // Removing bills would also invoke Notify_BillDeleted, which cannot be
        // undone by restoring a collection after the fact.
        [HarmonyPatch(typeof(BillStack), nameof(BillStack.RemoveIncompletableBills))]
        private static class SkipRemoval
        {
            private static bool Prefix() => pauseStates == null;
        }

        // AnyShouldDoNow runs before RemoveIncompletableBills. Its native pause
        // calculation is needed to generate correct options, but must not persist.
        [HarmonyPatch(typeof(Bill_Production), nameof(Bill_Production.ShouldDoNow))]
        private static class CapturePause
        {
            private static void Prefix(Bill_Production __instance) =>
                pauseStates?.TryAdd(__instance, __instance.paused);
        }
    }
}
