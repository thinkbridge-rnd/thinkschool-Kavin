using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using QuotesApi.Authorization;
using QuotesApi.Extensions;
using QuotesApi.Models;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Authorization;

// The building blocks of the two policies, without HTTP.
public sealed class AuthorizationUnitTests
{
    private const string TenantId = "0d1e2f3a-4b5c-4d6e-8f70-112233445566";
    private const string ObjectId = "11111111-aaaa-4aaa-8aaa-000000000001";

    private readonly OwnerResolver _resolver = new();

    // ---- OwnerResolver ----

    [Theory]
    [InlineData("7", "internal:7")]
    [InlineData("42", "internal:42")]
    public void Resolver_InternalIdentity_UsesPrefixedUserId(string sub, string expected)
    {
        Assert.Equal(expected, _resolver.GetOwnerId(Internal(("sub", sub))));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("+7")]
    [InlineData("007x")]
    [InlineData(" 7")]
    [InlineData("99999999999")] // larger than int
    [InlineData("")]
    public void Resolver_InternalIdentityWithMalformedSub_ReturnsNull(string sub)
    {
        Assert.Null(_resolver.GetOwnerId(Internal(("sub", sub))));
    }

    [Fact]
    public void Resolver_InternalIdentityWithoutOrWithTwoSubs_ReturnsNull()
    {
        Assert.Null(_resolver.GetOwnerId(Internal()));
        Assert.Null(_resolver.GetOwnerId(Internal(("sub", "1"), ("sub", "2"))));
    }

    [Fact]
    public void Resolver_EntraIdentity_UsesTenantAndObjectId_Lowercase()
    {
        var owner = _resolver.GetOwnerId(Entra(("tid", TenantId.ToUpperInvariant()), ("oid", ObjectId.ToUpperInvariant())));

        Assert.Equal($"entra:{TenantId}:{ObjectId}", owner);
    }

    [Theory]
    [InlineData(null, ObjectId)]
    [InlineData(TenantId, null)]
    [InlineData(TenantId, "not-a-guid")]
    [InlineData(TenantId, "00000000-0000-0000-0000-000000000000")]
    [InlineData("not-a-guid", ObjectId)]
    public void Resolver_EntraIdentityWithMissingOrMalformedClaims_ReturnsNull(string? tid, string? oid)
    {
        var claims = new List<(string, string)>();
        if (tid is not null) claims.Add(("tid", tid));
        if (oid is not null) claims.Add(("oid", oid));

        Assert.Null(_resolver.GetOwnerId(Entra(claims.ToArray())));
    }

    [Fact]
    public void Resolver_EntraClaimsInAnInternalIdentity_AreNotUsed()
    {
        // Only the scheme that validated the identity decides which claims count.
        var identity = Internal(("tid", TenantId), ("oid", ObjectId));

        Assert.Null(_resolver.GetOwnerId(identity));
    }

