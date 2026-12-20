using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RimAgent.Core;
using RimAgent.Domain;
using RimAgent.Perception;
using RimWorld;
using Verse;
using static RimAgent.Actions.ColonyInputs;

namespace RimAgent.Actions
{
    internal static partial class BuildActions
    {
        public static object BuildRoom(Map map, PawnHandle handle, JsonElement body)
        {
            int width = JsonCodec.GetInt(body, "width", 6), height = JsonCodec.GetInt(body, "height", 5);
            if (width < 3 || height < 3 || width > map.Size.x || height > map.Size.z)
                return ActionResult.Fail("rectangle must have an interior and fit the map",
                    new { minWidth = 3, minHeight = 3, maxWidth = map.Size.x, maxHeight = map.Size.z });
            bool preview = Flag(body, "preview"), partial = Flag(body, "allowPartial"), roof = Flag(body, "roof");
            string side = Text(body, "doorSide", "South"), policy = Text(body, "stuffPolicy", "default");
            bool door = !Same(side, "None");
            if (!door && (Has(body, "doorOffset") || Has(body, "doorStuff")))
                return ActionResult.Fail("doorOffset and doorStuff require a door");
            var turn = door ? Rotation(side) : Rot4.South;
            int edge = turn.IsHorizontal ? height : width;
            int offset = JsonCodec.GetInt(body, "doorOffset", edge / 2);
            if (offset < 0 || offset >= edge) return ActionResult.Fail("doorOffset must lie on the selected edge");
            bool auto = !Has(body, "x");
            if (auto != !Has(body, "z")) return ActionResult.Fail("specify both x and z, or omit both");
            if (auto && !preview && !Flag(body, "autoSite"))
                return ActionResult.Fail("use preview to find a site or set autoSite to choose a site automatically");
            if (!auto && (Flag(body, "autoSite") || Has(body, "searchRadius")))
                return ActionResult.Fail("choose coordinates or auto site search");
            if (roof && map.areaManager?.BuildRoof == null) return ActionResult.Fail("roof area unavailable");

            string wallName = Text(body, "wallStuff");
            var wall = Buildable("Wall");
            var wallStuff = Material(map, wall, wallName, policy, out var wallMaterials);
            var doorDef = door ? Buildable("Door") : null;
            object doorMaterials = null;
            var doorStuff = door ? Material(map, doorDef, Text(body, "doorStuff", wallName), policy, out doorMaterials) : null;
            var floor = Has(body, "floorDef") ? Buildable(Text(body, "floorDef")) : null;
            if (floor != null && floor is not TerrainDef) return ActionResult.Fail("floorDef must be a terrain");
            var floorStuff = floor == null ? null : Material(map, floor, "", policy, out _);

            var furniture = new List<(ThingDef def, ThingDef stuff, IntVec3 delta, Rot4 rot)>();
            if (JsonCodec.TryGetPropCI(body, "parts", out var items))
            {
                if (items.ValueKind != JsonValueKind.Array) return ActionResult.Fail("parts must be an array");
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object || Buildable(Text(item, "def")) is not ThingDef def)
                        return ActionResult.Fail("each part requires a building def");
                    var delta = Point(item, "dx", "dz");
                    if (delta.x < 0 || delta.x >= width || delta.z < 0 || delta.z >= height)
                        return ActionResult.Fail("parts need relative dx,dz inside the rectangle");
                    furniture.Add((def, Material(map, def, Text(item, "stuff"), policy, out _), delta,
                        Rotation(Text(item, "rot", "South"))));
                }
            }
            foreach (string name in Strings(body, "furniture"))
            {
                if (Buildable(name) is not ThingDef def) return ActionResult.Fail("furniture must be a building");
                furniture.Add((def, Material(map, def, "", policy, out _), IntVec3.Invalid, Rot4.South));
            }

