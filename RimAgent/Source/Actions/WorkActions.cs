using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using RimAgent.Core;
using RimAgent.Domain;
using RimWorld;
using Verse;
using Verse.AI;
using static RimAgent.Actions.ColonyInputs;

namespace RimAgent.Actions
{
    internal static class WorkActions
    {
        // Weak keys prevent carrying priorities into another save that reuses a pawn ID.
        private static readonly ConditionalWeakTable<Pawn, Dictionary<WorkTypeDef, int>> previous = new();
        private static readonly AccessTools.FieldRef<Pawn_WorkSettings, DefMap<WorkTypeDef, int>> rawPriorities =
            AccessTools.FieldRefAccess<Pawn_WorkSettings, DefMap<WorkTypeDef, int>>("priorities");

        public static object SetWorkPriorities(PawnHandle handle, JsonElement body) => Edit(handle, body, false);
        public static object ResetWorkPriorities(PawnHandle handle, JsonElement body) => Edit(handle, body, true);

        private static object Edit(PawnHandle handle, JsonElement body, bool reset)
        {
            if (handle?.Pawn == null || handle.Lifecycle != "alive" || handle.Pawn.workSettings == null)
                return ActionResult.Fail(handle?.CannotActReason() ?? "pawn has no work settings");
            var p = handle.Pawn;
            var settings = p.workSettings;
            bool preview = Flag(body, "preview"), partial = Flag(body, "allowPartial"), initialize = Flag(body, "initialize");
            bool restore = Flag(body, "restorePrevious"), includeOff = Flag(body, "includeOff");
            if (!reset && (restore || includeOff || Has(body, "priority")) || reset && Has(body, "priorities"))
                return ActionResult.Fail("set_work uses priorities, reset_work uses priority or restorePrevious");
            bool needsInitialization = !settings.EverWork;
            int minimum = 0, max = Pawn_WorkSettings.LowestPriority;
            // Use the underlying map for snapshots. GetPriority masks every nonzero
            // value when the player turns off manual priorities.
            int Current(WorkTypeDef wt) => rawPriorities(settings)[wt];
            var types = DefDatabase<WorkTypeDef>.AllDefsListForReading;
            if (!needsInitialization) max = Math.Max(max, types.Max(Current));
            bool patched = Harmony.GetPatchInfo(AccessTools.Method(typeof(Pawn_WorkSettings), nameof(Pawn_WorkSettings.SetPriority))) != null;
            // A patch may just log calls. Only use the game's range, observed values,
            // or an explicit extension range supplied by the player.
            if (patched && AgentConfig.Current.WorkPriorityMax is int configured && configured > max) max = configured;
            var requested = new Dictionary<WorkTypeDef, int>();
            if (reset && restore)
            {
                if (Has(body, "priority") || Has(body, "includeOff"))
                    return ActionResult.Fail("restorePrevious cannot be combined with priority or includeOff");
                if (!previous.TryGetValue(p, out var snapshot))
                    return ActionResult.Fail("no previous work settings for this pawn in this game");
                requested = new Dictionary<WorkTypeDef, int>(snapshot);
            }
            else if (reset)
            {
                int value = JsonCodec.GetInt(body, "priority", -1);
                if (value < minimum || value > max)
                    return ActionResult.Fail("provide an explicit supported priority", new { minimum, max });
                foreach (var type in types)
                    if (!p.WorkTypeIsDisabled(type) && (includeOff || needsInitialization || Current(type) != 0))
                        requested.Add(type, value);
            }
            else
            {
                if (!JsonCodec.TryGetPropCI(body, "priorities", out var input) || input.ValueKind != JsonValueKind.Object)
                    return ActionResult.Fail("priorities keyed by work type defName required");
                foreach (var pair in input.EnumerateObject())
                {
                    var type = DefDatabase<WorkTypeDef>.GetNamedSilentFail(pair.Name);
                    if (type == null) return ActionResult.Fail("unknown work type " + pair.Name);
                    if (pair.Value.ValueKind != JsonValueKind.Number || !pair.Value.TryGetInt32(out int value) ||
                        value < minimum || value > max || requested.ContainsKey(type))
                        return ActionResult.Fail("invalid or duplicate priority for " + pair.Name, new { minimum, max });
                    requested.Add(type, value);
                }
            }

