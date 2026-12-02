namespace App.Shared.RCL.Services;

/// <summary>
///     A small route stack for hosts without browser history. MAUI uses it so the system back
///     gesture returns to the previous page with its query, the way browser back does on the web.
///     A query-only change replaces the current entry, because the app writes those navigations
///     with <c>replace: true</c>, for example the Upcoming date.
/// </summary>
public sealed class InAppRouteHistory
{
    public const int DefaultCapacity = 20;

    private readonly List<string> _entries = [];
    private readonly int _capacity;
    private string? _current;

    public InAppRouteHistory(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    /// <summary>Number of routes behind the current one.</summary>
    public int Count => _entries.Count;

    public string? Current => _current;

    /// <summary>
    ///     Records a completed navigation. The first call only sets the current route. A different
    ///     path pushes the old route, and a query-only change replaces the current entry.
    /// </summary>
    public void Track(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return;
        }

        if (_current is null)
        {
            _current = uri;
            return;
        }

        if (string.Equals(_current, uri, StringComparison.Ordinal))
        {
            return;
        }

        if (SamePath(_current, uri))
        {
            _current = uri;
            return;
        }

        _entries.Add(_current);
        if (_entries.Count > _capacity)
        {
            _entries.RemoveAt(0);
        }

        _current = uri;
    }

    /// <summary>
    ///     Sets the current route without pushing. The host calls this before it navigates back,
    ///     so the location change that follows is not recorded as a new forward entry.
    /// </summary>
    public void ReplaceCurrent(string? uri)
    {
        if (!string.IsNullOrWhiteSpace(uri))
        {
            _current = uri;
        }
    }

    /// <summary>Returns the previous route, or false when the current route is the first one.</summary>
    public bool TryPop(out string? previous)
    {
        if (_entries.Count == 0)
        {
            previous = null;
            return false;
        }

        previous = _entries[^1];
        _entries.RemoveAt(_entries.Count - 1);
        return true;
    }

    public void Clear()
    {
        _entries.Clear();
        _current = null;
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(PathOf(first), PathOf(second), StringComparison.OrdinalIgnoreCase);

    private static string PathOf(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var absolute))
        {
            return absolute.AbsolutePath.TrimEnd('/');
        }

        var queryIndex = uri.IndexOf('?', StringComparison.Ordinal);
        var path = queryIndex >= 0 ? uri[..queryIndex] : uri;
        return path.TrimEnd('/');
    }
}
