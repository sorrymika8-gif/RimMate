using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using System.Text.Json;
using RimAgent.Core;
using RimAgent.Domain;
using RimWorld;
using Verse;

namespace RimAgent.Actions
{
    // Use RimWorld's local order path so warmup,
    // resource costs, confirmations and interruption work the same as a player cast.
    internal static class AbilityActions
    {
        private static readonly MethodInfo FlameCells = AccessTools.Method(typeof(CompAbilityEffect_FireSpew), "AffectedCells");
        private static readonly FieldInfo SelectedTarget = AccessTools.Field(typeof(CompAbilityEffect_WithDest), "selectedTarget");
        private static readonly MethodInfo Affected = AccessTools.Method(typeof(Ability), "GetAffectedTargets");
        private static readonly ConditionalWeakTable<Ability, CastProof> Orders = new();

        // Casting is asynchronous. A later inspect_gizmos rechecks the same
        // ability instance, without issuing a second order or writing the save.
        private sealed class CastProof
        {
            public readonly string Id = Guid.NewGuid().ToString("N");
            public int Tick;
            public int Charges;
            public int Cooldown;
            public LocalTargetInfo Target;
            public string Window;
            public System.WeakReference<Window> Confirmation;
            public bool Activated;
            public bool Queued;

            public object Read(Ability ability)
            {
                Activated |= ability.lastCastTick > Tick ||
                    ability.UsesCharges && ability.RemainingCharges < Charges || ability.CooldownTicksRemaining > Cooldown;
                Queued = ability.pawn?.jobs?.AllJobs().Any(j => j.ability == ability && j.targetA == Target) == true;
                bool pendingWindow = Confirmation != null && Confirmation.TryGetTarget(out var w) && Find.WindowStack.IsOpen(w);
                return new
                {
                    orderId = Id, submittedAtLastCastTick = Tick, chargesBefore = Charges, activated = Activated,
                    queued = Queued, openedWindow = Window, windowStillOpen = pendingWindow,
                    state = Activated ? "activated" : Queued ? "queued" : pendingWindow ? "window_open" : "pending_verification"
                };
            }
        }

        private static string Unsupported(Ability ability)
        {
            if (ability.def.targetWorldCell) return "world target requires the world targeting interface";
            if (!(ability.verb is Verb_CastAbility)) return "custom verb has no local casting adapter";
            if (ability.verb.DestinationSelector != null &&
                (!(ability.verb.DestinationSelector is CompAbilityEffect_WithDest) || SelectedTarget == null))
                return "custom destination selector has no local adapter";
            return null;
        }

        public static object Describe(Ability ability)
        {
            if (ability?.def == null) return null;
            Verb verb = ability.verb;
            return new
            {
                def = ability.def.defName,
                targetRequired = ability.def.targetRequired,
                targetCount = !ability.def.targetRequired ? 0 : verb?.DestinationSelector == null ? 1 : 2,
                targeting = ability.def.targetWorldCell ? "world" : !ability.def.targetRequired ? "self" :
                    verb?.DestinationSelector == null ? "local" : "local_then_destination",
                unsupportedReason = Unsupported(ability),
                effects = ability.EffectComps.Select(c => c.GetType().Name).ToArray(),
                lastOrder = Orders.TryGetValue(ability, out var proof) ? proof.Read(ability) : null,
                worldTarget = ability.def.targetWorldCell,
                canTargetLocations = verb?.targetParams?.canTargetLocations,
                canTargetPawns = verb?.targetParams?.canTargetPawns,
                canTargetBuildings = verb?.targetParams?.canTargetBuildings,
                hostile = ability.def.hostile,
                range = verb?.EffectiveRange,
                effectRadius = EffectRadius(ability.def),
                warmupSeconds = verb?.verbProps?.warmupTime,
                remainingCharges = ability.UsesCharges ? (int?)ability.RemainingCharges : null,
                maxCharges = ability.UsesCharges ? (int?)ability.maxCharges : null,
                cooldownTicksRemaining = ability.CooldownTicksRemaining,
                casting = ability.Casting,
                lastCastTick = ability.lastCastTick,
            };
        }