            var disabled = requested.Keys.Where(t => p.WorkTypeIsDisabled(t) && requested[t] != 0).ToList();
            bool commit = !preview && (!needsInitialization || initialize) && (partial || disabled.Count == 0)
                && requested.Count > disabled.Count;
            if (commit && needsInitialization) settings.EnableAndInitialize();
            if (commit && !settings.EverWork) return ActionResult.Fail("game could not enable work settings");
            var before = new Dictionary<WorkTypeDef, int>();
            var results = new List<object>();
            bool complete = disabled.Count == 0 && (preview || commit);
            int updated = 0;
            foreach (var (type, priority) in requested)
            {
                int? old = settings.EverWork ? Current(type) : null;
                string issue = disabled.Contains(type) ? "disabled" : null;
                if (reset && !restore && !includeOff && old == 0) issue = "kept off";
                if (commit && issue == null && old != priority)
                {
                    try { settings.SetPriority(type, priority); }
                    catch (Exception ex) { issue = ex.Message; }
                    if (Current(type) != priority) issue ??= "game did not apply requested priority";
                    if (issue != null) { complete = false; if (!partial) commit = false; }
                }
                int? after = settings.EverWork ? Current(type) : null;
                if (after != old) { before[type] = old.Value; updated++; }
                results.Add(new { workType = type.defName, before = old, requested = priority, after,
                    effective = settings.EverWork ? (int?)settings.GetPriority(type) : null, issue });
            }
            if (updated > 0)
            {
                previous.Remove(p);
                previous.Add(p, before);
            }
            var data = new { preview, needsInitialization, initialized = needsInitialization && settings.EverWork, updated,
                complete, skippedDisabled = disabled.Select(t => t.defName).ToArray(), results, minimum,
                max, patched, manualPriorities = Find.PlaySettings.useWorkPriorities };
            if (!complete || requested.Count == 0 || (!preview && updated == 0 && !data.initialized))
                return ActionResult.Fail(!preview && needsInitialization && !initialize ? "set initialize to enable work settings" :
                    updated == 0 ? "no priorities changed" : "partially applied work priorities", data);
            return ActionResult.Ok(preview ? "work preview" : "work priorities updated", data);
        }

        private sealed class Candidate
        {
            internal WorkGiver_Scanner Scanner;
            internal Thing Target;
            internal IntVec3 Cell;
            internal object Describe() => new { workGiver = Scanner.def.defName, workType = Scanner.def.workType?.defName,
                targetKind = Target == null ? "cell" : "thing", thingId = Target?.ThingID, x = Cell.x, z = Cell.z };
        }

        private static bool MatchesWork(WorkGiverDef def, string kind)
        {
            if (kind == "" || kind == "any") return true;
            if (DefDatabase<WorkTypeDef>.AllDefsListForReading.Any(t => Same(t.defName, kind)))
                return Same(def.workType?.defName, kind);
            if (DefDatabase<WorkGiverDef>.AllDefsListForReading.Any(d => Same(d.defName, kind))) return Same(def.defName, kind);
            return kind switch
            {
                "construct" or "build" => Same(def.workType?.defName, "Construction"),
                "smith" => Same(def.workType?.defName, "Smithing"),
                "craft" or "bill" => def.Worker is WorkGiver_DoBill,
                "drill" or "deepdrill" => def.Worker is WorkGiver_DeepDrill,
                "haul" => def.Worker is WorkGiver_Haul,
                "refuel" => def.Worker is WorkGiver_Refuel,
                "flick" => def.Worker is WorkGiver_Flick,
                "cut" => def.Worker is WorkGiver_PlantsCut,
                "harvest" => def.Worker is WorkGiver_PlantsCut || def.Worker is WorkGiver_GrowerHarvest,
                "plant" => Same(def.workType?.defName, "Growing"),
                "tend" => def.Worker is WorkGiver_Tend,
                _ => false
            };
        }

        private static string Unavailable(Pawn p, WorkGiverDef def, WorkGiver_Scanner scanner, bool preview = false)
        {
            if (scanner == null) return "not a thing/cell scanner";
            if (!def.directOrderable) return "not directly orderable";
            if (p.Drafted && !def.canBeDoneWhileDrafted) return "not available while drafted";
            if (def.workType != null && p.WorkTypeIsDisabled(def.workType) || p.WorkTagIsDisabled(def.workTags)) return "disabled work type or tags";
            var capacity = scanner.MissingRequiredCapacity(p);
            if (capacity != null) return "missing capacity " + capacity.defName;
            if (scanner is WorkGiver_ExecuteGuiltyColonist || scanner is WorkGiver_Warden_ExecuteSlave)
                return "safety_block: execution is not companion work";
            // ShouldSkip can evaluate production bills and change their paused flag.
            if (!preview && scanner.ShouldSkip(p, forced: true)) return JobFailReason.HaveReason ? JobFailReason.Reason : "native scanner skipped";
            return null;
        }

