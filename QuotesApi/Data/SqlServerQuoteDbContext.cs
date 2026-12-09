using Microsoft.EntityFrameworkCore;

namespace QuotesApi.Data;

// The same model as QuoteDbContext, used when Database:Provider is SqlServer. It exists
// only so SQL Server has its own migrations and model snapshot: EF Core binds each
// migration to one context type, so the SQLite migrations (QuoteDbContext) and the SQL
// Server migrations (this type, in Migrations/SqlServer) are never mixed. The rest of
// the application keeps depending on QuoteDbContext.
//
// No IDesignTimeDbContextFactory: that interface is covariant, so the dotnet-ef tools
// would also use a factory for this type when asked for QuoteDbContext and put SQLite
// migrations in the SQL Server set. The tools build the real host instead; the provider
// is passed as arguments (README: "Adding a migration").
public sealed class SqlServerQuoteDbContext : QuoteDbContext
{
    public SqlServerQuoteDbContext(DbContextOptions<SqlServerQuoteDbContext> options)
        : base(options)
    {
    }
}