        public static bool HasTarget(JsonElement body) =>
            JsonCodec.TryGetPropCI(body, "x", out _) || JsonCodec.TryGetPropCI(body, "z", out _) ||
            JsonCodec.TryGetPropCI(body, "targetId", out _) || HasDestination(body);

        private static bool HasDestination(JsonElement body) =>
            JsonCodec.TryGetPropCI(body, "destX", out _) || JsonCodec.TryGetPropCI(body, "destZ", out _) ||
            JsonCodec.TryGetPropCI(body, "destId", out _);

        public static object Cast(Map map, PawnHandle handle, Thing owner, Command_Ability command,
            int index, string label, JsonElement body)
        {
            Ability ability = command.Ability;
            if (handle == null || !handle.CanActOnMap)
                return ActionResult.Fail(handle?.CannotActReason() ?? "no bound pawn");
            Pawn caster = handle.Pawn;
            if (owner != caster || command.Pawn != caster || ability?.pawn != caster)
                return ActionResult.Fail("safety_block: button owner, command pawn and ability caster must match the bound pawn");
            if (caster.Map != map || !PawnResolver.IsPlayerColonist(caster))
                return ActionResult.Fail("safety_block: caster must be a player colonist on the selected map");
            string unsupported = Unsupported(ability);
            if (unsupported != null) return ActionResult.Fail(unsupported, Describe(ability));
            var verb = (Verb_CastAbility)ability.verb;
            if (ability.Casting || !ability.CanQueueCast)
                return ActionResult.Fail("ability is busy or cannot be queued", Describe(ability));
            LocalTargetInfo target = caster, destination = LocalTargetInfo.Invalid;
            if (ability.def.targetRequired)
            {
                if (!TryTarget(map, body, out target, out string error)) return ActionResult.Fail(error);
            }
            else if (HasTarget(body)) return ActionResult.Fail("this ability takes no target; omit targetId, x and z");

            var selector = verb.DestinationSelector as CompAbilityEffect_WithDest;
            if (selector != null)
            {
                if (!TryTarget(map, body, out destination, out string error, second: true))
                    return ActionResult.Fail("provide destId or destX and destZ: " + error);
            }
            else if (HasDestination(body)) return ActionResult.Fail("this ability takes no second target");

            bool fogged = target.Cell.Fogged(map);
            bool allowNeutral = JsonCodec.GetNullableBool(body, "allowNeutral") == true;
            string danger = CheckEffects(map, ability, target, allowNeutral, out var safety);
            if (danger != null) return ActionResult.Fail("safety_block: " + danger, new { fogged, safety });
            if (ability.def.targetRequired)
            {
                if (verb.targetParams == null || !verb.targetParams.CanTarget(target.ToTargetInfo(map), verb))
                    return ActionResult.Fail("invalid target type; check ability target parameters in inspect_gizmos", new { fogged });
                if (!verb.ValidateTarget(target, false))
                    return ActionResult.Fail("ability rejected target; check visibility, range and restrictions", new { fogged });
            }
            if (selector != null)
            {
                // SetTarget only stores the first point. Restore it even after
                // validation failure so no player targeting state is left behind.
                var saved = (LocalTargetInfo)SelectedTarget.GetValue(selector);
                try
                {
                    selector.SetTarget(target);
                    if (!selector.targetParams.CanTarget(destination.ToTargetInfo(map), selector) ||
                        !selector.ValidateTarget(destination, false))
                        return ActionResult.Fail("ability rejected destination", new { fogged = destination.Cell.Fogged(map) });
                }
                finally { selector.SetTarget(saved); }
            }

            if (JsonCodec.GetNullableBool(body, "preview") == true)
                return ActionResult.Ok("cast preview", new { index, label, fogged, safety, ability = Describe(ability) });

            Window[] windows = Find.WindowStack.Windows.ToArray();
            var proof = new CastProof
            {
                Tick = ability.lastCastTick, Target = target, Charges = ability.RemainingCharges, Cooldown = ability.CooldownTicksRemaining
            };
            using (var scope = new MenuOrderScope(caster, body))
            {
                if (ability.def.targetRequired && selector == null) verb.OrderForceTarget(target);
                else ability.QueueCastingJob(target, destination);
                if (scope.Failure != null) return ActionResult.Fail(scope.Failure);
            }
            Window added = Find.WindowStack.Windows.LastOrDefault(w => !windows.Contains(w));
            if (added != null)
            {
                proof.Window = added.GetType().Name;
                proof.Confirmation = new System.WeakReference<Window>(added);
            }
            Orders.Remove(ability);
            Orders.Add(ability, proof);
            var order = proof.Read(ability);
            return ActionResult.Ok(proof.Activated ? "activated " + label : proof.Queued ? "ordered cast of " + label :
                "cast submitted; verify lastOrder in inspect_gizmos before retrying", new
            {
                index, label, thingId = caster.ThingID, targetId = target.Thing?.ThingID, fogged, safety, order,
                x = target.Cell.x, z = target.Cell.z, queued = proof.Queued, activated = proof.Activated,
                destX = destination.IsValid ? (int?)destination.Cell.x : null,
                destZ = destination.IsValid ? (int?)destination.Cell.z : null, ability = Describe(ability)
            });
        }

