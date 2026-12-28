using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using QuotesApi.BackgroundJobs;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// Day 18 piece 1: POST /api/reports/quotes queues a background job and answers 202 at once;
// GET /api/reports/{jobId} reads its state. These tests run the real host, real JWT
// authentication, the real queue and worker, and the real SQLite database. Only the tests
// that check queueing or shutdown replace the report generator with one they can hold.
public sealed class ReportJobTests
{
    private const string PostRoute = "/api/reports/quotes";
    private const string EntraUserA = "11111111-aaaa-4aaa-8aaa-000000000001";
    private const string EntraUserB = "11111111-bbbb-4bbb-8bbb-000000000002";
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(15);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static QuotesApiFactory Factory(GateGenerator? gate = null, int? queueCapacity = null) => new()
    {
        SettingOverrides = queueCapacity is null
            ? new Dictionary<string, string?>()
            : new Dictionary<string, string?> { ["BackgroundJobs:QueueCapacity"] = queueCapacity.ToString() },
        ConfigureServices = gate is null ? null : services =>
        {
            services.RemoveAll<IQuoteReportGenerator>();
            services.AddScoped<IQuoteReportGenerator>(_ => gate);
        }
    };

    // ---- authentication and authorization ----

    [Fact]
    public async Task PostReport_Anonymous_Returns401AndCreatesNoJob()
    {
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsync(PostRoute, content: null, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, StoreOf(factory).Count);
    }

    [Fact]
    public async Task PostReport_TokenWithoutEditPermission_Returns403()
    {
        await using var factory = Factory();
        using var client = factory.CreateClient();
        var token = TestJwt.Create(factory, includeEditPermission: false);

        using var response = await SendAsync(client, HttpMethod.Post, PostRoute, token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, StoreOf(factory).Count);
    }

