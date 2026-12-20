using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RimAgent.Core;
using RimWorld;
using Verse;
using static RimAgent.Actions.ColonyInputs;

namespace RimAgent.Actions
{
    internal static partial class BuildActions
    {
        public static object CreateGrowingZone(Map map, JsonElement body) => ChangeZone(map, body, true);
        public static object CreateStockpileZone(Map map, JsonElement body) => ChangeZone(map, body, false);
        public static object StockpileSettings(Map map, JsonElement body) => ChangeZone(map, body, false, true);

        private static object ChangeZone(Map map, JsonElement body, bool growing, bool settingsOnly = false)
        {
            bool preview = Flag(body, "preview"), partial = Flag(body, "allowPartial");
            int? zoneId = JsonCodec.GetNullableInt(body, "zoneId");
            var zone = map.zoneManager.AllZones.FirstOrDefault(z => z.ID == zoneId);
            if ((settingsOnly || zoneId.HasValue) && (growing ? zone is not Zone_Growing : zone is not Zone_Stockpile))
                return ActionResult.Fail("zoneId must identify an existing zone of the requested type");
            if (settingsOnly && new[] { "x", "z", "width", "height" }.Any(k => Has(body, k)))
                return ActionResult.Fail("stockpile_settings only edits settings");
            if (growing && (Has(body, "allowedDefs") || Has(body, "storagePriority")) || !growing && Has(body, "plant"))
                return ActionResult.Fail("plant is for growing zones, allowedDefs and storagePriority for stockpiles");

            var crop = (zone as Zone_Growing)?.GetPlantDefToGrow();
            if (Has(body, "plant"))
            {
                var hits = Matches(DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.plant?.Sowable == true), Text(body, "plant"));
                if (hits.Count != 1) return ActionResult.Fail("specify a unique sowable plant def",
                    new { candidates = hits.Select(d => d.defName).ToArray() });
                if (crop != null && crop != hits[0]) return ActionResult.Fail("expansion cannot change the existing crop");
                crop = hits[0];
                if (crop.plant.sowResearchPrerequisites?.Any(p => !p.IsFinished) == true)
                    return ActionResult.Fail("research required for " + crop.defName);
            }

            StoragePriority? priority = null;
            if (Has(body, "storagePriority"))
            {
                var name = Text(body, "storagePriority");
                if (!Enum.GetNames(typeof(StoragePriority)).Any(n => Same(n, name)) ||
                    !Enum.TryParse<StoragePriority>(name, true, out var value) || value == StoragePriority.Unstored)
                    return ActionResult.Fail("unknown stockpile priority " + name);
                priority = value;
            }
            var allowed = new List<ThingDef>();
            bool replace = Has(body, "allowedDefs");
            foreach (var name in Strings(body, "allowedDefs").Distinct())
            {
                var def = DefDatabase<ThingDef>.GetNamedSilentFail(name);
                if (def == null || !def.EverStorable(false)) return ActionResult.Fail("unknown or unstorable def " + name);
                allowed.Add(def);
            }

            var valid = new List<IntVec3>();
            var results = new List<object>();
            int failed = 0;
            if (!settingsOnly)
            {
                if (growing && map != Find.CurrentMap)
                    return ActionResult.Fail("native growing-zone designator uses the current map");
                Designator growingRule = growing ? new Designator_ZoneAdd_Growing() : null;
                foreach (var c in Rect(map, body))
                {
                    var existing = map.zoneManager.ZoneAt(c);
                    bool already = existing != null && existing == zone;
                    float fertility = map.fertilityGrid.FertilityAt(c);
                    var report = growing ? growingRule.CanDesignateCell(c) : Designator_ZoneAdd.IsZoneableCell(c, map);
                    string error = already ? null : existing != null ? "another zone occupies cell" :
                        !report.Accepted ? (string.IsNullOrWhiteSpace(report.Reason) ? "not zoneable" : report.Reason) :
                        !growing && c.GetTerrain(map).passability == Traversability.Impassable ? "impassable stockpile terrain" :
                        crop != null && fertility < crop.plant.fertilityMin ? "below crop fertility minimum" : null;
                    if (error != null) failed++;
                    else if (!already) valid.Add(c);
                    results.Add(new { c.x, c.z, fertility, error, already });
                }
            }
            var settings = (zone as Zone_Stockpile)?.GetStoreSettings();
            object Snapshot() => settings == null ? null : new
            {
                priority = settings.Priority.ToString(),
                allowedDefs = settings.filter.AllowedThingDefs.Select(d => d.defName).OrderBy(n => n).ToArray()
            };
            var before = Snapshot();
            int added = 0;
            bool complete = failed == 0 && (settingsOnly || valid.Count != 0);
            if (!preview && (complete || (partial && valid.Count > 0)))
            {
                if (zone == null)
                {
                    zone = growing ? new Zone_Growing(map.zoneManager) :
                        new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
                    map.zoneManager.RegisterZone(zone);
                    if (crop != null) ((Zone_Growing)zone).SetPlantDefToGrow(crop);
                    settings = (zone as Zone_Stockpile)?.GetStoreSettings();
                }
                foreach (var c in valid)
                {
                    zone.AddCell(c);
                    if (map.zoneManager.ZoneAt(c) == zone) added++;
                    else { complete = false; if (!partial) break; }
                }
                if (priority.HasValue) settings.Priority = priority.Value;
                if (replace)
                {
                    settings.filter.SetDisallowAll();
                    foreach (var d in allowed) settings.filter.SetAllow(d, true);
                }
            }
            var data = new { preview, complete, results, zoneId = zone?.ID, label = zone?.label, cells = added, wouldAdd = valid.Count,
                plant = crop?.defName ?? (zone as Zone_Growing)?.GetPlantDefToGrow()?.defName,
                before, settings = Snapshot(), requestedPriority = priority?.ToString(),
                requestedDefs = replace ? allowed.Select(d => d.defName).ToArray() : null };
            return complete ? ActionResult.Ok(settingsOnly ? "stockpile settings" : "zone result", data) :
                ActionResult.Fail("zone incomplete or no new cells", data);
        }

