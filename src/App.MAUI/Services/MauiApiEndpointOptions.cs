using App.Shared.RCL.Services;

namespace App.MAUI.Services;

/// <summary>Resolved API origin, same value used for HttpClient and SignalR. Trailing slash.</summary>
public sealed class MauiApiEndpointOptions
{
    public const string CustomUrlSettingsKey = "habitinator.server.url.v1";

    private readonly ILocalSettingsStore _settingsStore;
    private readonly Lock _gate = new();
    private readonly List<Uri> _knownBaseUris = [];
    private string? _customBaseUrl;

    public MauiApiEndpointOptions(string defaultBaseUrlWithTrailingSlash, ILocalSettingsStore settingsStore)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultBaseUrlWithTrailingSlash);
        ArgumentNullException.ThrowIfNull(settingsStore);

        _settingsStore = settingsStore;
        DefaultBaseUrlWithTrailingSlash = string.Concat(defaultBaseUrlWithTrailingSlash.Trim().TrimEnd('/'), '/');
        _knownBaseUris.Add(new Uri(DefaultBaseUrlWithTrailingSlash, UriKind.Absolute));

        var stored = _settingsStore.Read(CustomUrlSettingsKey);
        if (TryNormalizeUrl(stored, out var normalized, out _)
            && normalized is not null
            && !string.Equals(normalized, DefaultBaseUrlWithTrailingSlash, StringComparison.OrdinalIgnoreCase))
        {
            _customBaseUrl = normalized;
            TrackKnownBaseUri(new Uri(normalized, UriKind.Absolute));
        }
    }

    public event EventHandler? Changed;

    public string DefaultBaseUrlWithTrailingSlash { get; }

    public string BaseUrlWithTrailingSlash
    {
        get
        {
            lock (_gate)
            {
                return _customBaseUrl ?? DefaultBaseUrlWithTrailingSlash;
            }
        }
    }

    public bool IsCustomUrl
    {
        get
        {
            lock (_gate)
            {
                return _customBaseUrl is not null;
            }
        }
    }

    public static bool TryNormalizeUrl(string? rawUrl, out string? normalizedWithTrailingSlash, out string? error)
    {
        normalizedWithTrailingSlash = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            error = Loc.Settings["Enter a valid http:// or https:// URL."];
            return false;
        }

        var trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(uri.Host)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = Loc.Settings["Enter a valid http:// or https:// URL."];
            return false;
        }

        normalizedWithTrailingSlash = string.Concat(uri.AbsoluteUri.TrimEnd('/'), '/');
        error = null;
        return true;
    }

    public bool TrySetCustomUrl(string? rawUrl, out string? error)
    {
        if (!TryNormalizeUrl(rawUrl, out var normalized, out error) || normalized is null)
        {
            return false;
        }

        if (string.Equals(normalized, DefaultBaseUrlWithTrailingSlash, StringComparison.OrdinalIgnoreCase))
        {
            ResetToDefault();
            return true;
        }

        bool changed;
        lock (_gate)
        {
            changed = !string.Equals(_customBaseUrl, normalized, StringComparison.Ordinal);
            _customBaseUrl = normalized;
            TrackKnownBaseUri(new Uri(normalized, UriKind.Absolute));
        }

        _settingsStore.Write(CustomUrlSettingsKey, normalized);
        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    public void ResetToDefault()
    {
        bool changed;
        lock (_gate)
        {
            changed = _customBaseUrl is not null;
            _customBaseUrl = null;
        }

        _settingsStore.Write(CustomUrlSettingsKey, string.Empty);
        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    internal bool TryMakeRelativeToKnownBase(Uri requestUri, out Uri? relativeUri)
    {
        lock (_gate)
        {
            var matched = _knownBaseUris.FirstOrDefault(known => known.IsBaseOf(requestUri));
            if (matched is not null)
            {
                relativeUri = matched.MakeRelativeUri(requestUri);
                return true;
            }
        }

        relativeUri = null;
        return false;
    }

    private void TrackKnownBaseUri(Uri uri)
    {
        if (_knownBaseUris.Any(existing => string.Equals(existing.AbsoluteUri, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _knownBaseUris.Add(uri);
        // Longest paths first so sub-path base URIs match before root origins.
        _knownBaseUris.Sort(static (a, b) => b.AbsoluteUri.Length.CompareTo(a.AbsoluteUri.Length));
    }
}
