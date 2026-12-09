#pragma warning disable S1144, S4487, S2325, IDE0051, IDE0052, S8949, S6966, IDE0011, CA1859 // Unused/private members are used by the Razor markup part. Flagged methods use services injected there.
namespace App.Shared.RCL.Components;

/// <summary>The tag filter state shared by the multi-select, chips, and clear actions.</summary>
public partial class StatisticsPanel
{
    private void PruneTagFilter(IReadOnlyList<string>? tagList)
    {
        tagList ??= [];
        if (!string.IsNullOrEmpty(_tagFilter))
        {
            var splitFilter = _tagFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var validTags = splitFilter.Where(t => tagList.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
            _selectedTags = validTags;
            _tagFilter = string.Join(",", _selectedTags);
        }
        else
        {
            _selectedTags = Array.Empty<string>();
            _tagFilter = "";
        }
    }

    private bool HasAvailableTags => (_data?.AvailableTags?.Count ?? 0) > 0;

    private bool AreAllFilterTagsSelected =>
        HasAvailableTags && _selectedTags.Count == (_data?.AvailableTags?.Count ?? 0);

    private bool IsTagSelected(string tag) => _selectedTags.Contains(tag, StringComparer.OrdinalIgnoreCase);

    private Task OnTagToggledAsync(string tag, bool selected)
    {
        var current = _selectedTags.ToList();
        if (selected)
        {
            if (!current.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                current.Add(tag);
            }
        }
        else
        {
            current.RemoveAll(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
        }

        return OnSelectedTagsChanged(current);
    }

    private Task OnSelectAllTagsAsync() =>
        OnSelectedTagsChanged(_data?.AvailableTags?.ToList() ?? []);

    private Task OnSelectAllTagsChangedAsync(bool selectAll) =>
        selectAll ? OnSelectAllTagsAsync() : OnClearTagFiltersAsync();

    private static string GetMultiSelectionText(IReadOnlyCollection<string> selectedValues)
    {
        if (selectedValues is null || selectedValues.Count == 0)
        {
            return Loc.Stats["All tags"];
        }

        if (selectedValues.Count <= 2)
        {
            using var enumerator = selectedValues.GetEnumerator();
            if (!enumerator.MoveNext())
            {
                return Loc.Stats["All tags"];
            }

            var first = enumerator.Current;
            return enumerator.MoveNext() ? $"{first}, {enumerator.Current}" : first;
        }

        return Loc.Stats["{0} tags selected", selectedValues.Count];
    }

    private async Task OnSelectedTagsChanged(IReadOnlyCollection<string> values)
    {
        var newTags = values ?? Array.Empty<string>();
        if (newTags.Count == _selectedTags.Count && newTags.All(_selectedTags.Contains))
        {
            return;
        }

        _selectedTags = newTags;
        _tagFilter = string.Join(",", _selectedTags);
        await RefreshAsync(() => LoadStatisticsAsync(_selectedPeriodKey));
    }

    private async Task OnRemoveTagFilterAsync(string tag)
    {
        var newTags = _selectedTags.Where(t => !string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)).ToList();
        await OnSelectedTagsChanged(newTags);
    }

    private async Task OnClearTagFiltersAsync()
    {
        await OnSelectedTagsChanged(Array.Empty<string>());
    }
}