            List<Plan> Layout(IntVec3 origin, bool searching)
            {
                var list = new List<Plan>();
                var occupied = new HashSet<IntVec3>();
                int x = origin.x, z = origin.z, maxX = x + width - 1, maxZ = z + height - 1;
                var doorCell = !door ? IntVec3.Invalid : turn.IsHorizontal
                    ? new IntVec3(turn == Rot4.West ? x : maxX, 0, z + offset)
                    : new IntVec3(x + offset, 0, turn == Rot4.South ? z : maxZ);
                for (int cx = x; cx <= maxX; cx++)
                    for (int cz = z; cz <= maxZ; cz++)
                    {
                        bool border = cx == x || cx == maxX || cz == z || cz == maxZ;
                        var c = new IntVec3(cx, 0, cz);
                        if (searching && map.thingGrid.ThingsListAtFast(c).Any(t =>
                            (t is Building || t is Blueprint || t is Frame) && !MapScanner.IsConduitOrWire(t))) return null;
                        if (!border && floor == null) continue;
                        var plan = !border ? new Plan("floor", floor, c, Rot4.North, floorStuff) :
                            c == doorCell ? new Plan("door", doorDef, c, turn, doorStuff) : new Plan("wall", wall, c, Rot4.North, wallStuff);
                        plan.Error = plan.Check(map);
                        if (searching && plan.Error != null) return null;
                        list.Add(plan);
                    }

                foreach (var f in furniture)
                {
                    Plan candidate = null;
                    bool Try(IntVec3 c, Rot4 r)
                    {
                        var plan = new Plan("furniture", f.def, c, r, f.stuff);
                        candidate = plan;
                        foreach (var tile in plan.Footprint)
                            if (tile.x <= x || tile.x >= maxX || tile.z <= z || tile.z >= maxZ || occupied.Contains(tile) ||
                                (!f.delta.IsValid && door && tile == doorCell - turn.FacingCell))
                            {
                                plan.Error = "footprint outside interior or overlaps planned furniture";
                                return false;
                            }
                        if ((plan.Error = plan.Check(map)) != null) return false;
                        foreach (var tile in plan.Footprint) occupied.Add(tile);
                        return true;
                    }
                    if (f.delta.IsValid) Try(origin + f.delta, f.rot);
                    else
                    {
                        bool located = false;
                        for (int cz = maxZ - 1; cz > z && !located; cz--)
                            for (int cx = x + 1; cx < maxX && !located; cx++)
                                foreach (var rot in new[] { Rot4.South, Rot4.North, Rot4.East, Rot4.West })
                                    if (Try(new IntVec3(cx, 0, cz), rot)) { located = true; break; }
                        if (!located) candidate.Error = "no valid automatic position inside room";
                    }
                    if (searching && candidate.Error != null) return null;
                    list.Add(candidate);
                }
                return list;
            }

