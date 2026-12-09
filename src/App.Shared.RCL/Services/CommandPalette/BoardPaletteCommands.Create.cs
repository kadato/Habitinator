using App.Shared.RCL.Components;
using App.Shared.RCL.Models;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>Item creation flows: quick add parsing, the editor dialog, and pruning unchanged items.</summary>
internal sealed partial class BoardPaletteCommands
{
    public async Task CreateItemAsync(BoardSection section)
    {
        if (_isCreatingItem)
        {
            return;
        }

        _isCreatingItem = true;
        _close();
        try
        {
            if (await BoardItemEditor.CreateAndEditAsync(_dialogs, _boardData, section))
            {
                await _notifyRefresh();
            }
        }
        catch
        {
            await _notifier.NotifyAsync(Loc.Board["Couldn't create item."], Severity.Error);
        }
        finally
        {
            _isCreatingItem = false;
        }
    }

    public async Task CreateItemWithTitleAsync(BoardSection section, string title)
    {
        if (_isCreatingItem)
        {
            return;
        }

        var clean = title.Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            await CreateItemAsync(section);
            return;
        }

        // Extract inline tags like "#evening", a simple "due tomorrow|today|yyyy-MM-dd" hint, and a priority token.
        var (parsedTitle, tags, dueDate, priority) = ParseInlineTitle(clean, GetLocalToday());
        _isCreatingItem = true;
        _close();
        try
        {
            BoardItem item;
            using (_undo.BeginBatch(Loc.Board["Added \"{0}\"", parsedTitle]))
            {
                item = await BoardQuickAdd.CreateWithDetailsAsync(_boardData, section, parsedTitle, tags, dueDate,
                    priority: priority);
            }

            await _notifyRefresh();
            var dueSuffix = dueDate.HasValue ? Loc.Board[" (Due: {0})", dueDate.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)] : "";
            var prioritySuffix = priority == BoardPriority.None ? "" : Loc.Board[" ({0} priority)", BoardPriorityRules.Label(priority)];
            await _notifier.NotifyAsync(Loc.Board["Added {0}: '{1}'{2}{3}.", SectionName(section), item.Title, dueSuffix, prioritySuffix], Severity.Success);
        }
        catch
        {
            await _notifier.NotifyAsync(Loc.Board["Couldn't create item."], Severity.Error);
        }
        finally
        {
            _isCreatingItem = false;
        }
    }

    internal static (string Title, string? Tags, DateOnly? DueDate, BoardPriority Priority) ParseInlineTitle(
        string input,
        DateOnly? today = null) =>
        BoardQuickAddParser.ParseInlineTitle(input, today);

    private static string SectionName(BoardSection section) =>
        section switch
        {
            BoardSection.Habit => Loc.Board["Habit"],
            BoardSection.Daily => Loc.Board["Daily"],
            BoardSection.Todo => Loc.Board["To-do"],
            _ => section.ToString()
        };
}
