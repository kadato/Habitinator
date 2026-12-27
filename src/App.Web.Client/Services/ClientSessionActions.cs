using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Web.Client.Services;

/// <summary>Shared logout, sign-in-to-sync, and local data wipe actions for the web client.</summary>
public sealed class ClientSessionActions(
    IJSRuntime js,
    IClientSessionProvider sessionProvider,
    AuthenticationStateProvider authStateProvider,
    NavigationManager nav,
    IDialogService dialogs,
    IBoardReadService boardData,
    IActivityStatisticsReader statsReader,
    IActivityEventStore activityEvents,
    IUserActivityLogService activityLog,
    IBoardLocalStoreLifecycle localBoardLifecycle)
{
    public async Task LogoutAsync()
    {
        if (!await LocalLogoutConfirmation.ConfirmAsync(dialogs, boardData))
        {
            return;
        }

        await ClearLocalBoardAsync(clearIdentity: true);
        await js.InvokeVoidAsync("habitinatorSubmitForm", "globalLogoutForm");
    }

    public async Task SignInToSyncAsync()
    {
        if (authStateProvider is WasmAuthenticationStateProvider wasmAuth)
        {
            await wasmAuth.ExitLocalOnlyModeAsync();
        }

        nav.NavigateTo("/auth/login", forceLoad: true);
    }

    public async Task ClearLocalBoardAsync(bool clearIdentity)
    {
        // Clear activity while the session still names the user. The keys are
        // user-scoped, so this removes only this account's data.
        try
        {
            await activityLog.ClearLocalAsync();
        }
        catch
        {
            // Never block logout on a local activity queue wipe failure.
        }

        try
        {
            await activityEvents.ClearAsync();
        }
        catch
        {
            // Never block logout on a local event log wipe failure.
        }

        try
        {
            statsReader.InvalidateCache();
        }
        catch
        {
            // The next stats read rebuilds its cache.
        }

        await ClearAiChatAsync();

        if (clearIdentity)
        {
            try
            {
                await js.InvokeVoidAsync("habitinatorAuthIdentity.clear");
            }
            catch
            {
                // Never block logout on a local identity wipe failure.
            }
        }

        try
        {
            if (localBoardLifecycle is LocalFirstBoardDataService localFirst)
            {
                await localFirst.ClearConflictJournalAsync();
            }

            await localBoardLifecycle.ClearAllLocalStateAsync();
        }
        catch
        {
            // Never block logout on a local wipe failure.
        }
    }

    private async Task ClearAiChatAsync()
    {
        try
        {
            await js.InvokeVoidAsync("habitinatorLoadScript", "_content/App.Shared.RCL/js/aiChat.js");
            await js.InvokeVoidAsync(
                "habitinatorClearAiChatStorage",
                AiChatStorage.StorageKey(sessionProvider.Email));
        }
        catch
        {
            // Never block logout on a chat history wipe failure.
        }
    }
}
