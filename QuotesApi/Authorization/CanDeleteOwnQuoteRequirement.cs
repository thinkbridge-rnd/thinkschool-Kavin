using Microsoft.AspNetCore.Authorization;
using QuotesApi.Models;

namespace QuotesApi.Authorization;

// The caller must own the quote being deleted.
public sealed class CanDeleteOwnQuoteRequirement : IAuthorizationRequirement;

// Resource-based: the endpoint loads the quote, then asks IAuthorizationService to
// evaluate the can-delete-own-quote policy against that quote. The owner key comes
// from IQuoteOwnerResolver (injected), i.e. from validated claims only.
//
// Not calling Succeed means the policy fails and the endpoint returns 403.
// A quote without an owner (created before ownership existed) never matches.
public sealed class CanDeleteOwnQuoteHandler : AuthorizationHandler<CanDeleteOwnQuoteRequirement, Quote>
{
    private readonly IQuoteOwnerResolver _owners;

    public CanDeleteOwnQuoteHandler(IQuoteOwnerResolver owners) => _owners = owners;

    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, CanDeleteOwnQuoteRequirement requirement, Quote quote)
    {
        var ownerId = _owners.GetOwnerId(context.User);

        if (ownerId is not null && quote.IsOwnedBy(ownerId))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
