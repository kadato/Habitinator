#pragma warning disable S8949, S6966, S2325, IDE0028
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

            case "Enter":
                await ExecuteSelectedAsync();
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
            var path = e.Key.ToLowerInvariant() switch
            {
                "b" => "/",
                "s" => "/stats",
                "u" => "/upcoming",
                "p" => "/settings",
                _ => null
            };
            if (path is not null && string.IsNullOrWhiteSpace(_query))
            {
                var nav = _rootItems.FirstOrDefault(c => c.Id == $"nav-{PathToNavId(path)}");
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

    private static string PathToNavId(string path) => path switch
    {
        "/" => "board",
        "/stats" => "stats",
        "/upcoming" => "upcoming",
        "/settings" => "settings",
        _ => "board"
    };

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

    private Task ExecuteSelectedAsync()
    {
        return SelectedItem is not null ? ExecuteItemAsync(SelectedItem) : Task.CompletedTask;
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
        if (item.PrimaryAction is not null)
        {
            await SaveRecentAsync(item.Id);
            try
            {
                await item.PrimaryAction();
            }
            catch (Exception ex)
            {
                // Action hosts already notify. Keep the palette stable and record the failure.
                Logger.LogWarning(ex, "Command {CommandId} failed.", item.Id);
            }
        }
        else if (item.ChildrenProvider is not null)
        {
            await DrillDownAsync(item);
        }
        else if (item.Action is not null)
        {
            await SaveRecentAsync(item.Id);
            try
            {
                await item.Action();
            }
            catch (Exception ex)
            {
                // Action hosts already notify. Keep the palette stable and record the failure.
                Logger.LogWarning(ex, "Command {CommandId} failed.", item.Id);
            }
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
