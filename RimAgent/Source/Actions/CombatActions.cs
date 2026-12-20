using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RimAgent.Core;
using RimAgent.Domain;
using RimAgent.Perception;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimAgent.Actions
{
    internal static class CombatActions
    {
        public static object Draft(PawnHandle handle, JsonElement body) => SetDraft(handle, true, JsonCodec.GetBool(body, "preview"));
        public static object Undraft(PawnHandle handle, JsonElement body) => SetDraft(handle, false, JsonCodec.GetBool(body, "preview"));

        private static object SetDraft(PawnHandle handle, bool value, bool preview)
        {
            if (!handle.CanActOnMap) return ActionResult.Fail(handle.CannotActReason());
            if (handle.Pawn.drafter == null) return ActionResult.Fail("pawn has no drafter");
            if (preview) return ActionResult.Ok("draft preview", new { preview, drafted = handle.Pawn.Drafted, requested = value });
            handle.Pawn.drafter.Drafted = value;
            bool drafted = handle.Pawn.Drafted;
            return drafted == value ? ActionResult.Ok(handle.Pawn.LabelShort + (drafted ? " drafted" : " undrafted"), new { drafted }) :
                ActionResult.Fail("game rejected draft change", new { drafted });
        }

        // Friendly pawns and their possessions remain protected regardless of diplomacy options.
        internal static string ProtectedReason(Thing t, bool allowNeutral = false)
        {
            if (t.Faction == Faction.OfPlayer) return "player";
            if (t is Pawn pawn && (pawn.IsPrisonerOfColony || pawn.IsSlaveOfColony)) return "colony custody";
            if (t.Faction?.PlayerRelationKind == FactionRelationKind.Ally) return "ally";
            if (allowNeutral) return null;
            if (t is Pawn p) return !ColonyQuery.IsHostilePawn(p) &&
                !(p.Faction == null && p.RaceProps?.Animal == true) ? "non-hostile pawn" : null;
            return t.Faction != null && !t.Faction.HostileTo(Faction.OfPlayer) ? "non-hostile faction" : null;
        }

        private static IEnumerable<Pawn> Hostiles(PawnOrders o) =>
            o.Map.mapPawns.AllPawnsSpawned.Where(t => !t.Dead && !t.Downed && ColonyQuery.IsHostilePawn(t) &&
                ProtectedReason(t) == null).OrderBy(t => t.Position.DistanceToSquared(o.Pawn.Position));

        public static object AttackRanged(PawnHandle handle, JsonElement body) =>
            PawnOrders.Run(handle, body, o => Attack(o, ranged: true));

        public static object AttackMelee(PawnHandle handle, JsonElement body) =>
            PawnOrders.Run(handle, body, o => Attack(o, ranged: false));

        private static object Attack(PawnOrders o, bool ranged)
        {
            Pawn p = o.Pawn;
            if (o.Strategy != "" && o.Strategy != "nearest") return ActionResult.Fail("expected strategy=nearest or targetId");
            if (o.Number("maxAttacks", 1) <= 0 || o.Number("expiryTicks", 1) <= 0)
                return ActionResult.Fail("maxAttacks and expiryTicks must be positive");
            string id = o.Text("targetId");
            bool manual = o.Flag("allowManualCastWeapons");
            bool allowNeutral = o.Flag("allowNeutral");
            string Protection(Thing t) => t == p ? "self" : ProtectedReason(t, allowNeutral);
            object Describe(Thing t)
            {
                Verb v = ranged && t != p ? p.TryGetAttackVerb(t, allowManualCastWeapons: manual) : null;
                return new
                {
                    targetId = t.ThingID, label = t.LabelShort, faction = t.Faction?.Name,
                    protection = Protection(t), distance = p.Position.DistanceTo(t.Position),
                    x = t.Position.x, z = t.Position.z, verb = v?.GetType().Name,
                    melee = v?.IsMeleeAttack, canHitNow = v?.CanHitTarget(t), drafted = p.Drafted,
                    reachable = p.CanReach(t, PathEndMode.Touch, o.MaxDanger)
                };
            }
            if (id == "" && (o.Preview || o.Strategy == ""))
            {
                var data = o.Page(Hostiles(o).ToList(), Describe);
                return o.Preview ? ActionResult.Ok("hostile targets", data) :
                    ActionResult.Fail("specify targetId or strategy=nearest", data);
            }
            Thing target = id.Length > 0 ? o.Map.listerThings.AllThings.FirstOrDefault(t => t.Spawned && t.ThingID == id) :
                Hostiles(o).FirstOrDefault();
            if (target == null) return ActionResult.Fail(id == "" ? "no hostile targets on map" : "targetId not found on map: " + id);
            if (o.Preview) return ActionResult.Ok("attack preview", Describe(target));
            string protectedBy = Protection(target);
            if (protectedBy != null)
                return ActionResult.Fail("safety_block: refusing to attack " + protectedBy + " (" + target.LabelShort + ")", Describe(target));
            if (target is Pawn tp && tp.Dead) return ActionResult.Fail("target is already dead");
            if (p.WorkTagIsDisabled(WorkTags.Violent)) return ActionResult.Fail("pawn cannot perform violent work");
            Verb verb = ranged ? p.TryGetAttackVerb(target, allowManualCastWeapons: manual) : null;
            if (ranged && (verb == null || verb.IsMeleeAttack))
                return ActionResult.Fail(verb == null ? "no available ranged verb" : "game selected a melee verb", Describe(target));
            Job job = JobMaker.MakeJob(ranged ? JobDefOf.AttackStatic : JobDefOf.AttackMelee, target);
            if (ranged)
            {
                job.verbToUse = verb;
                if (o.Has("endIfCantShootTargetFromCurPos"))
                    job.endIfCantShootTargetFromCurPos = o.Flag("endIfCantShootTargetFromCurPos");
                if (o.Has("maxAttacks")) job.maxNumStaticAttacks = o.Number("maxAttacks");
            }
            else if (o.Has("maxAttacks")) job.maxNumMeleeAttacks = o.Number("maxAttacks");
            if (o.Has("expiryTicks")) job.expiryInterval = o.Number("expiryTicks");
            return o.Submit(job, new
            {
                targetId = target.ThingID, target = target.LabelShort, mode = ranged ? "ranged" : "melee",
                verb = verb?.GetType().Name, maxAttacks = ranged ? job.maxNumStaticAttacks : job.maxNumMeleeAttacks,
                expiryTicks = job.expiryInterval, job.endIfCantShootTargetFromCurPos
            });
        }

        public static object HuntAnimal(Map map, PawnHandle handle, JsonElement body)
        {
            string id = JsonCodec.GetStr(body, "targetId").Trim();
            Pawn animal = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => !p.Dead && p.ThingID == id);
            if (animal == null) return ActionResult.Fail("wild animal not found: " + id);
            if (animal.RaceProps?.Animal != true || animal.Faction != null || ProtectedReason(animal) != null)
                return ActionResult.Fail("target is not a huntable wild animal: " + animal.LabelShort);
            string mode = JsonCodec.GetStr(body, "huntMode", "designate");
            bool designated = map.designationManager.DesignationOn(animal, DesignationDefOf.Hunt) != null;
            if (JsonCodec.GetBool(body, "preview"))
                return ActionResult.Ok("hunt options", new { targetId = id, designated, modes = new[] { "designate", "job" },
                    canOrderPawn = handle?.CanActOnMap == true && handle.MapHeld == map });
            if (mode == "designate")
            {
                if (!designated) map.designationManager.AddDesignation(new Designation(animal, DesignationDefOf.Hunt));
                return ActionResult.Ok("designated hunt on " + animal.LabelShort, new { targetId = id, mode, alreadyDesignated = designated });
            }
            if (mode != "job") return ActionResult.Fail("huntMode must be designate or job");
            return PawnOrders.Run(handle, body, o =>
            {
                if (o.Map != map || !designated) return ActionResult.Fail("native hunt job requires a designation on the pawn's map");
                Pawn p = o.Pawn;
                if (p.WorkTagIsDisabled(WorkTags.Violent) || p.WorkTypeIsDisabled(WorkTypeDefOf.Hunting))
                    return ActionResult.Fail("pawn cannot hunt");
                var giver = new WorkGiver_HunterHunt();
                if (giver.ShouldSkip(p, forced: true) || !giver.HasJobOnThing(p, animal, forced: true))
                    return ActionResult.Fail("native hunt work unavailable; check weapon, reservations and firing positions");
                return o.Submit(giver.JobOnThing(p, animal, forced: true), new { targetId = id, mode });
            });
        }

        public static object EquipWeapon(PawnHandle handle, JsonElement body) => PawnOrders.Run(handle, body, o =>
        {
            if (o.Pawn.equipment == null) return ActionResult.Fail("pawn has no equipment tracker");
            var weapons = o.Map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon)
                .Where(t => t.def.IsWeapon && t.TryGetComp<CompEquippable>() != null);
            if (!o.Select(weapons, "no reachable weapon matching selection", out Thing item, out object result)) return result;
            return o.Submit(JobMaker.MakeJob(JobDefOf.Equip, item), new { thingId = item.ThingID, weapon = item.LabelShort }, item);
        });

        public static object DropWeapon(PawnHandle handle, JsonElement body) => PawnOrders.Run(handle, body, o =>
        {
            Pawn p = o.Pawn;
            if (p.equipment == null) return ActionResult.Fail("pawn has no equipment tracker");
            var items = p.equipment.AllEquipmentListForReading;
            ThingWithComps held = p.equipment.Primary;
            if (o.Preview || o.Has("thingId") || o.Has("keyword") || items.Count > 1)
            {
                if (!o.Select(items, "no such equipped weapon", out Thing item, out object result, held: true)) return result;
                held = (ThingWithComps)item;
            }
            if (held == null) return ActionResult.Ok("no weapon equipped");
            bool forbid = o.Flag("forbid");
            Thing dropped;
            string id = held.ThingID;
            if (o.HasCell)
            {
                if (!o.CanDropAt(o.Cell)) return ActionResult.Fail("drop cell must be an accessible adjacent cell or the pawn's own cell");
                if (!held.holdingOwner.TryDrop(held, o.Cell, o.Map, ThingPlaceMode.Direct, out dropped))
                    return ActionResult.Fail("cannot place weapon at the requested cell");
                dropped?.SetForbidden(forbid, false);
            }
            else
            {
                if (!p.equipment.TryDropEquipment(held, out var result, p.Position, forbid))
                    return ActionResult.Fail("failed to drop weapon");
                dropped = result;
            }
            return ActionResult.Ok("dropped weapon", new { thingId = id, droppedId = dropped?.ThingID,
                x = dropped?.Position.x, z = dropped?.Position.z, forbidden = dropped?.IsForbidden(p) });
        });

        public static object TakeCover(PawnHandle handle, JsonElement body) =>
            PawnOrders.Run(handle, body, o => Position(o, cover: true));

        public static object Retreat(PawnHandle handle, JsonElement body) =>
            PawnOrders.Run(handle, body, o => Position(o, cover: false));

        private static object Position(PawnOrders o, bool cover)
        {
            Pawn p = o.Pawn;
            string id = o.Text("targetId");
            Pawn reference = id == "" ? null : o.Map.mapPawns.AllPawnsSpawned.FirstOrDefault(t => t.ThingID == id);
            if (id != "" && (reference == null || reference.Dead || reference.Downed))
                return ActionResult.Fail("reference targetId missing, dead or downed: " + id);
            if (o.HasCell)
            {
                if (o.Strategy != "") return ActionResult.Fail("use either an exact cell or a strategy");
                if (!o.Cell.InBounds(o.Map)) return ActionResult.Fail("cell out of bounds");
                return o.Preview ? CellChoices(o, o.Cell, 0, reference) : PawnActions.Walk(o, o.Cell, reference);
            }
            int radius = o.Number(cover ? "radius" : "distance", 12);
            if (radius <= 0) return ActionResult.Fail("radius and distance must be positive");
            if (!cover && o.Strategy == "base" && reference == null)
            {
                // The estimated centre may be inside furniture, rock or a wall.
                IntVec3 center = ColonyQuery.ComputeBaseCenter(o.Map);
                int search = Math.Min(radius, 12);
                if (o.Preview) return CellChoices(o, center, search, null);
                foreach (IntVec3 c in Around(o.Map, center, search).OrderBy(c => c.DistanceToSquared(center)))
                    if (o.CanGo(c)) return PawnActions.Walk(o, c);
                return ActionResult.Fail("no reachable cell near base center; preview cells or specify x,z",
                    new { x = center.x, z = center.z, radius = search, maxDanger = o.MaxDanger.ToString() });
            }
            if (o.Preview || o.Strategy == "")
                return CellChoices(o, p.Position, radius, reference, requireSelection: !o.Preview);
            if (cover && o.Strategy == "bestcover")
            {
                foreach (IntVec3 c in Around(o.Map, p.Position, radius).Where(c => c.Standable(o.Map))
                    .OrderByDescending(c => Cover(o.Map, c, reference)).ThenBy(c => c.DistanceToSquared(p.Position)))
                    if (o.CanGo(c)) return PawnActions.Walk(o, c, reference);
                return ActionResult.Fail("no reachable cover cell");
            }
            if (!cover && o.Strategy == "away" && reference != null)
            {
                float distance = p.Position.DistanceTo(reference.Position);
                if (distance == 0) return ActionResult.Fail("reference overlaps the pawn; choose an exact cell");
                double x = p.Position.x + Math.Round((p.Position.x - reference.Position.x) * (double)radius / distance);
                double z = p.Position.z + Math.Round((p.Position.z - reference.Position.z) * (double)radius / distance);
                if (x < 0 || z < 0 || x >= o.Map.Size.x || z >= o.Map.Size.z)
                    return ActionResult.Fail("retreat destination out of bounds; preview candidates or specify x,z");
                return PawnActions.Walk(o, new IntVec3((int)x, 0, (int)z), reference);
            }
            return ActionResult.Fail(cover ? "use x,z or strategy=bestCover" :
                "use x,z, strategy=away with targetId, or strategy=base without a target");
        }

        private static float Cover(Map map, IntVec3 cell, Thing reference) => reference == null
            ? CoverUtility.TotalSurroundingCoverScore(cell, map)
            : CoverUtility.CalculateOverallBlockChance(cell, reference.Position, map);

        private static IEnumerable<IntVec3> Around(Map map, IntVec3 origin, int radius)
        {
            // Enumerate only map cells. A large requested radius cannot overflow
            // GenRadial's precomputed table or allocate an unbounded search area.
            int extent = Math.Min(Math.Max(map.Size.x, map.Size.z), radius);
            foreach (IntVec3 c in CellRect.CenteredOn(origin, extent).ClipInsideMap(map))
                if (c.DistanceToSquared(origin) <= (long)radius * radius) yield return c;
        }

        internal static object CellChoices(PawnOrders o, IntVec3 origin, int radius, Thing reference, bool requireSelection = false)
        {
            if (radius < 0) return ActionResult.Fail("radius must be nonnegative");
            var cells = Around(o.Map, origin, radius).OrderBy(c => c.DistanceToSquared(origin)).ToList();
            var data = new
            {
                targetId = reference?.ThingID, radius, maxDanger = o.MaxDanger.ToString(),
                cells = o.Page(cells, c => new
                {
                    x = c.x, z = c.z, distance = c.DistanceTo(o.Pawn.Position), distanceToTarget = reference?.Position.DistanceTo(c),
                    standable = c.Standable(o.Map), reachable = o.CanGo(c), danger = c.GetDangerFor(o.Pawn, o.Map).ToString(),
                    cover = Cover(o.Map, c, reference)
                })
            };
            return requireSelection ? ActionResult.Fail("choose x,z or specify a strategy", data) :
                ActionResult.Ok("cell candidates", data);
        }
    }
}
