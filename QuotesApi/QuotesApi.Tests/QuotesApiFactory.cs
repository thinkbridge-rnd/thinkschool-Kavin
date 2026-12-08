using System.Data.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuotesApi.Data;
using QuotesApi.Services;

namespace QuotesApi.Tests;

// QuoteDbContext is a public type in the same assembly as the API's entry point.
internal sealed class QuotesApiFactory : WebApplicationFactory<QuoteDbContext>
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"QuotesApi.Tests-{Guid.NewGuid():N}.db");
    private readonly ConcurrentSaveGate _saveGate = new();
    private readonly CommandCancellationInterceptor _commandCancellation = new();

    public FakeClock Clock { get; } = new(new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.Zero));
    public CommandCancellationInterceptor CommandCancellation => _commandCancellation;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);

            services.RemoveAll<IDbContextOptionsConfiguration<QuoteDbContext>>();
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = _databasePath,
                Pooling = false
            };

            services.AddDbContext<QuoteDbContext>(options =>
                options.UseSqlite(connection.ToString()).AddInterceptors(_saveGate, _commandCancellation));
        });
    }

    public void CoordinateNextTwoSaves() => _saveGate.Arm();

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        File.Delete(_databasePath);
    }

    private sealed class ConcurrentSaveGate : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _bothReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _armed;
        private int _arrivals;

        public void Arm() => _armed = true;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            // Both requests must reach SaveChanges before either can write.
            if (_armed)
            {
                if (Interlocked.Increment(ref _arrivals) == 2)
                    _bothReady.SetResult();

                await _bothReady.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }

            return result;
        }
    }
}

internal sealed class CommandCancellationInterceptor : DbCommandInterceptor
{
    private TaskCompletionSource _started = NewSignal();
    private TaskCompletionSource _cancellationObserved = NewSignal();
    private TaskCompletionSource _completed = NewSignal();
    private TaskCompletionSource _continue = NewSignal();
    private int _armed;
    private CancellationToken _observedToken;

    public Task Started => _started.Task;
    public Task CancellationObserved => _cancellationObserved.Task;
    public Task Completed => _completed.Task;
    public CancellationToken ObservedToken => _observedToken;

    public void Continue() => _continue.TrySetResult();

    public void Arm()
    {
        _started = NewSignal();
        _cancellationObserved = NewSignal();
        _completed = NewSignal();
        _continue = NewSignal();
        _observedToken = default;
        Volatile.Write(ref _armed, 1);
    }

    public void Disarm() => Volatile.Write(ref _armed, 0);

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _armed, 0) == 0)
            return result;

        _observedToken = cancellationToken;
        _started.TrySetResult();

        try
        {
            await _continue.Task.WaitAsync(cancellationToken);
            _completed.TrySetResult();
            return result;
        }
        catch (OperationCanceledException)
        {
            _cancellationObserved.TrySetResult();
            throw;
        }
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
