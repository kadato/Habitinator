using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace App.Shared.RCL.Models;

/// <summary>
///     Writes the concrete item fields and reads them back through the <c>section</c>
///     discriminator. The flat property names keep old clients and old exports readable.
/// </summary>
public sealed class BoardItemJsonConverter : JsonConverter<BoardItem>
{
    public override BoardItem? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var section = BoardSectionJson.ReadSection(document.RootElement)
                      ?? throw new JsonException("Board item JSON needs a 'section' discriminator.");
        return BoardSectionJson.Deserialize(document.RootElement, section, options);
    }

    public override void Write(Utf8JsonWriter writer, BoardItem value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case HabitItem habit:
                Write(writer, habit, options);
                break;
            case DailyItem daily:
                Write(writer, daily, options);
                break;
            case TodoItem todo:
                Write(writer, todo, options);
                break;
            default:
                throw new JsonException($"Unsupported board item type {value.GetType().Name}.");
        }
    }

    private static void Write<TItem>(Utf8JsonWriter writer, TItem value, JsonSerializerOptions options)
        where TItem : BoardItem
        => JsonSerializer.Serialize(writer, value, options.GetTypeInfo<TItem>());
}

/// <summary>
///     Serializes the sync and export wrapper as <c>{ section, item }</c>. The section on the
///     wrapper is the discriminator, so export files written before the item split still import.
/// </summary>
public sealed class BoardSyncItemJsonConverter : JsonConverter<BoardSyncItem>
{
    public override BoardSyncItem? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Board sync item must be a JSON object.");
        }

        if (!BoardSectionJson.TryGetProperty(root, "item", out var itemElement) || itemElement.ValueKind == JsonValueKind.Null)
        {
            var emptySection = BoardSectionJson.ReadSection(root) ?? default;
            return new BoardSyncItem(emptySection, null!);
        }

        var section = BoardSectionJson.ReadSection(root)
                      ?? BoardSectionJson.ReadSection(itemElement)
                      ?? throw new JsonException("Board sync item JSON needs a section.");
        return new BoardSyncItem(section, BoardSectionJson.Deserialize(itemElement, section, options));
    }

    public override void Write(Utf8JsonWriter writer, BoardSyncItem value, JsonSerializerOptions options)
    {
        var sectionName = options.PropertyNamingPolicy?.ConvertName("Section") ?? "Section";
        var itemName = options.PropertyNamingPolicy?.ConvertName("Item") ?? "Item";
        writer.WriteStartObject();
        writer.WriteNumber(sectionName, (int)value.Section);
        writer.WritePropertyName(itemName);
        JsonSerializer.Serialize(writer, value.Item, options.GetTypeInfo<BoardItem>());
        writer.WriteEndObject();
    }
}

internal static class BoardSectionJson
{
    public static BoardSection? ReadSection(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !BoardSectionJson.TryGetProperty(element, "section", out var section))
        {
            return null;
        }

        if (section.ValueKind == JsonValueKind.Number && section.TryGetInt32(out var number))
        {
            return Enum.IsDefined((BoardSection)number) ? (BoardSection)number : null;
        }

        if (section.ValueKind == JsonValueKind.String
            && Enum.TryParse<BoardSection>(section.GetString(), ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        return null;
    }

    /// <summary>
    ///     Looks up a property by name, ignoring case. Export files use PascalCase while the API
    ///     uses camelCase, and both must import.
    /// </summary>
    internal static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(name, out value))
            {
                return true;
            }

            var match = element.EnumerateObject()
                .Where(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                .Select(property => (JsonProperty?)property)
                .FirstOrDefault();
            if (match is { } found)
            {
                value = found.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    public static BoardItem Deserialize(JsonElement element, BoardSection section, JsonSerializerOptions options)
    {
        return section switch
        {
            BoardSection.Habit => element.Deserialize(options.GetTypeInfo<HabitItem>())
                                  ?? throw new JsonException("Habit item is null."),
            BoardSection.Daily => element.Deserialize(options.GetTypeInfo<DailyItem>())
                                  ?? throw new JsonException("Daily item is null."),
            BoardSection.Todo => element.Deserialize(options.GetTypeInfo<TodoItem>())
                                 ?? throw new JsonException("Todo item is null."),
            _ => throw new JsonException($"Unknown board section {section}.")
        };
    }
}
