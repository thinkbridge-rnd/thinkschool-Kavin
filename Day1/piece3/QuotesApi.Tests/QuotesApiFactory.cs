using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuotesApi.Data;
using QuotesApi.Repositories;

namespace QuotesApi.Tests;

internal sealed class QuotesApiFactory(IQuoteRepository? replacement = null) : WebApplicationFactory<QuoteDbContext>
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"day1-quotes-{Guid.NewGuid():N}.db");

    public ConcurrentQueue<bool> EfRequestTokenMatches { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            services.RemoveAll<IDbContextOptionsConfiguration<QuoteDbContext>>();
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = _databasePath,
                Pooling = false
            };
            services.AddDbContext<QuoteDbContext>((provider, options) => options
                .UseSqlite(connection.ToString())
                .AddInterceptors(new RequestTokenProbe(
                    provider.GetRequiredService<IHttpContextAccessor>(), EfRequestTokenMatches)));

            if (replacement is not null)
                services.Replace(ServiceDescriptor.Scoped<IQuoteRepository>(_ => replacement));
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        File.Delete(_databasePath);
    }

    private sealed class RequestTokenProbe(
        IHttpContextAccessor accessor, ConcurrentQueue<bool> matches) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (accessor.HttpContext is { } context)
                matches.Enqueue(cancellationToken.CanBeCanceled && cancellationToken == context.RequestAborted);

            return ValueTask.FromResult(result);
        }
    }
}
