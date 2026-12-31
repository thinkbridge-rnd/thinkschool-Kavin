using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;

namespace QuotesApi.Data;

public class QuoteDbContext : DbContext
{
    internal const string CollectionVersion = "Version";

    public QuoteDbContext(
        DbContextOptions<QuoteDbContext> options)
        : base(options)
    {
    }

    // For SqlServerQuoteDbContext: a derived context passes its own options type, so
    // EF Core keeps its migrations (bound by context type) separate from SQLite's.
    protected QuoteDbContext(DbContextOptions options)
        : base(options)
    {
    }

    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<Collection> Collections => Set<Collection>();
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<AuditLogEntry> AuditLogEntries => Set<AuditLogEntry>();
    public DbSet<AuthorQuoteCount> AuthorQuoteCounts => Set<AuthorQuoteCount>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Every Quote query skips soft-deleted quotes unless it calls IgnoreQueryFilters().
        // Author is limited to the domain rule (Quote.MaxAuthorLength) so SQL Server can index it
        // (nvarchar(max) cannot be an index key). SQLite does not enforce the length; Quote.Create
        // checks new quotes, and the SQL Server migration refuses to narrow the column if an
        // existing row is longer.
        var quote = modelBuilder.Entity<Quote>();
        quote.HasQueryFilter(q => !q.IsDeleted);
        quote.Property(q => q.Author).HasMaxLength(Quote.MaxAuthorLength);

        // Day 11 piece 2: covers the report query (GROUP BY Author over live quotes). Filtered
        // to live rows so soft-deleted quotes cost nothing; INCLUDE (Text) lets SQL Server answer
        // from the index alone (Id is the clustering key, so it is always in the index).
        // See Day11/piece2/WHY.md for the measured plans and the storage trade-off.
        quote.HasIndex(q => q.Author)
            .HasDatabaseName("IX_Quotes_Author_Active")
            .HasFilter("[IsDeleted] = 0")
            .IncludeProperties(q => q.Text);

        var collection = modelBuilder.Entity<Collection>();
        collection.Property(c => c.Name).HasMaxLength(80);
        collection.Property<Guid>(CollectionVersion).IsConcurrencyToken();

        collection.OwnsMany(c => c.Items, items =>
        {
            items.ToTable("CollectionItems");
            items.WithOwner().HasForeignKey("CollectionId");

            // A quote can be deleted without deleting its collection item.
            items.Property(item => item.QuoteId).ValueGeneratedNever();
            items.Property(item => item.AddedAt);
            items.HasKey("CollectionId", nameof(CollectionItem.QuoteId));
        });

        collection.Navigation(c => c.Items)
            .HasField("_items")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        // User.NormalizeEmail lowercases emails before they are saved, so this
        // index rejects the same address in a different case.
        var user = modelBuilder.Entity<User>();
        user.Property(u => u.Email).IsRequired();
        user.Property(u => u.PasswordHash).IsRequired();
        user.HasIndex(u => u.Email).IsUnique();

        // Token and ReplacedByToken store SHA-256 hashes, never raw tokens.
        var refreshToken = modelBuilder.Entity<RefreshToken>();
        refreshToken.Property(t => t.Token).IsRequired();
        refreshToken.HasIndex(t => t.Token).IsUnique();
        refreshToken.HasIndex(t => t.FamilyId);
        // Second line of defence behind the write transaction: EF adds
        // "AND RevokedAt IS NULL" to the UPDATE, so a token cannot be revoked
        // (or replaced) twice even if two writes ever overlapped.
        refreshToken.Property(t => t.RevokedAt).IsConcurrencyToken();
        refreshToken.HasOne(t => t.User)
            .WithMany()
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Day 19: the composite key lets both subscriptions process the same message once each.
        var processed = modelBuilder.Entity<ProcessedMessage>();
        processed.HasKey(p => new { p.ConsumerName, p.MessageId });
        processed.Property(p => p.ConsumerName).HasMaxLength(ProcessedMessage.MaxConsumerNameLength);
        processed.Property(p => p.MessageId).HasMaxLength(ProcessedMessage.MaxMessageIdLength);

        var authorCount = modelBuilder.Entity<AuthorQuoteCount>();
        authorCount.HasKey(a => a.Author);
        authorCount.Property(a => a.Author).HasMaxLength(Quote.MaxAuthorLength);

        // Day 20: transactional outbox. The foreign key ties every event to its quote.
        // Restrict: a quote with an event row cannot be hard-deleted (quotes are soft-deleted).
        var outbox = modelBuilder.Entity<OutboxMessage>();
        outbox.HasKey(o => o.Id);
        outbox.Property(o => o.Id).ValueGeneratedNever();
        outbox.Property(o => o.Type).HasMaxLength(OutboxMessage.MaxTypeLength);
        outbox.Property(o => o.LastError).HasMaxLength(OutboxMessage.MaxErrorLength);
        outbox.HasOne<Quote>().WithMany().HasForeignKey(o => o.QuoteId).OnDelete(DeleteBehavior.Restrict);
        // The relay only scans unsent rows, so index just those.
        outbox.HasIndex(o => o.OccurredAt)
            .HasDatabaseName("IX_OutboxMessages_Pending")
            .HasFilter("[ProcessedAt] IS NULL");

        modelBuilder.Entity<AuditLogEntry>().Property(a => a.Author).HasMaxLength(Quote.MaxAuthorLength);
    }
}