        private static bool TryTarget(Map map, JsonElement body, out LocalTargetInfo target, out string error, bool second = false)
        {
            target = LocalTargetInfo.Invalid;
            error = second ? "missing destination" : "provide targetId or a complete integer x/z pair";
            bool hasX = JsonCodec.TryGetPropCI(body, second ? "destX" : "x", out JsonElement x);
            bool hasZ = JsonCodec.TryGetPropCI(body, second ? "destZ" : "z", out JsonElement z);
            if (hasX || hasZ)
            {
                if (x.ValueKind != JsonValueKind.Number || z.ValueKind != JsonValueKind.Number ||
                    !x.TryGetInt32(out int cx) || !z.TryGetInt32(out int cz)) return false;
                target = new IntVec3(cx, 0, cz);
                if (!target.Cell.InBounds(map)) { error = "ability target out of bounds"; return false; }
            }
            if (!JsonCodec.TryGetPropCI(body, second ? "destId" : "targetId", out _)) return target.IsValid;
            string id = JsonCodec.GetStr(body, second ? "destId" : "targetId", "").Trim();
            if (id.Length == 0) return false;
            Thing thing = map.listerThings.AllThings.FirstOrDefault(t => t.Spawned && t.ThingID == id);
            if (thing == null) { error = "targetId not found on map: " + id; return false; }
            if (hasX && target.Cell != thing.Position)
            {
                error = "targetId is not at the provided x/z; inspect its current position";
                return false;
            }
            target = thing;
            return true;
        }

        // Some abilities have no Ability_EffectRadius stat but launch an explosive
        // projectile. A cell order must not bypass protection by targeting the ground.
        private static float EffectRadius(AbilityDef def)
        {
            float radius = Math.Max(def.EffectRadius, ProjectileRadius(def.verbProperties?.defaultProjectile));
            if (def.comps != null)
                foreach (var comp in def.comps)
                {
                    if (comp is CompProperties_AbilityLaunchProjectile launch)
                        radius = Math.Max(radius, ProjectileRadius(launch.projectileDef));
                    if (comp is CompProperties_AbilityExplosion blast)
                        radius = Math.Max(radius, blast.explosionRadius + (blast.applyDamageToExplosionCellsNeighbors ? MathF.Sqrt(2) : 0));
                }
            return radius;
        }

        private static float ProjectileRadius(ThingDef def)
        {
            var p = def?.projectile;
            return p == null ? 0 : p.explosionRadius + (p.applyDamageToExplosionCellsNeighbors ? MathF.Sqrt(2) : 0);
        }

