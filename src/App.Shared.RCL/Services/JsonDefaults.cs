using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace App.Shared.RCL.Services;

/// <summary>Shared JSON serialization options used across the app.</summary>
public static class JsonDefaults
{
    /// <summary>Web/API conventions: camelCase, case-insensitive reads, nulls omitted on write.</summary>
    public static readonly JsonSerializerOptions Api = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = CreateApiResolver()
    };

    /// <summary>
    ///     Strict contract options for schema verification and contract tests: rejects unmapped
    ///     fields and enforces required constructor parameters and nullability annotations.
    /// </summary>
    public static readonly JsonSerializerOptions StrictApi = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        TypeInfoResolver = CreateApiResolver()
    };

    /// <summary>
    ///     Builds the resolver for the API options. The source-generated context covers every
    ///     wire type. Hosts with reflection enabled also keep the fallback for types that never
    ///     reach the client. Client code must use <see cref="SharedJson" /> so the app also runs
    ///     on a host without the fallback.
    /// </summary>
    private static IJsonTypeInfoResolver CreateApiResolver()
    {
        if (!JsonSerializer.IsReflectionEnabledByDefault)
        {
            return SharedJsonSerializerContext.Default;
        }

        return JsonTypeInfoResolver.Combine(SharedJsonSerializerContext.Default, CreateReflectionResolver());
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Only reached when JsonSerializer.IsReflectionEnabledByDefault is true, as in the server, tests, and the Blazor WASM client.")]
    private static DefaultJsonTypeInfoResolver CreateReflectionResolver() => new();
}