    [Fact]
    public async Task GetReport_Anonymous_Returns401()
    {
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/reports/{Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---- enqueue and process ----

    [Fact]
    public async Task PostReport_ValidCaller_Returns202WithJobIdAndLocation()
    {
        await using var factory = Factory();
        using var client = factory.CreateClient();
        var token = (await factory.LoginAsync(client, Ct)).AccessToken;

        using var response = await SendAsync(client, HttpMethod.Post, PostRoute, token);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ReportEndpointExtensions.ReportJobAccepted>(Ct);
        Assert.NotNull(body);
        Assert.NotEqual(Guid.Empty, body.JobId);
        Assert.Equal($"/api/reports/{body.JobId}", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Report_RealDatabase_CountsLiveQuotesAndIgnoresSoftDeletedOnes()
    {
        await using var factory = Factory();
        await SeedAsync(factory);
        using var client = factory.CreateClient();
        var token = (await factory.LoginAsync(client, Ct)).AccessToken;

        var jobId = await PostReportAsync(client, token);
        var job = await WaitForFinishAsync(client, token, jobId);

        Assert.Equal("Succeeded", job.Status);
        Assert.NotNull(job.Report);
        Assert.Equal(3, job.Report.AuthorCount);
        Assert.Equal(5, job.Report.QuoteCount); // the soft-deleted "Ada" quote is not counted
        Assert.Equal(
            [("Ada", 2, 8L), ("Bob", 1, 2L), ("Cy", 2, 6L)],
            job.Report.Authors.Select(a => (a.Author, a.QuoteCount, a.TotalTextLength)));
    }

    [Fact]
    public async Task PostReport_SlowJob_ReturnsBeforeTheJobFinishes()
    {
        var gate = new GateGenerator { HoldJobs = true };
        await using var factory = Factory(gate);
        using var client = factory.CreateClient();
        var token = (await factory.LoginAsync(client, Ct)).AccessToken;

        var jobId = await PostReportAsync(client, token); // returns although the job is held
        await gate.FirstJobStarted.WaitAsync(Bound, Ct);
        var running = await GetJobAsync(client, token, jobId);
        gate.Release();
        var finished = await WaitForFinishAsync(client, token, jobId);

        Assert.Equal("Running", running.Status);
        Assert.Equal("Succeeded", finished.Status);
    }

    // ---- ownership ----

    [Fact]
    public async Task GetReport_AnotherUsersJob_Returns404AndOwnerStillSeesIt()
    {
        await using var factory = Factory();
        using var client = factory.CreateClient();
        var owner = TestJwt.CreateEntra(factory, objectId: EntraUserA);
        var other = TestJwt.CreateEntra(factory, objectId: EntraUserB);
        var jobId = await PostReportAsync(client, owner);

        using var asOther = await SendAsync(client, HttpMethod.Get, $"/api/reports/{jobId}", other);
        using var asOwner = await SendAsync(client, HttpMethod.Get, $"/api/reports/{jobId}", owner);

        Assert.Equal(HttpStatusCode.NotFound, asOther.StatusCode); // 404, not 403: do not reveal the job exists
        Assert.Equal(HttpStatusCode.OK, asOwner.StatusCode);
    }

    [Fact]
    public async Task GetReport_UnknownJob_Returns404()
    {
        await using var factory = Factory();
        using var client = factory.CreateClient();
        var token = (await factory.LoginAsync(client, Ct)).AccessToken;

        using var response = await SendAsync(client, HttpMethod.Get, $"/api/reports/{Guid.NewGuid()}", token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- capacity ----

    [Fact]
    public async Task PostReport_QueueFull_Returns503WithRetryAfterAndLeavesNoOrphanRecord()
    {
        // Capacity 1: job 1 runs (held), job 2 fills the queue, job 3 is rejected.
        var gate = new GateGenerator { HoldJobs = true };
        await using var factory = Factory(gate, queueCapacity: 1);
        using var client = factory.CreateClient();
        var token = (await factory.LoginAsync(client, Ct)).AccessToken;
        await PostReportAsync(client, token);
        await gate.FirstJobStarted.WaitAsync(Bound, Ct);
        await PostReportAsync(client, token);
        var before = StoreOf(factory).Count;

        using var rejected = await SendAsync(client, HttpMethod.Post, PostRoute, token);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, rejected.StatusCode);
        Assert.NotNull(rejected.Headers.RetryAfter?.Delta);
        Assert.Equal(before, StoreOf(factory).Count); // the rejected request left no record behind
        gate.Release();
    }

    // ---- failure isolation ----

    [Fact]
    public async Task Report_FirstJobThrows_IsFailedWithGenericMessageAndNextJobStillSucceeds()
    {
        var gate = new GateGenerator { FailureMessage = "secret connection detail" };
        await using var factory = Factory(gate);
        using var client = factory.CreateClient();
        var token = (await factory.LoginAsync(client, Ct)).AccessToken;

        var failingId = await PostReportAsync(client, token);
        var failed = await WaitForFinishAsync(client, token, failingId);
        var healthyId = await PostReportAsync(client, token);
        var healthy = await WaitForFinishAsync(client, token, healthyId);

        Assert.Equal("Failed", failed.Status);
        Assert.DoesNotContain("secret", failed.Error);
        Assert.Equal("Succeeded", healthy.Status);
    }

    // ---- graceful shutdown on the real host ----

    [Fact]
    public async Task HostStop_QueuedJobs_AreDrainedBeforeShutdownCompletesAndNewJobsAreRefused()
    {
        var gate = new GateGenerator { HoldJobs = true };
        await using var factory = Factory(gate);
        using var client = factory.CreateClient();
        var token = (await factory.LoginAsync(client, Ct)).AccessToken;
        var ids = new[] { await PostReportAsync(client, token), await PostReportAsync(client, token), await PostReportAsync(client, token) };
        await gate.FirstJobStarted.WaitAsync(Bound, Ct);

        var stores = StoreOf(factory); // resolved now: the service provider is disposed once the host stops
        var host = factory.Services.GetRequiredService<IHost>();
        var stop = host.StopAsync(Ct);
        await WaitUntilAsync(() => stores.Queue.TryEnqueue(Guid.NewGuid()) == EnqueueResult.Closed);

        Assert.False(stop.IsCompleted); // still draining: the held job has not been released
        gate.Release();
        await stop.WaitAsync(Bound, Ct);

        Assert.All(ids, id => Assert.Equal(ReportJobStatus.Succeeded, stores.Get(id)!.Status));
    }

    [Fact]
    public async Task HostStop_DeadlineExpires_CancelsRunningJobAndMarksTheRestCancelled()
    {
        var gate = new GateGenerator { BlockUntilCancelled = true };
        await using var factory = Factory(gate);
        using var client = factory.CreateClient();
        var token = (await factory.LoginAsync(client, Ct)).AccessToken;
        var ids = new[] { await PostReportAsync(client, token), await PostReportAsync(client, token) };
        await gate.FirstJobStarted.WaitAsync(Bound, Ct);

        var stores = StoreOf(factory); // resolved now: the service provider is disposed once the host stops
        var host = factory.Services.GetRequiredService<IHost>();
        using var deadline = new CancellationTokenSource(); // stands in for the shutdown timeout
        var stop = host.StopAsync(deadline.Token);
        await WaitUntilAsync(() => stores.Queue.TryEnqueue(Guid.NewGuid()) == EnqueueResult.Closed);
        Assert.False(stop.IsCompleted);

        await deadline.CancelAsync();
        try { await stop.WaitAsync(Bound, Ct); }
        catch (OperationCanceledException) { /* other host services may report the same cancelled token */ }

        Assert.All(ids, id => Assert.Equal(ReportJobStatus.Cancelled, stores.Get(id)!.Status));
    }

    // ---- helpers ----

    private static ReportStores StoreOf(QuotesApiFactory factory) => new(
        (InMemoryReportJobStore)factory.Services.GetRequiredService<IReportJobStore>(),
        factory.Services.GetRequiredService<IReportJobQueue>());

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string token)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, Ct);
    }

    private static async Task<Guid> PostReportAsync(HttpClient client, string token)
    {
        using var response = await SendAsync(client, HttpMethod.Post, PostRoute, token);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ReportEndpointExtensions.ReportJobAccepted>(Ct))!.JobId;
    }

    private static async Task<ReportEndpointExtensions.ReportJobResponse> GetJobAsync(HttpClient client, string token, Guid jobId)
    {
        using var response = await SendAsync(client, HttpMethod.Get, $"/api/reports/{jobId}", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ReportEndpointExtensions.ReportJobResponse>(Ct))!;
    }

    // Polls the real GET endpoint. Bounded: it fails the test after 15 s instead of hanging.
    private static async Task<ReportEndpointExtensions.ReportJobResponse> WaitForFinishAsync(HttpClient client, string token, Guid jobId)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(Bound);
        while (true)
        {
            var job = await GetJobAsync(client, token, jobId);
            if (job.Status is "Succeeded" or "Failed" or "Cancelled")
                return job;
            await Task.Delay(TimeSpan.FromMilliseconds(20), cts.Token);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(Bound);
        while (!condition())
            await Task.Delay(TimeSpan.FromMilliseconds(10), cts.Token);
    }

    private static async Task SeedAsync(QuotesApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        foreach (var (author, text, deleted) in new[]
        {
            ("Ada", "abc", false), ("Ada", "abcde", false), ("Ada", "deleted", true),
            ("Bob", "xy", false), ("Cy", "hello", false), ("Cy", "o", false)
        })
        {
            var quote = Quote.Create(author, text, "internal:1").Value;
            if (deleted) quote.Delete();
            db.Quotes.Add(quote);
        }
        await db.SaveChangesAsync(Ct);
    }

    // Lets a test reach the store (for Count and Get) and the queue of the running host.
    private sealed record ReportStores(InMemoryReportJobStore Store, IReportJobQueue Queue)
    {
        public int Count => Store.Count;
        public ReportJob? Get(Guid id) => Store.Get(id);
    }

    // Replaces the real generator, so a test decides when a job finishes, fails or hangs.
    private sealed class GateGenerator : IQuoteReportGenerator
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _failuresLeft;
        private string? _failureMessage;

        public bool HoldJobs { get; init; }
        public bool BlockUntilCancelled { get; init; }
        public Task FirstJobStarted => _started.Task;

        // Fails the first job only.
        public string? FailureMessage
        {
            init { _failureMessage = value; _failuresLeft = value is null ? 0 : 1; }
        }

        public void Release() => _release.TrySetResult();

        public async Task<QuoteReport> GenerateAsync(CancellationToken cancellationToken)
        {
            _started.TrySetResult();
            if (_failureMessage is not null && Interlocked.Decrement(ref _failuresLeft) >= 0)
                throw new InvalidOperationException(_failureMessage);
            if (BlockUntilCancelled)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            if (HoldJobs)
                await _release.Task.WaitAsync(cancellationToken);
            return new QuoteReport(DateTimeOffset.UnixEpoch, 0, 0, []);
        }
    }
}
