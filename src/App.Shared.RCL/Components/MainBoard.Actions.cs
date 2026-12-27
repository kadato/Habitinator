#pragma warning disable S4487, S2325, S3459, S8949, S6966 // Razor markup reads and assigns the flagged fields through @if bindings and @ref. The flagged methods call injected services and ComponentBase members. Sonar analyzes this code-behind file in isolation.
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class MainBoard
{
    private void HandleHistoryPerformed(object? sender, EventArgs e)
    {
        _ = InvokeAsync(async () =>
        {
            try
            {
                _lastLocalMutationTime = DateTimeOffset.UtcNow;
                await LoadBoardAsync();
                await RefreshStreaksAsync();
                StateHasChanged();
            }
            catch
            {
                // Keep current board state if background reload after undo or redo fails or the component disposes.
            }
        });
    }

    [JSInvokable]
    public Task OnSwipeSectionAsync(int direction)
    {
        var next = direction > 0
            ? (_mobileSectionIndex + 1) % 3
            : (_mobileSectionIndex + 2) % 3;
        SetMobileSectionIndex(next);
        StateHasChanged();
        return Task.CompletedTask;
    }

    [JSInvokable]
    public async Task OnCtrlZPressed()
    {
        if (UndoService.CanUndo)
        {
            await UndoService.UndoAsync();
        }
    }

    [JSInvokable]
    public async Task OnRedoPressed()
    {
        if (UndoService.CanRedo)
        {
            await UndoService.RedoAsync();
        }
    }

    private bool _isCreatingItem;

    public async Task CreateItemPublicAsync(BoardSection section)
    {
        if (_isCreatingItem)
        {
            return;
        }

        _isCreatingItem = true;
        try
        {
            if (await BoardItemEditor.CreateAndEditAsync(DialogService, BoardDataService, section))
            {
                await OnBoardChanged();
            }
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Board["Couldn't add item. Try again."], Severity.Error);
        }
        finally
        {
            _isCreatingItem = false;
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2111",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    private Task OpenTagManagerAsync() => OpenWideDialogAndReloadAsync<TagManagerDialog>();

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2111",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    private async Task OpenWideDialogAndReloadAsync<[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All)] TDialog>()
        where TDialog : IComponent
    {
        await CloseTagsMenuAsync();

        var dialog = await DialogService.ShowAsync<TDialog>(string.Empty, DialogDefaults.Wide);
        var result = await dialog.Result;
        if (result is { Canceled: false, Data: true })
        {
            _lastLocalMutationTime = DateTimeOffset.UtcNow;
            await LoadBoardAsync();
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2111",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    private Task OpenArchivedItemsDialogAsync() => OpenWideDialogAndReloadAsync<ArchivedItemsDialog>();

    private async Task CloseTagsMenuAsync()
    {
        try
        {
            if (_tagsMenu is not null)
            {
                await _tagsMenu.CloseMenuAsync();
            }
        }
        catch (Exception ex)
        {
            // The menu may already be closed. The dialog still opens.
            System.Diagnostics.Debug.WriteLine(ex.Message);
        }
    }
}
