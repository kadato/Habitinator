using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>
///     Trim-safe JSON access through <see cref="SharedJsonSerializerContext" />.
///     Every type serialized on the client must be listed in the context. A missing type
///     throws at the call site instead of falling back to the reflection serializer.
/// </summary>
public static class SharedJson
{
    /// <summary>Source-generated metadata for one type. Throws when the context does not cover it.</summary>
    public static JsonTypeInfo<T> Info<T>()
    {
        return SharedJsonSerializerContext.Default.GetTypeInfo(typeof(T)) as JsonTypeInfo<T>
               ?? throw new NotSupportedException(
                   $"Add [JsonSerializable(typeof({typeof(T).Name}))] to {nameof(SharedJsonSerializerContext)}.");
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Info<T>());

    /// <summary>Serializes a value whose compile-time type is <see cref="object" />, using its runtime type.</summary>
    public static string SerializeObject(object value)
    {
        var jsonTypeInfo = SharedJsonSerializerContext.Default.GetTypeInfo(value.GetType())
                           ?? throw new NotSupportedException(
                               $"Add [JsonSerializable(typeof({value.GetType().Name}))] to {nameof(SharedJsonSerializerContext)}.");
        return JsonSerializer.Serialize(value, jsonTypeInfo);
    }

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize(json, Info<T>());
}

/// <summary>
///     JSON for local settings. Null values are written, so an explicitly null property
///     round-trips instead of falling back to its constructor default.
/// </summary>
public static class SharedStorageJson
{
    public static string Serialize<T>(T value)
        => JsonSerializer.Serialize(value, StorageInfo<T>());

    public static T? Deserialize<T>(string json)
        => JsonSerializer.Deserialize(json, StorageInfo<T>());

    private static JsonTypeInfo<T> StorageInfo<T>()
        => StorageJsonSerializerContext.Default.GetTypeInfo(typeof(T)) as JsonTypeInfo<T>
           ?? throw new NotSupportedException(
               $"Add [JsonSerializable(typeof({typeof(T).Name}))] to {nameof(StorageJsonSerializerContext)}.");
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(
    PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)]
[System.Text.Json.Serialization.JsonSerializable(typeof(NotificationSettings))]
[System.Text.Json.Serialization.JsonSerializable(typeof(UserPreferences))]
internal partial class StorageJsonSerializerContext : System.Text.Json.Serialization.JsonSerializerContext
{
}

/// <summary>
///     JSON for export files. Exports keep their PascalCase, indented shape, while the API
///     and the local store use <see cref="SharedJsonSerializerContext" /> and its camelCase
///     conventions.
/// </summary>
public static class SharedExportJson
{
    public static string Serialize(UserDataExportDto export)
        => JsonSerializer.Serialize(export, ExportJsonSerializerContext.Default.UserDataExportDto);
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(UserDataExportDto))]
[System.Text.Json.Serialization.JsonSerializable(typeof(BoardItem))]
[System.Text.Json.Serialization.JsonSerializable(typeof(HabitItem))]
[System.Text.Json.Serialization.JsonSerializable(typeof(DailyItem))]
[System.Text.Json.Serialization.JsonSerializable(typeof(TodoItem))]
[System.Text.Json.Serialization.JsonSerializable(typeof(BoardSyncItem))]
internal partial class ExportJsonSerializerContext : System.Text.Json.Serialization.JsonSerializerContext
{
}