        // Only single-target orders with a verifiable designation. Other designators
        // may invoke interactive placement, area flood fill or an irreversible action.
        private static readonly Dictionary<string, (Func<Designator> make, DesignationDef def)> orders =
            new Dictionary<string, (Func<Designator>, DesignationDef)>(StringComparer.OrdinalIgnoreCase)
            {
                ["CutPlant"] = (() => new Designator_PlantsCut(), DesignationDefOf.CutPlant),
                ["HarvestPlant"] = (() => new Designator_PlantsHarvest(), DesignationDefOf.HarvestPlant),
                ["HarvestWood"] = (() => new Designator_PlantsHarvestWood(), DesignationDefOf.HarvestPlant),
                ["Haul"] = (() => new Designator_Haul(), DesignationDefOf.Haul),
                ["Mine"] = (() => new Designator_Mine(), DesignationDefOf.Mine),
                ["Deconstruct"] = (() => new Designator_Deconstruct(), DesignationDefOf.Deconstruct),
                ["Uninstall"] = (() => new Designator_Uninstall(), DesignationDefOf.Uninstall),
                ["Open"] = (() => new Designator_Open(), DesignationDefOf.Open),
                ["Strip"] = (() => new Designator_Strip(), DesignationDefOf.Strip),
                ["ExtractTree"] = (() => new Designator_ExtractTree(), DesignationDefOf.ExtractTree)
            };

        public static object Designate(Map map, JsonElement body)
        {
            string kind = Text(body, "kind");
            if (Same(kind, "cut")) kind = "CutPlant";
            if (Same(kind, "harvest")) kind = "HarvestPlant";
            var supported = orders.Where(o => o.Value.def != null).Select(o => new
                { kind = o.Key, def = o.Value.def.defName, targetType = o.Value.def.targetType.ToString() }).ToArray();
            if (kind.Length == 0) return ActionResult.Ok("single-target order designators", supported);
            if (!orders.TryGetValue(kind, out var order) || order.def == null)
                return ActionResult.Fail("unknown or unavailable designator " + kind, supported);
            if (map != Find.CurrentMap) return ActionResult.Fail("native order designators require the current map");
            bool preview = Flag(body, "preview"), partial = Flag(body, "allowPartial");
            bool precise = Has(body, "thingId") || Has(body, "thingIds");
            if (!preview && DebugSettings.godMode) return ActionResult.Fail("active god tool changes native order execution");
            var exclude = Strings(body, "excludeIds").ToHashSet();
            var designator = order.make();
            var rejected = new List<object>();
            var accepted = new List<Thing>();
            foreach (var t in Targets(map, body, true))
            {
                if (exclude.Contains(t.ThingID)) continue;
                bool playerOnly = order.def == DesignationDefOf.Uninstall || order.def == DesignationDefOf.Deconstruct;
                string issue = t.Position.Fogged(map) ? "fogged" :
                    playerOnly && t.Faction != Faction.OfPlayer ? "requires player ownership" : null;
                if (issue == null)
                {
                    var rep = designator.CanDesignateThing(t);
                    if (!rep.Accepted) issue = rep.Reason ?? "not eligible";
                }
                if (issue == null) accepted.Add(t);
                else if (precise || preview) rejected.Add(new { thingId = t.ThingID, reason = issue });
            }
            bool commit = !preview && (!precise || partial || rejected.Count == 0);
            int designated = 0;
            var results = new List<object>();
            foreach (var t in accepted)
            {
                string id = t.ThingID, error = null;
                var pos = t.Position;
                if (commit)
                {
                    try
                    {
                        if (!t.Spawned || !designator.CanDesignateThing(t).Accepted) error = "target changed";
                        else
                        {
                            designator.DesignateThing(t);
                            bool applied = !t.Spawned || (order.def == DesignationDefOf.Mine
                                ? map.designationManager.DesignationAt(pos, order.def) != null
                                : map.designationManager.DesignationOn(t, order.def) != null);
                            if (applied) designated++;
                            else error = "no designation observed";
                        }
                    }
                    catch (Exception e) { error = e.Message; }
                    if (error != null && !partial) commit = false;
                }
                results.Add(new { thingId = id, pos.x, pos.z, error });
            }
            bool complete = accepted.Count > 0 && (!precise || rejected.Count == 0) && (preview || designated == accepted.Count);
            var data = new { kind, preview, complete, designated, results, rejected };
            return complete ? ActionResult.Ok(preview ? "designation preview" : "designated", data)
                : ActionResult.Fail("no eligible targets or incomplete designation", data);
        }
    }
}
