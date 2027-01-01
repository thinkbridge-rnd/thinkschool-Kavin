using KeyGate.Access.Application;
using KeyGate.Access.Endpoints;
using KeyGate.Access.Infrastructure.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KeyGate.Access;

public static class AccessModule
{
    public const string ConnectionStringName = "KeyGateAccess";

    // The claim the host must put on an authenticated developer. Future JWT integration maps
    // the identity provider's subject to this claim; the module never reads a request body.
    public const string DeveloperIdClaim = "developer_id";

    public static IServiceCollection AddAccessModule(this IServiceCollection services)
    {
        // The connection string is read when the context is first created, not while services
        // are registered, so host configuration (and tests) can supply it last.
        services.AddDbContext<AccessDbContext>((serviceProvider, options) =>
        {
            var connectionString = serviceProvider.GetRequiredService<IConfiguration>()
                .GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException(
                    $"The connection string '{ConnectionStringName}' is not configured.");

            options.UseSqlite(
                connectionString,
                sqlite => sqlite.MigrationsHistoryTable("__access_migrations_history"));
        });

        services.AddScoped<IApiClientRepository, ApiClientRepository>();
        services.AddScoped<ApiKeyService>();

        return services;
    }

    public static IEndpointRouteBuilder MapAccessEndpoints(this IEndpointRouteBuilder endpoints) =>
        AccessEndpoints.Map(endpoints);

    // Applies the module's own migrations. A failure stops start-up, so the host never runs
    // against a missing or outdated schema.
    public static async Task ApplyAccessMigrationsAsync(
        this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
        await db.Database.MigrateAsync(cancellationToken);
    }
}
