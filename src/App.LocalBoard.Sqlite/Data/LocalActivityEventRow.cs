namespace App.LocalBoard.Sqlite.Data;

/// <summary>One append-only activity event row. The JSON column keeps the shared model as the source of shape.</summary>
public sealed class LocalActivityEventRow
{
    public long Id { get; set; }

    public string UserKey { get; set; } = string.Empty;

    public long OccurredAtUtcTicks { get; set; }

    public string Json { get; set; } = string.Empty;
}
