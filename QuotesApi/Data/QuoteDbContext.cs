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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Every Quote query skips soft-deleted quotes unless it calls IgnoreQueryFilters().
        // No HasMaxLength: SQLite does not enforce it. Quote.Create checks the lengths of new
        // quotes only; rows already in the database are not re-validated.
        modelBuilder.Entity<Quote>().HasQueryFilter(q => !q.IsDeleted);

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
    }
}
