using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Repositories;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Integration;

public sealed class DependencyInjectionTests
{
    [Fact]
    public void AddInfrastructure_UsesTheExpectedServiceLifetimes()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(new ConfigurationBuilder().Build());
        // Since Day 3 piece 3 CollectionService checks the collection owner
        // through IAuthorizationService, which the app registers in AddJwtAuthentication.
        services.AddAuthorizationCore();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        // Scoped: one per request, because it uses the scoped repositories.
        var service = first.ServiceProvider.GetRequiredService<ICollectionService>();
        Assert.IsType<CollectionService>(service);
        Assert.Same(service, first.ServiceProvider.GetRequiredService<ICollectionService>());
        Assert.NotSame(service, second.ServiceProvider.GetRequiredService<ICollectionService>());

        var repository = first.ServiceProvider.GetRequiredService<ICollectionRepository>();
        Assert.Same(repository, first.ServiceProvider.GetRequiredService<ICollectionRepository>());
        Assert.NotSame(repository, second.ServiceProvider.GetRequiredService<ICollectionRepository>());

        var db = first.ServiceProvider.GetRequiredService<QuoteDbContext>();
        Assert.Same(db, first.ServiceProvider.GetRequiredService<QuoteDbContext>());
        Assert.NotSame(db, second.ServiceProvider.GetRequiredService<QuoteDbContext>());

        var clock = Assert.IsType<SystemClock>(provider.GetRequiredService<IClock>());
        Assert.Same(clock, first.ServiceProvider.GetRequiredService<IClock>());
        Assert.Same(clock, second.ServiceProvider.GetRequiredService<IClock>());
    }
}
