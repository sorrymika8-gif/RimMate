using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RimAgent.Core;
using RimAgent.Domain;
using RimWorld;
using Verse;
using static RimAgent.Actions.ColonyInputs;

namespace RimAgent.Actions
{
    internal static class CraftActions
    {
        public static object AddPersonalBill(Map map, PawnHandle handle, JsonElement body) => Create(map, handle, body, true);
        public static object AddColonyBill(Map map, PawnHandle handle, JsonElement body) => Create(map, handle, body, false);

        private static IEnumerable<Building_WorkTable> Benches(Map map) =>
            map.listerThings.AllThings.OfType<Building_WorkTable>().Where(b => b.Spawned && b.Faction == Faction.OfPlayer);

        private static bool MatchId(Building_WorkTable b, string id) => b.ThingID == id || b.thingIDNumber.ToString() == id;

        private static object Create(Map map, PawnHandle handle, JsonElement body, bool personal)
        {
            bool preview = Flag(body, "preview"), start = Flag(body, "startNow"), restrict = Flag(body, "restrictToSelf", personal);
            if ((restrict || start) && (handle?.Pawn == null || handle.Lifecycle != "alive"))
                return ActionResult.Fail(handle?.CannotActReason() ?? "no bound pawn");
            if (start && handle.MapHeld != map) return ActionResult.Fail("startNow requires the pawn on this map");
            string keyword = Text(body, "recipe"), benchId = Text(body, "workbenchId"), hint = Text(body, "workbench");
            if (keyword.Length == 0) return ActionResult.Fail("recipe required");
            if (benchId.Length != 0 && !Benches(map).Any(b => MatchId(b, benchId)))
                return ActionResult.Fail("no player workbench for workbenchId: " + benchId);
            var hits = Matches(DefDatabase<RecipeDef>.AllDefsListForReading, keyword, additional: r =>
                r.ProducedThingDef?.defName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0 ||
                r.ProducedThingDef?.label?.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0);
            if (hits.Count != 1) return ActionResult.Fail(hits.Count == 0 ? "no matching recipe" : "specify a unique recipe def",
                new { candidates = hits.Select(r => new { def = r.defName, r.label, r.AvailableNow }).ToArray() });
            var recipe = hits[0];
            var choices = new List<object>();
            var valid = new List<Building_WorkTable>();
            var validDefs = recipe.AllRecipeUsers.Select(d => d.defName).ToHashSet();
            foreach (var b in Benches(map))
            {
                bool supports = b.def.AllRecipes?.Contains(recipe) == true;
                if (!supports && !MatchId(b, benchId)) continue;
                if (supports) validDefs.Add(b.def.defName);
                string issue = !supports ? "unsupported recipe" :
                    !recipe.AvailableNow || !recipe.AvailableOnNow(b) ? "recipe unavailable" :
                    benchId.Length > 0 && !MatchId(b, benchId) ? "different workbenchId" :
                    hint.Length > 0 && !MatchId(b, hint) && b.def.defName.IndexOf(hint, StringComparison.OrdinalIgnoreCase) < 0 &&
                        b.LabelShort.IndexOf(hint, StringComparison.OrdinalIgnoreCase) < 0 ? "workbench filter" :
                    b.BillStack == null || b.BillStack.Count >= BillStack.MaxCount ? "no free bill slot" : null;
                if (issue == null) valid.Add(b);
                choices.Add(new { workbenchId = b.ThingID, def = b.def.defName, issue, broken = b.IsBrokenDown(),
                    powered = b.TryGetComp<CompPowerTrader>()?.PowerOn, queued = b.BillStack?.Count });
            }
            if (valid.Count != 1)
                return ActionResult.Fail(valid.Count > 1 ? "choose a workbenchId" : "no matching bill slot",
                    new { available = recipe.AvailableNow, supportedBy = validDefs, workbenches = choices });
            var bench = valid[0];

