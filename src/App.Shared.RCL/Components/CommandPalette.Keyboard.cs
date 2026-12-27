using App.Shared.RCL.Models;
using App.Shared.RCL.Services.CommandPalette;
using App.Shared.RCL.Services.Js;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace App.Shared.RCL.Components;

public partial class CommandPalette
{
    private async Task HandleKeyDown(KeyboardEventArgs e)
    {
        if (await HandleChordAsync(e))
        {
            return;
        }

        if (await HandleCreationShortcutAsync(e))
        {
            return;
        }

        switch (e.Key)
        {
            case "ArrowDown":
                await MoveSelectionAsync(1);
                break;

            case "ArrowUp":
                await MoveSelectionAsync(-1);
                break;

            case "Home":
                await MoveToEdgeAsync(first: true);
                break;

            case "End":
                await MoveToEdgeAsync(first: false);
                break;

            case "PageDown":
                await MoveSelectionAsync(5);
                break;

            case "PageUp":
                await MoveSelectionAsync(-5);
                break;

            case "Enter" when SelectedItem is not null:
                await ExecuteItemAsync(SelectedItem);
                break;

            case "ArrowRight" when SelectedItem?.ChildrenProvider is not null:
                await DrillDownAsync(SelectedItem);
                break;

            case "ArrowLeft" when _breadcrumbStack.Count > 0:
                await PopBreadcrumbAsync();
                break;

            case "Backspace" when string.IsNullOrEmpty(_query) && _breadcrumbStack.Count > 0:
                await PopBreadcrumbAsync();
                break;

            case "Escape":
                await HandleEscapeAsync();
                break;
        }
    }

    private async Task<bool> HandleChordAsync(KeyboardEventArgs e)
    {
        // When the query is empty, press G then B, S, U, or P.
        if (_currentSubItems is not null)
        {
            _pendingChord = false;
            return false;
        }

        if (_pendingChord)
        {
            _pendingChord = false;
            var commandId = e.Key.ToLowerInvariant() switch
            {
                "b" => "nav-board",
                "s" => "nav-stats",
                "u" => "nav-upcoming",
                "p" => "nav-settings",
                _ => null
            };
            var isChordPrefixQuery = string.IsNullOrWhiteSpace(_query)
                || string.Equals(_query, "g", StringComparison.OrdinalIgnoreCase);
            if (commandId is not null && isChordPrefixQuery)
            {
                _query = string.Empty;
                var nav = _rootItems.FirstOrDefault(c => c.Id == commandId);
                if (nav?.Action is not null)
                {
                    await SaveRecentAsync(nav.Id);
                    await nav.Action();
                    return true;
                }
            }

            return false;
        }

        if (string.IsNullOrWhiteSpace(_query) && e.Key.Equals("g", StringComparison.OrdinalIgnoreCase)
            && !e.CtrlKey && !e.MetaKey && !e.AltKey)
        {
            _pendingChord = true;
            StateHasChanged();
            return true;
        }

        return false;
    }

    private async Task<bool> HandleCreationShortcutAsync(KeyboardEventArgs e)
    {
        BoardSection? section = null;
        if (e.CtrlKey && e.Key.Equals("h", StringComparison.OrdinalIgnoreCase))
        {
            section = BoardSection.Habit;
        }
        else if (e.CtrlKey && e.Key.Equals("d", StringComparison.OrdinalIgnoreCase))
        {
            section = BoardSection.Daily;
        }
        else if (e.AltKey && e.Key.Equals("t", StringComparison.OrdinalIgnoreCase))
        {
            section = BoardSection.Todo;
        }

        if (section is null)
        {
            return false;
        }

        await PaletteService.CreateItemAsync(section.Value);
        return true;
    }

    private async Task MoveSelectionAsync(int delta)
    {
        if (_flatVisibleItems.Count == 0)
        {
            return;
        }

        _selectedIndex = (_selectedIndex + delta + _flatVisibleItems.Count) % _flatVisibleItems.Count;
        StateHasChanged();
        await CommandPaletteJs.SafeScrollSelectedIntoViewAsync(JS, SelectedItemId);
    }

    private async Task MoveToEdgeAsync(bool first)
    {
        if (_flatVisibleItems.Count == 0)
        {
            return;
        }

        _selectedIndex = first ? 0 : _flatVisibleItems.Count - 1;
        StateHasChanged();
        await CommandPaletteJs.SafeScrollSelectedIntoViewAsync(JS, SelectedItemId);
    }

    private string? _escapeNotice;

    private async Task HandleEscapeAsync()
    {
        if (_pendingChord)
        {
            _pendingChord = false;
            _escapeNotice = null;
            StateHasChanged();
            return;
        }

        if (!string.IsNullOrEmpty(_query))
        {
            _query = string.Empty;
            _selectedIndex = 0;
            _escapeNotice = Loc.Board["Search cleared."];
            await RecomputeVisibleItemsAsync();
        }
        else if (_breadcrumbStack.Count > 0)
        {
            await PopBreadcrumbAsync();
            _escapeNotice = _breadcrumbs.Count > 0 ? Loc.Board["Back to {0}.", _breadcrumbs[^1]] : Loc.Board["Back to all commands."];
        }
        else
        {
            _escapeNotice = null;
            PaletteService.Close();
        }
    }

    private async Task ExecuteItemAsync(CommandItem item)
    {
        if (item.PrimaryAction is null && item.ChildrenProvider is not null)
        {
            await DrillDownAsync(item);
            return;
        }

        var action = item.PrimaryAction ?? item.Action;
        if (action is null)
        {
            return;
        }

        await SaveRecentAsync(item.Id);
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            // Action hosts already notify. Keep the palette stable and record the failure.
            Logger.LogWarning(ex, "Command {CommandId} failed.", item.Id);
        }
    }

    private async Task DrillDownAsync(CommandItem item)
    {
        if (item.ChildrenProvider is null)
        {
            return;
        }

        try
        {
            var children = await item.ChildrenProvider();
            _breadcrumbStack.Push((item.Title, _currentSubItems ?? _rootItems));
            _breadcrumbs.Add(item.Title);
            _currentSubItems = children;
            _query = string.Empty;
            _selectedIndex = 0;
            _pendingChord = false;
            await RecomputeVisibleItemsAsync();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Loading sub-items for {CommandId} failed.", item.Id);
        }
    }

    private async Task PopBreadcrumbAsync()
    {
        if (_breadcrumbStack.Count == 0)
        {
            return;
        }

        var (_, previousItems) = _breadcrumbStack.Pop();
        if (_breadcrumbs.Count > 0)
        {
            _breadcrumbs.RemoveAt(_breadcrumbs.Count - 1);
        }

        _currentSubItems = _breadcrumbStack.Count > 0 ? previousItems : null;
        _query = string.Empty;
        _selectedIndex = 0;
        await RecomputeVisibleItemsAsync();
    }

}
