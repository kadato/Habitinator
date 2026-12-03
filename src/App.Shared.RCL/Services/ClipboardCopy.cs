using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Services;

/// <summary>Copies text with the board UI helper script and reports the result in a toast.</summary>
public static class ClipboardCopy
{
    public static async Task CopyAsync(IJSRuntime js, ISnackbar snackbar, string? text, string successMessage)
    {
        try
        {
            try
            {
                await js.InvokeVoidAsync("habitinatorLoadScript", "_content/App.Shared.RCL/js/boardUiState.js");
            }
            catch
            {
                // Ignored. The copy call below will fail and be caught too.
            }

            var ok = await js.InvokeAsync<bool>("habitinatorCopyText", text ?? string.Empty);
            if (ok)
            {
                snackbar.Add(successMessage, Severity.Success, o => o.VisibleStateDuration = 1200);
            }
            else
            {
                snackbar.Add(Loc.System["Copy failed."], Severity.Warning);
            }
        }
        catch
        {
            snackbar.Add(Loc.System["Copy failed."], Severity.Warning);
        }
    }
}
