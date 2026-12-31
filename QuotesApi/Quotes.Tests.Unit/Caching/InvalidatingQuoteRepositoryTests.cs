using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using QuotesApi.Caching;
using QuotesApi.Models;
using QuotesApi.Repositories;
using Xunit;

namespace Quotes.Tests.Unit.Caching;

// The decorator decides WHEN the quote list cache is invalidated: only after a write has been
// committed. The generation is read through its only public effect: the keys that an invalidation
// removes from the distributed cache carry it (":g0:" first, ":g1:" after one invalidation, ...).
public sealed class InvalidatingQuoteRepositoryTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly int KeysPerInvalidation = new QuoteCacheOptions().MaxCachedPage * QuoteListCache.CachedSizes.Count;

    private readonly IQuoteRepository _inner = Substitute.For<IQuoteRepository>();
    private readonly IDistributedCache _l2 = Substitute.For<IDistributedCache>();
    private readonly ServiceProvider _provider;
    private readonly InvalidatingQuoteRepository _repository;

    public InvalidatingQuoteRepositoryTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMetrics();
        services.AddSingleton(_l2);
        services.AddHybridCache();
        _provider = services.BuildServiceProvider();

        var cache = new QuoteListCache(
            _provider.GetRequiredService<Microsoft.Extensions.Caching.Hybrid.HybridCache>(),
            _provider.GetRequiredService<IServiceScopeFactory>(),
            QuoteCacheEpoch.From("epoch0"),
            Options.Create(new QuoteCacheOptions()),
            TimeProvider.System,
            NullLogger<QuoteListCache>.Instance,
            new QuoteCacheMetrics(_provider.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()));
        _repository = new InvalidatingQuoteRepository(_inner, cache, NullLogger<InvalidatingQuoteRepository>.Instance);
    }

    public async ValueTask DisposeAsync() => await _provider.DisposeAsync();

    [Fact]
    public async Task CreateAsync_WriteSucceeds_InvalidatesEveryCachedKeyOfTheCurrentGeneration()
    {
        Create_Returns(Quote_());

        await _repository.CreateAsync(Quote_(), null, Ct);

        RemovedKeys().Should().HaveCount(KeysPerInvalidation).And.OnlyContain(k => k.StartsWith("quotes:list:v2:epoch0:g0:"));
    }

    [Fact]
    public async Task CreateAsync_WriteThrows_DoesNotInvalidateAndRethrows()
    {
        _inner.CreateAsync(default!, default, Ct).ReturnsForAnyArgs<Task<Quote>>(_ => throw new InvalidOperationException("write failed"));

        var act = () => _repository.CreateAsync(Quote_(), null, Ct);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("write failed");
        RemovedKeys().Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAsync_AfterAFailedWrite_GenerationHasNotAdvanced()
    {
        // Three writes: succeeds, fails, succeeds. Each successful one retires the current generation.
        _inner.CreateAsync(default!, default, Ct).ReturnsForAnyArgs(
            Task.FromResult(Quote_()),
            Task.FromException<Quote>(new InvalidOperationException("write failed")),
            Task.FromResult(Quote_()));
        await _repository.CreateAsync(Quote_(), null, Ct);                      // removes generation 0, now at 1
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.CreateAsync(Quote_(), null, Ct));

        _l2.ClearReceivedCalls();
        await _repository.CreateAsync(Quote_(), null, Ct);                      // must retire generation 1, not 2

        RemovedKeys().Should().HaveCount(KeysPerInvalidation).And.OnlyContain(k => k.StartsWith("quotes:list:v2:epoch0:g1:"));
    }

    [Fact]
    public async Task DeleteAsync_QuoteDeleted_InvalidatesEveryCachedKeyOfTheCurrentGeneration()
    {
        _inner.DeleteAsync(1, Ct).Returns(true);

        var deleted = await _repository.DeleteAsync(1, Ct);

        deleted.Should().BeTrue();
        RemovedKeys().Should().HaveCount(KeysPerInvalidation).And.OnlyContain(k => k.StartsWith("quotes:list:v2:epoch0:g0:"));
    }

    [Fact]
    public async Task DeleteAsync_NothingDeleted_DoesNotInvalidate()
    {
        _inner.DeleteAsync(1, Ct).Returns(false);

        var deleted = await _repository.DeleteAsync(1, Ct);

        deleted.Should().BeFalse();
        RemovedKeys().Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteAsync_WriteThrows_DoesNotInvalidateAndRethrows()
    {
        _inner.DeleteAsync(1, Ct).Returns<Task<bool>>(_ => throw new InvalidOperationException("write failed"));

        var act = () => _repository.DeleteAsync(1, Ct);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("write failed");
        RemovedKeys().Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteAsync_AfterNothingWasDeleted_GenerationHasNotAdvanced()
    {
        _inner.DeleteAsync(1, Ct).Returns(false);
        await _repository.DeleteAsync(1, Ct);
        _inner.DeleteAsync(2, Ct).Returns(true);

        await _repository.DeleteAsync(2, Ct);

        RemovedKeys().Should().HaveCount(KeysPerInvalidation).And.OnlyContain(k => k.StartsWith("quotes:list:v2:epoch0:g0:"));
    }

    private static Quote Quote_() => Quote.Create("Author", "Text", "owner:1").Value!;

    private void Create_Returns(Quote quote) =>
        _inner.CreateAsync(default!, default, Ct).ReturnsForAnyArgs(Task.FromResult(quote));

    private List<string> RemovedKeys() => _l2.ReceivedCalls()
        .Where(call => call.GetMethodInfo().Name == nameof(IDistributedCache.RemoveAsync))
        .Select(call => (string)call.GetArguments()[0]!)
        .ToList();
}
