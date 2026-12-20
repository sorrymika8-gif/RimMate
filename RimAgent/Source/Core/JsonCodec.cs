using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RimAgent.Core
{
    internal static class JsonCodec
    {
        public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
        };

        public static readonly JsonSerializerOptions PrettyOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
        };

        public static string Serialize<T>(T value, bool pretty = false)
        {
            return JsonSerializer.Serialize(value, pretty ? PrettyOptions : Options);
        }

        public static T Deserialize<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return default;
            return JsonSerializer.Deserialize<T>(json, Options);
        }

        public static JsonDocument ParseDoc(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return JsonDocument.Parse("{}");
            return JsonDocument.Parse(json);
        }

        public static string ValidateFields(JsonElement body, string integers, string flags)
        {
            if (body.ValueKind != JsonValueKind.Object) return "expected an object";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in body.EnumerateObject())
            {
                if (!seen.Add(p.Name)) return "duplicate argument: " + p.Name;
                string key = " " + p.Name + " ";
                if ((" " + integers + " ").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 &&
                    !GetNullableInt(body, p.Name).HasValue) return p.Name + " must be an integer";
                if ((" " + flags + " ").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 &&
                    !GetNullableBool(body, p.Name).HasValue) return p.Name + " must be boolean";
            }
            return null;
        }

        public static string GetStr(JsonElement el, string prop, string fallback = "")
        {
            if (el.ValueKind != JsonValueKind.Object) return fallback;
            if (!TryGetPropCI(el, prop, out JsonElement val)) return fallback;
            if (val.ValueKind == JsonValueKind.String) return val.GetString() ?? fallback;
            if (val.ValueKind == JsonValueKind.Null || val.ValueKind == JsonValueKind.Undefined) return fallback;
            return val.ToString();
        }

        public static int GetInt(JsonElement el, string prop, int fallback = 0)
        {
            if (el.ValueKind != JsonValueKind.Object) return fallback;
            if (!TryGetPropCI(el, prop, out JsonElement val)) return fallback;
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int i)) return i;
            if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out int p)) return p;
            return fallback;
        }

        public static int? GetNullableInt(JsonElement el, string prop)
        {
            if (el.ValueKind != JsonValueKind.Object) return null;
            if (!TryGetPropCI(el, prop, out JsonElement val)) return null;
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int i)) return i;
            if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out int p)) return p;
            return null;
        }

        public static bool GetBool(JsonElement el, string prop, bool fallback = false)
        {
            if (el.ValueKind != JsonValueKind.Object) return fallback;
            if (!TryGetPropCI(el, prop, out JsonElement val)) return fallback;
            if (val.ValueKind == JsonValueKind.True) return true;
            if (val.ValueKind == JsonValueKind.False) return false;
            if (val.ValueKind == JsonValueKind.String)
            {
                string s = (val.GetString() ?? "").Trim();
                if (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1") return true;
                if (s.Equals("false", StringComparison.OrdinalIgnoreCase) || s == "0") return false;
            }
            return fallback;
        }

        public static float? GetNullableFloat(JsonElement el, string prop)
        {
            if (el.ValueKind != JsonValueKind.Object) return null;
            if (!TryGetPropCI(el, prop, out JsonElement val)) return null;
            if (val.ValueKind == JsonValueKind.Number && val.TryGetSingle(out float f)) return f;
            if (val.ValueKind == JsonValueKind.Number && val.TryGetDouble(out double d)) return (float)d;
            if (val.ValueKind == JsonValueKind.String &&
                float.TryParse(val.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float p))
                return p;
            return null;
        }

        public static bool? GetNullableBool(JsonElement el, string prop)
        {
            if (el.ValueKind != JsonValueKind.Object) return null;
            if (!TryGetPropCI(el, prop, out JsonElement val)) return null;
            if (val.ValueKind == JsonValueKind.True) return true;
            if (val.ValueKind == JsonValueKind.False) return false;
            return null;
        }

        public static List<string> GetStringList(JsonElement el, string prop)
        {
            var result = new List<string>();
            if (el.ValueKind != JsonValueKind.Object) return result;
            if (!TryGetPropCI(el, prop, out JsonElement val) || val.ValueKind != JsonValueKind.Array) return result;
            foreach (JsonElement item in val.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    string s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) result.Add(s.Trim());
                }
            }
            return result;
        }

        public static bool TryGetPropCI(JsonElement el, string prop, out JsonElement value)
        {
            if (el.TryGetProperty(prop, out value)) return true;
            foreach (JsonProperty p in el.EnumerateObject())
            {
                if (p.Name.Equals(prop, StringComparison.OrdinalIgnoreCase))
                {
                    value = p.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }
    }
}
