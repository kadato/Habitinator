using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace App.Web.Data;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    // A compiled model lives in Data/CompiledModels. EF discovers it through the
    // [DbContextModel] assembly attribute. Regenerate the model after an entity or
    // configuration change:
    //   dotnet ef dbcontext optimize --project src/App.Web --startup-project src/App.Web \
    //     --output-dir Data/CompiledModels --namespace App.Web.Data.CompiledModels
    public DbSet<BoardItemEntity> BoardItems => Set<BoardItemEntity>();

    public DbSet<BoardRequestIdempotencyEntity> BoardRequestIdempotencies => Set<BoardRequestIdempotencyEntity>();

    public DbSet<UserActivityEventEntity> UserActivityEvents => Set<UserActivityEventEntity>();

    public DbSet<McpTokenEntity> McpTokens => Set<McpTokenEntity>();

    public DbSet<CalendarFeedTokenEntity> CalendarFeedTokens => Set<CalendarFeedTokenEntity>();

    public DbSet<AiUsageDailyEntity> AiUsageDaily => Set<AiUsageDailyEntity>();

    public DbSet<DemoGuestCloneEntity> DemoGuestClones => Set<DemoGuestCloneEntity>();

    public override int SaveChanges()
    {
        StampSettingsVersions();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        StampSettingsVersions();
        return base.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    ///     Any write to a settings document bumps its version, so a client holding the old
    ///     If-Match value gets a conflict instead of silently overwriting the change.
    /// </summary>
    private void StampSettingsVersions()
    {
        foreach (var entry in ChangeTracker.Entries<ApplicationUser>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            if (entry.State == EntityState.Added || entry.Property(u => u.NotificationSettings).IsModified)
            {
                entry.Entity.NotificationSettingsVersion = Guid.NewGuid();
            }

            if (entry.State == EntityState.Added || entry.Property(u => u.UserPreferences).IsModified)
            {
                entry.Entity.UserPreferencesVersion = Guid.NewGuid();
            }
        }
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.HasPostgresExtension("pg_trgm");
        builder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
    }
}
