using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;

using MudBlazor;

namespace App.Shared.RCL.Components;

/// <summary>
///     Loads and saves the signed-in user's preferences for one settings tab. The General and
///     Timer tabs edit disjoint fields, so each tab loads its own copy and saves the whole
///     record back through the local-first store.
/// </summary>
public abstract class PreferencesSectionBase : ComponentBase
{
    [Inject]
    protected IUserPreferencesService PreferencesService { get; set; } = null!;

    [Inject]
    protected IUserNotifier Notifier { get; set; } = null!;

    protected UserPreferences? Model { get; set; }

    protected bool Loading { get; private set; } = true;

    protected string? LoadError { get; private set; }

    protected override Task OnInitializedAsync() => LoadAsync();

    protected async Task RetryLoadAsync()
    {
        Loading = true;
        LoadError = null;
        StateHasChanged();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            ApplyModel(await PreferencesService.GetAsync());
        }
        catch (Exception ex)
        {
            LoadError = ex.Message;
            try { await Notifier.NotifyAsync(Loc.System["Couldn't load preferences. Try again."], Severity.Error); } catch (Exception) { /* Best-effort toast. Fallback UI already indicates the failure. */ }
        }
        finally
        {
            Loading = false;
        }
    }

    /// <summary>Copies the loaded preferences into the tab's editable state.</summary>
    protected abstract void ApplyModel(UserPreferences preferences);

    protected static UserPreferences Clone(UserPreferences preferences)
    {
        return UserPreferencesJson.DeserializeOrDefault(UserPreferencesJson.Serialize(preferences));
    }

    /// <summary>Validates the tab's fields and sets its inline errors. A failed check blocks the save.</summary>
    protected virtual bool ValidateInputs() => true;

    protected async Task AutoSaveAsync()
    {
        if (Model is null || !ValidateInputs())
        {
            return;
        }

        try
        {
            await PreferencesService.SaveAsync(Model);
            OnPreferencesSaved();
        }
        catch (Exception ex)
        {
            await Notifier.NotifyAsync(Loc.System["Couldn't save: {0}", ex.Message], Severity.Error);
        }
    }

    /// <summary>Applies side effects after a successful save, such as a new timezone.</summary>
    protected virtual void OnPreferencesSaved()
    {
    }
}