        private static IEnumerable<Candidate> Scan(Pawn pawn, WorkGiver_Scanner scanner, Thing target, IntVec3 cell, string type)
        {
            var map = pawn.Map;
            bool search = !cell.IsValid && target == null;
            if (type != "cell" && scanner.def.scanThings)
            {
                var request = scanner.PotentialWorkThingRequest;
                var global = scanner.PotentialWorkThingsGlobal(pawn);
                IEnumerable<Thing> things = search ? global ?? (request.IsUndefined ? Enumerable.Empty<Thing>() : map.listerThings.ThingsMatching(request))
                    : target != null ? new[] { target } : map.thingGrid.ThingsListAtFast(cell);
                foreach (var t in things.Distinct())
                {
                    if (t == null || !t.Spawned || t.Map != map || t.Position.Fogged(map)) continue;
                    if (!search && (request.IsUndefined || !request.Accepts(t)) && global?.Contains(t) != true) continue;
                    if (scanner is WorkGiver_DeconstructForBlueprint && t is not Building) continue;
                    if (scanner is WorkGiver_HunterHunt && (t is not Pawn animal || !animal.IsAnimal || animal.Faction != null)) continue;
                    yield return new Candidate { Scanner = scanner, Target = t, Cell = t.Position };
                }
            }
            if (type != "thing" && target == null && scanner.def.scanCells)
                foreach (var c in scanner.PotentialWorkCellsGlobal(pawn).Distinct())
                    if ((search || c == cell) && c.InBounds(map) && !c.Fogged(map))
                        yield return new Candidate { Scanner = scanner, Cell = c };
        }

        private static Job GetJob(Pawn p, Candidate c, string kind, Bill expected, out string issue)
        {
            issue = null;
            var s = c.Scanner;
            JobFailReason.Clear();
            Job job = null;
            if (c.Target != null)
            {
                if (s.HasJobOnThing(p, c.Target, true)) job = s.JobOnThing(p, c.Target, true);
            }
            else if (s.HasJobOnCell(p, c.Cell, true)) job = s.JobOnCell(p, c.Cell, true);
            if (job == null) { issue = JobFailReason.HaveReason ? JobFailReason.Reason : "no job offered"; return null; }
            if (expected != null && job.bill != expected) issue = "workbench offered a different job or bill";
            else if (s is WorkGiver_PlantsCut && (kind == "harvest" && job.def != JobDefOf.HarvestDesignated ||
                kind == "cut" && job.def != JobDefOf.CutPlantDesignated)) issue = "different plant order";
            else if (job.def == JobDefOf.AttackMelee || job.def == JobDefOf.AttackStatic)
                issue = "safety_block: use combat interface for attacks";
            else if (!s.AllowUnreachable && !p.CanReach(c.Target == null ? new LocalTargetInfo(c.Cell) : new LocalTargetInfo(c.Target),
                s.PathEndMode, s.MaxPathDanger(p))) issue = "unreachable target";
            if (issue == null) return job;
            JobMaker.ReturnToPool(job);
            return null;
        }

        public static bool TryStartBill(PawnHandle handle, Thing target, Bill expectedBill, out string jobName, out string failReason)
        {
            jobName = null;
            failReason = "target unavailable";
            if (handle?.CanActOnMap != true || target?.Spawned != true || handle.MapHeld != target.Map) return false;
            var p = handle.Pawn;
            var reasons = new List<string>();
            foreach (var def in DefDatabase<WorkGiverDef>.AllDefsListForReading.OrderByDescending(d => d.priorityInType))
            {
                try
                {
                    if (def.Worker is not WorkGiver_DoBill scanner) continue;
                    JobFailReason.Clear();
                    var reason = Unavailable(p, def, scanner);
                    if (reason != null) { reasons.Add(def.defName + ": " + reason); continue; }
                    var candidate = Scan(p, scanner, target, IntVec3.Invalid, "thing").FirstOrDefault();
                    if (candidate == null) continue;
                    var job = GetJob(p, candidate, "craft", expectedBill, out reason);
                    if (job == null) { reasons.Add(def.defName + ": " + reason); continue; }
                    string name = job.def.defName;
                    if (p.jobs.TryTakeOrderedJobPrioritizedWork(job, scanner, target.Position))
                    {
                        jobName = name;
                        failReason = null;
                        return true;
                    }
                    reasons.Add(def.defName + ": game rejected order");
                }
                catch (Exception e) { reasons.Add(def.defName + ": " + e.Message); }
            }
            failReason = reasons.Count == 0 ? "no matching scanner" : string.Join(" | ", reasons);
            return false;
        }