            var repeat = DefDatabase<BillRepeatModeDef>.GetNamedSilentFail(Text(body, "repeatMode", "RepeatCount"));
            if (repeat == null || repeat != BillRepeatModeDefOf.RepeatCount && repeat != BillRepeatModeDefOf.Forever &&
                repeat != BillRepeatModeDefOf.TargetCount) return ActionResult.Fail("unknown repeatMode");
            bool forever = repeat == BillRepeatModeDefOf.Forever;
            if (forever && Has(body, "count")) return ActionResult.Fail("Forever has no count");
            int count = JsonCodec.GetInt(body, "count", 1);
            if (count < 1) return ActionResult.Fail("count must be a positive integer");
            var mode = DefDatabase<BillStoreModeDef>.GetNamedSilentFail(Text(body, "storeMode", "BestStockpile"));
            if (mode == null || mode != BillStoreModeDefOf.BestStockpile && mode != BillStoreModeDefOf.DropOnFloor &&
                mode != BillStoreModeDefOf.SpecificStockpile) return ActionResult.Fail("unknown storeMode");
            int? zoneId = JsonCodec.GetNullableInt(body, "zoneId");
            if (zoneId.HasValue != (mode == BillStoreModeDefOf.SpecificStockpile))
                return ActionResult.Fail("provide zoneId exactly when using SpecificStockpile");
            var stockpile = map.zoneManager.AllZones.OfType<Zone_Stockpile>().FirstOrDefault(z => z.ID == zoneId);
            if (zoneId.HasValue && stockpile == null) return ActionResult.Fail("stockpile zoneId not found on map");
            var destination = stockpile?.GetSlotGroup();

            var filter = IngredientFilter(recipe, body, out var groups);
            // A normal bill constructor allocates a permanent load ID. A detached
            // preview uses the parameterless serializer constructor instead.
            var probe = new Bill_Production { recipe = recipe, ingredientFilter = filter, billStack = bench.BillStack };
            if (repeat == BillRepeatModeDefOf.TargetCount && !recipe.WorkerCounter.CanCountProducts(probe))
                return ActionResult.Fail("recipe does not support a target count");
            if (destination != null && !recipe.WorkerCounter.CanPossiblyStore(probe, destination))
                return ActionResult.Fail("stockpile does not accept this recipe's product");
            string job = null, note = null;
            bool started = false;
            Bill_Production bill = null;
            if (!preview)
            {
                if (BillUtility.MakeNewBill(recipe) is not Bill_Production made)
                    return ActionResult.Fail("recipe does not create a production bill");
                bill = made;
                bill.repeatMode = repeat;
                if (repeat == BillRepeatModeDefOf.TargetCount) bill.targetCount = count;
                if (repeat == BillRepeatModeDefOf.RepeatCount) bill.repeatCount = count;
                if (restrict) bill.SetPawnRestriction(handle.Pawn);
                bill.SetStoreMode(mode, destination);
                bill.ingredientFilter.CopyAllowancesFrom(filter);
                bench.BillStack.AddBill(bill);
                if (bench.BillStack.IndexOf(bill) < 0) return ActionResult.Fail("game did not queue bill");
                if (start) started = WorkActions.TryStartBill(handle, bench, bill, out job, out note);
            }
            return ActionResult.Ok(preview ? "bill preview" : "bill queued", new
            {
                preview, workbenchId = bench.ThingID, workbench = bench.LabelShort, workbenches = choices,
                recipe = recipe.defName, count = forever ? (int?)null : count, repeatMode = repeat.defName,
                restrictedTo = restrict ? handle.Pawn.LabelShort : null, pawnId = restrict ? handle.Pawn.ThingID : null,
                storeMode = mode.defName, zoneId, billId = bill?.GetUniqueLoadID(), ingredientGroups = groups,
                queued = !preview, startRequested = start, startedImmediately = started, job, startNote = note
            });
        }

