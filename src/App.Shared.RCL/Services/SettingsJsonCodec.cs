namespace App.Shared.RCL.Services;

/// <summary>Generic JSON codec for settings models with a default fallback.</summary>
public static class SettingsJsonCodec
{
    public static string Serialize<T>(T settings)
    {
        return SharedStorageJson.Serialize(settings);
    }

    public static T DeserializeOrDefault<T>(string? json, Func<T> createDefault, Func<T, T>? normalize = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return createDefault();
        }

        try
        {
            var parsed = SharedStorageJson.Deserialize<T>(json);
            if (parsed is null)
            {
                return createDefault();
            }

            return normalize is null ? parsed : normalize(parsed);
        }
        catch (System.Text.Json.JsonException)
        {
            return createDefault();
        }
    }
}
