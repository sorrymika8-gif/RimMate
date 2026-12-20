using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RimAgent.Core;
using RimAgent.Domain;
using RimAgent.Events;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimAgent.Actions
{
    internal static class PawnActions
    {
        public static object MoveTo(PawnHandle handle, JsonElement body) => PawnOrders.Run(handle, body, o =>
        {
            if (!o.Cell.InBounds(o.Map)) return ActionResult.Fail("cell out of bounds");
            if (o.Preview)
                return CombatActions.CellChoices(o, o.Cell, o.Number("radius"), null);
            return Walk(o, o.Cell);
        });

        internal static object Walk(PawnOrders o, IntVec3 cell, Thing reference = null)
        {
            if (!o.CanGo(cell)) return ActionResult.Fail("destination is not standable or reachable; preview nearby cells",
                new { x = cell.x, z = cell.z, maxDanger = o.MaxDanger.ToString() });
            return o.Submit(JobMaker.MakeJob(JobDefOf.Goto, cell),
                new { x = cell.x, z = cell.z, targetId = reference?.ThingID });
        }

        public static object HaulTo(PawnHandle handle, JsonElement body) => PawnOrders.Run(handle, body, o =>
        {
            if ((!o.Preview || o.HasCell) && !o.CanGo(o.Cell))
                return ActionResult.Fail("destination cell invalid or impassable");
            return PickUp(o, JobDefOf.HaulToCell);
        });

        public static object WearApparel(PawnHandle handle, JsonElement body) => PawnOrders.Run(handle, body, o =>
        {
            if (o.Pawn.apparel == null) return ActionResult.Fail("pawn has no apparel tracker");
            var source = o.Map.listerThings.ThingsInGroup(ThingRequestGroup.Apparel).OfType<Apparel>();
            if (!o.Select(source, "no reachable apparel matching selection", out Thing item, out object result))
                return result;
            return o.Submit(JobMaker.MakeJob(JobDefOf.Wear, item),
                new { thingId = item.ThingID, apparel = item.LabelShort }, item);
        });

        public static object DropApparel(PawnHandle handle, JsonElement body) => PawnOrders.Run(handle, body, o =>
        {
            if (o.Pawn.apparel == null) return ActionResult.Fail("pawn has no apparel tracker");
            if (!o.Select(o.Pawn.apparel.WornApparel, "pawn is not wearing apparel matching selection",
                out Thing item, out object result, held: true)) return result;
            return o.Submit(JobMaker.MakeJob(JobDefOf.RemoveApparel, item),
                new { thingId = item.ThingID, apparel = item.LabelShort });
        });

        public static object TakeToInventory(PawnHandle handle, JsonElement body) =>
            PawnOrders.Run(handle, body, o => PickUp(o, JobDefOf.TakeInventory));

        private static object PickUp(PawnOrders o, JobDef def)
        {
            bool haul = def == JobDefOf.HaulToCell;
            if (!haul && o.Pawn.inventory == null) return ActionResult.Fail("pawn has no inventory");
            var source = o.Map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Where(t => t.def.EverHaulable);
            if (!o.Select(source, "no reachable haulable item matching selection", out Thing item, out object result) ||
                !PawnOrders.Count(o.Body, item, out int count, out result)) return result;
            Job job = haul ? JobMaker.MakeJob(def, item, o.Cell) : JobMaker.MakeJob(def, item);
            job.count = count;
            return o.Submit(job, new
            {
                thingId = item.ThingID, item = item.LabelShort, requestedCount = count, count,
                x = haul ? (int?)o.Cell.x : null, z = haul ? (int?)o.Cell.z : null
            }, item);
        }

        public static object DropFromInventory(PawnHandle handle, JsonElement body) => PawnOrders.Run(handle, body, o =>
        {
            var inventory = o.Pawn.inventory?.innerContainer;
            if (inventory == null) return ActionResult.Fail("pawn has no inventory");
            IntVec3 cell = o.HasCell ? o.Cell : o.Pawn.Position;
            if (o.HasCell && !o.CanDropAt(cell))
                return ActionResult.Fail("drop cell must be an accessible adjacent cell or the pawn's own cell");
            var plan = new List<(Thing item, int count)>();
            if (JsonCodec.TryGetPropCI(body, "stacks", out var stacks))
            {
                if (stacks.ValueKind != JsonValueKind.Array || stacks.GetArrayLength() == 0 ||
                    o.Has("count") || o.Has("wholeStack") || o.Has("thingId") || o.Has("keyword"))
                    return ActionResult.Fail("provide stacks as a nonempty array instead of single-item parameters");
                var ids = new HashSet<string>();
                foreach (var row in stacks.EnumerateArray())
                {
                    string invalid = JsonCodec.ValidateFields(row, "count", "wholeStack");
                    if (invalid != null) return ActionResult.Fail("invalid stacks entry: " + invalid);
                    string id = JsonCodec.GetStr(row, "thingId").Trim();
                    Thing stack = inventory.FirstOrDefault(t => t.ThingID == id);
                    if (stack == null || !ids.Add(id))
                        return ActionResult.Fail("duplicate item or item not found in pawn inventory: " + id);
                    if (!PawnOrders.Count(row, stack, out int count, out object error)) return error;
                    plan.Add((stack, count));
                }
                if (o.Preview) return ActionResult.Ok("drop plan", plan.Select(s => new { item = o.Details(s.item), s.count }).ToArray());
            }
            else
            {
                if (!o.Select(inventory, "item not found in pawn inventory", out Thing item, out object result, held: true) ||
                    !PawnOrders.Count(body, item, out int count, out result)) return result;
                plan.Add((item, count));
            }
            var changes = new List<object>();
            foreach ((Thing item, int count) in plan)
            {
                string id = item.ThingID;
                int before = item.stackCount;
                bool ok = inventory.TryDrop(item, cell, o.Map, o.HasCell ? ThingPlaceMode.Direct : ThingPlaceMode.Near,
                    count, out Thing dropped);
                int actual = before - (inventory.Contains(item) ? item.stackCount : 0);
                changes.Add(new
                {
                    thingId = id, requestedCount = count, actualCount = actual, droppedId = dropped?.ThingID,
                    x = dropped?.Position.x, z = dropped?.Position.z, ok
                });
                if (!ok || actual != count)
                    return ActionResult.Fail("drop incomplete; inspect changes before retrying", new { changes });
            }
            return ActionResult.Ok("dropped inventory", new { changes });
        });

        private static IEnumerable<Thing> FoodAndMedicine(PawnOrders o)
        {
            if (o.Pawn.inventory != null)
                foreach (Thing t in o.Pawn.inventory.innerContainer) yield return t;
            foreach (Thing t in o.Map.listerThings.AllThings)
                if (t.Spawned && !t.Destroyed && (t.def.IsIngestible || t.def.IsMedicine || t is Building_NutrientPasteDispenser))
                    yield return t;
        }

        public static object EatFood(PawnHandle handle, JsonElement body) => PawnOrders.Run(handle, body, o =>
        {
            Pawn p = o.Pawn;
            Thing food;
            ThingDef def;
            if (o.Strategy == "vanilla")
            {
                if (o.Has("thingId") || o.Has("keyword")) return ActionResult.Fail("choose a food source or strategy=vanilla");
                if (!FoodUtility.TryFindBestFoodSourceFor(p, p, o.Flag("desperate"), out food, out def,
                    canRefillDispenser: o.Flag("canRefillDispenser"), allowForbidden: o.Flag("unforbid")))
                    return ActionResult.Fail("no reachable food source found");
                if (o.Preview) return ActionResult.Ok("vanilla food choice", o.Details(food));
            }
            else
            {
                var foods = FoodAndMedicine(o).Where(t => t is Building_NutrientPasteDispenser || t.def.IsIngestible);
                if (!o.Select(foods, "no reachable food source found", out food, out object result, allowInventory: true,
                    describe: t => new { item = o.Details(t), ingestibleNow = t.IngestibleNow, willEat = p.WillEat(FoodUtility.GetFinalIngestibleDef(t), p) }))
                    return result;
                def = FoodUtility.GetFinalIngestibleDef(food);
            }
            if (def?.IsIngestible != true || !p.RaceProps.CanEverEat(def) || !o.CanTake(food) ||
                (!(food is Building_NutrientPasteDispenser) && !food.IngestibleNow))
                return ActionResult.Fail("food is not ingestible or reachable now", o.Details(food));
            if (food is Building_NutrientPasteDispenser dispenser && !dispenser.CanDispenseNow)
                return ActionResult.Fail("dispenser cannot dispense now; refill or power it first");
            int count = 1;
            if (o.Has("count") || o.Has("wholeStack"))
            {
                if (!PawnOrders.Count(o.Body, food, out count, out object error)) return error;
            }
            else count = FoodUtility.WillIngestStackCountOf(p, def, FoodUtility.GetNutrition(p, food, def));
            if (count <= 0) return ActionResult.Fail("game calculated no desired intake; specify count");
            Job job = JobMaker.MakeJob(JobDefOf.Ingest, food);
            job.count = count;
            return o.Submit(job, new { food = food.LabelShort, thingId = food.ThingID, count }, food);
        });

        public static object SleepInBed(PawnHandle handle, JsonElement body) => PawnOrders.Run(handle, body, o =>
        {
            if (!o.HasCell) return Bed(o, o.Pawn);
            if (o.Has("bedId") || o.Has("thingId") || o.Has("strategy"))
                return ActionResult.Fail("choose either a bed or a ground cell");
            var info = new { x = o.Cell.x, z = o.Cell.z, reachable = o.CanGo(o.Cell) };
            if (o.Preview) return ActionResult.Ok("ground rest", info);
            if (!info.reachable) return ActionResult.Fail("ground rest cell is not reachable", info);
            return o.Submit(JobMaker.MakeJob(JobDefOf.LayDown, o.Cell), info);
        });

        private static object Bed(PawnOrders o, Pawn sleeper)
        {
            Pawn p = o.Pawn;
            bool rescue = sleeper != p, social = o.Flag("checkSocialProperness", true);
            string bedId = o.Text("bedId");
            if (!rescue && o.Has("thingId"))
            {
                if (bedId.Length > 0 && bedId != o.Text("thingId")) return ActionResult.Fail("conflicting bed IDs");
                bedId = o.Text("thingId");
            }
            bool Valid(Building_Bed b) => RestUtility.IsValidBedFor(b, sleeper, p, social) &&
                p.CanReach(b, PathEndMode.OnCell, o.MaxDanger);
            var beds = o.Map.listerThings.AllThings.OfType<Building_Bed>()
                .Where(b => b.Spawned && (bedId == "" || b.ThingID == bedId)).ToList();
            if (o.Strategy != "" && (o.Strategy != "vanilla" || bedId.Length > 0))
                return ActionResult.Fail("specify bedId or strategy=vanilla");
            Building_Bed bed = o.Strategy == "vanilla" ? RestUtility.FindBedFor(sleeper, p, social) :
                bedId.Length > 0 ? beds.SingleOrDefault() : null;
            if (o.Preview || bed == null || !Valid(bed))
            {
                var data = new
                {
                    targetId = sleeper.ThingID, selectedBedId = bed?.ThingID, checkSocialProperness = social,
                    beds = o.Page(beds, b => new { bedId = b.ThingID, b.Medical, b.ForPrisoners, x = b.Position.x,
                        z = b.Position.z, label = b.LabelShort, valid = Valid(b) })
                };
                return o.Preview ? ActionResult.Ok("bed choices", data) :
                    ActionResult.Fail("no available bed selected; use a valid bedId or strategy=vanilla", data);
            }
            Job job = rescue ? JobMaker.MakeJob(JobDefOf.Rescue, sleeper, bed) : JobMaker.MakeJob(JobDefOf.LayDown, bed);
            if (rescue) job.count = 1;
            return o.Submit(job, new { targetId = sleeper.ThingID, victimId = rescue ? sleeper.ThingID : null,
                bedId = bed.ThingID, bed = bed.LabelShort, x = bed.Position.x, z = bed.Position.z, checkSocialProperness = social });
        }

        public static object RescueColonist(PawnHandle handle, JsonElement body) =>
            PawnOrders.Run(handle, body, o => Care(o, rescue: true));

        public static object TendColonist(PawnHandle handle, JsonElement body) =>
            PawnOrders.Run(handle, body, o => Care(o, rescue: false));

        private static object Care(PawnOrders o, bool rescue)
        {
            Pawn p = o.Pawn;
            string id = o.Text("targetId");
            bool Needs(Pawn c) => !c.Dead && c.health != null && (rescue ?
                c != p && c.Downed && !c.InBed() : c.health.HasHediffsNeedingTend());
            var patients = o.Map.mapPawns.AllPawnsSpawned.Where(c => Needs(c) && (id == "" || c.ThingID == id)).ToList();
            string Issue(Pawn c) => c.HostileTo(p) && !c.IsPrisonerOfColony && !c.Downed ? "active hostile" :
                !p.CanReserveAndReach(c, PathEndMode.Touch, o.MaxDanger) && p != c ? "cannot reserve or reach patient" : null;
            if (id == "" || patients.Count == 0 || Issue(patients[0]) != null)
            {
                var data = o.Page(patients, c => new
                {
                    targetId = c.ThingID, label = c.LabelShort, faction = c.Faction?.Name, c.Downed, inBed = c.InBed(),
                    x = c.Position.x, z = c.Position.z, health = c.health.summaryHealth.SummaryHealthPercent,
                    bleeding = c.health.hediffSet.BleedRateTotal, issue = Issue(c)
                });
                return o.Preview ? ActionResult.Ok("patient choices; preview targetId for beds or medicine", data) :
                    ActionResult.Fail(patients.Count == 0 ? rescue ? "no downed unbedded patient found" : "no colonist or other patient needs tending" :
                        id == "" ? "select targetId" : Issue(patients[0]), data);
            }
            Pawn patient = patients.Single();
            if (rescue) return Bed(o, patient);
            string medicineId = o.Text("medicineId");
            var medicines = FoodAndMedicine(o).Where(t => t.def.IsMedicine).ToList();
            bool Allowed(Thing t) => patient.playerSettings == null || patient.playerSettings.medCare.AllowsMedicine(t.def);
            if (o.Preview)
            {
                return ActionResult.Ok("medicine choices", new
                {
                    targetId = id, care = patient.playerSettings?.medCare.ToString(),
                    vanilla = HealthAIUtility.FindBestMedicine(p, patient)?.ThingID,
                    medicines = o.Page(medicines, t => new { item = o.Details(t), allowed = Allowed(t) })
                });
            }
            if (p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor) || !p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation))
                return ActionResult.Fail("pawn cannot perform medical work");
            Thing medicine = medicineId == "" || medicineId == "vanilla" ? HealthAIUtility.FindBestMedicine(p, patient) :
                medicineId == "none" ? null : medicines.SingleOrDefault(t => t.ThingID == medicineId);
            if (medicine == null && medicineId != "" && medicineId != "vanilla" && medicineId != "none")
                return ActionResult.Fail("medicineId not found; preview targetId for available medicine");
            if (medicine != null && (!Allowed(medicine) || medicine.Spawned && !o.CanTake(medicine)))
                return ActionResult.Fail("medicine outside patient care policy or not reachable", o.Details(medicine));
            Job job = medicine == null ? JobMaker.MakeJob(JobDefOf.TendPatient, patient) :
                medicine.Spawned ? JobMaker.MakeJob(JobDefOf.TendPatient, patient, medicine) :
                JobMaker.MakeJob(JobDefOf.TendPatient, patient, medicine, medicine.SpawnedParentOrMe);
            job.draftedTend = p.Drafted;
            job.endAfterTendedOnce = medicineId != "" && medicineId != "vanilla";
            return o.Submit(job, new { targetId = id, patient = patient.LabelShort, medicineId = medicine?.ThingID ?? "none",
                x = patient.Position.x, z = patient.Position.z, job.draftedTend, job.endAfterTendedOnce }, medicine);
        }

        // Universal RimWorld right-click menu inspector (covers ALL vanilla + modded pawn actions!)
        public static object InspectCellMenu(PawnHandle handle, JsonElement body)
        {
            if (!handle.CanActOnMap) return ActionResult.Fail(handle.CannotActReason());
            if (Find.CurrentMap != handle.MapHeld) return ActionResult.Fail("right-click menu requires the pawn's map to be active", InteractionActions.MapInfo(handle));
            if (!TryResolveClickCell(handle.MapHeld, body, out IntVec3 cell, out string err))
                return ActionResult.Fail(err);

            List<FloatMenuOption> opts = MenuCandidates.Read(handle.Pawn, cell);
            var calls = InteractionActions.Calls(handle, cell);
            var list = new List<object>();
            if (opts != null)
            {
                for (int i = 0; i < opts.Count; i++)
                {
                    FloatMenuOption opt = opts[i];
                    if (opt == null) continue;
                    string label = LetterInterceptor.CleanText(opt.Label);
                    string blockedReason = InteractionActions.BlockedReason(label, opt.action) ??
                        MenuAttackIssue(handle.MapHeld, cell, opt, body);
                    calls.TryGetValue(label, out var contacts);
                    var contact = contacts?.Count == 1 ? contacts[0] : null;
                    var faction = contact?.Contact as Faction;
                    list.Add(new
                    {
                        index = i,
                        label,
                        disabled = opt.Disabled || blockedReason != null, blockedReason,
                        debug = InteractionActions.IsDebug(label, opt.action), priority = opt.Priority.ToString(),
                        commTargetId = contact?.Id, commTargetType = contact?.Contact.GetType().Name,
                        contacts = contacts?.Select(c => new { commTargetId = c.Id, label = c.Contact.GetCallLabel(),
                            kind = c.Contact.GetType().Name, factionDef = (c.Contact as Faction)?.def.defName }).ToArray(),
                        factionDef = faction?.def.defName,
                        factionLabel = faction?.def.label,
                        factionName = faction?.Name,
                        goodwill = faction?.PlayerGoodwill,
                    });
                }
            }
            return ActionResult.Ok("found " + list.Count + " right-click options at (" + cell.x + "," + cell.z + ")",
                new { x = cell.x, z = cell.z, context = InteractionActions.MapInfo(handle), options = list });
        }

        // Universal RimWorld right-click menu executor with friendly-fire guardrail
        public static object ExecuteCellMenu(PawnHandle handle, JsonElement body)
        {
            if (!handle.CanActOnMap) return ActionResult.Fail(handle.CannotActReason());
            if (Find.CurrentMap != handle.MapHeld) return ActionResult.Fail("right-click menu requires the pawn's map to be active", InteractionActions.MapInfo(handle));
            if (!TryResolveClickCell(handle.MapHeld, body, out IntVec3 cell, out string err))
                return ActionResult.Fail(err);

            int? index = JsonCodec.GetNullableInt(body, "index");
            string labelKeyword = JsonCodec.GetStr(body, "labelKeyword", "").Trim();
            if (labelKeyword.Length == 0)
                return ActionResult.Fail("supply labelKeyword from inspect_menu, with the full label when using index");

            List<FloatMenuOption> opts = MenuCandidates.Read(handle.Pawn, cell);
            if (opts == null || opts.Count == 0)
                return ActionResult.Fail("no right-click options available at (" + cell.x + "," + cell.z + ")");

            FloatMenuOption chosen = null;
            int chosenIdx = -1;
            if (index.HasValue)
            {
                if (index.Value < 0 || index.Value >= opts.Count)
                    return ActionResult.Fail("option index out of range (0.." + (opts.Count - 1) + ")");
                chosen = opts[index.Value];
                chosenIdx = index.Value;
                if (!string.Equals(LetterInterceptor.CleanText(chosen?.Label), labelKeyword, StringComparison.Ordinal))
                    return ActionResult.Fail("right-click option changed; inspect_menu again and supply the full label with its index");
            }
            else
            {
                for (int i = 0; i < opts.Count; i++)
                {
                    string lbl = LetterInterceptor.CleanText(opts[i]?.Label ?? "");
                    if (lbl.IndexOf(labelKeyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (chosen != null) return ActionResult.Fail("ambiguous option; specify index and full label from inspect_menu");
                        chosen = opts[i];
                        chosenIdx = i;
                    }
                }
            }

            if (chosen == null) return ActionResult.Fail("no option matching '" + labelKeyword + "'");
            string cleanLabel = LetterInterceptor.CleanText(chosen.Label);
            string blocked = InteractionActions.BlockedReason(cleanLabel, chosen.action) ??
                MenuAttackIssue(handle.MapHeld, cell, chosen, body);
            if (blocked != null) return ActionResult.Fail("safety_block: " + blocked);
            if (chosen.Disabled || chosen.action == null)
                return ActionResult.Fail("option is disabled: " + cleanLabel);

            return InteractionActions.Choose(handle, body, cell, chosen, chosenIdx, cleanLabel);
        }

        internal static string MenuAttackIssue(Map map, IntVec3 cell, FloatMenuOption option, JsonElement body)
        {
            // Prefer game metadata over translated text. For native attacks the
            // scoped TryTakeOrderedJob hook also checks the concrete job target.
            string method = option.action?.Method.DeclaringType?.FullName ?? "";
            bool attack = option.Priority == MenuOptionPriority.AttackEnemy ||
                method.Contains("FloatMenuOptionProvider_Attack", StringComparison.Ordinal) ||
                method.Contains("FloatMenuOptionProvider_Melee", StringComparison.Ordinal);
            if (!attack) return null;
            bool allowNeutral = JsonCodec.GetNullableBool(body, "allowNeutral") == true;
            if (option.revalidateClickTarget is Thing actual)
            {
                string reason = CombatActions.ProtectedReason(actual, allowNeutral);
                return reason == null ? null : "attack on protected target " + actual.ThingID + " (" + reason + ")";
            }
            if (!cell.InBounds(map)) return "cannot establish attack target";
            var pawns = map.thingGrid.ThingsListAtFast(cell).OfType<Pawn>().ToArray();
            if (pawns.Length > 0 && pawns.All(p => CombatActions.ProtectedReason(p, allowNeutral) != null))
                return "attack with no identified target on a protected pawn's cell";
            return null;
        }

        private static bool TryResolveClickCell(Map map, JsonElement body, out IntVec3 cell, out string error)
        {
            cell = IntVec3.Invalid;
            error = "";
            string thingId = JsonCodec.GetStr(body, "thingId", "").Trim();
            if (JsonCodec.TryGetPropCI(body, "thingId", out _) && thingId.Length == 0)
            {
                error = "thingId cannot be empty";
                return false;
            }
            if (thingId.Length > 0)
            {
                Thing t = FindSpawnedThing(map, thingId);
                if (t == null) { error = "thingId not found on map: " + thingId; return false; }
                cell = t.Position;
                if (JsonCodec.TryGetPropCI(body, "x", out _) || JsonCodec.TryGetPropCI(body, "z", out _))
                {
                    if (JsonCodec.GetNullableInt(body, "x") != cell.x || JsonCodec.GetNullableInt(body, "z") != cell.z)
                    {
                        error = "thingId is no longer at the provided x/z; inspect_menu again";
                        return false;
                    }
                }
                return true;
            }
            int? x = JsonCodec.GetNullableInt(body, "x");
            int? z = JsonCodec.GetNullableInt(body, "z");
            if (!x.HasValue || !z.HasValue) { error = "specify thingId or (x, z)"; return false; }
            cell = new IntVec3(x.Value, 0, z.Value);
            if (!cell.InBounds(map)) { error = "cell out of bounds"; return false; }
            return true;
        }

        private static Thing FindSpawnedThing(Map map, string thingId)
        {
            if (string.IsNullOrEmpty(thingId)) return null;
            foreach (Thing t in map.listerThings.AllThings)
                if (t != null && t.Spawned && string.Equals(t.ThingID, thingId, StringComparison.Ordinal))
                    return t;
            return null;
        }
    }
}
