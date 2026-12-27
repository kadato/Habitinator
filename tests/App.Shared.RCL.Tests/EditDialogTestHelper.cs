using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;

using NSubstitute;

namespace App.Shared.RCL.Tests;

internal static class EditDialogTestHelper
{
    public static async Task<IRenderedComponent<MudDialogProvider>> ShowEditHabitDialogAsync(
        BunitContext context,
        IBoardDataService boardData,
        HabitItem item)
    {
        boardData.UpdateHabitAsync(Arg.Any<Guid>(), Arg.Any<UpdateHabitArgs>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<BoardItem?>(item));

        var provider = context.Render<MudDialogProvider>();
        var dialogs = context.Services.GetRequiredService<IDialogService>();
        var parameters = new DialogParameters<EditHabitDialog> { { x => x.Item, item } };

        await provider.InvokeAsync(async () => await dialogs.ShowAsync<EditHabitDialog>(string.Empty, parameters));
        await provider.WaitForStateAsync(() => provider.Markup.Contains("Due days"), TimeSpan.FromSeconds(5));
        return provider;
    }
}
