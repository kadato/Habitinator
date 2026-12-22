namespace App.Web.Services;

/// <summary>Controls PostgreSQL runtime behavior for single-instance and multi-instance deployments.</summary>
public sealed class PostgresOptions
{
    public const string SectionName = "Postgres";

    /// <summary>
    ///     Enables PostgreSQL LISTEN and NOTIFY for cross-instance cache invalidation and SignalR fanout.
    ///     Keep this false on single-instance deployments, such as Azure App Service B1 at capacity 1,
    ///     so a persistent LISTEN connection does not block Neon scale-to-zero.
    /// </summary>
    public bool EnableCrossInstanceNotifications { get; set; }
}
