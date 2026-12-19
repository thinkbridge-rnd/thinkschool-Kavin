using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Exporters.Csv;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Features.Quotes;
using Testcontainers.MsSql;

namespace Quotes.Benchmarks;

// Usage (from QuotesApi/): dotnet run -c Release --project Quotes.Benchmarks [-- --evidence-only]
// 1. starts its own SQL Server 2022 container (random port, random password, removed at the end);
// 2. applies the real SQL Server migrations and seeds the deterministic dataset;
// 3. proves EF and Dapper return identical rows (aborts otherwise);
// 4. writes SQL, execution plans, logical reads and server times to the evidence folder;
// 5. runs BenchmarkDotNet against that database (skipped with --evidence-only).
internal static class Program
{
    // Same pinned image as Quotes.Tests.SqlServer (SqlServerContainerFixture.Image).
    private const string Image = "mcr.microsoft.com/mssql/server:2022-CU27-GDR2-ubuntu-22.04@sha256:11927f5edc5122658e90b3a80ee36e8aef779310bf771415c1d89271859c73fd";
    private const string DatabaseName = "quotes_bench";
    private const int ServerRunsPerPoint = 30;

    private static readonly (int Page, int Size)[] ParityGrid = [(1, 10), (2, 10), (1, 100), (5, 100), (100, 10), (500, 10)];
    // Runs per point: the deep page takes EF about half a minute per run, so it is measured 3 times.
    private static readonly (int Page, int Size, int Runs)[] PlanGrid = [(1, 10, 30), (10, 10, 30), (1, 100, 30), (10, 100, 30), (500, 10, 3)];
    private static readonly int[] ScalingPages = [1, 10, 50, 100, 250, 500];

    public static async Task<int> Main(string[] args)
    {
        var evidenceOnly = args.Contains("--evidence-only");
        // --launch-count N repeats the whole benchmark in N fresh processes and writes only those
        // results, to evidence/benchmarkdotnet-launches-N; the other evidence files are left alone.
        var launchArg = Array.IndexOf(args, "--launch-count");
        var launchCount = launchArg >= 0 ? int.Parse(args[launchArg + 1]) : 1;
        var repoEvidence = Path.Combine(FindRepositoryRoot(), "Day12", "piece2", "evidence");
        var evidenceDir = launchCount > 1 ? Path.Combine(Path.GetTempPath(), "quotes-bench-scratch-evidence") : repoEvidence;
        var resultsDir = launchCount > 1 ? Path.Combine(repoEvidence, $"benchmarkdotnet-launches-{launchCount}") : Path.Combine(repoEvidence, "benchmarkdotnet");
        Directory.CreateDirectory(evidenceDir);
        var password = $"{Convert.ToHexString(RandomNumberGenerator.GetBytes(24))}a!";
        await using var container = new MsSqlBuilder(Image).WithPassword(password).Build();

        using var startup = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        await container.StartAsync(startup.Token);
        var connectionString = new SqlConnectionStringBuilder(container.GetConnectionString()) { InitialCatalog = DatabaseName }.ConnectionString;

        await using (var db = new SqlServerQuoteDbContext(new DbContextOptionsBuilder<SqlServerQuoteDbContext>().UseSqlServer(connectionString).Options))
            await db.Database.MigrateAsync(startup.Token);
        var seedTimer = Stopwatch.StartNew();
        await Dataset.SeedAsync(connectionString, startup.Token);
        seedTimer.Stop();
        var datasetDescription = await Dataset.DescribeAsync(connectionString, startup.Token);
        Console.WriteLine($"Seeded in {seedTimer.Elapsed.TotalSeconds:F1}s: {datasetDescription}");

        // 120 s command timeout for the evidence steps only: EF takes ~30 s on the deepest page.
        var evidenceConnectionString = new SqlConnectionStringBuilder(connectionString) { CommandTimeout = 120 }.ConnectionString;
        var options = new DbContextOptionsBuilder<SqlServerQuoteDbContext>().UseSqlServer(evidenceConnectionString).Options;
        await WriteSqlFilesAsync(options, evidenceDir);
        await VerifyParityAsync(options, Path.Combine(evidenceDir, "parity.txt"));
        await WriteEnvironmentAsync(connectionString, datasetDescription, Path.Combine(evidenceDir, "environment.txt"));
        await WriteSqlAndServerEvidenceAsync(options, evidenceConnectionString, evidenceDir);
        await WriteOffsetScalingAsync(options, Path.Combine(evidenceDir, "offset-scaling.txt"));

        if (evidenceOnly) return 0;

        // BenchmarkDotNet runs each benchmark in a child process, which inherits this variable.
        // It holds the container password: never printed, never written to a file.
        Environment.SetEnvironmentVariable(SummaryBenchmarks.ConnectionEnvironmentVariable, connectionString);
        var artifacts = Path.Combine(Path.GetTempPath(), "quotes-bench-artifacts");
        if (Directory.Exists(artifacts)) Directory.Delete(artifacts, recursive: true);

        var job = Job.Default.WithId("Default").WithLaunchCount(launchCount).WithWarmupCount(5).WithIterationCount(30)
            .WithMinIterationTime(Perfolizer.Horology.TimeInterval.FromMilliseconds(100));
        var config = DefaultConfig.Instance
            .AddJob(job)
            .AddDiagnoser(MemoryDiagnoser.Default)
            .AddColumn(StatisticColumn.Median, StatisticColumn.StdDev, StatisticColumn.P95)
            .AddExporter(JsonExporter.Full, CsvExporter.Default)
            .WithArtifactsPath(artifacts);
        BenchmarkRunner.Run<SummaryBenchmarks>(config);

        CopyResults(artifacts, resultsDir);
        return 0;
    }

