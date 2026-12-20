using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RimAgent.Core;
using Verse;

namespace RimAgent.Actions
{
    internal static class ColonyInputs
    {
        internal static bool Has(JsonElement body, string key) => JsonCodec.TryGetPropCI(body, key, out _);

        internal static bool Flag(JsonElement body, string key, bool fallback = false) =>
            !Has(body, key) ? fallback : JsonCodec.GetNullableBool(body, key)
                ?? throw new ArgumentException(key + " must be boolean");

        internal static string Text(JsonElement body, string key, string fallback = "")
        {
            if (!JsonCodec.TryGetPropCI(body, key, out var el)) return fallback;
            if (el.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(el.GetString()))
                throw new ArgumentException(key + " must be a nonempty string");
            return el.GetString().Trim();
        }

        internal static List<string> Strings(JsonElement body, string key)
        {
            if (!JsonCodec.TryGetPropCI(body, key, out var el)) return new List<string>();
            if (el.ValueKind != JsonValueKind.Array || el.EnumerateArray().Any(e =>
                    e.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(e.GetString())))
                throw new ArgumentException(key + " must be an array of nonempty strings");
            return JsonCodec.GetStringList(body, key);
        }

        internal static IntVec3 Point(JsonElement body, string x = "x", string z = "z") =>
            new IntVec3(JsonCodec.GetInt(body, x, -1), 0, JsonCodec.GetInt(body, z, -1));

        internal static CellRect Rect(Map map, JsonElement body)
        {
            IntVec3 c = Point(body);
            int w = JsonCodec.GetInt(body, "width", 1), h = JsonCodec.GetInt(body, "height", 1);
            if (w < 1 || h < 1 || !c.InBounds(map) || w > map.Size.x - c.x || h > map.Size.z - c.z)
                throw new ArgumentException("rectangle out of bounds, provide x,z and positive width,height");
            return new CellRect(c.x, c.z, w, h);
        }

        // Exact IDs and area selection are mutually exclusive. A malformed list must
        // never broaden a destructive operation to an entire area.
        internal static List<Thing> Targets(Map map, JsonElement body, bool rectangular = false)
        {
            string id = Text(body, "thingId");
            bool plural = Has(body, "thingIds");
            bool area = Has(body, "x") || Has(body, "z") || Has(body, "width") || Has(body, "height") || Has(body, "radius");
            if ((id.Length > 0 ? 1 : 0) + (plural ? 1 : 0) + (area ? 1 : 0) != 1)
                throw new ArgumentException("specify exactly one of thingId, thingIds or x,z with optional size");
            if (!area)
            {
                var ids = plural ? Strings(body, "thingIds").ToHashSet() : new HashSet<string> { id };
                if (ids.Count == 0) throw new ArgumentException("thingIds is empty");
                var found = map.listerThings.AllThings.Where(t => t.Spawned && ids.Remove(t.ThingID)).ToList();
                if (ids.Count > 0) throw new ArgumentException("unknown thingIds on map: " + string.Join(", ", ids));
                return found;
            }
            if (rectangular ? Has(body, "radius") : Has(body, "width") || Has(body, "height"))
                throw new ArgumentException(rectangular ? "use width,height" : "use radius");
            var result = new HashSet<Thing>();
            if (rectangular)
            {
                foreach (var c in Rect(map, body)) result.UnionWith(map.thingGrid.ThingsListAtFast(c));
            }
            else
            {
                IntVec3 center = Point(body);
                int r = JsonCodec.GetInt(body, "radius", 0);
                if (!center.InBounds(map) || r < 0) throw new ArgumentException("center out of bounds or negative radius");
                long rr = (long)r * r;
                int dx = Math.Min(r, map.Size.x), dz = Math.Min(r, map.Size.z);
                for (int x = Math.Max(0, center.x - dx); x <= Math.Min(map.Size.x - 1, center.x + dx); x++)
                    for (int z = Math.Max(0, center.z - dz); z <= Math.Min(map.Size.z - 1, center.z + dz); z++)
                    {
                        var c = new IntVec3(x, 0, z);
                        if (center.DistanceToSquared(c) <= rr) result.UnionWith(map.thingGrid.ThingsListAtFast(c));
                    }
            }
            return result.ToList();
        }

        internal static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // Never select the first def in mod load order. Aliases and partial
        // translations are only hints after an exact defName/label lookup.
        internal static List<T> Matches<T>(IEnumerable<T> source, string key, string alias = null,
            Func<T,bool> additional = null) where T : Def
        {
            if (key.Length == 0) return new List<T>();
            var defs = source.ToList();
            var result = defs.Where(d => Same(d.defName, key)).ToList();
            if (result.Count == 0) result = defs.Where(d => Same(d.label, key)).ToList();
            if (result.Count == 0) result = defs.Where(d => Same(d.defName, alias) ||
                d.defName.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 ||
                d.label?.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 || additional?.Invoke(d) == true).ToList();
            return result;
        }
    }
}
