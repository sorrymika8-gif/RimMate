using System;
using System.Collections.Generic;
using System.Text;
using RimAgent.Domain;
using RimWorld;
using Verse;

namespace RimAgent.Perception
{
    internal static class MapScanner
    {
        public static bool IsConduitOrWire(Thing t)
        {
            if (t == null || t.def == null) return false;
            if (t.def.altitudeLayer == AltitudeLayer.Conduits) return true;
            string dn = t.def.defName ?? "";
            return dn.IndexOf("Conduit", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static object Scan(ColonySession session, string agentId, int? centerX, int? centerZ, int radius, int? mapId = null, bool includeCells = false)
        {
            AgentClient client = session.Agents.Get(agentId);
            PawnHandle handle = client != null ? client.ResolvePawn() : null;
            Map map = ColonyQuery.ResolveMap(mapId, handle?.MapHeld);
            if (map == null) return new { ok = false, error = "map not loaded" };
            if (centerX.HasValue != centerZ.HasValue || radius < 0) return new { ok = false, error = "use paired coordinates and radius >= 0" };

            IntVec3 fallback = (handle != null && handle.Position.IsValid && handle.MapHeld == map)
                ? handle.Position
                : ColonyQuery.ComputeBaseCenter(map);

            int cx = centerX ?? fallback.x;
            int cz = centerZ ?? fallback.z;
            if (!new IntVec3(cx, 0, cz).InBounds(map))
                return new { ok = false, error = "scan center out of bounds" };
            radius = Math.Min(Math.Max(map.Size.x, map.Size.z), radius);
            int minX = Math.Max(0, cx - radius), maxX = Math.Min(map.Size.x - 1, cx + radius);
            int minZ = Math.Max(0, cz - radius), maxZ = Math.Min(map.Size.z - 1, cz + radius);
            var cells = includeCells ? new List<object>() : null;

            IntVec3 pawnPos = (handle != null && handle.Pawn != null && handle.Pawn.Spawned && handle.MapHeld == map)
                ? handle.Pawn.Position
                : IntVec3.Invalid;

            var rows = new List<string>(maxZ - minZ + 1);
            for (int z = maxZ; z >= minZ; z--)
            {
                var sb = new StringBuilder(maxX - minX + 1);
                for (int x = minX; x <= maxX; x++)
                {
                    var c = new IntVec3(x, 0, z);
                    sb.Append(c.Fogged(map) ? '?' : ClassifyCell(map, c, pawnPos));
                    if (includeCells && !c.Fogged(map)) cells.Add(new { x, z, terrain = c.GetTerrain(map)?.defName,
                        walkable = c.Walkable(map), roofed = c.Roofed(map),
                        things = c.GetThingList(map).ConvertAll(t => new { thingId = t.ThingID, def = t.def.defName }) });
                }
                rows.Add(sb.ToString());
            }

            var nearbyBuildings = new List<object>();
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
            {
                if (t == null || !t.Spawned || t.Position.Fogged(map)) continue;
                if (t.Position.x < minX || t.Position.x > maxX || t.Position.z < minZ || t.Position.z > maxZ) continue;
                nearbyBuildings.Add(new
                {
                    conduit = IsConduitOrWire(t), playerOwned = t.Faction == Faction.OfPlayer,
                    thingId = t.ThingID,
                    def = t.def.defName,
                    label = t.LabelShort,
                    x = t.Position.x,
                    z = t.Position.z,
                });
            }

            return new
            {
                ok = true,
                mapId = map.uniqueID,
                tick = Find.TickManager != null ? Find.TickManager.TicksGame : 0,
                center = new { x = cx, z = cz },
                centerSource = centerX.HasValue ? "coordinates" : handle?.MapHeld == map && handle.Position.IsValid ? "pawn" : "estimatedBase",
                cells,
                minX,
                maxX,
                minZ,
                maxZ,
                note = "rows ordered top-to-bottom from maxZ down to minZ; column i is x = minX + i",
                legend = new Dictionary<string, string>
                {
                    ["?"] = "fog",
                    ["."] = "light terrain, no dominant marker (placement not checked)",
                    ["#"] = "wall",
                    ["+"] = "door",
                    ["B"] = "building",
                    ["P"] = "blueprint/frame",
                    ["T"] = "tree",
                    ["^"] = "rock/mineable",
                    ["~"] = "no light terrain affordance",
                    ["@"] = "bound pawn",
                },
                grid = rows,
                nearbyBuildings,
            };
        }

        private static char ClassifyCell(Map map, IntVec3 c, IntVec3 pawnPos)
        {
            if (pawnPos.IsValid && c == pawnPos) return '@';

            List<Thing> things = map.thingGrid.ThingsListAtFast(c);
            bool hasBlueprint = false;
            bool hasTree = false;
            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t == null || t.def == null || IsConduitOrWire(t)) continue;
                // Frame inherits Building. A finished building on the same cell still takes precedence.
                if (t is Blueprint or Frame)
                {
                    hasBlueprint = true;
                    continue;
                }
                if (t is Building_Door) return '+';
                if (t is Building b)
                {
                    if (b.def.mineable) return '^';
                    if (b.def.defName == "Wall") return '#';
                    return 'B';
                }
                if (t.def.plant != null && t.def.plant.IsTree) hasTree = true;
            }
            if (hasBlueprint) return 'P';

            TerrainDef ter = map.terrainGrid.TerrainAt(c);
            if (ter == null || !ter.affordances.Contains(TerrainAffordanceDefOf.Light)) return '~';
            if (hasTree) return 'T';
            return '.';
        }
    }
}
