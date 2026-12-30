using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.DataProtection;

namespace App.Web.Mcp;

/// <summary>
/// Signs and verifies MCP elicitation <c>requestState</c> tokens with a nonce, expiry,
/// tool name, and SHA-256 hash of the canonical arguments so confirmations survive
/// mobile process kills and cannot be replayed against altered arguments.
/// </summary>
internal static class McpConfirmState
{
    private const string ProtectorPurpose = "Habitinator.Mcp.ConfirmState.v1";
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(15);
    private static readonly byte[] FallbackKey = RandomNumberGenerator.GetBytes(32);

    private sealed record Payload(
        string Nonce,
        long IssuedAtUnixSeconds,
        long ExpiresAtUnixSeconds,
        string Tool,
        string ArgsSha256);

    public static string ComputeArgsHash(string canonicalArgs)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalArgs));
        return Convert.ToHexStringLower(bytes);
    }

    public static string ComputeBulkArchiveArgs(IReadOnlyList<Guid> itemIds)
    {
        var sorted = itemIds
            .Select(static id => id.ToString("D"))
            .Order(StringComparer.Ordinal);
        return string.Join(',', sorted);
    }

    public static string Create(
        IServiceProvider? services,
        string toolName,
        string canonicalArgs,
        TimeSpan? ttl = null)
    {
        var now = DateTimeOffset.UtcNow;
        var payload = new Payload(
            Nonce: Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
            IssuedAtUnixSeconds: now.ToUnixTimeSeconds(),
            ExpiresAtUnixSeconds: now.Add(ttl ?? DefaultTtl).ToUnixTimeSeconds(),
            Tool: toolName,
            ArgsSha256: ComputeArgsHash(canonicalArgs));
        var json = JsonSerializer.SerializeToUtf8Bytes(payload);

        var protector = services?.GetService<IDataProtectionProvider>()?.CreateProtector(ProtectorPurpose);
        if (protector is not null)
        {
            return "dp:" + Convert.ToBase64String(protector.Protect(json));
        }

        var sig = HMACSHA256.HashData(FallbackKey, json);
        return "hm:" + Convert.ToBase64String(json) + "." + Convert.ToBase64String(sig);
    }

    public static bool Verify(
        IServiceProvider? services,
        string? token,
        string expectedToolName,
        string expectedCanonicalArgs)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        byte[]? jsonBytes = null;
        if (token.StartsWith("dp:", StringComparison.Ordinal))
        {
            var protector = services?.GetService<IDataProtectionProvider>()?.CreateProtector(ProtectorPurpose);
            if (protector is null)
            {
                return false;
            }

            try
            {
                jsonBytes = protector.Unprotect(Convert.FromBase64String(token[3..]));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                return false;
            }
        }
        else if (token.StartsWith("hm:", StringComparison.Ordinal))
        {
            var parts = token[3..].Split('.', 2);
            if (parts.Length != 2)
            {
                return false;
            }

            try
            {
                var candidate = Convert.FromBase64String(parts[0]);
                var providedSig = Convert.FromBase64String(parts[1]);
                var expectedSig = HMACSHA256.HashData(FallbackKey, candidate);
                if (!CryptographicOperations.FixedTimeEquals(providedSig, expectedSig))
                {
                    return false;
                }

                jsonBytes = candidate;
            }
            catch (FormatException)
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        Payload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<Payload>(jsonBytes);
        }
        catch (JsonException)
        {
            return false;
        }

        if (payload is null
            || string.IsNullOrEmpty(payload.Nonce)
            || payload.ExpiresAtUnixSeconds < DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            || !string.Equals(payload.Tool, expectedToolName, StringComparison.Ordinal))
        {
            return false;
        }

        var expectedHash = Encoding.UTF8.GetBytes(ComputeArgsHash(expectedCanonicalArgs));
        var actualHash = Encoding.UTF8.GetBytes(payload.ArgsSha256);
        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }
}