        public static object Prioritize(PawnHandle handle, JsonElement body)
        {
            if (!handle.CanActOnMap) return ActionResult.Fail(handle.CannotActReason());
            var p = handle.Pawn;
            var map = p.Map;
            string id = Text(body, "thingId"), giver = Text(body, "workGiver");
            string kind = Text(body, "workKind", "any").ToLowerInvariant(), type = Text(body, "targetKind", "any").ToLowerInvariant();
            bool preview = Flag(body, "preview"), auto = Flag(body, "autoSelect");
            bool xy = Has(body, "x") || Has(body, "z");
            int offset = JsonCodec.GetInt(body, "offset", 0), limit = JsonCodec.GetInt(body, "limit", 100);
            if (offset < 0 || limit <= 0) return ActionResult.Fail("offset must be nonnegative and limit positive");
            if (type != "any" && type != "thing" && type != "cell") return ActionResult.Fail("unknown targetKind");
            if (id.Length > 0 && (xy || type == "cell")) return ActionResult.Fail("choose thingId or cell coordinates");
            if (!preview && !auto && !xy && id.Length == 0) return ActionResult.Fail("specify a target or use preview or autoSelect");
            var target = id.Length > 0 ? map.listerThings.AllThings.FirstOrDefault(t => t.Spawned && t.ThingID == id) : null;
            if (id.Length > 0 && target == null) return ActionResult.Fail("thingId not found on pawn map");
            var cell = xy ? Point(body) : IntVec3.Invalid;
            if (xy && !cell.InBounds(map)) return ActionResult.Fail("provide both x and z in bounds");

            var failures = new List<object>();
            var list = new List<Candidate>();
            var matching = new List<string>();
            foreach (var d in DefDatabase<WorkGiverDef>.AllDefsListForReading)
            {
                if (giver.Length > 0 && !Same(d.defName, giver)) continue;
                try
                {
                    if (!MatchesWork(d, kind)) continue;
                    matching.Add(d.defName);
                    if (!preview) JobFailReason.Clear();
                    var scanner = d.Worker as WorkGiver_Scanner;
                    string issue = Unavailable(p, d, scanner, preview);
                    if (issue == null)
                    {
                        int before = list.Count;
                        list.AddRange(Scan(p, scanner, target, cell, type));
                        if (list.Count == before) issue = "no matching candidate from scanner";
                    }
                    if (issue != null) failures.Add(new { workGiver = d.defName, issue });
                }
                catch (Exception ex) { failures.Add(new { workGiver = d.defName, exception = ex.Message }); }
            }
            var page = list.OrderBy(c => c.Cell.DistanceToSquared(p.Position)).ThenByDescending(c => c.Scanner.def.priorityInType)
                .ThenBy(c => c.Scanner.def.defName, StringComparer.Ordinal).ThenBy(c => c.Target?.ThingID, StringComparer.Ordinal)
                .ThenBy(c => c.Cell.x).ThenBy(c => c.Cell.z).Skip(offset).Take(limit).ToList();
            var choices = page.Select(c => c.Describe()).ToList();
            var data = new { preview, drafted = p.Drafted, matching, candidates = choices, failures,
                total = list.Count, offset, nextOffset = (long)offset + page.Count < list.Count ? (int?)(offset + page.Count) : null };
            // HasJobOnThing may call JobOnThing, which can delete incompletable
            // bills. Only resolve concrete jobs when explicitly ordering work.
            if (preview) return ActionResult.Ok("potential work only, job availability checked on dispatch", data);
            if (page.Count == 0) return ActionResult.Fail("no matching candidates", data);
            if (!auto && (offset != 0 || page.Count != list.Count))
                return ActionResult.Fail("choose workGiver and target or allow autoSelect before paging execution", data);
            Candidate selected = null;
            Job selectedJob = null;
            foreach (var candidate in page)
            {
                try
                {
                    var job = GetJob(p, candidate, kind, null, out var issue);
                    if (job == null) { failures.Add(new { candidate = candidate.Describe(), issue }); continue; }
                    if (selected != null)
                    {
                        JobMaker.ReturnToPool(selectedJob);
                        JobMaker.ReturnToPool(job);
                        return ActionResult.Fail("multiple jobs, select a workGiver and target or use autoSelect", data);
                    }
                    selected = candidate;
                    selectedJob = job;
                    if (auto) break;
                }
                catch (Exception ex) { failures.Add(new { candidate = candidate.Describe(), exception = ex.Message }); }
            }
            if (selected == null) return ActionResult.Fail("no candidate offered a job", data);
            string jobName = selectedJob.def.defName;
            if (!p.jobs.TryTakeOrderedJobPrioritizedWork(selectedJob, selected.Scanner, selected.Cell))
                return ActionResult.Fail("game rejected priority order", data);
            return ActionResult.Ok("priority order accepted", new { job = jobName, workGiver = selected.Scanner.def.defName,
                targetId = selected.Target?.ThingID, x = selected.Cell.x, z = selected.Cell.z, autoSelect = auto, drafted = p.Drafted, failures });
        }
    }
}
