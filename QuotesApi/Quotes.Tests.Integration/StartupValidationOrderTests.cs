using Microsoft.Data.Sqlite;
using Xunit;

namespace Quotes.Tests.Integration;

// Invalid settings must stop the app before its first database side effect. Each test
// uses a file database: the factory itself never opens it, so the file exists only if the
// app connected (the startup migration creates it). That is the evidence, not just the
// exception.
public sealed class StartupValidationOrderTests
{
    // Non-secret: bytes 0..15, 128 bits (half the required length).
    private const string Key16Bytes = "AAECAwQFBgcICQoLDA0ODw==";

    [Theory]
    [InlineData("Jwt:SigningKey", "", "Jwt:SigningKey is missing")]
    [InlineData("Jwt:SigningKey", "not base64!", "Jwt:SigningKey must be Base64-encoded")]
    [InlineData("Jwt:SigningKey", Key16Bytes, "Jwt:SigningKey must decode to at least 32 bytes")]
    [InlineData("Jwt:Issuer", "", "Jwt:Issuer is required")]
    [InlineData("Jwt:Audience", " ", "Jwt:Audience is required")]
    [InlineData("Jwt:AccessTokenMinutes", "0", "Jwt:AccessTokenMinutes must be between 1 and 60")]
    [InlineData("Jwt:AccessTokenMinutes", "61", "Jwt:AccessTokenMinutes must be between 1 and 60")]
    [InlineData("Jwt:RefreshTokenDays", "91", "Jwt:RefreshTokenDays must be between 1 and 90")]
    public async Task Startup_InvalidJwtSetting_StopsBeforeTheDatabaseIsCreatedOrMigrated(
        string key, string value, string expectedMessage)
    {
        // Arrange
        await using var factory = new QuotesApiFactory
        {
            UseFileDatabase = true,
            SettingOverrides = new Dictionary<string, string?> { [key] = value }
        };
        var databasePath = DatabasePath(factory);

        // Act
        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        // Assert
        Assert.Contains(expectedMessage, AuthApiTests.AllMessages(exception));
        Assert.False(File.Exists(databasePath), "The app opened the database before validating its settings.");
    }

    [Fact]
    public async Task Startup_ValidSettings_CreatesAndMigratesTheDatabase()
    {
        // Arrange
        await using var factory = new QuotesApiFactory { UseFileDatabase = true };
        var databasePath = DatabasePath(factory);

        // Act
        using var client = factory.CreateClient();

        // Assert: the same check as above sees the migration when settings are valid
        Assert.True(File.Exists(databasePath));
        await using var connection = new SqliteConnection(factory.DatabaseConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM \"__EFMigrationsHistory\"";
        var applied = Convert.ToInt32(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken));
        Assert.True(applied > 0);
    }

    private static string DatabasePath(QuotesApiFactory factory) =>
        new SqliteConnectionStringBuilder(factory.DatabaseConnectionString).DataSource;
}