        private static string CheckEffects(Map map, Ability ability, LocalTargetInfo target, bool allowNeutral,
            out List<object> safety)
        {
            var report = new List<object>();
            safety = report;
            string Inspect(Thing thing, string source)
            {
                if (thing == null) return null;
                string protection = CombatActions.ProtectedReason(thing, allowNeutral);
                if (protection == null) return null;
                report.Add(new { source, protection, thingId = thing.ThingID, label = thing.LabelShort, faction = thing.Faction?.Name });
                return protection + " in " + source + ": " + thing.LabelShort;
            }
            string Area(IntVec3 center, float radius, string source)
            {
                report.Add(new { source, x = center.x, z = center.z, radius, estimated = true });
                if (!float.IsFinite(radius) || radius < 0) return "cannot check non-finite or negative effect radius";
                IEnumerable<Thing> things = radius < GenRadial.MaxRadialPatternRadius
                    ? GenRadial.RadialDistinctThingsAround(center, map, radius, true)
                    : map.listerThings.AllThings.Where(t => t.Spawned && t.OccupiedRect().ClosestCellTo(center).DistanceTo(center) <= radius);
                foreach (Thing t in things)
                {
                    string issue = Inspect(t, source);
                    if (issue != null) return issue;
                }
                return null;
            }

            bool projectile = ability.def.verbProperties?.defaultProjectile != null;
            float blastRadius = ProjectileRadius(ability.def.verbProperties?.defaultProjectile);
            bool shapeChecked = false;
            foreach (var effect in ability.EffectComps)
            {
                if (effect is CompAbilityEffect_FireSpew flame)
                {
                    shapeChecked = true;
                    if (!(FlameCells?.Invoke(flame, new object[] { target }) is List<IntVec3> affected))
                        return "cannot inspect flame path";
                    var cells = affected.ToArray();
                    report.Add(new { source = "flame path", cells = cells.Length, aiRecommendation = flame.AICanTargetNow(target) });
                    foreach (IntVec3 cell in cells)
                        if (cell.InBounds(map))
                            foreach (Thing thing in cell.GetThingList(map))
                            {
                                string issue = Inspect(thing, "flame path");
                                if (issue != null) return issue;
                            }
                }
                if (effect.props is CompProperties_AbilityExplosion blast)
                {
                    shapeChecked = true;
                    // The vanilla explosion component calls DoExplosion at the caster.
                    string issue = Area(ability.pawn.Position, blast.explosionRadius +
                        (blast.applyDamageToExplosionCellsNeighbors ? MathF.Sqrt(2) : 0), "caster explosion");
                    if (issue != null) return issue;
                }
                if (effect.props is CompProperties_AbilityLaunchProjectile launch)
                {
                    projectile = true;
                    blastRadius = Math.Max(blastRadius, ProjectileRadius(launch.projectileDef));
                }
            }
            if (!projectile && !ability.def.hostile) return null;
            if (ability.def.targetRequired && target.HasThing)
            {
                string issue = Inspect(target.Thing, "direct target");
                if (issue != null) return issue;
            }
            if (projectile && (blastRadius > 0 || !target.HasThing))
            {
                string issue = Area(target.Cell, blastRadius, "projectile impact");
                if (issue != null) return issue;
                shapeChecked = true;
            }
            // A no-target cast uses the caster as an order anchor. Only actual
            // effect targets or splash cells establish who can be hit.
            if (ability.def.HasAreaOfEffect && ability.def.canUseAoeToGetTargets &&
                ability.def.EffectRadius < GenRadial.MaxRadialPatternRadius &&
                Affected?.Invoke(ability, new object[] { target }) is IEnumerable<LocalTargetInfo> targets)
            {
                shapeChecked = true;
                report.Add(new { source = "native affected targets", estimated = false });
                foreach (LocalTargetInfo local in targets)
                {
                    string issue = Inspect(local.Thing, "native affected targets");
                    if (issue != null) return issue;
                }
            }
            if (!shapeChecked && (ability.def.EffectRadius > 0 || !target.HasThing))
                return Area(target.Cell, ability.def.EffectRadius, "estimated effect area");
            if (!shapeChecked && !ability.def.targetRequired)
                report.Add(new { source = "self order anchor", estimated = true, unknownCustomEffects = true });
            return null;
        }
    }
}