    [Fact]
    public void Resolver_AnonymousUnknownSchemeOrTwoIdentities_ReturnsNull()
    {
        Assert.Null(_resolver.GetOwnerId(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "1")]))));
        Assert.Null(_resolver.GetOwnerId(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "1")], "Cookies"))));

        var two = new ClaimsPrincipal(Internal(("sub", "1")).Identities
            .Concat(Entra(("tid", TenantId), ("oid", ObjectId)).Identities));
        Assert.Null(_resolver.GetOwnerId(two));
    }

    // ---- EntraPermissionMapper ----

    [Theory]
    [InlineData("Quotes.Write", null, true)]
    [InlineData("openid  Quotes.Write profile", null, true)]
    [InlineData("Quotes.Write.All", null, false)]
    [InlineData("quotes.write", null, false)]
    [InlineData("User.Read", "Quotes.Write", false)] // delegated: roles ignored
    [InlineData(null, "Quotes.Write", true)]
    [InlineData(null, "Quotes.Read", false)]
    public void Mapper_AddsTheEditPermissionOnlyWhenEntraGrantsQuotesWrite(string? scp, string? role, bool expected)
    {
        var identity = (ClaimsIdentity)Entra(Claims(scp, role)).Identity!;

        EntraPermissionMapper.ApplyTrustedPermissions(identity, Options());

        Assert.Equal(expected, identity.HasClaim("permission", "quotes.edit"));
        Assert.True(identity.FindAll("permission").Count() <= 1);
    }

    [Fact]
    public void Mapper_RemovesPermissionClaimsThatCameWithTheToken()
    {
        var identity = (ClaimsIdentity)Entra(("scp", "Quotes.Read"), ("permission", "quotes.edit"), ("permission", "admin")).Identity!;

        EntraPermissionMapper.ApplyTrustedPermissions(identity, Options());

        Assert.Empty(identity.FindAll("permission"));
    }

    [Fact]
    public void Mapper_ReplacesASuppliedPermissionWithItsOwn()
    {
        var identity = (ClaimsIdentity)Entra(("scp", "Quotes.Write"), ("permission", "admin")).Identity!;

        EntraPermissionMapper.ApplyTrustedPermissions(identity, Options());

        var permission = Assert.Single(identity.FindAll("permission"));
        Assert.Equal(("quotes.edit", "QuotesApi"), (permission.Value, permission.Issuer));
    }

    // ---- CanDeleteOwnQuoteHandler ----

    [Theory]
    [InlineData("internal:7", "7", true)]
    [InlineData("internal:7", "8", false)]
    [InlineData(null, "7", false)] // legacy quote without an owner
    public async Task Handler_SucceedsOnlyForTheOwner(string? quoteOwner, string sub, bool expected)
    {
        var quote = quoteOwner is null ? LegacyQuote() : Quote.Create("Ada", "Text", quoteOwner).Value;
        var requirement = new CanDeleteOwnQuoteRequirement();
        var context = new AuthorizationHandlerContext([requirement], Internal(("sub", sub)), quote);

        await new CanDeleteOwnQuoteHandler(_resolver).HandleAsync(context);

        Assert.Equal(expected, context.HasSucceeded);
    }

    [Fact]
    public async Task Handler_IgnoresResourcesThatAreNotQuotes()
    {
        var requirement = new CanDeleteOwnQuoteRequirement();
        var context = new AuthorizationHandlerContext([requirement], Internal(("sub", "7")), resource: "internal:7");

        await new CanDeleteOwnQuoteHandler(_resolver).HandleAsync(context);

        Assert.False(context.HasSucceeded);
    }

    // ---- CanModifyOwnCollectionHandler ----

    [Theory]
    [InlineData("internal:7", "7", true)]
    [InlineData("internal:7", "8", false)]
    [InlineData(null, "7", false)] // legacy collection: owner cleared by the migration
    public async Task CollectionHandler_SucceedsOnlyForTheOwner(string? collectionOwner, string sub, bool expected)
    {
        var collection = collectionOwner is null
            ? (Collection)Activator.CreateInstance(typeof(Collection), nonPublic: true)!
            : new Collection("Favourites", collectionOwner);
        var requirement = new CanModifyOwnCollectionRequirement();
        var context = new AuthorizationHandlerContext([requirement], Internal(("sub", sub)), collection);

        await new CanModifyOwnCollectionHandler(_resolver).HandleAsync(context);

        Assert.Equal(expected, context.HasSucceeded);
    }

    [Fact]
    public async Task CollectionHandler_EntraOwner_MatchesByTenantAndObjectId()
    {
        var collection = new Collection("Favourites", $"entra:{TenantId}:{ObjectId}");
        var requirement = new CanModifyOwnCollectionRequirement();
        var owner = new AuthorizationHandlerContext([requirement], Entra(("tid", TenantId), ("oid", ObjectId.ToUpperInvariant())), collection);
        var sameSubInternal = new AuthorizationHandlerContext([requirement], Internal(("sub", ObjectId)), collection);

        await new CanModifyOwnCollectionHandler(_resolver).HandleAsync(owner);
        await new CanModifyOwnCollectionHandler(_resolver).HandleAsync(sameSubInternal);

        Assert.True(owner.HasSucceeded);
        Assert.False(sameSubInternal.HasSucceeded);
    }

    [Fact]
    public async Task CollectionHandler_IgnoresResourcesThatAreNotCollections()
    {
        var requirement = new CanModifyOwnCollectionRequirement();
        var quote = Quote.Create("Ada", "Text", "internal:7").Value; // owned, but not a collection
        var context = new AuthorizationHandlerContext([requirement], Internal(("sub", "7")), quote);

        await new CanModifyOwnCollectionHandler(_resolver).HandleAsync(context);

        Assert.False(context.HasSucceeded);
    }

    // ---- Helpers ----

    private static ClaimsPrincipal Internal(params (string Type, string Value)[] claims) =>
        Principal(AuthenticationExtensions.InternalScheme, claims);

    private static ClaimsPrincipal Entra(params (string Type, string Value)[] claims) =>
        Principal(AuthenticationExtensions.EntraIdScheme, claims);

    private static ClaimsPrincipal Principal(string scheme, (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(claim => new Claim(claim.Type, claim.Value)), scheme));

    private static (string, string)[] Claims(string? scp, string? role)
    {
        var claims = new List<(string, string)>();
        if (scp is not null) claims.Add(("scp", scp));
        if (role is not null) claims.Add(("roles", role));
        return claims.ToArray();
    }

    private static EntraIdOptions Options() => new() { RequiredScope = "Quotes.Write", RequiredAppRole = "Quotes.Write" };

    // A quote as loaded from a row with OwnerId NULL (EF uses the private constructor).
    private static Quote LegacyQuote() =>
        (Quote)Activator.CreateInstance(typeof(Quote), nonPublic: true)!;
}
