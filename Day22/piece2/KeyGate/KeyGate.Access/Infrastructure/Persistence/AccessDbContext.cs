using KeyGate.Access.Domain;
using Microsoft.EntityFrameworkCore;

namespace KeyGate.Access.Infrastructure.Persistence;

// The Access module owns its tables (prefix access_) and its migrations history. No other
// module and no QuotesApi code shares this context.
internal sealed class AccessDbContext(DbContextOptions<AccessDbContext> options) : DbContext(options)
{
    public DbSet<ApiClient> ApiClients => Set<ApiClient>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AccessDbContext).Assembly);
    }
}
