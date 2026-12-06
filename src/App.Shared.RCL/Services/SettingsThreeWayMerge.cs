using System.Text.Json.Nodes;

namespace App.Shared.RCL.Services;

/// <summary>
///     Three-way merge for settings documents. A field only one side changed keeps that
///     side's value. A field both sides changed takes the local value, because the local
///     write is the one currently being sent. Nested objects merge field by field.
/// </summary>
public static class SettingsThreeWayMerge
{
    public static string Merge(string? baseJson, string localJson, string serverJson)
    {
        var baseNode = Parse(baseJson);
        var localNode = Parse(localJson);
        var serverNode = Parse(serverJson);
        var merged = MergeNode(baseNode, localNode, serverNode);
        return merged?.ToJsonString() ?? "null";
    }

    public static bool AreEqual(string leftJson, string rightJson) =>
        JsonNode.DeepEquals(Parse(leftJson), Parse(rightJson));

    private static JsonNode? MergeNode(JsonNode? baseNode, JsonNode? localNode, JsonNode? serverNode)
    {
        var localChanged = !JsonNode.DeepEquals(localNode, baseNode);
        var serverChanged = !JsonNode.DeepEquals(serverNode, baseNode);

        if (localChanged && serverChanged)
        {
            return baseNode is JsonObject baseObject
                   && localNode is JsonObject localObject
                   && serverNode is JsonObject serverObject
                ? MergeObject(baseObject, localObject, serverObject)
                : localNode?.DeepClone();
        }

        if (localChanged)
        {
            return localNode?.DeepClone();
        }

        if (serverChanged)
        {
            return serverNode?.DeepClone();
        }

        return serverNode?.DeepClone() ?? localNode?.DeepClone() ?? baseNode?.DeepClone();
    }

    private static JsonObject MergeObject(JsonObject baseObject, JsonObject localObject, JsonObject serverObject)
    {
        var merged = new JsonObject();
        foreach (var name in CollectNames(baseObject, localObject, serverObject))
        {
            var baseNode = ReadProperty(baseObject, name);
            var localNode = ReadProperty(localObject, name);
            var serverNode = ReadProperty(serverObject, name);
            merged[name] = MergeNode(baseNode, localNode, serverNode);
        }

        return merged;
    }

    private static IEnumerable<string> CollectNames(params JsonObject[] objects)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in objects.SelectMany(node => node).Where(property => seen.Add(property.Key)))
        {
            yield return property.Key;
        }
    }

    private static JsonNode? ReadProperty(JsonObject node, string name) =>
        node.TryGetPropertyValue(name, out var value) ? value : null;

    private static JsonNode? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
