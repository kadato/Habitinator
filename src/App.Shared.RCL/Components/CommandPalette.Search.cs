using App.Shared.RCL.Models;
using App.Shared.RCL.Services.CommandPalette;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class CommandPalette
{
    private async Task OnQueryInput(ChangeEventArgs e)
    {
        _query = e.Value?.ToString() ?? string.Empty;
        _selectedIndex = 0;
        await RecomputeVisibleItemsAsync();
    }

    private async Task RecomputeVisibleItemsAsync()
    {
        var token = await ResetSearchAsync();
        // Debounce fast typing so snapshot reads do not stack up.
        if (!string.IsNullOrWhiteSpace(_query) && _currentSubItems is null)
        {
            try
            {
                await Task.Delay(120, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        var items = _currentSubItems is not null
            ? FilterSubItems(_query)
            : await BuildRootItemsAsync(_query, token);
        if (items is null || token.IsCancellationRequested)
        {
            return;
        }

        ApplyGrouping(items);

        if (_selectedIndex >= _flatVisibleItems.Count)
        {
            _selectedIndex = Math.Max(0, _flatVisibleItems.Count - 1);
        }

        StateHasChanged();
    }

    private async Task<CancellationToken> ResetSearchAsync()
    {
        if (_searchCts is not null)
        {
            await _searchCts.CancelAsync();
            _searchCts.Dispose();
        }

        _searchCts = new CancellationTokenSource();
        return _searchCts.Token;
    }

    private List<CommandItem> FilterSubItems(string query)
    {
        if (_currentSubItems is null)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return [.. _currentSubItems];
        }

        return RankByScore(_currentSubItems, query.Trim());
    }

    private async Task<List<CommandItem>?> BuildRootItemsAsync(string query, CancellationToken token)
    {
        var modes = ParseQuery(query);
        if (modes.IsAiMode)
        {
            return BuildAiModeItems(modes.Effective);
        }

        if (modes.IsBrowseMode)
        {
            return BuildBrowseItems();
        }

        List<CommandItem> items = [];
        if (modes.IncludesRootCommands)
        {
            AddRootCommandMatches(items, modes.Effective);
        }

        if (modes.CommandOnly)
        {
            return RankByScore(items, modes.Effective);
        }

        // 4. Search board items.
        var boardResults = await SearchBoardItemsSafeAsync(modes.BoardSearchQuery, token);
        if (boardResults is null)
        {
            return null;
        }

        if (!token.IsCancellationRequested)
        {
            items.AddRange(FilterBoardResults(boardResults, modes));
        }

        return items;
    }

    /// <summary>Reads the mode prefixes: &gt; commands, ? or / AI, # tag, ! urgent, @ section.</summary>
    private static PaletteQuery ParseQuery(string query)
    {
        var effective = query.Trim();
        var commandOnly = effective.StartsWith('>');
        if (commandOnly)
        {
            effective = effective[1..].Trim();
        }

        var isAiMode = effective.StartsWith('?') || effective.StartsWith('/');
        if (isAiMode)
        {
            effective = effective[1..].Trim();
        }

        var isTagMode = effective.StartsWith('#');
        if (isTagMode)
        {
            effective = effective[1..].Trim();
        }

        var isUrgentMode = effective.StartsWith('!');
        if (isUrgentMode)
        {
            effective = effective[1..].Trim();
        }

        var isSectionMode = effective.StartsWith('@');
        string? targetSection = null;
        if (isSectionMode)
        {
            var parts = effective[1..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0)
            {
                targetSection = parts[0].ToLowerInvariant();
                effective = parts.Length > 1 ? parts[1].Trim() : string.Empty;
            }
            else
            {
                effective = string.Empty;
            }
        }

        return new PaletteQuery(effective, commandOnly, isAiMode, isTagMode, isUrgentMode, isSectionMode, targetSection);
    }

    private List<CommandItem> BuildAiModeItems(string q)
    {
        List<CommandItem> items = [];
        if (PaletteService.BuildAskAiCommand(string.IsNullOrWhiteSpace(q) ? Loc.Board["Help me plan today"] : q) is { } askAiCmd)
        {
            items.Add(askAiCmd);
        }
        var quickAiPrompts = new[]
        {
            ("Plan my day", "Plan my day based on today dailies and active todos", Loc.Board["Plan my day"], Loc.Board["Plan my day based on today dailies and active todos"]),
            ("What is pending?", "What dailies and todos do I have left for today?", Loc.Board["What is pending?"], Loc.Board["What dailies and todos do I have left for today?"]),
            ("Suggest habits", "Suggest 3 positive daily habits for better focus and health", Loc.Board["Suggest habits"], Loc.Board["Suggest 3 positive daily habits for better focus and health"]),
            ("Focus stats", "Show my timer summary and focus minutes", Loc.Board["Focus stats"], Loc.Board["Show my timer summary and focus minutes"])
        };
        foreach (var (title, prompt, titleText, promptText) in quickAiPrompts)
        {
            if (string.IsNullOrWhiteSpace(q) || title.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                items.Add(new CommandItem(
                    Id: $"quick-ai-{title.GetHashCode(StringComparison.Ordinal):x}",
                    Title: titleText,
                    Subtitle: promptText,
                    Category: "AI assistant",
                    Icon: Icons.Material.Filled.SmartToy,
                    Action: () =>
                    {
                        PaletteService.Close();
                        PaletteService.BuildAskAiCommand(prompt)?.Action?.Invoke();
                        return Task.CompletedTask;
                    }));
            }
        }
        return items;
    }

    private void AddRootCommandMatches(List<CommandItem> items, string q)
    {
        // 1. Matching root commands with fuzzy ranking.
        items.AddRange(RankByScore(_rootItems, q));

        // 2. Quick-add: "add <section> <title> #tag".
        items.AddRange(PaletteService.BuildQuickAddCommands(q));

        // 3. Ask AI handoff.
        if (PaletteService.BuildAskAiCommand(q) is { } askAi)
        {
            items.Add(askAi);
        }
    }

    private static IEnumerable<CommandItem> FilterBoardResults(List<CommandItem> boardResults, PaletteQuery modes)
    {
        if (modes.IsTagMode)
        {
            return boardResults.Where(b => MatchesTag(b, modes.Effective));
        }

        if (modes.IsUrgentMode)
        {
            return boardResults.Where(b => MatchesUrgent(b, modes.Effective));
        }

        if (modes.IsSectionMode && modes.TargetSection is { } targetSection)
        {
            return boardResults.Where(b => MatchesSection(b, targetSection));
        }

        return boardResults;
    }

    private static bool MatchesTag(CommandItem item, string q) =>
        !string.IsNullOrWhiteSpace(q)
            ? item.Tags?.Any(tag => tag.Contains(q, StringComparison.OrdinalIgnoreCase)) == true
            : item.Tags is { Count: > 0 };

    private static bool MatchesUrgent(CommandItem item, string q) =>
        item.IsUrgent
        && (string.IsNullOrWhiteSpace(q)
            || item.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
            || item.Subtitle?.Contains(q, StringComparison.OrdinalIgnoreCase) == true);

    private static bool MatchesSection(CommandItem item, string targetSection) =>
        (targetSection.StartsWith("habit", StringComparison.Ordinal) && item.Category == "Habits")
        || ((targetSection.StartsWith("dail", StringComparison.Ordinal)
             || targetSection.StartsWith("routine", StringComparison.Ordinal)
             || targetSection.StartsWith("rutin", StringComparison.Ordinal)
             || targetSection.StartsWith("napi", StringComparison.Ordinal))
            && item.Category == "Dailies")
        || (targetSection.StartsWith("todo", StringComparison.Ordinal) && item.Category == "To-dos");

    private static List<CommandItem> RankByScore(List<CommandItem> items, string q) =>
        [.. items
            .Select(i => (Item: i, Score: CommandPaletteScoring.ScoreItem(i, q)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Select(x => x.Item)];

    private List<CommandItem> BuildBrowseItems()
    {
        // Show recent first, then every category capped with totals in the group header.
        var recent = PaletteService.BuildRecentGroup(_rootItems);
        List<CommandItem> ordered = [];
        ordered.AddRange(recent);
        ordered.AddRange(_rootItems);
        return ordered;
    }

    private async Task<List<CommandItem>?> SearchBoardItemsSafeAsync(string query, CancellationToken token)
    {
        try
        {
            return await PaletteService.SearchBoardItemsAsync(query, token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private sealed class CappedGrouping(string key, IEnumerable<CommandItem> items) : IGrouping<string, CommandItem>
    {
        private readonly List<CommandItem> _items = items.ToList();

        public string Key { get; } = key;

        public IEnumerator<CommandItem> GetEnumerator() => _items.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _items.GetEnumerator();
    }

    /// <summary>The parsed mode prefixes and the remaining search text.</summary>
    private sealed record PaletteQuery(
        string Effective,
        bool CommandOnly,
        bool IsAiMode,
        bool IsTagMode,
        bool IsUrgentMode,
        bool IsSectionMode,
        string? TargetSection)
    {
        public bool IsBrowseMode =>
            string.IsNullOrWhiteSpace(Effective) && !IsUrgentMode && !IsTagMode && !IsSectionMode && !IsAiMode;

        public bool IncludesRootCommands => !IsTagMode && !IsUrgentMode && !IsSectionMode;

        public string BoardSearchQuery => Effective;
    }
}
