using System;
using System.Text.Json;
using HarmonyLib;
using RimAgent.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimAgent.Actions
{
    // FloatMenuOption.Chosen only controls the selection sound. Native options
    // submit jobs themselves. Scope the queue flag and the target check to the
    // synchronous callback for this pawn, never to unrelated player orders.
    [HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.TryTakeOrderedJob))]
    internal sealed class MenuOrderScope : IDisposable
    {
        [ThreadStatic] private static MenuOrderScope active;
        private readonly MenuOrderScope previous;
        private readonly Pawn pawn;
        private readonly bool allowNeutral;
        private readonly bool queue;
        internal string Failure { get; private set; }

        internal MenuOrderScope(Pawn pawn, JsonElement body)
        {
            this.pawn = pawn;
            allowNeutral = JsonCodec.GetNullableBool(body, "allowNeutral") == true;
            queue = JsonCodec.GetNullableBool(body, "queue") == true;
            previous = active;
            active = this;
        }

        public void Dispose() => active = previous;

        private static bool Prefix(Pawn_JobTracker __instance, Job job, ref bool requestQueueing, ref bool __result)
        {
            var scope = active;
            if (scope == null || job == null) return true;
            if (__instance != scope.pawn.jobs)
            {
                scope.Failure = "safety_block: menu would order a different pawn";
                __result = false;
                return false;
            }

            if (job.def == JobDefOf.AttackMelee || job.def == JobDefOf.AttackStatic || job.def == JobDefOf.Hunt)
            {
                Thing target = job.targetA.Thing;
                string protection = target == null ? null : CombatActions.ProtectedReason(target, scope.allowNeutral);
                if (target == null && job.targetA.Cell.InBounds(scope.pawn.Map))
                {
                    foreach (Thing t in scope.pawn.Map.thingGrid.ThingsListAtFast(job.targetA.Cell))
                    {
                        protection = CombatActions.ProtectedReason(t, scope.allowNeutral);
                        if (protection != null) { target = t; break; }
                    }
                }
                if (protection != null)
                {
                    scope.Failure = "safety_block: refusing attack on " + protection + " " + target.ThingID;
                    __result = false;
                    return false;
                }
            }
            if (scope.queue) requestQueueing = true;
            return true;
        }
    }

    // A queued comms job receives a fresh driver when it actually starts.
    // Register the completion callback only on that driver, not a reservation probe.
    [HarmonyPatch(typeof(JobDriver_UseCommsConsole), nameof(JobDriver_UseCommsConsole.TryMakePreToilReservations))]
    internal static class QueuedCommsPatch
    {
        private static void Postfix(JobDriver_UseCommsConsole __instance, bool __result)
        {
            if (__result && __instance.pawn?.jobs?.curDriver == __instance)
                InteractionActions.TrackCurrent(__instance.pawn);
        }
    }
}
