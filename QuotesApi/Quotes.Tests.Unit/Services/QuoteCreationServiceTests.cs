using FluentAssertions;
using NSubstitute;
using QuotesApi.Messaging;
using QuotesApi.Messaging.Outbox;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Services;

// The creation workflow only: validation rules themselves are tested in QuoteTests.
public sealed class QuoteCreationServiceTests
{
    private const string Owner = "internal:1";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly IQuoteRepository _repository = Substitute.For<IQuoteRepository>();
    private readonly QuoteCreationService _service;

    public QuoteCreationServiceTests()
    {
        _service = new QuoteCreationService(_repository, new SystemClock(), new OutboxWriteSetting(true));
    }

    [Fact]
    public async Task CreateAsync_ValidRequest_SavesTheQuoteOnceAndReturnsIt()
    {
        // Arrange
        var request = new CreateQuoteRequest("  Ada  ", "  Small steps count.  ");

        // Act
        var result = await _service.CreateAsync(request, Owner, Ct);

        // Assert: the domain factory's trimming and owner are what gets saved.
        result.IsSuccess.Should().BeTrue();
        result.Value.Author.Should().Be("Ada");
        result.Value.Text.Should().Be("Small steps count.");
        result.Value.OwnerId.Should().Be(Owner);
        await _repository.Received(1).CreateAsync(result.Value, Arg.Any<Func<Quote, QuoteCreatedEvent>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_ValidRequest_PassesTheCancellationTokenToTheRepository()
    {
        // Arrange
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // Act
        await _service.CreateAsync(new CreateQuoteRequest("Ada", "Text."), Owner, cts.Token);

        // Assert
        await _repository.Received(1).CreateAsync(Arg.Any<Quote>(), Arg.Any<Func<Quote, QuoteCreatedEvent>>(), cts.Token);
    }

    [Theory]
    [InlineData(null, "Text.", "author", "Author is required.")]
    [InlineData("  ", "Text.", "author", "Author is required.")]
    [InlineData("Ada", null, "text", "Text is required.")]
    [InlineData("Ada", " ", "text", "Text is required.")]
    public async Task CreateAsync_InvalidRequest_ReturnsTheDomainErrorAndSavesNothing(
        string? author, string? text, string field, string message)
    {
        // Act
        var result = await _service.CreateAsync(new CreateQuoteRequest(author, text), Owner, Ct);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().ContainSingle().Which.Should().Be(new DomainError(field, message));
        await _repository.DidNotReceive().CreateAsync(Arg.Any<Quote>(), Arg.Any<Func<Quote, QuoteCreatedEvent>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_BothFieldsInvalid_ReportsBothErrors()
    {
        // Act
        var result = await _service.CreateAsync(new CreateQuoteRequest(null, null), Owner, Ct);

        // Assert
        result.Errors.Select(e => e.Field).Should().BeEquivalentTo("author", "text");
        await _repository.DidNotReceive().CreateAsync(Arg.Any<Quote>(), Arg.Any<Func<Quote, QuoteCreatedEvent>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_RepositoryThrows_PropagatesTheException()
    {
        // Arrange: ExceptionMiddleware decides the response, so the service must not swallow it.
        _repository.CreateAsync(Arg.Any<Quote>(), Arg.Any<Func<Quote, QuoteCreatedEvent>>(), Arg.Any<CancellationToken>())
            .Returns<Quote>(_ => throw new InvalidOperationException("db down"));

        // Act
        var act = () => _service.CreateAsync(new CreateQuoteRequest("Ada", "Text."), Owner, Ct);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    // The event is built by the repository after the save (the Id is database-generated),
    // from the factory the service hands over. It must describe the saved quote.
    [Fact]
    public async Task CreateAsync_ValidRequest_HandsTheRepositoryAFactoryForTheCreatedEvent()
    {
        Func<Quote, QuoteCreatedEvent>? factory = null;
        await _repository.CreateAsync(
            Arg.Any<Quote>(), Arg.Do<Func<Quote, QuoteCreatedEvent>>(f => factory = f), Arg.Any<CancellationToken>());

        var result = await _service.CreateAsync(new CreateQuoteRequest("Ada", "Text."), Owner, Ct);

        var quoteEvent = factory!(result.Value);
        quoteEvent.Author.Should().Be("Ada");
        quoteEvent.OwnerId.Should().Be(Owner);
        quoteEvent.EventId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task CreateAsync_OutboxDisabled_SavesTheQuoteWithoutAnEventFactory()
    {
        var service = new QuoteCreationService(_repository, new SystemClock(), new OutboxWriteSetting(false));

        var result = await service.CreateAsync(new CreateQuoteRequest("Ada", "Text."), Owner, Ct);

        await _repository.Received(1).CreateAsync(result.Value, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_MissingOwner_ThrowsAndSavesNothing()
    {
        // Act: a missing owner is a programming error, not a validation error.
        var act = () => _service.CreateAsync(new CreateQuoteRequest("Ada", "Text."), " ", Ct);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>();
        await _repository.DidNotReceive().CreateAsync(Arg.Any<Quote>(), Arg.Any<Func<Quote, QuoteCreatedEvent>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_NullRequest_Throws()
    {
        // Act
        var act = () => _service.CreateAsync(null!, Owner, Ct);

        // Assert
        await act.Should().ThrowAsync<ArgumentNullException>();
    }
}
