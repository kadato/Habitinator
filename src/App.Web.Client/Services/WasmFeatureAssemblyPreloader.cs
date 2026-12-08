using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components.WebAssembly.Services;

namespace App.Web.Client.Services;

internal sealed class WasmFeatureAssemblyPreloader(
    LazyAssemblyLoader loader,
    ILogger<WasmFeatureAssemblyPreloader> logger) : IFeatureAssemblyPreloader
{
    private readonly Lock _gate = new();
    private Task? _loadTask;

    public bool IsLoaded { get; private set; }

    public Task EnsureLoadedAsync()
    {
        if (IsLoaded)
        {
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            if (IsLoaded)
            {
                return Task.CompletedTask;
            }

            _loadTask ??= LoadCoreAsync();
            return _loadTask;
        }
    }

    private async Task LoadCoreAsync()
    {
        try
        {
            await loader.LoadAssembliesAsync(["App.Shared.RCL.Features.wasm"]);
            IsLoaded = true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not load the route-only feature assembly.");
            lock (_gate)
            {
                _loadTask = null;
            }
        }
    }
}