            IntVec3 origin = Point(body);
            List<Plan> plans = null;
            bool Fits(IntVec3 c) => c.InBounds(map) && c.x <= map.Size.x - width && c.z <= map.Size.z - height;
            var candidates = new List<object>();
            if (!auto)
            {
                if (!Fits(origin)) return ActionResult.Fail("room outside map");
                plans = Layout(origin, false);
            }
            else
            {
                var anchor = handle?.MapHeld == map && handle.Position.IsValid ? handle.Position : ColonyQuery.ComputeBaseCenter(map);
                int radius = JsonCodec.GetInt(body, "searchRadius", 28);
                if (radius < 0) return ActionResult.Fail("searchRadius must be nonnegative");
                int max = Math.Min(radius, Math.Max(map.Size.x, map.Size.z));
                // Return the first complete ring of candidate sites. No implicit
                // construction when coordinates are omitted from a preview.
                for (int r = 0; r <= max && plans == null; r++)
                {
                    void Consider(int dx, int dz)
                    {
                        var site = new IntVec3(anchor.x + dx, 0, anchor.z + dz);
                        if (!Fits(site)) return;
                        var layout = Layout(site, true);
                        if (layout == null) return;
                        candidates.Add(new { x = site.x, z = site.z });
                        if (plans == null) { origin = site; plans = layout; }
                    }
                    for (int i = -r; i <= r; i++) { Consider(i, -r); if (r > 0) Consider(i, r); }
                    for (int i = 1 - r; i < r; i++) { Consider(-r, i); Consider(r, i); }
                }
                if (plans == null) return ActionResult.Fail("no complete site in search area", new { radius, anchor.x, anchor.z });
            }
            var rect = new CellRect(origin.x, origin.z, width, height);
            bool blocked = plans.Any(p => p.Error != null);
            bool commit = !preview && (!blocked || partial);
            if (commit)
                foreach (var plan in plans)
                {
                    plan.Place(map);
                    if (!partial && plan.Error != null) break;
                }
            int skipped = plans.Count(p => p.Error != null);
            bool complete = skipped == 0 && (preview || plans.All(p => p.Placed != null));
            var roofCells = new List<object>();
            if (roof && complete)
                foreach (IntVec3 c in rect)
                    if (!map.areaManager.BuildRoof[c])
                    {
                        if (!preview) map.areaManager.BuildRoof[c] = true;
                        roofCells.Add(new { c.x, c.z });
                    }
            int Count(string part) => plans.Count(p => p.Part == part && p.Placed?.Spawned == true);
            var data = new
            {
                preview, complete, autoSite = auto, candidates, minX = rect.minX, minZ = rect.minZ, maxX = rect.maxX, maxZ = rect.maxZ,
                walls = Count("wall"), doors = Count("door"), floors = Count("floor"), furniture = Count("furniture"),
                skipped, roofCells, wallMaterials, doorMaterials, results = plans.Select(p => p.Info()).ToArray(),
                firstBlueprintId = plans.FirstOrDefault(p => p.Placed is Blueprint)?.Placed.ThingID
            };
            return complete ? ActionResult.Ok(preview ? "room preview" : "room designated", data) :
                ActionResult.Fail(commit ? "incomplete room, inspect results before retrying" : "room plan blocked", data);
        }

        public static object ConnectHiddenPower(Map map, JsonElement body) => Connect(map, body, "HiddenConduit");
        public static object ConnectExposedPower(Map map, JsonElement body) => Connect(map, body, "PowerConduit");

        private static object Connect(Map map, JsonElement body, string name)
        {
            var def = Buildable(name);
            bool preview = Flag(body, "preview"), partial = Flag(body, "allowPartial");
            var vertices = new List<IntVec3>();
            if (JsonCodec.TryGetPropCI(body, "path", out var path))
            {
                if (path.ValueKind != JsonValueKind.Array || path.GetArrayLength() == 0 ||
                    new[] { "x1", "z1", "x2", "z2", "zFirst" }.Any(k => Has(body, k)))
                    return ActionResult.Fail("specify path of axis-aligned points or two endpoints");
                foreach (var point in path.EnumerateArray())
                {
                    if (point.ValueKind != JsonValueKind.Object) return ActionResult.Fail("each path point needs x,z");
                    vertices.Add(Point(point));
                }
            }
            else
            {
                var a = Point(body, "x1", "z1");
                var b = Point(body, "x2", "z2");
                vertices.Add(a);
                vertices.Add(Flag(body, "zFirst") ? new IntVec3(a.x, 0, b.z) : new IntVec3(b.x, 0, a.z));
                vertices.Add(b);
            }
            if (vertices.Any(c => !c.InBounds(map))) return ActionResult.Fail("coordinates out of bounds");
            var seen = new HashSet<IntVec3>();
            var plans = new List<Plan>();
            IntVec3 current = vertices[0];
            foreach (var end in vertices)
            {
                var delta = new IntVec3(Math.Sign(end.x - current.x), 0, Math.Sign(end.z - current.z));
                if (delta.x != 0 && delta.z != 0) return ActionResult.Fail("each segment must be axis aligned");
                for (;; current += delta)
                {
                    if (seen.Add(current))
                    {
                        var p = new Plan("conduit", def, current, Rot4.North, null);
                        p.Existing = map.thingGrid.ThingsListAtFast(current).FirstOrDefault(t =>
                            t.Faction == Faction.OfPlayer && (t.def == def || t.def.entityDefToBuild == def));
                        if (p.Existing == null) p.Error = p.Check(map);
                        plans.Add(p);
                    }
                    if (current == end) break;
                }
            }
            if (!preview && (partial || plans.All(p => p.Error == null)))
                foreach (var p in plans)
                {
                    p.Place(map);
                    if (p.Error != null && !partial) break;
                }
            int placed = plans.Count(p => p.Placed?.Spawned == true);
            bool complete = plans.All(p => p.Error == null);
            var data = new { preview, placed, complete, def = name, existing = plans.Count(p => p.Existing != null),
                results = plans.Select(p => p.Info()).ToArray() };
            if (!complete) return ActionResult.Fail("path has gaps, inspect results", data);
            if (!preview && placed == 0) return ActionResult.Fail("no new conduit blueprints", data);
            return ActionResult.Ok(preview ? "conduit preview" : "conduit path designated", data);
        }

        public static object CancelBlueprint(Map map, JsonElement body)
        {
            bool preview = Flag(body, "preview"), frames = Flag(body, "includeFrames"), partial = Flag(body, "allowPartial");
            bool ids = Has(body, "thingId") || Has(body, "thingIds");
            var all = Targets(map, body);
            var valid = all.Where(t => t.Faction == Faction.OfPlayer && (t is Blueprint || (frames && t is Frame))).ToList();
            var rejected = ids ? all.Except(valid).Select(t => t.ThingID).ToList() : new List<string>();
            var results = new List<object>();
            int cancelled = 0;
            foreach (var t in valid)
            {
                string id = t.ThingID;
                var pos = t.Position;
                if (!preview && (partial || rejected.Count == 0))
                {
                    try { if (!t.Destroyed) t.Destroy(DestroyMode.Cancel); }
                    catch (Exception e) { rejected.Add(id + ": " + e.Message); }
                    if (t.Destroyed) cancelled++;
                    else rejected.Add(id);
                }
                results.Add(new { thingId = id, pos.x, pos.z, frame = t is Frame, cancelled = t.Destroyed });
            }
            var data = new { preview, cancelled, results, rejected };
            return valid.Count == 0 || rejected.Count > 0 ? ActionResult.Fail("expected player blueprints or explicit includeFrames", data)
                : ActionResult.Ok(preview ? "cancellation preview" : "cancelled construction", data);
        }

        public static object Flick(Map map, JsonElement body)
        {
            var id = Text(body, "thingId");
            var t = map.listerThings.AllThings.FirstOrDefault(t => t.Spawned && t.Faction == Faction.OfPlayer && t.ThingID == id);
            var comp = t?.TryGetComp<CompFlickable>();
            if (comp == null) return ActionResult.Fail("player flickable not found: " + id);
            bool preview = Flag(body, "preview"), cancel = Flag(body, "cancelPending");
            if (cancel && Has(body, "enabled")) return ActionResult.Fail("specify enabled or cancelPending");
            bool Wanted() => comp.WantsFlick() ? !comp.SwitchIsOn : comp.SwitchIsOn;
            bool before = Wanted(), desired = cancel ? comp.SwitchIsOn : Flag(body, "enabled", before);
            object State() => new { preview, thingId = id, actual = comp.SwitchIsOn, before, desired,
                requested = Wanted(), pending = comp.WantsFlick(), changed = before != Wanted() };
            if (desired != before)
            {
                var controls = comp.CompGetGizmosExtra().OfType<Command_Toggle>().Where(g =>
                    g.Visible && !g.Disabled && g.toggleAction?.Target == comp && g.isActive?.Invoke() == before).ToList();
                if (controls.Count != 1) return ActionResult.Fail("no unique native flick control", State());
                if (!preview) controls[0].toggleAction();
            }
            return preview || Wanted() == desired ? ActionResult.Ok("flick state", State())
                : ActionResult.Fail("native switch did not accept requested state", State());
        }
    }
}
