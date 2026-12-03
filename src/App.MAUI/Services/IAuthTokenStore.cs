namespace App.MAUI.Services;

public interface IAuthTokenStore
{
    Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default);

    Task SetAccessTokenAsync(string? token, CancellationToken cancellationToken = default);

    Task<string?> GetEmailAsync(CancellationToken cancellationToken = default);

    Task SetEmailAsync(string? email, CancellationToken cancellationToken = default);
}

/// <summary>
///     Unpackaged Windows <see cref="SecureStorage" /> uses a single <c>securestorage.dat</c> with exclusive create.
///     Parallel HTTP 401s, see <see cref="ClearSessionOnUnauthorizedHandler" />, must not run
///     <c>Remove</c>/<c>Set</c> concurrently.
/// </summary>
public sealed class AuthTokenStore : IAuthTokenStore
{
    private const int IoRetries = 3;
    private static readonly SemaphoreSlim StorageLock = new(1, 1);
    private static readonly CachedSecret Token = new("habitinator.jwt");
    private static readonly CachedSecret Email = new("habitinator.email");

    public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        Token.GetAsync(cancellationToken);

    public Task SetAccessTokenAsync(string? token, CancellationToken cancellationToken = default) =>
        Token.SetAsync(token, cancellationToken);

    public Task<string?> GetEmailAsync(CancellationToken cancellationToken = default) =>
        Email.GetAsync(cancellationToken);

    public Task SetEmailAsync(string? email, CancellationToken cancellationToken = default) =>
        Email.SetAsync(email, cancellationToken);

    /// <summary>
    ///     One secure entry with an in-memory copy. The session, the board key, and sync all read
    ///     the token, and on Android each encrypted read costs hundreds of milliseconds. Writes
    ///     update the copy, so a login or logout is visible immediately.
    /// </summary>
    private sealed class CachedSecret(string key)
    {
        private string? _value;
        private bool _loaded;

        public Task<string?> GetAsync(CancellationToken cancellationToken) =>
            RunSerializedAsync(
                async () =>
                {
                    if (_loaded)
                    {
                        return _value;
                    }

                    var stored = await SecureStorage.GetAsync(key);
                    _value = string.IsNullOrWhiteSpace(stored) ? null : stored;
                    _loaded = true;
                    return _value;
                },
                cancellationToken);

        public Task SetAsync(string? value, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(value))
            {
                return RunSerializedAsync(
                    () =>
                    {
                        SecureStorage.Remove(key);
                        _value = null;
                        _loaded = true;
                        return Task.CompletedTask;
                    },
                    cancellationToken);
            }

            return RunSerializedAsync(
                async () =>
                {
                    await SecureStorage.SetAsync(key, value);
                    _value = value;
                    _loaded = true;
                },
                cancellationToken);
        }
    }

    private static async Task<T> RunSerializedAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await StorageLock.WaitAsync(cancellationToken);
        try
        {
            var attempt = 0;
            while (true)
            {
                try
                {
                    return await action();
                }
                catch (IOException) when (attempt < IoRetries)
                {
                    attempt++;
                    await Task.Delay(20 * attempt, cancellationToken);
                }
            }
        }
        finally
        {
            StorageLock.Release();
        }
    }

    private static async Task RunSerializedAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        await RunSerializedAsync(
            async () =>
            {
                await action();
                return true;
            },
            cancellationToken);
    }
}
