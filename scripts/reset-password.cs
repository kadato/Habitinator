#!/usr/bin/env dotnet
#:property RunAnalyzers=false
// Reset a Habitinator password by writing a new ASP.NET Core Identity hash into
// the AspNetUsers table. Use this when the reset email cannot be delivered.
//
//   HABITINATOR_DB='Host=...;Database=...;Username=...;Password=...' \
//     dotnet scripts/reset-password.cs user@example.com 'NewPassword123'
//
// Leave the password out to use HABITINATOR_NEW_PASSWORD or to generate one.
// Existing sessions are signed out because the security stamp changes.

#:package Npgsql
#:package Microsoft.Extensions.Identity.Core

using System.Security.Cryptography;

using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

using Npgsql;

const int MinimumPasswordLength = 8;

var hasher = new PasswordHasher<object>(Options.Create(new PasswordHasherOptions
{
    CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3
}));

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("""
        Usage:
          HABITINATOR_DB='<connection string>' dotnet scripts/reset-password.cs <email> [new-password]

        If new-password is omitted, HABITINATOR_NEW_PASSWORD is used. If that is
        unset, a random password is generated and printed.

        Options:
          --hash-only   Print an Identity hash for a password and exit. Needs no
                        database. Pass the password as the second argument.
        """);
    return 1;
}

var hashOnly = args.Contains("--hash-only");
var positional = args.Where(static arg => !arg.StartsWith("--", StringComparison.Ordinal)).ToArray();

if (hashOnly)
{
    return await RunHashOnlyAsync(hasher, positional);
}

var input = ResolveInput(positional);
if (input is null)
{
    return 2;
}

var (email, password, generated, connectionString) = input.Value;
return await ResetPasswordAsync(hasher, email, password, generated, connectionString);

static async Task<int> RunHashOnlyAsync(PasswordHasher<object> hasher, string[] positional)
{
    if (positional.Length < 2)
    {
        await Console.Error.WriteLineAsync("--hash-only needs an email and a password.");
        return 2;
    }

    var hash = hasher.HashPassword(new object(), positional[1]);
    var matches = hasher.VerifyHashedPassword(new object(), hash, positional[1])
        != PasswordVerificationResult.Failed;
    Console.WriteLine(hash);
    Console.WriteLine(matches ? "Hash verified." : "Hash verification failed.");
    return matches ? 0 : 3;
}

static (string Email, string Password, bool Generated, string ConnectionString)? ResolveInput(string[] positional)
{
    if (positional.Length == 0)
    {
        Console.Error.WriteLine("Pass the account email.");
        return null;
    }

    var email = positional[0].Trim();
    if (email.Length == 0)
    {
        Console.Error.WriteLine("The email is empty.");
        return null;
    }

    var password = positional.Length > 1
        ? positional[1]
        : Environment.GetEnvironmentVariable("HABITINATOR_NEW_PASSWORD");

    var generated = false;
    if (string.IsNullOrEmpty(password))
    {
        password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        generated = true;
    }

    if (password.Length < MinimumPasswordLength)
    {
        Console.Error.WriteLine($"The password must be at least {MinimumPasswordLength} characters.");
        return null;
    }

    var connectionString = Environment.GetEnvironmentVariable("HABITINATOR_DB");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        Console.Error.WriteLine("Set HABITINATOR_DB to the Postgres connection string.");
        return null;
    }

    return (email, password, generated, connectionString);
}

static async Task<int> ResetPasswordAsync(
    PasswordHasher<object> hasher,
    string email,
    string password,
    bool generated,
    string connectionString)
{
    var passwordHash = hasher.HashPassword(new object(), password);
    var stamp = Guid.NewGuid().ToString();

    await using var db = new NpgsqlConnection(connectionString);
    await db.OpenAsync();
    await using var transaction = await db.BeginTransactionAsync();

    await using var update = new NpgsqlCommand("""
        UPDATE "AspNetUsers"
        SET "PasswordHash" = @hash,
            "SecurityStamp" = @stamp,
            "ConcurrencyStamp" = @stamp,
            "LockoutEnd" = NULL,
            "AccessFailedCount" = 0
        WHERE "NormalizedEmail" = UPPER(@email) OR LOWER("Email") = LOWER(@email)
        RETURNING "Id"
        """, db, transaction);
    update.Parameters.AddWithValue("hash", passwordHash);
    update.Parameters.AddWithValue("stamp", stamp);
    update.Parameters.AddWithValue("email", email);

    var userId = await update.ExecuteScalarAsync();
    if (userId is null)
    {
        await transaction.RollbackAsync();
        await Console.Error.WriteLineAsync($"No account found for {email}.");
        return 4;
    }

    await using var read = new NpgsqlCommand("""
        SELECT "PasswordHash" FROM "AspNetUsers" WHERE "Id" = @id
        """, db, transaction);
    read.Parameters.AddWithValue("id", userId);

    var stored = (string?)await read.ExecuteScalarAsync();
    var verified = stored is not null
        && hasher.VerifyHashedPassword(new object(), stored, password) != PasswordVerificationResult.Failed;

    if (!verified)
    {
        await transaction.RollbackAsync();
        await Console.Error.WriteLineAsync("The stored hash did not verify. Rolled back.");
        return 5;
    }

    await transaction.CommitAsync();

    Console.WriteLine($"Password updated for {email}, user {userId}.");
    if (generated)
    {
        Console.WriteLine($"New password: {password}");
    }

    return 0;
}