    // Both handlers must return the same rows in the same order before anything is timed.
    private static async Task VerifyParityAsync(DbContextOptions<SqlServerQuoteDbContext> options, string file)
    {
        var report = new StringBuilder("Result parity, EF handler vs Dapper handler (record equality, same order)\n");
        foreach (var (page, size) in ParityGrid)
        {
            await using var efDb = new SqlServerQuoteDbContext(options);
            await using var dapperDb = new SqlServerQuoteDbContext(options);
            Console.WriteLine($"parity page={page} size={size}");
            var timer = Stopwatch.StartNew();
            var ef = await new GetQuoteSummariesQueryHandler(efDb).Handle(new GetQuoteSummariesQuery(page, size), default);
            Console.WriteLine($"  ef {timer.ElapsedMilliseconds} ms");
            timer.Restart();
            var dapper = await new GetQuoteSummariesDapperQueryHandler(dapperDb).Handle(new GetQuoteSummariesDapperQuery(page, size), default);
            Console.WriteLine($"  dapper {timer.ElapsedMilliseconds} ms");
            var identical = ef.SequenceEqual(dapper);
            report.AppendLine($"page={page,5} size={size,3}: ef={ef.Count,3} rows, dapper={dapper.Count,3} rows, identical={identical}");
            if (!identical)
            {
                await File.WriteAllTextAsync(file, report.ToString());
                throw new InvalidOperationException($"EF and Dapper differ at page {page}, size {size}. Not measuring.");
            }
        }

        await File.WriteAllTextAsync(file, report.ToString());
        Console.Write(report);
    }

