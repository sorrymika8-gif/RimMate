using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RimMate.Core
{
    // Shared with scripts/migrate-rimagent.ps1. Does not depend on Unity or desktop clients.
    public static class LegacyDataMigration
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly JsonSerializerOptions Format = new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        // Only config.json and the two logs for known colony IDs are eligible. Do not
        // follow links into other mods, copy executables or reuse old desktop sessions.
        private static string Child(string parent, string name)
        {
            string path = Path.Combine(parent, name);
            if (Path.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing to migrate through a link: " + path);
            return path;
        }

        private static JsonObject ReadConfig(string path)
        {
            // A different mod may own the old folder. Require the v2 schema.
            var data = JsonNode.Parse(File.ReadAllText(path, Utf8),
                new JsonNodeOptions { PropertyNameCaseInsensitive = true }) as JsonObject;
            if (data?["harnesses"] is not JsonArray || data["colonies"] is not JsonObject ||
                data["pawnMultipliers"] is not JsonObject || data["autoBindCharacters"] is not JsonValue ||
                data["memoryBranch"] is not JsonValue || data["autoStartHarness"] is not JsonValue)
                throw new InvalidDataException("Unrecognized v2 config, left untouched: " + path);
            return data;
        }

        // Existing values, including false, empty arrays and explicit nulls, win.
        private static void FillMissing(JsonObject current, JsonObject old)
        {
            foreach (var pair in old)
            {
                if (!current.TryGetPropertyValue(pair.Key, out var value))
                    current.Add(pair.Key, pair.Value?.DeepClone());
                else if (value is JsonObject target && pair.Value is JsonObject source)
                    FillMissing(target, source);
            }
        }

        private static bool Same(JsonNode first, JsonNode second, string key) =>
            !string.IsNullOrWhiteSpace(first?[key]?.ToString()) &&
            string.Equals(first[key].ToString(), second?[key]?.ToString(), StringComparison.OrdinalIgnoreCase);

        private static void MergeConfig(JsonObject current, JsonObject old, bool restoreAppearance)
        {
            FillMissing(current, old);
            foreach (var pair in old["colonies"].AsObject())
            {
                if (pair.Value?["agents"] is not JsonArray previous ||
                    current["colonies"][pair.Key]?["agents"] is not JsonArray agents) continue;
                foreach (var profile in previous)
                {
                    if (string.IsNullOrWhiteSpace(profile?["agentId"]?.ToString()) ||
                        agents.Any(a => Same(profile, a, "agentId") || Same(profile, a, "pawnThingId") ||
                                        Same(profile, a, "characterId"))) continue;
                    agents.Add(profile.DeepClone());
                }
            }
            if (restoreAppearance)
                foreach (string key in new[] { "restoreLegacyClothTint", "forceWhiteCharacterTint", "showAgentRoomBubbles" })
                    if (old[key] is JsonValue value && value.TryGetValue<bool>(out bool enabled))
                        current[key] = enabled;
        }

        // Opt-in repair of known generated slots. Never take an identity away from
        // another slot, or change a generated ID that actually has a profile.
        private static void RepairSlots(JsonObject config, IDictionary<string, string> repairs, List<string> report)
        {
            var slots = config["harnesses"].AsArray();
            var colonies = config["colonies"].AsObject().Select(p => p.Value).OfType<JsonObject>().ToArray();
            foreach (var slot in slots.OfType<JsonObject>())
            {
                string id = slot["id"]?.ToString(), previous = slot["agentId"]?.ToString();
                if (!repairs.TryGetValue(slot["kind"] + "/" + id + "/" + previous, out string target)) continue;
                bool Bound(string agentId) => colonies.Any(c => c["agents"] is JsonArray profiles &&
                    profiles.Any(p => string.Equals(p?["agentId"]?.ToString(), agentId, StringComparison.OrdinalIgnoreCase)));
                if (!Bound(target) || Bound(previous) || slots.Any(s => s != slot &&
                    (Same(slot, s, "id") || Same(slot, s, "kind") ||
                     string.Equals(s?["agentId"]?.ToString(), target, StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidDataException("Ambiguous slot or profile, cannot safely repair " + id);
                slot["agentId"] = target;
                report.Add(id + ": " + previous + " -> " + target);
                foreach (var colony in colonies)
                {
                    if (colony["harnessSessions"] is not JsonObject sessions) continue;
                    sessions.Remove(previous);
                    sessions.Remove(target);
                }
            }
        }

        // Event IDs restart at ev-1 every session. Older rows may have no sessionId.
        private static string RecordKey(string line, bool events)
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var row = doc.RootElement;
                if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty("id", out var id) &&
                    id.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(id.GetString()))
                {
                    if (!events) return "chat:" + id.GetString();
                    if (row.TryGetProperty("sessionId", out var session) && session.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrEmpty(session.GetString())) return session.GetString() + "/" + id.GetString();
                }
            }
            catch (JsonException) { } // Preserve damaged lines verbatim, like MemoryStore.
            return line;
        }

        public static string[] Run(string saveData, bool apply, bool mergeExisting, bool restoreAppearance,
            IDictionary<string, string> repairs)
        {
            var report = new List<string>();
            string destRoot = Child(saveData, "RimMate"), destConfig = Child(destRoot, "config.json");
            bool existing = File.Exists(destConfig);
            if (!mergeExisting && existing) return Array.Empty<string>();
            string sourceRoot = Child(saveData, "RimAgent"), sourceConfig = Child(sourceRoot, "config.json");
            if (!File.Exists(sourceConfig)) return Array.Empty<string>();
            var old = ReadConfig(sourceConfig);
            foreach (var pair in old["colonies"].AsObject())
                if (pair.Value is JsonObject colony) colony.Remove("harnessSessions");
            var current = existing ? ReadConfig(destConfig) : old;
            var before = existing ? current.DeepClone() : null;
            if (existing) MergeConfig(current, old, restoreAppearance);
            if (repairs != null) RepairSlots(current, repairs, report);

            string backupRoot = Path.Combine(destRoot, "before-rimagent-" + Guid.NewGuid().ToString("N"));
            void Publish(string path, Action<string> write)
            {
                report.Add(Path.GetRelativePath(destRoot, path));
                if (!apply) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    write(temp);
                    if (mergeExisting && File.Exists(path))
                    {
                        string backup = Path.Combine(backupRoot, Path.GetRelativePath(destRoot, path));
                        Directory.CreateDirectory(Path.GetDirectoryName(backup));
                        File.Replace(temp, path, backup);
                    }
                    else File.Move(temp, path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }

            string sourceMemory = Child(sourceRoot, "memory"), destMemory = Child(destRoot, "memory");
            foreach (var pair in old["colonies"].AsObject())
            {
                string key = pair.Key;
                if (key.Length != 16 || !key.All(Uri.IsHexDigit)) continue;
                foreach (string name in new[] { "chat.jsonl", "events.jsonl" })
                {
                    string from = Child(Child(sourceMemory, key), name), to = Child(Child(destMemory, key), name);
                    if (!File.Exists(from)) continue;
                    if (!File.Exists(to))
                    {
                        Publish(to, temp => File.Copy(from, temp));
                        continue;
                    }
                    if (!mergeExisting) continue;
                    bool events = name == "events.jsonl";
                    var seen = new HashSet<string>(File.ReadLines(to, Utf8).Select(line => RecordKey(line, events)));
                    var missing = File.ReadLines(from, Utf8).Where(line => !seen.Contains(RecordKey(line, events))).ToList();
                    if (missing.Count == 0) continue;
                    Publish(to, temp =>
                    {
                        // The old log precedes the new one. Preserve the new tail, including incomplete lines.
                        using var output = new StreamWriter(temp, false, Utf8) { NewLine = "\n" };
                        foreach (string line in missing) output.WriteLine(line);
                        output.Write(File.ReadAllText(to, Utf8));
                    });
                }
            }
            // Config is published last so an interrupted first import is safe to retry.
            if (!JsonNode.DeepEquals(before, current))
                Publish(destConfig, temp => File.WriteAllText(temp, current.ToJsonString(Format), Utf8));
            if (Directory.Exists(backupRoot)) report.Add("Backup: " + backupRoot);
            return report.ToArray();
        }
    }
}
