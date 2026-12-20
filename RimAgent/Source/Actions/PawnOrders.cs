using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RimAgent.Core;
using RimAgent.Domain;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimAgent.Actions
{
    // One order is resolved, checked and submitted on the same main-thread turn.
    internal sealed class PawnOrders
    {
        internal readonly Pawn Pawn;
        internal readonly Map Map;
        internal readonly JsonElement Body;
        internal readonly Danger MaxDanger;
        internal bool Preview => Flag("preview");
        internal string Strategy => Text("strategy").ToLowerInvariant();
        internal bool Flag(string name, bool fallback = false) => JsonCodec.GetNullableBool(Body, name) ?? fallback;
        internal string Text(string name) => JsonCodec.GetStr(Body, name).Trim();
        internal bool Has(string name) => JsonCodec.TryGetPropCI(Body, name, out _);
        internal int Number(string name, int fallback = 0) => JsonCodec.GetInt(Body, name, fallback);
        internal bool HasCell => Has("x") || Has("z");
        internal IntVec3 Cell => new IntVec3(Number("x", -1), 0, Number("z", -1));

        private PawnOrders(PawnHandle handle, JsonElement body, Danger danger)
        {
            Pawn = handle.Pawn;
            Map = handle.MapHeld;
            Body = body;
            MaxDanger = danger;
        }

        internal static object Run(PawnHandle handle, JsonElement body, Func<PawnOrders, object> run)
        {
            if (handle == null || !handle.CanActOnMap)
                return ActionResult.Fail(handle?.CannotActReason() ?? "no pawn bound");
            Danger danger = handle.Pawn.NormalMaxDanger();
            if (JsonCodec.TryGetPropCI(body, "maxDanger", out _))
            {
                switch (JsonCodec.GetStr(body, "maxDanger").Trim().ToLowerInvariant())
                {
                    case "none": danger = Danger.None; break;
                    case "some": danger = Danger.Some; break;
                    case "deadly": danger = Danger.Deadly; break;
                    default: return ActionResult.Fail("maxDanger must be None, Some or Deadly");
                }
            }
            var order = new PawnOrders(handle, body, danger);
            if (order.Number("offset") < 0 || order.Number("limit", 50) <= 0)
                return ActionResult.Fail("offset must be nonnegative and limit positive");
            foreach (string field in new[] { "thingId", "targetId", "bedId", "medicineId", "strategy" })
                if (order.Has(field) && order.Text(field).Length == 0)
                    return ActionResult.Fail(field + " cannot be empty");
            return run(order);
        }

        internal object Page<T>(IList<T> source, Func<T, object> describe)
        {
            int offset = Number("offset"), limit = Number("limit", 50);
            object[] candidates = source.Skip(offset).Take(limit).Select(describe).ToArray();
            return new
            {
                total = source.Count, offset, candidates,
                nextOffset = offset + candidates.Length < source.Count ? (int?)(offset + candidates.Length) : null
            };
        }

        internal bool CanGo(IntVec3 cell) => cell.InBounds(Map) && cell.Standable(Map) &&
            Pawn.CanReach(cell, PathEndMode.OnCell, MaxDanger);

        internal bool CanTake(Thing t) => !t.Spawned ? t.ParentHolder == Pawn.inventory :
            Pawn.CanReserveAndReach(t, PathEndMode.ClosestTouch, MaxDanger);

        internal bool CanDropAt(IntVec3 cell) => cell.InBounds(Map) &&
            cell.AdjacentTo8WayOrInside(Pawn.Position) && CanGo(cell) &&
            GenSight.LineOfSight(Pawn.Position, cell, Map);

        internal object Details(Thing item)
        {
            bool held = !item.Spawned;
            return new
            {
                thingId = item.ThingID, label = item.LabelShort, def = item.def.defName, count = item.stackCount,
                quality = item.TryGetQuality(out QualityCategory quality) ? quality.ToString() : null,
                hitPoints = item.HitPoints, maxHitPoints = item.MaxHitPoints, held,
                x = held ? (int?)null : item.Position.x, z = held ? (int?)null : item.Position.z,
                distance = held ? 0 : item.Position.DistanceTo(Pawn.Position),
                danger = held ? null : item.Position.GetDangerFor(Pawn, Map).ToString(),
                maxDanger = MaxDanger.ToString(), reachable = held || CanTake(item),
                forbidden = !held && item.IsForbidden(Pawn)
            };
        }

        // Never fall through an explicit ID into another search. Keyword matches must
        // be unique unless the caller asks for the nearest usable item.
        internal bool Select(IEnumerable<Thing> source, string missing, out Thing item, out object result,
            bool held = false, Func<Thing, object> describe = null, bool allowInventory = false)
        {
            item = null;
            result = null;
            string id = Text("thingId"), keyword = Text("keyword");
            string mode = Strategy;
            if (mode != "" && (mode != "nearest" || held))
            {
                result = ActionResult.Fail(held ? "select held item by thingId or unique keyword" : "expected strategy=nearest or no strategy");
                return false;
            }
            bool Matches(Thing t) => t != null && !t.Destroyed && (held || t.Spawned || allowInventory && t.ParentHolder == Pawn.inventory) &&
                (id.Length == 0 || id == t.ThingID) && (keyword.Length == 0 ||
                t.LabelShort?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true ||
                t.def.label?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true ||
                t.def.defName.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            var matches = source.Where(Matches).ToList();
            if (Preview || matches.Count == 0 || (id.Length == 0 && mode == "" && (matches.Count > 1 || keyword.Length == 0)))
            {
                object data = Page(matches, describe ?? Details);
                result = Preview ? ActionResult.Ok("matching candidates", data) :
                    ActionResult.Fail(matches.Count == 0 ? missing : "select a thingId or unique keyword", data);
                return false;
            }
            item = mode == "nearest" && id.Length == 0
                ? matches.OrderBy(t => t.Spawned ? t.Position.DistanceToSquared(Pawn.Position) : 0)
                    .FirstOrDefault(t => (!t.Spawned || !t.IsForbidden(Pawn) || Flag("unforbid")) && CanTake(t))
                : matches.Single();
            if (item != null && (held || CanTake(item))) return true;
            result = ActionResult.Fail(missing, Page(matches, describe ?? Details));
            return false;
        }

        internal static bool Count(JsonElement args, Thing item, out int count, out object error)
        {
            bool whole = JsonCodec.GetNullableBool(args, "wholeStack") == true;
            bool hasCount = JsonCodec.TryGetPropCI(args, "count", out _);
            count = whole ? item.stackCount : JsonCodec.GetInt(args, "count", 1);
            error = null;
            if (whole && hasCount || count <= 0 || count > item.stackCount)
            {
                error = ActionResult.Fail("use wholeStack=true or a positive count within the selected stack",
                    new { thingId = item.ThingID, requestedCount = JsonCodec.GetNullableInt(args, "count"), available = item.stackCount });
                return false;
            }
            return true;
        }

        // Changing a forbidden flag is opt-in. If the game refuses the order or a
        // callback throws while submitting it, restore the original flag.
        internal object Submit(Job job, object details, Thing item = null)
        {
            if (Preview) return ActionResult.Ok("job preview", new { preview = true, job = job.def.defName, details });
            if (Pawn.jobs == null) return ActionResult.Fail("pawn has no job tracker");
            bool forbidden = item != null && item.Spawned && item.IsForbidden(Pawn);
            if (forbidden && !Flag("unforbid"))
                return ActionResult.Fail("item is forbidden; specify unforbid=true to change it", Details(item));
            bool accepted = false;
            bool queue = Flag("queue");
            string name = job.def.defName;
            int jobId = job.loadID;
            string previous = Pawn.CurJob?.def?.defName;
            try
            {
                if (forbidden) item.SetForbidden(false, false);
                accepted = Pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc, requestQueueing: queue);
            }
            finally
            {
                if (!accepted && forbidden && !item.Destroyed && item.Spawned) item.SetForbidden(true, false);
            }
            bool current = accepted && Pawn.CurJob == job && job.loadID == jobId;
            bool queued = accepted && !current && job.loadID == jobId && Pawn.jobs.AllJobs().Contains(job);
            // Keep legacy target, count and coordinate fields at the top level.
            var receipt = new Dictionary<string, object>
            {
                ["job"] = name, ["jobId"] = jobId, ["previousJob"] = previous, ["currentJob"] = Pawn.CurJob?.def?.defName,
                ["requestedQueue"] = queue, ["current"] = current, ["queued"] = queued, ["accepted"] = accepted,
                ["drafted"] = Pawn.Drafted, ["maxDanger"] = MaxDanger.ToString(), ["unforbidden"] = forbidden && accepted
            };
            foreach (var field in JsonSerializer.SerializeToElement(details, JsonCodec.Options).EnumerateObject())
                receipt.TryAdd(field.Name, field.Value);
            return accepted ? ActionResult.Ok("game accepted " + name, receipt)
                : ActionResult.Fail("game declined " + name, receipt);
        }
    }
}