    private static async Task WriteEnvironmentAsync(string connectionString, string dataset, string file)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT @@VERSION, CAST(SERVERPROPERTY('Collation') AS nvarchar(100)), CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(100)), (SELECT COUNT(*) FROM sys.dm_os_schedulers WHERE status = 'VISIBLE ONLINE'), (SELECT CAST(physical_memory_kb / 1024 AS int) FROM sys.dm_os_sys_info)";
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        var text = $"""
            Benchmark environment (generated by Quotes.Benchmarks)
            Date (UTC):        {DateTime.UtcNow:yyyy-MM-dd HH:mm}
            Host OS:           {RuntimeInformation.OSDescription}
            Host logical CPUs: {Environment.ProcessorCount}
            .NET runtime:      {RuntimeInformation.FrameworkDescription}
            Docker image:      {Image}
            Container limits:  none set (container shares the host; Docker Desktop VM)
            SQL Server:        {reader.GetString(0).ReplaceLineEndings(" ").Replace("\t", " ")}
            Server collation:  {reader.GetString(1)}
            Database collation:{reader.GetString(2)}
            SQL schedulers:    {reader.GetInt32(3)}
            SQL visible memory MB: {reader.GetInt32(4)}
            Database:          {DatabaseName} (created by the real EF Core SQL Server migrations)
            Dataset:           {dataset}
            Dataset seed:      deterministic set-based SQL (Dataset.cs), statistics updated WITH FULLSCAN
            Connection:        Microsoft.Data.SqlClient pooled connection, one DbContext per operation
            """;
        await File.WriteAllTextAsync(file, text);
        Console.WriteLine(text);
    }

    private static async Task WriteSqlFilesAsync(DbContextOptions<SqlServerQuoteDbContext> options, string evidenceDir)
    {
        var ef = SummaryBenchmarks.CaptureEfCommand(options, 1, 10);
        await File.WriteAllTextAsync(Path.Combine(evidenceDir, "ef-generated.sql"),
            "-- Captured from EF Core 10 for GetQuoteSummariesQuery(page 1, size 10) on SQL Server 2022.\n"
            + "-- Parameters: " + string.Join(", ", ef.Parameters.Select(p => $"{p.Name}={p.Value ?? "NULL"}")) + "\n" + ef.Sql + "\n");
        await File.WriteAllTextAsync(Path.Combine(evidenceDir, "dapper.sql"),
            "-- Constant in GetQuoteSummariesDapperQueryHandler.Sql, bound by Dapper as parameters.\n"
            + "-- Parameters (page 1, size 10): " + string.Join(", ", SummaryBenchmarks.DapperParameters(1, 10).Select(p => $"{p.Name}={p.Value}")) + "\n"
            + GetQuoteSummariesDapperQueryHandler.Sql + "\n");

    }

    private static async Task WriteSqlAndServerEvidenceAsync(DbContextOptions<SqlServerQuoteDbContext> options, string connectionString, string evidenceDir)
    {
        var plans = Directory.CreateDirectory(Path.Combine(evidenceDir, "plans")).FullName;
        var report = new StringBuilder();
        report.AppendLine($"Server-side execution per SQL text (SET STATISTICS IO, TIME), warm buffer cache: {ServerRunsPerPoint} runs after 3 warm-up runs (the deep page: 3 runs after 1).");
        report.AppendLine("CPU and elapsed are SQL Server's own millisecond counters (1 ms resolution), median of the runs.");
        report.AppendLine();
        foreach (var (page, size, runs) in PlanGrid)
        {
            var efPoint = SummaryBenchmarks.CaptureEfCommand(options, page, size);
            var variants = new (string Name, string Sql, IReadOnlyList<(string Name, object? Value)> Params)[]
            {
                ("ef", efPoint.Sql, efPoint.Parameters),
                ("dapper", GetQuoteSummariesDapperQueryHandler.Sql, SummaryBenchmarks.DapperParameters(page, size)),
            };
            foreach (var v in variants)
            {
                await File.WriteAllTextAsync(Path.Combine(plans, $"{v.Name}-page{page}-size{size}.sqlplan"), await GetActualPlanAsync(connectionString, v.Sql, v.Params));
                var stats = await MeasureServerAsync(connectionString, v.Sql, v.Params, runs);
                report.AppendLine($"{v.Name,-7} page={page,4} size={size,3}: logical reads={stats.LogicalReads,6}, CPU median={stats.CpuMs,3} ms, elapsed median={stats.ElapsedMs,3} ms");
                report.AppendLine(stats.IoDetail);
            }
        }

        await File.WriteAllTextAsync(Path.Combine(evidenceDir, "server-execution.txt"), report.ToString());
        Console.Write(report);
    }

    // How each implementation's latency grows with the page offset (size 10), wall clock per call,
    // including materialization. One DbContext per call, as in the benchmarks.
    private static async Task WriteOffsetScalingAsync(DbContextOptions<SqlServerQuoteDbContext> options, string file)
    {
        var report = new StringBuilder("Wall-clock ms per call by page offset (size 10), 3 calls each after one warm-up call: min / median / max" + Environment.NewLine);
        foreach (var page in ScalingPages)
        {
            var offset = (page - 1) * 10;
            var ef = new List<long>();
            var dapper = new List<long>();
            for (var run = 0; run < 4; run++)
            {
                await using var efDb = new SqlServerQuoteDbContext(options);
                await using var dapperDb = new SqlServerQuoteDbContext(options);
                var timer = Stopwatch.StartNew();
                await new GetQuoteSummariesQueryHandler(efDb).Handle(new GetQuoteSummariesQuery(page, 10), default);
                var efMs = timer.ElapsedMilliseconds;
                timer.Restart();
                await new GetQuoteSummariesDapperQueryHandler(dapperDb).Handle(new GetQuoteSummariesDapperQuery(page, 10), default);
                var dapperMs = timer.ElapsedMilliseconds;
                if (run == 0) continue; // warm-up
                ef.Add(efMs);
                dapper.Add(dapperMs);
            }

            report.AppendLine($"offset {offset,6}: ef {Summarize(ef)}   dapper {Summarize(dapper)}");
        }

        await File.WriteAllTextAsync(file, report.ToString());
        Console.Write(report);

        static string Summarize(List<long> v) => $"{v.Min(),6} / {v.Order().ElementAt(v.Count / 2),6} / {v.Max(),6}";
    }

    private static async Task<string> GetActualPlanAsync(string connectionString, string sql, IReadOnlyList<(string Name, object? Value)> parameters)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using (var set = connection.CreateCommand())
        {
            set.CommandText = "SET STATISTICS XML ON";
            await set.ExecuteNonQueryAsync();
        }

        await using var command = Build(connection, sql, parameters);
        await using var reader = await command.ExecuteReaderAsync();
        var plan = string.Empty;
        do
        {
            // The plan is the one result set with a single XML column.
            if (reader.FieldCount == 1 && reader.GetName(0).StartsWith("Microsoft SQL Server 2005 XML Showplan", StringComparison.Ordinal) && await reader.ReadAsync())
                plan = reader.GetString(0);
            else
                while (await reader.ReadAsync()) { }
        } while (await reader.NextResultAsync());
        return plan;
    }

    private sealed record ServerStats(long LogicalReads, int CpuMs, int ElapsedMs, string IoDetail);

    private static async Task<ServerStats> MeasureServerAsync(string connectionString, string sql, IReadOnlyList<(string Name, object? Value)> parameters, int runs)
    {
        await using var connection = new SqlConnection(connectionString);
        var messages = new List<string>();
        connection.InfoMessage += (_, e) => messages.Add(e.Message);
        await connection.OpenAsync();
        await using (var set = connection.CreateCommand())
        {
            set.CommandText = "SET STATISTICS IO ON; SET STATISTICS TIME ON";
            await set.ExecuteNonQueryAsync();
        }

        var cpu = new List<int>();
        var elapsed = new List<int>();
        long reads = 0;
        var detail = string.Empty;
        var warmUps = runs >= ServerRunsPerPoint ? 3 : 1;
        for (var run = 0; run < warmUps + runs; run++)
        {
            messages.Clear();
            await using var command = Build(connection, sql, parameters);
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync()) { }
                while (await reader.NextResultAsync()) { } // the statistics messages arrive with the end of the batch
            }
            var all = string.Join("\n", messages);
            if (run < warmUps) continue;
            var found = Regex.Matches(all, @"SQL Server Execution Times:\s*CPU time = (\d+) ms,\s*elapsed time = (\d+) ms");
            if (found.Count == 0) throw new InvalidOperationException("No timing message: " + all);
            var times = found.Last();
            cpu.Add(int.Parse(times.Groups[1].Value));
            elapsed.Add(int.Parse(times.Groups[2].Value));
            reads = Regex.Matches(all, @"logical reads (\d+)").Sum(m => long.Parse(m.Groups[1].Value));
            detail = string.Join("\n", messages.SelectMany(m => m.Split('\n')).Where(l => l.StartsWith("Table ", StringComparison.Ordinal)).Select(l => "    " + l.Trim()));
        }

        return new ServerStats(reads, Median(cpu), Median(elapsed), detail);
    }

    private static int Median(List<int> values) => values.Order().ElementAt(values.Count / 2);

    private static SqlCommand Build(SqlConnection connection, string sql, IReadOnlyList<(string Name, object? Value)> parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    // Raw results only (no logs: they hold local paths and the command lines of the child processes).
    private static void CopyResults(string artifacts, string rawDir)
    {
        var results = Path.Combine(artifacts, "results");
        var raw = Directory.CreateDirectory(rawDir).FullName;
        foreach (var file in Directory.GetFiles(results))
        {
            if (file.EndsWith("-report-github.md") || file.EndsWith("-report.csv") || file.EndsWith("-report-full.json"))
                File.Copy(file, Path.Combine(raw, Path.GetFileName(file)), overwrite: true);
        }
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "QuotesApi.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("QuotesApi.slnx not found above the output folder.");
    }
}
