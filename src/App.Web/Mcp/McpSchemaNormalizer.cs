using System.Text.Json;
using System.Text.Json.Nodes;

namespace App.Web.Mcp;

/// <summary>
/// Normalizes MCP tool JSON Schemas for strict consumers such as Gemini. Gemini rejects
/// array type unions like ["string", "null"], null anyOf branches, $ref, $defs, and
/// missing object properties. This normalizer removes each of those forms.
/// </summary>
internal static class McpSchemaNormalizer
{
    public static JsonElement Normalize(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return schema;
        }

        var root = JsonNode.Parse(schema.GetRawText()) as JsonObject;
        if (root is null)
        {
            return schema;
        }

        var defs = ExtractDefs(root);
        root.Remove("$schema");
        root.Remove("$defs");
        root.Remove("definitions");

        NormalizeNode(root, defs, isRoot: true);

        return JsonSerializer.SerializeToElement(root);
    }

    private static Dictionary<string, JsonObject> ExtractDefs(JsonObject root)
    {
        var defs = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        CollectDefs(root, "$defs", defs);
        CollectDefs(root, "definitions", defs);
        return defs;
    }

    private static void CollectDefs(JsonObject root, string key, Dictionary<string, JsonObject> defs)
    {
        if (!root.TryGetPropertyValue(key, out var node) || node is not JsonObject obj)
        {
            return;
        }

        foreach (var kv in obj)
        {
            if (kv.Value is JsonObject defObj)
            {
                defs[$"#/{key}/{kv.Key}"] = defObj;
            }
        }
    }

    private static void NormalizeNode(JsonObject obj, Dictionary<string, JsonObject> defs, bool isRoot)
    {
        InlineRef(obj, defs);
        UnwrapNullableCombinator(obj, "anyOf", defs);
        UnwrapNullableCombinator(obj, "oneOf", defs);
        CollapseTypeArray(obj);
        ConvertConstToEnum(obj);

        if (isRoot && !obj.ContainsKey("type"))
        {
            obj["type"] = "object";
        }

        if (IsType(obj, "object") && !obj.ContainsKey("properties"))
        {
            obj["properties"] = new JsonObject();
        }

        if (IsType(obj, "array") && !obj.ContainsKey("items"))
        {
            obj["items"] = new JsonObject { ["type"] = "string" };
        }

        if (obj.TryGetPropertyValue("properties", out var propsNode) && propsNode is JsonObject props)
        {
            foreach (var kv in props.ToList())
            {
                if (kv.Value is JsonObject propObj)
                {
                    NormalizeNode(propObj, defs, isRoot: false);
                }
            }
        }

        NormalizeChildObject(obj, "items", defs);
        NormalizeChildObject(obj, "additionalProperties", defs);
    }

    private static void NormalizeChildObject(JsonObject obj, string key, Dictionary<string, JsonObject> defs)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is JsonObject childObj)
        {
            NormalizeNode(childObj, defs, isRoot: false);
        }
    }

    private static void InlineRef(JsonObject obj, Dictionary<string, JsonObject> defs)
    {
        if (!obj.TryGetPropertyValue("$ref", out var refNode) || refNode is not JsonValue refVal)
        {
            return;
        }

        var refKey = refVal.TryGetValue<string>(out var s) ? s : null;
        if (refKey is null || !defs.TryGetValue(refKey, out var target))
        {
            return;
        }

        obj.Remove("$ref");
        MergeMissingProperties(obj, target);
    }

    private static void MergeMissingProperties(JsonObject target, JsonObject source)
    {
        foreach (var kv in source.Where(kv => !target.ContainsKey(kv.Key)))
        {
            target[kv.Key] = kv.Value?.DeepClone();
        }
    }

    private static void UnwrapNullableCombinator(JsonObject obj, string keyword, Dictionary<string, JsonObject> defs)
    {
        if (!obj.TryGetPropertyValue(keyword, out var combNode) || combNode is not JsonArray branches)
        {
            return;
        }

        var nonNull = new List<JsonObject>();
        var sawNull = false;
        foreach (var branchObj in branches.OfType<JsonObject>())
        {
            InlineRef(branchObj, defs);
            if (IsNullSchema(branchObj))
            {
                sawNull = true;
                continue;
            }

            nonNull.Add(branchObj);
        }

        if (nonNull.Count == 1)
        {
            obj.Remove(keyword);
            MergeMissingProperties(obj, nonNull[0]);
            return;
        }

        if (sawNull && nonNull.Count > 1)
        {
            var cleaned = new JsonArray();
            foreach (var item in nonNull)
            {
                NormalizeNode(item, defs, isRoot: false);
                cleaned.Add(item.DeepClone());
            }

            obj[keyword] = cleaned;
        }
    }

    private static void CollapseTypeArray(JsonObject obj)
    {
        if (!obj.TryGetPropertyValue("type", out var typeNode) || typeNode is not JsonArray typeArray)
        {
            return;
        }

        var types = typeArray
            .OfType<JsonValue>()
            .Select(val => val.TryGetValue<string>(out var s) ? s : null)
            .Where(s => !string.IsNullOrEmpty(s) && !string.Equals(s, "null", StringComparison.Ordinal))
            .Cast<string>()
            .ToList();

        obj["type"] = types.Count > 0 ? types[0] : "string";
    }

    private static void ConvertConstToEnum(JsonObject obj)
    {
        if (!obj.TryGetPropertyValue("const", out var constNode))
        {
            return;
        }

        obj.Remove("const");
        if (!obj.ContainsKey("enum"))
        {
            obj["enum"] = new JsonArray { constNode?.DeepClone() };
        }
    }

    private static bool IsNullSchema(JsonObject obj) =>
        obj.TryGetPropertyValue("type", out var t)
        && t is JsonValue val
        && val.TryGetValue<string>(out var s)
        && string.Equals(s, "null", StringComparison.Ordinal);

    private static bool IsType(JsonObject obj, string expected) =>
        obj.TryGetPropertyValue("type", out var t)
        && t is JsonValue val
        && val.TryGetValue<string>(out var s)
        && string.Equals(s, expected, StringComparison.Ordinal);
}
