using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Repositories;
using Xunit;

namespace QuotesApi.Tests;

public sealed class DependencyInjectionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Repository_UsesOneInstanceAndContextPerScope()
    {
        await using var factory = new QuotesApiFactory();
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();

        var repo = Assert.IsType<QuoteRepository>(first.ServiceProvider.GetRequiredService<IQuoteRepository>());
        Assert.Same(repo, first.ServiceProvider.GetRequiredService<IQuoteRepository>());
        Assert.NotSame(repo, second.ServiceProvider.GetRequiredService<IQuoteRepository>());
        var context = first.ServiceProvider.GetRequiredService<QuoteDbContext>();
        Assert.NotSame(context, second.ServiceProvider.GetRequiredService<QuoteDbContext>());
        Assert.True(context.Database.IsSqlite());
        Assert.Contains("20261207064941_InitialCreate", await context.Database.GetAppliedMigrationsAsync(Ct));

        var quote = await repo.CreateAsync(new Quote { Author = "Kavin V", Text = "DI proof" }, Ct);
        Assert.Same(quote, Assert.Single(context.Quotes.Local));
    }

    [Fact]
    public async Task AllFourRoutes_UseTheRegisteredReplacement()
    {
        var replacement = new RecordingRepository();
        await using var factory = new QuotesApiFactory(replacement);
        using var client = factory.CreateClient();

        using var list = await client.GetAsync("/api/quotes?page=3&size=2", Ct);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(71, Assert.Single(Assert.IsType<Quote[]>(await list.Content.ReadFromJsonAsync<Quote[]>(Ct))).Id);
        using var create = await client.PostAsJsonAsync("/api/quotes", new { author = "Kavin V", text = "DI proof" }, Ct);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.Equal("/api/quotes/72", create.Headers.Location?.OriginalString);
        using var get = await client.GetAsync("/api/quotes/73", Ct);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("fake lookup", (await get.Content.ReadFromJsonAsync<Quote>(Ct))?.Text);
        using var delete = await client.DeleteAsync("/api/quotes/74", Ct);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        Assert.Equal(["list:3:2", "create:Kavin V:DI proof", "get:73", "delete:74"], replacement.Calls);
        Assert.All(replacement.Tokens, token => Assert.True(token.CanBeCanceled));
    }

    [Fact]
    public async Task UnhandledRepositoryFailure_ReturnsProductionProblemDetails()
    {
        await using var factory = new QuotesApiFactory(new RecordingRepository(failLookup: true));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/quotes/73", Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = Assert.IsType<ProblemDetails>(await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct));
        Assert.Equal(500, problem.Status);
        Assert.Equal("An unexpected error occurred.", problem.Detail);
        Assert.DoesNotContain("private diagnostic", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task RequestCancellationToken_ReachesAsyncEfCommands()
    {
        await using var factory = new QuotesApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/quotes?page=1&size=10", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEmpty(factory.EfRequestTokenMatches);
        Assert.All(factory.EfRequestTokenMatches, matches => Assert.True(matches));
    }

    private sealed class RecordingRepository(bool failLookup = false) : IQuoteRepository
    {
        public List<string> Calls { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];

        private void Record(string call, CancellationToken ct)
        {
            Calls.Add(call);
            Tokens.Add(ct);
        }

        public Task<List<Quote>> GetAllAsync(int page, int size, CancellationToken ct)
        {
            Record($"list:{page}:{size}", ct);
            return Task.FromResult(new List<Quote> { new() { Id = 71 } });
        }

        public Task<Quote?> GetByIdAsync(int id, CancellationToken ct)
        {
            Record($"get:{id}", ct);
            if (failLookup)
                throw new InvalidOperationException("private diagnostic");
            return Task.FromResult<Quote?>(new Quote { Id = id, Text = "fake lookup" });
        }

        public Task<Quote> CreateAsync(Quote quote, CancellationToken ct)
        {
            Record($"create:{quote.Author}:{quote.Text}", ct);
            quote.Id = 72;
            return Task.FromResult(quote);
        }

        public Task<bool> DeleteAsync(int id, CancellationToken ct)
        {
            Record($"delete:{id}", ct);
            return Task.FromResult(true);
        }
    }
}
