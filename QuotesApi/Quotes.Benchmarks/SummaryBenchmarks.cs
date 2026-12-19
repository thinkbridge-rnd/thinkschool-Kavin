using System.Data.Common;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Order;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using QuotesApi.Authorization;
using QuotesApi.Data;
using QuotesApi.Features.Quotes;

namespace Quotes.Benchmarks;

// Same database, schema, indexes, dataset, DTO and connection lifecycle for all four methods:
// every operation creates its own DbContext (as a request scope does), runs one query and
// disposes it; SqlClient pooling supplies the physical connection.
//
//   EfHandler / DapperHandler      the two real handlers: the full cost a caller pays.
//   AdoNetWithEfSql / ...DapperSql the SQL each one sends, run with plain ADO.NET and a reader that
//                                  reads every column but builds no DTO. Compared with the handlers
//                                  this isolates ORM overhead (translation, materialization) from
//                                  what the database does with each SQL text.
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByParams)]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
public class SummaryBenchmarks
{
    public const string ConnectionEnvironmentVariable = "QUOTES_BENCH_CONNECTION";

    private DbContextOptions<SqlServerQuoteDbContext> _options = null!;
    private string _connectionString = null!;
    private CapturedCommand _efCommand = null!;

    [Params(10, 100)]
    public int Size { get; set; }

    // Page 10 is a moderately deep page (offset 90 and 900). Deeper pages are not benchmarked: EF
    // takes ~30 s per call at offset 4,990 (see evidence/offset-scaling.txt), which BenchmarkDotNet
    // cannot repeat 35 times.
    [Params(1, 10)]
    public int Page { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _connectionString = Environment.GetEnvironmentVariable(ConnectionEnvironmentVariable)
            ?? throw new InvalidOperationException($"{ConnectionEnvironmentVariable} is not set; run through the Quotes.Benchmarks entry point.");
        _options = new DbContextOptionsBuilder<SqlServerQuoteDbContext>().UseSqlServer(_connectionString).Options;
        _efCommand = CaptureEfCommand(_options, Page, Size);
    }

    [Benchmark(Baseline = true)]
    public async Task<IReadOnlyList<QuoteSummaryDto>> EfHandler()
    {
        await using var db = new SqlServerQuoteDbContext(_options);
        return await new GetQuoteSummariesQueryHandler(db).Handle(new GetQuoteSummariesQuery(Page, Size), CancellationToken.None);
    }

    [Benchmark]
    public async Task<IReadOnlyList<QuoteSummaryDto>> DapperHandler()
    {
        await using var db = new SqlServerQuoteDbContext(_options);
        return await new GetQuoteSummariesDapperQueryHandler(db).Handle(new GetQuoteSummariesDapperQuery(Page, Size), CancellationToken.None);
    }

    [Benchmark]
    public Task<int> AdoNetWithEfSql() => DrainAsync(_efCommand.Sql, _efCommand.Parameters);

    [Benchmark]
    public Task<int> AdoNetWithDapperSql() => DrainAsync(GetQuoteSummariesDapperQueryHandler.Sql, DapperParameters(Page, Size));

    private async Task<int> DrainAsync(string sql, IReadOnlyList<(string Name, object? Value)> parameters)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = 0;
        while (await reader.ReadAsync())
        {
            for (var i = 0; i < reader.FieldCount; i++)
                _ = reader.GetValue(i);
            rows++;
        }

        return rows;
    }

    // The parameters the Dapper handler binds, repeated here so plain ADO.NET can run the same SQL.
    public static IReadOnlyList<(string Name, object? Value)> DapperParameters(int page, int size) =>
    [
        ("@PreviewLength", GetQuoteSummariesQueryHandler.PreviewLength),
        ("@Offset", (page - 1) * size),
        ("@Size", size),
        ("@InternalPattern", OwnerResolver.InternalPrefix + "%"),
        ("@EntraPattern", OwnerResolver.EntraPrefix + "%"),
    ];

    // Runs the EF query once and keeps the exact SQL text and parameter values EF sent.
    public static CapturedCommand CaptureEfCommand(DbContextOptions<SqlServerQuoteDbContext> options, int page, int size)
    {
        var capture = new CaptureInterceptor();
        var builder = new DbContextOptionsBuilder<SqlServerQuoteDbContext>(options).AddInterceptors(capture);
        using var db = new SqlServerQuoteDbContext(builder.Options);
        _ = new GetQuoteSummariesQueryHandler(db).Handle(new GetQuoteSummariesQuery(page, size), CancellationToken.None).GetAwaiter().GetResult();
        return capture.Captured ?? throw new InvalidOperationException("EF sent no command.");
    }

    public sealed record CapturedCommand(string Sql, IReadOnlyList<(string Name, object? Value)> Parameters);

    private sealed class CaptureInterceptor : DbCommandInterceptor
    {
        public CapturedCommand? Captured { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Captured = new CapturedCommand(command.CommandText,
                command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, (object?)(p.Value is DBNull ? null : p.Value))).ToList());
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
