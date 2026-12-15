using App.Shared.RCL.Models;
using App.Shared.RCL.Services.CommandPalette;
using App.Shared.RCL.Services.Js;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class CommandPalette : IDisposable
{
    [Inject] public ILogger<CommandPalette> Logger { get; set; } = default!;

    private readonly List<string> _breadcrumbs = [];
    private readonly Stack<(string Title, List<CommandItem> Items)> _breadcrumbStack = [];
    private List<CommandItem> _rootItems = [];
    private List<CommandItem>? _currentSubItems;
    private List<CommandItem> _flatVisibleItems = [];
    private List<IGrouping<string, CommandItem>> _groupedItems = [];
    private readonly Dictionary<string, int> _groupTotals =
#pragma warning disable IDE0028 // Dictionary with comparer cannot use collection expression.
        new(StringComparer.Ordinal);
#pragma warning restore IDE0028
    private string _query = string.Empty;
    private int _selectedIndex;
    private CancellationTokenSource? _searchCts;
    private readonly CancellationTokenSource _disposeCts = new();
    private bool _pendingChord;
    private DotNetObjectReference<CommandPalette>? _dotNetRef;
    private bool _globalShortcutRegistered;

    protected override void OnInitialized()
    {
        PaletteService.StateChanged += HandleServiceStateChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_globalShortcutRegistered)
        {
            return;
        }

        _dotNetRef ??= DotNetObjectReference.Create(this);
        try
        {
            _globalShortcutRegistered = await CommandPaletteJs.TryInitGlobalAsync(JS, _dotNetRef, _disposeCts.Token);
        }
        catch (ObjectDisposedException)
        {
            // Component was disposed while initializing shortcuts.
        }
    }

    [JSInvokable("ToggleFromJs")]
    public void ToggleFromJs()
    {
        PaletteService.Toggle();
    }

    private void HandleServiceStateChanged()
    {
        _ = InvokeAsync(async () =>
        {
            if (PaletteService.IsOpen)
            {
                _breadcrumbs.Clear();
                _breadcrumbStack.Clear();
                _currentSubItems = null;
                _query = string.Empty;
                _selectedIndex = 0;
                _pendingChord = false;
                _rootItems = await PaletteService.GetRootCommandsAsync();
                await LoadRecentAsync();
                await RecomputeVisibleItemsAsync();
                StateHasChanged();
                await CommandPaletteJs.SafeOnOpenAsync(JS);
            }
            else
            {
                if (_searchCts is not null)
                {
                    await _searchCts.CancelAsync();
                    _searchCts.Dispose();
                    _searchCts = null;
                }

                StateHasChanged();
                await CommandPaletteJs.SafeOnCloseAsync(JS);
            }
        });
    }

    private async Task LoadRecentAsync()
    {
        var ids = await CommandPaletteJs.SafeLoadRecentAsync(JS, _disposeCts.Token);
        if (ids is not null)
        {
            PaletteService.SetRecentIds(ids);
        }
    }

    private async Task SaveRecentAsync(string commandId)
    {
        PaletteService.RecordRecent(commandId);
        await CommandPaletteJs.SafeSaveRecentAsync(JS, PaletteService.RecentIds.ToArray(), _disposeCts.Token);
    }

    private void ApplyGrouping(List<CommandItem> items)
    {
        _groupTotals.Clear();
        foreach (var g in items.GroupBy(i => i.Category))
        {
            _groupTotals[g.Key] = g.Count();
        }

        var maxItemsPerCategory = GetMaxItemsPerCategory();

        // GroupBy preserves first-seen order so Recent stays on top.
        _groupedItems = items
            .GroupBy(i => i.Category)
            .Select(g => new CappedGrouping(g.Key, g.Take(maxItemsPerCategory)))
            .Cast<IGrouping<string, CommandItem>>()
            .ToList();

        _flatVisibleItems = _groupedItems.SelectMany(g => g).ToList();
    }

    private int GetMaxItemsPerCategory()
    {
        if (_currentSubItems is not null)
        {
            return 100;
        }

        return string.IsNullOrWhiteSpace(_query) ? 6 : 10;
    }

    public string GetGroupTitle(string category)
    {
        if (_groupTotals.TryGetValue(category, out var total))
        {
            var shown = _groupedItems.FirstOrDefault(g => g.Key == category)?.Count() ?? 0;
            if (total > shown)
            {
                return Loc.Board["{0} ({1} of {2})", GetCategoryLabel(category), shown, total];
            }

            return Loc.Board["{0} ({1})", GetCategoryLabel(category), total];
        }

        return GetCategoryLabel(category);
    }

    public static string GetCategoryLabel(string category) => CommandPaletteCategories.GetLabel(category);

    public CommandItem? SelectedItem =>
        _selectedIndex >= 0 && _selectedIndex < _flatVisibleItems.Count
            ? _flatVisibleItems[_selectedIndex]
            : null;

    public string? SelectedItemId => SelectedItem?.Id;

    private void SelectItem(CommandItem item)
    {
        var idx = _flatVisibleItems.FindIndex(i => i.Id == item.Id);
        if (idx >= 0 && idx != _selectedIndex)
        {
            _selectedIndex = idx;
        }
    }

    private static string[] GetShortcutParts(string badge)
    {
        if (badge.Contains(' '))
        {
            return badge.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }

        if (badge.Contains('+'))
        {
            return badge.Split('+', StringSplitOptions.RemoveEmptyEntries);
        }

        return [badge];
    }

    private string GetSearchPlaceholder()
    {
        if (_breadcrumbs.Count > 0)
        {
            return Loc.Board["Search actions for {0}…", _breadcrumbs[^1]];
        }

        if (_pendingChord)
        {
            return Loc.Board["G pressed. Press B, S, U, or P…"];
        }

        if (_query.StartsWith('>'))
        {
            return Loc.Board["Commands mode (e.g. navigation, export, appearance)…"];
        }

        if (_query.StartsWith('?') || _query.StartsWith('/'))
        {
            return Loc.Board["Ask AI assistant anything…"];
        }

        if (_query.StartsWith('#'))
        {
            return Loc.Board["Filtering by tag (e.g. #work, #health)…"];
        }

        if (_query.StartsWith('!'))
        {
            return Loc.Board["Showing urgent and overdue items…"];
        }

        if (_query.StartsWith('@'))
        {
            return Loc.Board["Filter by section (@habits, @dailies, @todos)…"];
        }

        return Loc.Board["Search…"];
    }

    public string GetSearchResultsStatus()
    {
        var results = _flatVisibleItems.Count == 0
            ? Loc.Board["No matches"]
            : Loc.Board["{0} commands and items found", _flatVisibleItems.Count];
        var notice = _escapeNotice;
        _escapeNotice = null;
        return notice is null ? results : Loc.Board["{0} {1}", notice, results];
    }

    private string? GetActiveDescendantId()
    {
        return SelectedItemId is not null ? $"cmd-item-{SelectedItemId}" : null;
    }

    private static string GetHighlightedHtml(string text, string query)
    {
        var encoded = System.Net.WebUtility.HtmlEncode(text);
        var q = query.Trim().TrimStart('>');
        if (string.IsNullOrWhiteSpace(q) || q.StartsWith("add ", StringComparison.OrdinalIgnoreCase))
        {
            return encoded;
        }

        var idx = encoded.IndexOf(System.Net.WebUtility.HtmlEncode(q), StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            // Fall back to first-word highlight for fuzzy matches.
            var first = q.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(first))
            {
                return encoded;
            }

            idx = encoded.IndexOf(System.Net.WebUtility.HtmlEncode(first), StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return encoded;
            }

            q = first;
        }

        var encodedQ = System.Net.WebUtility.HtmlEncode(q);
        return string.Concat(
            encoded.AsSpan(0, idx).ToString(),
            "<mark class=\"cmd-palette-mark\">",
            encoded[idx..(idx + encodedQ.Length)],
            "</mark>",
            encoded[(idx + encodedQ.Length)..]);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            PaletteService.StateChanged -= HandleServiceStateChanged;
            _disposeCts.Cancel();
            _disposeCts.Dispose();
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = null;
            _dotNetRef?.Dispose();
            _dotNetRef = null;
        }
    }

}
