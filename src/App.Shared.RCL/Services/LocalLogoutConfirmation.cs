using MudBlazor;

namespace App.Shared.RCL.Services;

/// <summary>Warns before an explicit logout drops local work the server has not acknowledged.</summary>
public static class LocalLogoutConfirmation
{
    public static async Task<bool> ConfirmAsync(
        IDialogService dialogs,
        IBoardReadService board,
        CancellationToken cancellationToken = default)
    {
        var pending = 0;
        try
        {
            pending = await board.GetPendingOutboxCountAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // A failed count must not trap the user in the app.
            return true;
        }

        if (pending <= 0)
        {
            return true;
        }

        var message = pending == 1
            ? Loc.System["One change has not synced. Logging out removes it from this device."]
            : Loc.System["{0} changes have not synced. Logging out removes them from this device.", pending];

        var confirmed = await dialogs.ShowMessageBoxAsync(
            Loc.System["Unsynced changes"],
            message,
            Loc.Common["Log out"],
            null,
            Loc.Board["Cancel"]);

        return confirmed == true;
    }
}
