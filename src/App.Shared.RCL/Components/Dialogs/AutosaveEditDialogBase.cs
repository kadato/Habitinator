using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

using MudBlazor;

namespace App.Shared.RCL.Components.Dialogs;

/// <summary>
///     Shared plumbing for the autosave edit dialogs. Every field change is persisted right away.
///     Text fields are debounced. The dialog can be dismissed at any point without losing work.
///     All saves during the session collapse into a single undo entry via <see cref="IUndoService.BeginBatch" />.
/// </summary>
public abstract class AutosaveEditDialogBase<TResult> : ComponentBase, IAsyncDisposable
    where TResult : class
{
    [CascadingParameter] public required IMudDialogInstance MudDialog { get; set; }
    [Parameter] public bool IsCreate { get; set; }

    [Inject] protected IUserNotifier Notifier { get; set; } = default!;
    [Inject] protected IUndoService UndoService { get; set; } = default!;
    [Inject] protected IBoardDataService BoardData { get; set; } = default!;
    [Inject] protected ILogger<AutosaveEditDialogBase<TResult>> Logger { get; set; } = default!;

    /// <summary>Label of the single undo entry registered when the dialog session ends.</summary>
    protected abstract string BatchDescription { get; }

    /// <summary>False when the current dialog input is invalid, for example a blank title. Saving invalid input must not overwrite saved state.</summary>
    protected virtual bool CanSaveValues => true;

    private CancellationTokenSource? _debounceCts;
    private Task _saveChain = Task.CompletedTask;
    private IDisposable? _undoBatch;
    private bool _dirty;
    private bool _sessionEnded;
    private string _saveStatus = string.Empty;

    protected string SaveStatus => _saveStatus;

    protected override void OnInitialized()
    {
        _undoBatch = UndoService.BeginBatch(BatchDescription);
    }

    /// <summary>Queue a debounced save. Used by text fields that fire on every keystroke.</summary>
    protected void ScheduleSave(int delayMs = 500)
    {
        if (_sessionEnded)
        {
            return;
        }

        MarkChanged();
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _debounceCts = new CancellationTokenSource();
        var token = _debounceCts.Token;
        var previous = _saveChain;
        _saveChain = SaveAfterDelayAsync(previous, delayMs, token);
    }

    /// <summary>Save now with the latest values, serialized behind any save already in flight.</summary>
    protected Task SaveNowAsync()
    {
        if (_sessionEnded)
        {
            return Task.CompletedTask;
        }

        MarkChanged();
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _debounceCts = null;
        var previous = _saveChain;
        _saveChain = SaveLatestAsync(previous);
        return _saveChain;
    }

    private void MarkChanged()
    {
        _dirty = true;
        _saveStatus = "saving";
        StateHasChanged();
    }

    private async Task SaveAfterDelayAsync(Task previous, int delayMs, CancellationToken token)
    {
        try
        {
            await previous;
            await Task.Delay(delayMs, token);
            await SaveLatestAsync(Task.CompletedTask);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer edit. The latest change owns the chain now.
        }
        catch (ObjectDisposedException)
        {
            // Dialog torn down while a debounce timer was pending.
        }
    }

    private async Task SaveLatestAsync(Task previous)
    {
        try
        {
            await previous;
        }
        catch
        {
            // A previous save failed. Still try the latest state.
        }

        try
        {
            if (!CanSaveValues)
            {
                _dirty = false;
                _saveStatus = string.Empty;
                return;
            }

            await SaveValuesAsync(CancellationToken.None);
            _dirty = false;
            _saveStatus = "saved";
        }
        catch (Exception ex)
        {
            _saveStatus = "error";
            await OnSaveErrorAsync(ex);
        }
        finally
        {
            StateHasChanged();
        }
    }

    /// <summary>Persist the dialog's current values.</summary>
    protected abstract Task SaveValuesAsync(CancellationToken cancellationToken = default);

    /// <summary>Build the result payload for a close with the given action.</summary>
    protected abstract TResult BuildResult(EditDialogAction action);

    protected virtual async Task OnSaveErrorAsync(Exception exception)
    {
        await Notifier.NotifyAsync(Loc.Dialogs["Couldn't save. Try again."], Severity.Warning, CancellationToken.None);
    }

    /// <summary>
    ///     Dismiss the dialog. Changes are already persisted by the autosave pipeline. The final
    ///     debounce burst is flushed during teardown, so closing never blocks on the network.
    /// </summary>
    protected async Task CloseAsync()
    {
        if (_sessionEnded)
        {
            return;
        }

        _sessionEnded = true;
        if (_debounceCts is { } debounceCts)
        {
            await debounceCts.CancelAsync();
            debounceCts.Dispose();
        }

        _debounceCts = null;
        try
        {
            await _saveChain;
        }
        catch
        {
            // A prior save failure was already reported. Still flush any newer dirty edits.
        }

        if (_dirty && CanSaveValues)
        {
            try
            {
                await SaveValuesAsync(CancellationToken.None);
                _dirty = false;
                _saveStatus = "saved";
            }
            catch (Exception ex)
            {
                _saveStatus = "error";
                await OnSaveErrorAsync(ex);
            }
        }

        EndSession();
        MudDialog.Close(DialogResult.Ok(BuildResult(EditDialogAction.Close)));
    }

    /// <summary>Close with a non-save action such as archive or delete.</summary>
    protected void CloseWithAction(EditDialogAction action)
    {
        if (_sessionEnded)
        {
            return;
        }

        _sessionEnded = true;
        _dirty = false;
        _debounceCts?.Cancel();
        EndSession();
        MudDialog.Close(DialogResult.Ok(BuildResult(action)));
    }

    /// <summary>
    ///     Runs when the dialog is torn down, for example on escape or backdrop click. Flushes any
    ///     debounced change that did not reach the server yet so nothing is lost.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_debounceCts is { } debounceCts)
        {
            await debounceCts.CancelAsync();
            debounceCts.Dispose();
        }

        _debounceCts = null;

        try
        {
            await _saveChain;
        }
        catch
        {
            // The failure was already logged or reported. Still flush any newer dirty edits.
        }

        try
        {
            if (_dirty && CanSaveValues)
            {
                await SaveValuesAsync(CancellationToken.None);
                _dirty = false;
            }
        }
        catch (Exception ex)
        {
            // The dialog is gone, so there is no place for a toast. Keep the
            // failure in the log instead of losing it silently.
            Logger.LogWarning(ex, "Final autosave failed while the dialog closed.");
        }

        EndSession();
        GC.SuppressFinalize(this);
    }

    private void EndSession()
    {
        _undoBatch?.Dispose();
        _undoBatch = null;
    }
}
