using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Authorization;
using Xunit;

namespace Quotes.Tests.Integration;

// Guards against a new or changed endpoint that mutates data without a named
// authorization policy. It inspects the real endpoint metadata of the running app,
// so it fails as soon as someone maps a POST/PUT/PATCH/DELETE endpoint and forgets
// .RequireAuthorization("<policy>"), or adds .AllowAnonymous() to one.
public sealed class EndpointSecurityTests : IAsyncDisposable
{
    private static readonly string[] MutatingMethods = ["POST", "PUT", "PATCH", "DELETE"];

    // The only mutating endpoints that are reachable without an access token, and why:
    // the credential is in the request body (password or refresh token), and an expired
    // access token is the normal reason to call /refresh.
    private static readonly HashSet<string> AnonymousExceptions =
    [
        "POST /api/auth/login",
        "POST /api/auth/refresh",
        "POST /api/auth/logout"
    ];

    // The documented security matrix (Day3/piece3/README.md). Changing an endpoint's
    // policies means updating this list, and the README, on purpose.
    private static readonly Dictionary<string, string[]> ExpectedPolicies = new()
    {
        ["POST /api/quotes/"] = [AuthorizationPolicies.CanEditQuotes],
        ["DELETE /api/quotes/{id:int}"] = [AuthorizationPolicies.CanEditQuotes],
        ["POST /api/collections/"] = [AuthorizationPolicies.CanEditQuotes],
        ["POST /api/collections/{id:int}/items"] = [AuthorizationPolicies.CanEditQuotes],
        ["DELETE /api/collections/{id:int}/items/{quoteId:int}"] = [AuthorizationPolicies.CanEditQuotes],
        // Day 18: queues a background report job.
        ["POST /api/reports/quotes"] = [AuthorizationPolicies.CanEditQuotes]
    };

    private readonly QuotesApiFactory _factory = new();

    [Fact]
    public async Task EveryMutatingEndpoint_RequiresANamedPolicyThatRequiresAnAuthenticatedUser()
    {
        var policies = _factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var protectedEndpoints = new Dictionary<string, string[]>();

        foreach (var (key, endpoint) in MutatingEndpoints())
        {
            if (AnonymousExceptions.Contains(key))
                continue;

            Assert.True(endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null,
                $"{key} must not allow anonymous access.");

            var names = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Select(data => data.Policy)
                .ToArray();
            Assert.True(names.Length > 0 && names.All(name => !string.IsNullOrEmpty(name)),
                $"{key} must require a named authorization policy, e.g. .RequireAuthorization(AuthorizationPolicies.CanEditQuotes).");

            foreach (var name in names)
            {
                var policy = await policies.GetPolicyAsync(name!);
                Assert.True(policy is not null, $"{key} names policy '{name}', which is not registered.");
                Assert.Contains(policy!.Requirements, requirement => requirement is DenyAnonymousAuthorizationRequirement);
            }

            protectedEndpoints[key] = names!;
        }

        Assert.Equal(
            ExpectedPolicies.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key} => {string.Join(",", pair.Value)}"),
            protectedEndpoints.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key} => {string.Join(",", pair.Value)}"));
    }

    [Fact]
    public void AnonymousExceptions_AreExactlyLoginRefreshAndLogout_AndAreExplicit()
    {
        var anonymous = MutatingEndpoints()
            .Where(pair => pair.Endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count == 0)
            .Select(pair => pair.Key)
            .ToHashSet();

        Assert.Equal(AnonymousExceptions.Order(), anonymous.Order());
        foreach (var key in AnonymousExceptions)
        {
            var endpoint = MutatingEndpoints().Single(pair => pair.Key == key).Endpoint;
            Assert.True(endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null,
                $"{key} must be marked .AllowAnonymous() explicitly.");
        }
    }

    [Fact]
    public async Task ResourceBasedPolicies_AreRegistered_AndRequireAnAuthenticatedUser()
    {
        // Evaluated inside the endpoints with IAuthorizationService, so they do not
        // appear in endpoint metadata; this checks they exist and deny anonymous users.
        var policies = _factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();

        var deleteOwnQuote = await policies.GetPolicyAsync(AuthorizationPolicies.CanDeleteOwnQuote);
        var modifyOwnCollection = await policies.GetPolicyAsync(AuthorizationPolicies.CanModifyOwnCollection);

        Assert.NotNull(deleteOwnQuote);
        Assert.NotNull(modifyOwnCollection);
        Assert.Contains(deleteOwnQuote.Requirements, r => r is DenyAnonymousAuthorizationRequirement);
        Assert.Contains(deleteOwnQuote.Requirements, r => r is CanDeleteOwnQuoteRequirement);
        Assert.Contains(modifyOwnCollection.Requirements, r => r is DenyAnonymousAuthorizationRequirement);
        Assert.Contains(modifyOwnCollection.Requirements, r => r is CanModifyOwnCollectionRequirement);
    }

    private List<(string Key, RouteEndpoint Endpoint)> MutatingEndpoints()
    {
        // Starting the test server builds the app and maps every endpoint.
        _ = _factory.Server;

        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Where(method => MutatingMethods.Contains(method, StringComparer.OrdinalIgnoreCase))
                .Select(method => ($"{method.ToUpperInvariant()} {endpoint.RoutePattern.RawText}", endpoint)))
            .ToList();

        Assert.NotEmpty(endpoints);
        return endpoints;
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