        private static ThingFilter IngredientFilter(RecipeDef recipe, JsonElement body, out List<object> groups)
        {
            string stuff = Text(body, "stuff");
            var requested = new Dictionary<int, HashSet<ThingDef>>();
            var ingredients = recipe.ingredients;
            if (JsonCodec.TryGetPropCI(body, "ingredients", out var values))
            {
                if (stuff.Length > 0 || values.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("use stuff or ingredients keyed by zero-based group");
                foreach (var pair in values.EnumerateObject())
                {
                    if (!int.TryParse(pair.Name, out int i) || i < 0 || i >= ingredients.Count || requested.ContainsKey(i) ||
                        pair.Value.ValueKind != JsonValueKind.Array || pair.Value.GetArrayLength() == 0)
                        throw new ArgumentException("invalid ingredient group " + pair.Name);
                    var defs = new HashSet<ThingDef>();
                    foreach (var item in pair.Value.EnumerateArray())
                    {
                        var d = item.ValueKind == JsonValueKind.String ? DefDatabase<ThingDef>.GetNamedSilentFail(item.GetString()) : null;
                        if (d == null || !ingredients[i].filter.Allows(d) || !recipe.fixedIngredientFilter.Allows(d))
                            throw new ArgumentException("invalid ingredient for group " + i + ": " + item);
                        defs.Add(d);
                    }
                    requested.Add(i, defs);
                }
            }
            if (stuff.Length > 0)
            {
                var hits = Matches(recipe.fixedIngredientFilter.AllowedThingDefs, stuff, BuildActions.StuffAlias(stuff));
                if (hits.Count != 1) throw new ArgumentException("expected unique ingredient, matches: " +
                    string.Join(", ", hits.Select(t => t.defName)));
                for (int i = 0; i < ingredients.Count; i++)
                    if (!ingredients[i].IsFixedIngredient && ingredients[i].filter.Allows(hits[0]))
                        requested[i] = new HashSet<ThingDef> { hits[0] };
                if (requested.Count == 0) throw new ArgumentException("no variable ingredient group accepts " + stuff);
            }

            var filter = new ThingFilter();
            filter.CopyAllowancesFrom(recipe.defaultIngredientFilter);
            // Vanilla stores a single filter shared by all groups. Intersect
            // exclusions and verify every requested group after applying them.
            foreach (var d in requested.Values.SelectMany(s => s)) filter.SetAllow(d, true);
            foreach (var (i, wanted) in requested)
                foreach (var d in ingredients[i].filter.AllowedThingDefs)
                    if (!wanted.Contains(d)) filter.SetAllow(d, false);
            groups = new List<object>();
            for (int i = 0; i < ingredients.Count; i++)
            {
                var ingredient = ingredients[i];
                var allowed = ingredient.filter.AllowedThingDefs.Where(t => ingredient.IsFixedIngredient ||
                    (recipe.fixedIngredientFilter.Allows(t) && filter.Allows(t))).ToList();
                if (requested.Count > 0 && (allowed.Count == 0 || requested.TryGetValue(i, out var wanted) && !wanted.SetEquals(allowed)))
                    throw new ArgumentException("ingredient group " + i + " cannot be satisfied by one shared bill filter");
                groups.Add(new { index = i, fixedIngredient = ingredient.IsFixedIngredient, amount = ingredient.GetBaseCount(),
                    allowed = allowed.Select(t => t.defName).ToArray() });
            }
            return filter;
        }

        public static object RemoveBill(Map map, JsonElement body)
        {
            string benchId = Text(body, "workbenchId"), id = Text(body, "billId"), expectedRecipe = Text(body, "recipe");
            int? index = JsonCodec.GetNullableInt(body, "index");
            var bench = Benches(map).FirstOrDefault(b => MatchId(b, benchId));
            if (bench?.BillStack == null || (id.Length == 0 && (!index.HasValue || expectedRecipe.Length == 0)))
                return ActionResult.Fail("workbenchId and either billId or index plus recipe required");
            var stack = bench.BillStack;
            if (!index.HasValue)
                for (int i = 0; i < stack.Count; i++) if (stack[i].GetUniqueLoadID() == id) { index = i; break; }
            if (!index.HasValue || index < 0 || index >= stack.Count) return ActionResult.Fail("bill not found");
            var bill = stack[index.Value];
            string billId = bill.GetUniqueLoadID(), recipe = bill.recipe?.defName;
            if (id.Length != 0 && billId != id || expectedRecipe.Length > 0 && !Same(expectedRecipe, recipe))
                return ActionResult.Fail("bill changed, query workbenches again");
            bool preview = Flag(body, "preview");
            if (!preview) stack.Delete(bill);
            var data = new { preview, workbenchId = bench.ThingID, billId, index, recipe, removed = stack.IndexOf(bill) < 0 };
            return preview || data.removed ? ActionResult.Ok(preview ? "bill removal preview" : "bill removed", data)
                : ActionResult.Fail("game did not delete bill", data);
        }
    }
}
