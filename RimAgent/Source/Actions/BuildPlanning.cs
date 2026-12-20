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
        internal static Rot4 Rotation(string value) => value.ToLowerInvariant() switch
        {
            "north" or "n" or "0" => Rot4.North,
            "east" or "e" or "1" => Rot4.East,
            "south" or "s" or "2" => Rot4.South,
            "west" or "w" or "3" => Rot4.West,
            _ => throw new ArgumentException("unknown rotation " + value + ", expected North, East, South or West")
        };

        private static string BuildingAlias(string name) => name.ToLowerInvariant() switch
        {
            "墙" => "Wall", "门" => "Door", "床" => "Bed", "双人床" => "DoubleBed",
            "火把" or "torch" => "TorchLamp", "立灯" => "StandingLamp",
            "燃料锻造台" => "FueledSmithy", "电力锻造台" => "ElectricSmithy",
            "机械加工台" or "加工台" => "TableMachining", "深钻井" => "DeepDrill",
            "木柴发电机" => "WoodFiredGenerator", "木地板" => "WoodPlankFloor",
            "工作点" or "制作点" => "CraftingSpot", _ => null
        };

        internal static string StuffAlias(string name) => name.ToLowerInvariant() switch
        {
            "木" or "木头" or "原木" or "wood" => "WoodLog", "钢" or "钢铁" => "Steel",
            "玻璃钢" => "Plasteel", "花岗岩" or "花岗岩砖" => "BlocksGranite",
            "大理石" or "大理石砖" => "BlocksMarble", "石灰岩" or "石灰岩砖" => "BlocksLimestone",
            "砂岩" or "砂岩砖" => "BlocksSandstone", "板岩" or "板岩砖" => "BlocksSlate",
            _ => null
        };

        internal static BuildableDef Buildable(string name, bool debug = false)
        {
            var all = DefDatabase<ThingDef>.AllDefsListForReading.Cast<BuildableDef>()
                .Concat(DefDatabase<TerrainDef>.AllDefsListForReading);
            if (all.Any(d => Same(d.defName, name) && (!d.BuildableByPlayer || d.blueprintDef == null)))
                throw new ArgumentException("unbuildable def: " + name);
            var available = all.Where(d => d.BuildableByPlayer && d.blueprintDef != null);
            var hits = Matches(available, name, BuildingAlias(name));
            if (hits.Count != 1)
                throw new ArgumentException(hits.Count == 0 ? "unknown or unbuildable def: " + name :
                    "ambiguous buildable, choose exact def: " + string.Join(", ", hits.Select(d => d.defName)));
            if (!debug && !hits[0].IsResearchFinished) throw new ArgumentException("research locked: " + hits[0].defName);
            return hits[0];
        }

        internal static ThingDef Material(Map map, BuildableDef def, string name, string policy, out object options)
        {
            bool byStock = Same(policy, "mostStock");
            if (!byStock && !Same(policy, "default")) throw new ArgumentException("stuffPolicy must be default or mostStock");
            options = null;
            if (!def.MadeFromStuff)
            {
                if (name.Length != 0) throw new ArgumentException(def.defName + " does not use stuff");
                return null;
            }
            var allowed = GenStuff.AllowedStuffsFor(def).OrderBy(t => t.defName, StringComparer.Ordinal).ToList();
            var counts = map.resourceCounter.AllCountedAmounts;
            int Inventory(ThingDef t) => counts.TryGetValue(t, out int n) ? n : 0;
            options = allowed.Select(t => new { def = t.defName, t.label, stock = Inventory(t) }).ToArray();
            if (name.Length == 0 && !byStock) return GenStuff.DefaultStuffFor(def)
                ?? throw new ArgumentException("no default stuff, specify stuff for " + def.defName);
            if (name.Length == 0)
            {
                int max = allowed.Count == 0 ? 0 : allowed.Max(Inventory);
                if (max > 0) return allowed.First(t => Inventory(t) == max);
                throw new ArgumentException("no counted inventory for " + def.defName + ", specify stuff or use default");
            }
            var hits = Matches(allowed, name, StuffAlias(name));
            if (hits.Count != 1)
                throw new ArgumentException((hits.Count == 0 ? "invalid material, allowed: " : "ambiguous material, choose: ") +
                    string.Join(", ", (hits.Count == 0 ? allowed : hits).Select(t => t.defName + "=" + Inventory(t))));
            return hits[0];
        }

        private sealed class SpotDesignator : Designator_Build
        {
            internal SpotDesignator(ThingDef def, Rot4 rotation) : base(def) { placingRot = rotation; }
        }

        private sealed class Plan
        {
            internal readonly BuildableDef Def;
            internal readonly IntVec3 Cell;
            internal readonly Rot4 Rot;
            internal readonly ThingDef Stuff;
            internal readonly string Part;
            internal readonly bool Spot;
            internal readonly CellRect Footprint;
            internal string Error;
            internal Thing Placed, Existing;

            internal Plan(string part, BuildableDef def, IntVec3 cell, Rot4 rot, ThingDef stuff)
            {
                Part = part;
                Def = def;
                Cell = cell;
                Rot = rot;
                Stuff = stuff;
                Footprint = GenAdj.OccupiedRect(cell, rot, def.Size);
                Spot = def is ThingDef t && !t.MadeFromStuff && t.costList.NullOrEmpty()
                    && t.GetStatValueAbstract(StatDefOf.WorkToBuild) == 0f;
            }

            internal string Check(Map map)
            {
                foreach (var c in Footprint)
                    if (!c.InBounds(map) || c.Fogged(map)) return "footprint must be visible and in bounds";
                var report = GenConstruct.CanPlaceBlueprintAt(Def, Cell, Rot, map, false, null, null, Stuff);
                if (!report.Accepted) return report.Reason ?? "game rejected placement";
                if (Spot)
                {
                    if (map != Find.CurrentMap) return "free spot uses the current-map architect designator";
                    if (Prefs.DevMode && DebugSettings.godMode)
                        return "the player's active god tool changes architect placement";
                    report = new SpotDesignator((ThingDef)Def, Rot).CanDesignateCell(Cell);
                    if (!report.Accepted) return report.Reason ?? "spot cannot be designated";
                }
                if (GenSpawn.WouldWipeAnythingWith(Footprint, Spot ? Def : Def.blueprintDef, map, _ => true))
                    return "placement would remove an existing object";
                return null;
            }

            internal void Place(Map map)
            {
                if (Error != null || Existing != null) return;
                try
                {
                    if ((Error = Check(map)) != null) return;
                    if (Spot)
                    {
                        new SpotDesignator((ThingDef)Def, Rot).DesignateSingleCell(Cell);
                        Placed = map.thingGrid.ThingsListAtFast(Cell).FirstOrDefault(t => (t.def == Def || t.def == Def.blueprintDef)
                            && t.Faction == Faction.OfPlayer);
                    }
                    else Placed = GenConstruct.PlaceBlueprintForBuild(Def, Cell, map, Rot, Faction.OfPlayer, Stuff);
                    if (Placed?.Spawned != true) Error = "game did not place object";
                }
                catch (Exception e) { Error = e.Message; }
            }

            internal object Info() => new
            {
                part = Part, def = Def.defName, x = Cell.x, z = Cell.z, rot = Rot.AsInt,
                stuff = Stuff?.defName, thingId = Placed?.ThingID, existingId = Existing?.ThingID,
                error = Error, blueprint = Placed == null ? (bool?)null : Placed is Blueprint,
                usesCurrentMapDesignator = Spot
            };
        }

        public static object PlaceBlueprint(Map map, JsonElement body)
        {
            bool preview = Flag(body, "preview");
            var def = Buildable(Text(body, "def"));
            var stuff = Material(map, def, Text(body, "stuff"), Text(body, "stuffPolicy", "default"), out var materials);
            var plan = new Plan("single", def, Point(body), Rotation(Text(body, "rot", "South")), stuff);
            if (preview) plan.Error = plan.Check(map);
            else plan.Place(map);
            var data = new
            {
                preview, mapId = map.uniqueID, thingId = plan.Placed?.ThingID, def = def.defName, stuff = stuff?.defName,
                x = plan.Cell.x, z = plan.Cell.z, rot = plan.Rot.AsInt,
                blueprint = plan.Placed == null ? (bool?)null : plan.Placed is Blueprint,
                usesCurrentMapDesignator = plan.Spot, materials, costStuffCount = def.costStuffCount,
                costs = def.costList?.Select(c => new { def = c.thingDef.defName, c.count }).ToArray()
            };
            return plan.Error == null ? ActionResult.Ok(preview ? "site accepted" : "placed " + def.defName, data)
                : ActionResult.Fail("cannot place " + def.defName + ": " + plan.Error, data);
        }
    }
}
