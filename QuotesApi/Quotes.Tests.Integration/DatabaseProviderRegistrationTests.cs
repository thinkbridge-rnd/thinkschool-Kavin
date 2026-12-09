using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Extensions;
using Xunit;

namespace Quotes.Tests.Integration;

// Database:Provider selects the EF Core provider and, through the context type, the
// migration set. Nothing here connects to a database, so these run without Docker, and
// a model change without a migration for each provider fails here, locally;
// Quotes.Tests.SqlServer runs the SQL Server path against a real server.
public sealed class DatabaseProviderRegistrationTests
{
    private const string UnusedSqlServer = "Server=unused-test-host;Database=Quotes";

    [Theory]
    [InlineData(null)]
    [InlineData("Sqlite")]
    [InlineData("sqlite")]
    public void AddInfrastructure_NoProviderOrSqlite_RegistersQuoteDbContextWithOnlyTheSqliteMigrations(string? provider)
    {
        // Arrange
        using var services = BuildServices(provider, connectionString: null);
        using var scope = services.CreateScope();

        // Act
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var migrations = db.Database.GetMigrations().ToList();

        // Assert
        db.Should().BeOfType<QuoteDbContext>();
        db.Database.ProviderName.Should().Be("Microsoft.EntityFrameworkCore.Sqlite");
        migrations.Should().Contain(migration => migration.EndsWith("_InitialCreate"));
        migrations.Should().NotContain(migration => migration.EndsWith("_InitialSqlServer"));
        db.Database.HasPendingModelChanges().Should().BeFalse("the SQLite snapshot matches the model");
    }

    [Theory]
    [InlineData("SqlServer")]
    [InlineData("sqlserver")]
    public void AddInfrastructure_SqlServer_RegistersSqlServerContextWithOnlyTheSqlServerMigrations(string provider)
    {
        // Arrange
        using var services = BuildServices(provider, UnusedSqlServer);
        using var scope = services.CreateScope();

        // Act
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var migrations = db.Database.GetMigrations().ToList();

        // Assert: repositories keep asking for QuoteDbContext and get the SQL Server one
        db.Should().BeOfType<SqlServerQuoteDbContext>();
        db.Database.ProviderName.Should().Be("Microsoft.EntityFrameworkCore.SqlServer");
        migrations.Should().ContainSingle().Which.Should().EndWith("_InitialSqlServer");
        db.Database.HasPendingModelChanges().Should().BeFalse("a model change needs a SQL Server migration too");
    }

    [Theory]
    [InlineData("Postgres")]
    [InlineData("Sql Server")]
    [InlineData("SqlServer2022")]
    public void AddInfrastructure_UnknownProvider_ThrowsInsteadOfFallingBackToSqlite(string provider)
    {
        // Arrange
        var register = () => BuildServices(provider, UnusedSqlServer);

        // Act + Assert
        register.Should().Throw<InvalidOperationException>()
            .WithMessage("Database:Provider must be 'Sqlite' or 'SqlServer'.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void AddInfrastructure_SqlServerWithoutConnectionString_Throws(string? connectionString)
    {
        // Arrange
        var register = () => BuildServices("SqlServer", connectionString);

        // Act + Assert
        register.Should().Throw<InvalidOperationException>()
            .WithMessage("ConnectionStrings:DefaultConnection is required*");
    }

    [Fact]
    public async Task Startup_UnknownProviderInHostSettings_FailsBeforeServingRequests()
    {
        // Arrange: UseSetting, as SqlServerApiFactory selects SQL Server. The provider is
        // read while Program registers services; values added with ConfigureAppConfiguration
        // only arrive when the host is built, which is too late for this setting.
        await using var factory = new QuotesApiFactory();
        var derived = factory.WithWebHostBuilder(builder =>
            builder.UseSetting(InfrastructureExtensions.ProviderSetting, "Unknown"));

        // Act
        var startup = () => derived.CreateClient();

        // Assert
        startup.Should().Throw<InvalidOperationException>().WithMessage("Database:Provider*");
    }

    private static ServiceProvider BuildServices(string? provider, string? connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [InfrastructureExtensions.ProviderSetting] = provider,
                ["ConnectionStrings:DefaultConnection"] = connectionString
            })
            .Build();

        var services = new ServiceCollection().AddLogging();
        services.AddInfrastructure(configuration);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }
}
