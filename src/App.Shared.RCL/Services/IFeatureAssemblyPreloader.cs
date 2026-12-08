namespace App.Shared.RCL.Services;

/// <summary>
///     Preloads the route-only feature assembly for Settings, Statistics, and Upcoming
///     on hover or navigation, so switching tabs does not wait for a cold assembly download.
/// </summary>
public interface IFeatureAssemblyPreloader
{
    bool IsLoaded { get; }

    Task EnsureLoadedAsync();
}

public sealed class NoOpFeatureAssemblyPreloader : IFeatureAssemblyPreloader
{
    public bool IsLoaded => true;

    public Task EnsureLoadedAsync() => Task.CompletedTask;
}
