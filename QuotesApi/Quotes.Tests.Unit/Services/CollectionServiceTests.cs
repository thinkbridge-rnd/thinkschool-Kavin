using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using NSubstitute;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Services;

// CollectionService with substituted repositories: what the service decides, and that it
// forwards the caller's exact CancellationToken (never default or None) to every repository
// call. These are mocked-repository tests; real EF Core cancellation is in the integration tests.
public sealed class CollectionServiceTests
{
    private const int CollectionId = 7;
    private const int QuoteId = 11;
    private const string OwnerId = "internal:1";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity());

    private readonly ICollectionRepository _collections = Substitute.For<ICollectionRepository>();
    private readonly IQuoteRepository _quotes = Substitute.For<IQuoteRepository>();
    private readonly IAuthorizationService _authorization = Substitute.For<IAuthorizationService>();
    private readonly CollectionService _service;

    // A token that is distinguishable from default, so a dropped token cannot match by accident.
    private readonly CancellationTokenSource _cts = new();
    private CancellationToken Token => _cts.Token;

    public CollectionServiceTests()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);
        _service = new CollectionService(_collections, _quotes, clock, _authorization);
        AllowOwnership(true);
    }

    private void AllowOwnership(bool succeeds) =>
        _authorization
            .AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>())
            .Returns(succeeds ? AuthorizationResult.Success() : AuthorizationResult.Failed());

    private static Collection NewCollection() => new("Favourites", OwnerId);

    private static Quote NewQuote() => Quote.Create("Ada", "A quote for the service tests.", OwnerId).Value;

    // --- Token forwarding ---

    [Fact]
    public async Task GetByIdAsync_ForwardsTheExactTokenToTheRepository()
    {
        _collections.GetByIdAsync(CollectionId, Token).Returns(NewCollection());

        var result = await _service.GetByIdAsync(CollectionId, Token);

        result.Should().NotBeNull();
        await _collections.Received(1).GetByIdAsync(CollectionId, Token);
    }

    [Fact]
    public async Task CreateAsync_ForwardsTheExactTokenToTheRepository()
    {
        var collection = await _service.CreateAsync("Favourites", OwnerId, Token);

        collection.OwnerId.Should().Be(OwnerId);
        await _collections.Received(1).AddAsync(collection, Token);
    }

    [Fact]
    public async Task AddItemAsync_ForwardsTheExactTokenToEveryRepositoryCall()
    {
        var collection = NewCollection();
        _collections.GetByIdAsync(CollectionId, Token).Returns(collection);
        _quotes.GetByIdAsync(QuoteId, Token).Returns(NewQuote());

        var result = await _service.AddItemAsync(CollectionId, QuoteId, User, Token);

        result.Status.Should().Be(CollectionItemStatus.Added);
        collection.ContainsItem(QuoteId).Should().BeTrue();
        await _collections.Received(1).GetByIdAsync(CollectionId, Token);
        await _quotes.Received(1).GetByIdAsync(QuoteId, Token);
        await _collections.Received(1).UpdateAsync(collection, Token);
    }

    [Fact]
    public async Task RemoveItemAsync_ForwardsTheExactTokenToEveryRepositoryCall()
    {
        var collection = NewCollection();
        collection.AddItem(QuoteId, Now);
        _collections.GetByIdAsync(CollectionId, Token).Returns(collection);

        var result = await _service.RemoveItemAsync(CollectionId, QuoteId, User, Token);

        result.Status.Should().Be(CollectionItemStatus.Removed);
        collection.ContainsItem(QuoteId).Should().BeFalse();
        await _collections.Received(1).GetByIdAsync(CollectionId, Token);
        await _collections.Received(1).UpdateAsync(collection, Token);
    }

    // --- Cancellation is not swallowed, and nothing is written afterwards ---

    [Fact]
    public async Task AddItemAsync_CancelledWhileLoadingTheCollection_PropagatesAndNeverWrites()
    {
        _cts.Cancel();
        _collections.GetByIdAsync(CollectionId, Token).Returns(Task.FromCanceled<Collection?>(Token));

        var act = () => _service.AddItemAsync(CollectionId, QuoteId, User, Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        await _collections.DidNotReceive().UpdateAsync(Arg.Any<Collection>(), Arg.Any<CancellationToken>());
        await _quotes.DidNotReceive().GetByIdAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddItemAsync_CancelledWhileSaving_PropagatesTheCancellation()
    {
        var collection = NewCollection();
        _collections.GetByIdAsync(CollectionId, Token).Returns(collection);
        _quotes.GetByIdAsync(QuoteId, Token).Returns(NewQuote());
        _collections.UpdateAsync(collection, Token).Returns(Task.FromCanceled(new CancellationToken(true)));

        var act = () => _service.AddItemAsync(CollectionId, QuoteId, User, Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task RemoveItemAsync_CancelledWhileLoadingTheCollection_PropagatesAndNeverWrites()
    {
        _cts.Cancel();
        _collections.GetByIdAsync(CollectionId, Token).Returns(Task.FromCanceled<Collection?>(Token));

        var act = () => _service.RemoveItemAsync(CollectionId, QuoteId, User, Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        await _collections.DidNotReceive().UpdateAsync(Arg.Any<Collection>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_CancelledWhileSaving_PropagatesTheCancellation()
    {
        _collections.AddAsync(Arg.Any<Collection>(), Token).Returns(Task.FromCanceled(new CancellationToken(true)));

        var act = () => _service.CreateAsync("Favourites", OwnerId, Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // --- Behaviour moved out of the endpoints ---

    [Fact]
    public async Task AddItemAsync_CollectionMissing_ReturnsCollectionNotFound()
    {
        var result = await _service.AddItemAsync(CollectionId, QuoteId, User, Token);

        result.Status.Should().Be(CollectionItemStatus.CollectionNotFound);
    }

    [Fact]
    public async Task AddItemAsync_CallerIsNotTheOwner_ReturnsForbiddenBeforeReadingTheQuoteOrWriting()
    {
        _collections.GetByIdAsync(CollectionId, Token).Returns(NewCollection());
        AllowOwnership(false);

        var result = await _service.AddItemAsync(CollectionId, QuoteId, User, Token);

        result.Status.Should().Be(CollectionItemStatus.Forbidden);
        await _quotes.DidNotReceive().GetByIdAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await _collections.DidNotReceive().UpdateAsync(Arg.Any<Collection>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddItemAsync_QuoteMissing_ReturnsQuoteNotFoundAndDoesNotWrite()
    {
        _collections.GetByIdAsync(CollectionId, Token).Returns(NewCollection());

        var result = await _service.AddItemAsync(CollectionId, QuoteId, User, Token);

        result.Status.Should().Be(CollectionItemStatus.QuoteNotFound);
        await _collections.DidNotReceive().UpdateAsync(Arg.Any<Collection>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddItemAsync_QuoteAlreadyInTheCollection_ThrowsTheDomainExceptionAndDoesNotWrite()
    {
        var collection = NewCollection();
        collection.AddItem(QuoteId, Now);
        _collections.GetByIdAsync(CollectionId, Token).Returns(collection);
        _quotes.GetByIdAsync(QuoteId, Token).Returns(NewQuote());

        var act = () => _service.AddItemAsync(CollectionId, QuoteId, User, Token);

        await act.Should().ThrowAsync<CollectionDomainException>();
        await _collections.DidNotReceive().UpdateAsync(Arg.Any<Collection>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemoveItemAsync_CollectionMissing_ReturnsCollectionNotFound()
    {
        var result = await _service.RemoveItemAsync(CollectionId, QuoteId, User, Token);

        result.Status.Should().Be(CollectionItemStatus.CollectionNotFound);
    }

    [Fact]
    public async Task RemoveItemAsync_CallerIsNotTheOwner_ReturnsForbiddenAndDoesNotWrite()
    {
        var collection = NewCollection();
        collection.AddItem(QuoteId, Now);
        _collections.GetByIdAsync(CollectionId, Token).Returns(collection);
        AllowOwnership(false);

        var result = await _service.RemoveItemAsync(CollectionId, QuoteId, User, Token);

        result.Status.Should().Be(CollectionItemStatus.Forbidden);
        collection.ContainsItem(QuoteId).Should().BeTrue();
        await _collections.DidNotReceive().UpdateAsync(Arg.Any<Collection>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemoveItemAsync_ItemNotInTheCollection_ReturnsItemNotFoundAndDoesNotWrite()
    {
        _collections.GetByIdAsync(CollectionId, Token).Returns(NewCollection());

        var result = await _service.RemoveItemAsync(CollectionId, QuoteId, User, Token);

        result.Status.Should().Be(CollectionItemStatus.ItemNotFound);
        await _collections.DidNotReceive().UpdateAsync(Arg.Any<Collection>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_NameTooShort_ThrowsTheDomainExceptionAndDoesNotSave()
    {
        var act = () => _service.CreateAsync("ab", OwnerId, Token);

        await act.Should().ThrowAsync<CollectionDomainException>();
        await _collections.DidNotReceive().AddAsync(Arg.Any<Collection>(), Arg.Any<CancellationToken>());
    }
}
