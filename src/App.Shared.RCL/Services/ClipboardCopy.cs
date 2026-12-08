using App.Shared.RCL.Services.Js;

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
            await ScriptLoaderJs.SafeLoadAsync(js, ScriptLoaderJs.BoardUiState);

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
