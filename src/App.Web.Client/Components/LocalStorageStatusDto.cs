namespace App.Web.Client.Components;

/// <summary>Storage status returned by <c>habitinatorStorage.status</c>.</summary>
internal sealed record LocalStorageStatusDto(bool Supported, bool Persisted, long Usage, long Quota);
