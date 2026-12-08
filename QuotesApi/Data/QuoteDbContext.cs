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

    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<Collection> Collections => Set<Collection>();
    public DbSet<User> Users => Set<User>();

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
    }
}
