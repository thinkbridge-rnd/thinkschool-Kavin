using System.Net;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Polly.CircuitBreaker;
using QuotesApi.Extensions;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Http;

// What IHttpClientFactory handler rotation does to the resilience pipeline, measured on the
// real factory (real timers; the smallest allowed HandlerLifetime is 1 s). The primary handler
// is the only fake; every test waits by polling with a hard bound, never by a fixed sleep.
public sealed class HandlerRotationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan PollBound = TimeSpan.FromSeconds(15);

    private static HttpRequestMessage Post() => new(HttpMethod.Post, "https://dependency.test/resource"); // never retried: one call = one attempt

    private sealed class TrackedHandler(Rig rig) : HttpMessageHandler
    {
        public int Calls;
        public bool Disposed;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            if (rig.Hang) await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(rig.Healthy ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class Rig : IDisposable
    {
        private readonly ServiceProvider _provider;
        public volatile bool Healthy = true;
        public volatile bool Hang;
        public List<TrackedHandler> Created { get; } = [];

        public Rig(TimeSpan handlerLifetime)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.Configure<HttpResilienceOptions>(o =>
            {
                o.HandlerLifetime = handlerLifetime;
                o.BreakerMinimumThroughput = 2;
                o.BreakerBreakDuration = TimeSpan.FromSeconds(60); // stays open for the whole test
            });
            services.AddHttpClient("rotating").AddQuotesResilience().ConfigurePrimaryHttpMessageHandler(() =>
            {
                var handler = new TrackedHandler(this);
                lock (Created) Created.Add(handler);
                return handler;
            });
            _provider = services.BuildServiceProvider();
        }

        public IHttpClientFactory Factory => _provider.GetRequiredService<IHttpClientFactory>();
        public HttpClient CreateClient() => Factory.CreateClient("rotating");
        public int HandlerCount { get { lock (Created) return Created.Count; } }
        public void Dispose() => _provider.Dispose();

        // Resolves clients until the factory has built a new handler chain. Bounded.
        public async Task<HttpClient> WaitForRotationAsync(int handlersBefore)
        {
            var deadline = DateTime.UtcNow + PollBound;
            while (DateTime.UtcNow < deadline)
            {
                var client = CreateClient();
                if (HandlerCount > handlersBefore) return client;
                await Task.Delay(100, Ct);
            }
            throw new TimeoutException("The factory did not rotate its handler within the bound.");
        }
    }

    [Fact]
    public async Task Handler_ResolvedWithinItsLifetime_IsReused()
    {
        using var rig = new Rig(TimeSpan.FromMinutes(5));

        for (int i = 0; i < 20; i++)
            (await rig.CreateClient().SendAsync(Post(), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        rig.HandlerCount.Should().Be(1, "one handler chain (and its connections) serves every client in the lifetime");
        rig.Created[0].Calls.Should().Be(20);
    }

    [Fact]
    public async Task Handler_AfterItsLifetimeExpires_IsRotated_ExistingAndNewClientsBothKeepWorking()
    {
        using var rig = new Rig(TimeSpan.FromSeconds(1));
        var existing = rig.CreateClient();
        (await existing.SendAsync(Post(), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var fresh = await rig.WaitForRotationAsync(handlersBefore: 1);

        rig.HandlerCount.Should().BeGreaterThanOrEqualTo(2);
        (await fresh.SendAsync(Post(), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        // A client created before the rotation keeps its own chain (the factory only disposes
        // an expired chain once nothing references it) and still works.
        (await existing.SendAsync(Post(), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        rig.Created[0].Calls.Should().Be(2, "the old client still talks through the old handler");
        rig.Created[0].Disposed.Should().BeFalse("it is still referenced by a live client");
        rig.Created[^1].Calls.Should().BeGreaterThanOrEqualTo(1, "the new client uses the new handler");
    }

    [Fact]
    public async Task CircuitState_SurvivesHandlerRotation_ForOldAndNewClients()
    {
        using var rig = new Rig(TimeSpan.FromSeconds(1));
        var old = rig.CreateClient();
        rig.Healthy = false;
        (await old.SendAsync(Post(), Ct)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await old.SendAsync(Post(), Ct)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable); // 2 of 2: opens
        await ((Func<Task>)(() => old.SendAsync(Post(), Ct))).Should().ThrowAsync<BrokenCircuitException>();

        var fresh = await rig.WaitForRotationAsync(handlersBefore: 1);
        rig.Healthy = true; // even a healthy dependency is not contacted while the circuit is open

        await ((Func<Task>)(() => fresh.SendAsync(Post(), Ct))).Should().ThrowAsync<BrokenCircuitException>(
            "the breaker belongs to the named pipeline, not to one handler chain");
        await ((Func<Task>)(() => old.SendAsync(Post(), Ct))).Should().ThrowAsync<BrokenCircuitException>();
        rig.Created[^1].Calls.Should().Be(0, "the new handler was never contacted");
    }

    [Fact]
    public async Task CallerCancellation_OnARotatedChain_PropagatesAndDoesNotTripTheCircuit()
    {
        using var rig = new Rig(TimeSpan.FromSeconds(1));
        (await rig.CreateClient().SendAsync(Post(), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var fresh = await rig.WaitForRotationAsync(handlersBefore: 1);
        rig.Hang = true;

        // More cancelled calls than the minimum throughput: if cancellation counted as a
        // failure the circuit would open.
        for (int i = 0; i < 4; i++)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var call = fresh.SendAsync(Post(), cts.Token);
            cts.CancelAfter(TimeSpan.FromMilliseconds(50));
            await ((Func<Task>)(() => call)).Should().ThrowAsync<OperationCanceledException>();
        }

        rig.Hang = false;
        (await fresh.SendAsync(Post(), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ExpiredHandler_IsDisposedByTheFactoryOnceNothingReferencesIt()
    {
        using var rig = new Rig(TimeSpan.FromSeconds(1));
        await UseAndForgetClientAsync(rig); // the only reference to handler #1's chain is dropped here
        (await rig.WaitForRotationAsync(handlersBefore: 1)).Should().NotBeNull();

        // The factory disposes an expired chain from a cleanup timer that runs every 10 s and
        // only after the chain has been garbage collected, so this wait is bounded, not fixed.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
        while (!rig.Created[0].Disposed && DateTime.UtcNow < deadline)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(250, Ct);
        }

        rig.Created[0].Disposed.Should().BeTrue("an expired, unreferenced handler must be released, or its connections leak");
    }

    // Not inlined, so no local of the caller keeps the client (and its handler chain) alive.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task UseAndForgetClientAsync(Rig rig)
    {
        var client = rig.CreateClient();
        (await client.SendAsync(Post(), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
