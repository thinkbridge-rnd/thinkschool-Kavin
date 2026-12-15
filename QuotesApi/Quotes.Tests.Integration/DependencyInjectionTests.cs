using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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

        // Transient: a new instance on every resolution, even inside one scope.
        var creation = first.ServiceProvider.GetRequiredService<QuoteCreationService>();
        Assert.NotSame(creation, first.ServiceProvider.GetRequiredService<QuoteCreationService>());
        Assert.NotSame(creation, second.ServiceProvider.GetRequiredService<QuoteCreationService>());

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

    [Fact]
    public void AddInfrastructure_TransientServiceResolvedFromRoot_FailsScopeValidation()
    {
        // Guards ValidateScopes: the transient service depends on a scoped repository,
        // so resolving it outside a request scope must be rejected, not silently captured.
        var provider = BuildProvider();

        Assert.Throws<InvalidOperationException>(
            () => provider.GetRequiredService<QuoteCreationService>());
    }

    [Fact]
    public void AddInfrastructure_FakeClockReplacement_IsSharedSingletonAndDeterministic()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(new ConfigurationBuilder().Build());
        services.AddAuthorizationCore();
        services.RemoveAll<IClock>();
        services.AddSingleton<IClock>(clock);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        using var scope = provider.CreateScope();

        var resolved = scope.ServiceProvider.GetRequiredService<IClock>();
        Assert.Same(clock, resolved);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), resolved.UtcNow);

        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 9, 5, TimeSpan.Zero),
            provider.GetRequiredService<IClock>().UtcNow);
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(new ConfigurationBuilder().Build());
        services.AddAuthorizationCore();
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }
}
