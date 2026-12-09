using Microsoft.AspNetCore.Authorization;
using QuotesApi.Models;

namespace QuotesApi.Authorization;

// The caller must own the collection being changed (adding or removing items).
public sealed class CanModifyOwnCollectionRequirement : IAuthorizationRequirement;

// Resource-based: the endpoint loads the collection, then asks IAuthorizationService
// to evaluate the can-modify-own-collection policy against it. The owner key comes
// from IOwnerResolver (shared with quotes), i.e. from validated claims only.
//
// Not calling Succeed means the policy fails and the endpoint returns 403.
// A collection without an owner (created before Day 3 piece 3) never matches.
// Collection.OwnerId cannot change after creation, and the update is guarded by the
// collection's Version concurrency token, so the owner checked here is the owner of
// the row that gets written.
public sealed class CanModifyOwnCollectionHandler
    : AuthorizationHandler<CanModifyOwnCollectionRequirement, Collection>
{
    private readonly IOwnerResolver _owners;

    public CanModifyOwnCollectionHandler(IOwnerResolver owners) => _owners = owners;

    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, CanModifyOwnCollectionRequirement requirement, Collection collection)
    {
        var ownerId = _owners.GetOwnerId(context.User);

        if (ownerId is not null && collection.IsOwnedBy(ownerId))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
