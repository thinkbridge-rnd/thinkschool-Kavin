using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuotesApi.Messaging;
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
    private readonly IQuoteEventPublisher _publisher = Substitute.For<IQuoteEventPublisher>();
    private readonly RecordingLogger _logger = new();
    private readonly QuoteCreationService _service;

    public QuoteCreationServiceTests()
    {
        _service = new QuoteCreationService(_repository, _publisher, new SystemClock(), _logger);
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
        await _repository.Received(1).CreateAsync(result.Value, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_ValidRequest_PassesTheCancellationTokenToTheRepository()
    {
        // Arrange
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // Act
        await _service.CreateAsync(new CreateQuoteRequest("Ada", "Text."), Owner, cts.Token);

        // Assert
        await _repository.Received(1).CreateAsync(Arg.Any<Quote>(), cts.Token);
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
        await _repository.DidNotReceive().CreateAsync(Arg.Any<Quote>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_BothFieldsInvalid_ReportsBothErrors()
    {
        // Act
        var result = await _service.CreateAsync(new CreateQuoteRequest(null, null), Owner, Ct);

        // Assert
        result.Errors.Select(e => e.Field).Should().BeEquivalentTo("author", "text");
        await _repository.DidNotReceive().CreateAsync(Arg.Any<Quote>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_RepositoryThrows_PropagatesTheException()
    {
        // Arrange: ExceptionMiddleware decides the response, so the service must not swallow it.
        _repository.CreateAsync(Arg.Any<Quote>(), Arg.Any<CancellationToken>())
            .Returns<Quote>(_ => throw new InvalidOperationException("db down"));

        // Act
        var act = () => _service.CreateAsync(new CreateQuoteRequest("Ada", "Text."), Owner, Ct);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        await _publisher.DidNotReceiveWithAnyArgs().PublishAsync(default!, default);
    }

    [Fact]
    public async Task CreateAsync_SaveSucceeds_PublishesAfterSavingWithItsOwnToken()
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var result = await _service.CreateAsync(new CreateQuoteRequest("Ada", "Text."), Owner, request.Token);

        Received.InOrder(() =>
        {
            _repository.CreateAsync(result.Value, request.Token);
            _publisher.PublishAsync(
                Arg.Is<QuoteCreatedEvent>(e => e.Author == "Ada" && e.OwnerId == Owner),
                Arg.Is<CancellationToken>(t => t.CanBeCanceled && t != request.Token));
        });
        _logger.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAsync_PublishFails_StillSucceedsAndLogsBothIds()
    {
        QuoteCreatedEvent? sent = null;
        _publisher.PublishAsync(Arg.Do<QuoteCreatedEvent>(e => sent = e), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(new InvalidOperationException("broker down")));

        var result = await _service.CreateAsync(new CreateQuoteRequest("Ada", "Text."), Owner, Ct);

        result.IsSuccess.Should().BeTrue();
        var error = _logger.Errors.Should().ContainSingle().Subject;
        error.Should().Contain(new KeyValuePair<string, object?>("EventId", sent!.EventId));
        error.Should().ContainKey("QuoteId");
    }

    // Takes the real five seconds: it proves the timeout itself cancels a hung publisher.
    [Fact]
    public async Task CreateAsync_PublishHangs_TimesOutAndStillSucceeds()
    {
        _publisher.PublishAsync(Arg.Any<QuoteCreatedEvent>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>()));

        var result = await _service.CreateAsync(new CreateQuoteRequest("Ada", "Text."), Owner, Ct);

        result.IsSuccess.Should().BeTrue();
        _logger.Errors.Should().ContainSingle().Which.Should().ContainKey("TimeoutSeconds");
    }

    [Fact]
    public async Task CreateAsync_MissingOwner_ThrowsAndSavesNothing()
    {
        // Act: a missing owner is a programming error, not a validation error.
        var act = () => _service.CreateAsync(new CreateQuoteRequest("Ada", "Text."), " ", Ct);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>();
        await _repository.DidNotReceive().CreateAsync(Arg.Any<Quote>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateAsync_NullRequest_Throws()
    {
        // Act
        var act = () => _service.CreateAsync(null!, Owner, Ct);

        // Assert
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    // Captures the structured properties of each Error entry.
    private sealed class RecordingLogger : ILogger<QuoteCreationService>
    {
        public List<Dictionary<string, object?>> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error && state is IReadOnlyList<KeyValuePair<string, object?>> properties)
                Errors.Add(properties.ToDictionary());
        }
    }
}
