using KeyGate.Access.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeyGate.Access.Infrastructure.Persistence;

internal sealed class ApiClientConfiguration : IEntityTypeConfiguration<ApiClient>
{
    public void Configure(EntityTypeBuilder<ApiClient> builder)
    {
        builder.ToTable("access_api_clients");

        // Ids are assigned by the domain. ValueGeneratedNever makes EF treat a new key added
        // to a tracked client as an INSERT; with the default for Guid keys it would be an UPDATE.
        builder.HasKey(client => client.Id);
        builder.Property(client => client.Id).ValueGeneratedNever();

        builder.Property(client => client.OwnerId).IsRequired();
        builder.Property(client => client.Name).IsRequired().HasMaxLength(ApiClient.MaxNameLength);
        builder.Property(client => client.CreatedAtUtc).IsRequired();

        // Optimistic concurrency: every UPDATE is "WHERE Id = @id AND Version = @loadedVersion".
        // The domain increments Version on each key change, so a key change always writes the
        // parent row and two concurrent changes cannot both succeed.
        builder.Property(client => client.Version).IsConcurrencyToken();

        builder.HasMany(client => client.Keys)
            .WithOne()
            .HasForeignKey("ApiClientId")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(client => client.Keys).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
