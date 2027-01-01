using KeyGate.Access.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeyGate.Access.Infrastructure.Persistence;

internal sealed class ApiKeyConfiguration : IEntityTypeConfiguration<ApiKey>
{
    private const int Sha256HexLength = 64;

    public void Configure(EntityTypeBuilder<ApiKey> builder)
    {
        builder.ToTable("access_api_keys");

        builder.HasKey(key => key.Id);
        builder.Property(key => key.Id).ValueGeneratedNever();

        // Only the SHA-256 hash is stored, never the key. The unique index is also the lookup
        // path used to validate a presented key.
        builder.Property(key => key.KeyHash).IsRequired().HasMaxLength(Sha256HexLength);
        builder.HasIndex(key => key.KeyHash).IsUnique();

        builder.Property(key => key.CreatedAtUtc).IsRequired();
        builder.Property(key => key.ExpiresAtUtc);
        builder.Property(key => key.RevokedAtUtc);
    }
}
