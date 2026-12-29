using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using QuotesApi.Messaging;
using Xunit;

namespace Quotes.Tests.Unit.Messaging;

public sealed class MessageSettlementTests
{
    private readonly IMessageSettler _settler = Substitute.For<IMessageSettler>();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<SettlementOutcome> HandleAsync(
        Func<CancellationToken, Task<ProcessingOutcome>> process,
        int deliveryCount = 1,
        CancellationToken? shutdown = null,
        TimeSpan? timeout = null) =>
        new MessageSettlement(NullLogger<MessageSettlement>.Instance).HandleAsync(
            process, _settler, "audit", "audit-1", "m1", deliveryCount,
            timeout ?? TimeSpan.FromSeconds(30), shutdown ?? Ct);

    private static Func<CancellationToken, Task<ProcessingOutcome>> Returns(ProcessingOutcome outcome) =>
        _ => Task.FromResult(outcome);

    private static Func<CancellationToken, Task<ProcessingOutcome>> Throws(Exception ex) =>
        _ => Task.FromException<ProcessingOutcome>(ex);

    [Theory]
    [InlineData(ProcessingOutcome.Processed, SettlementOutcome.Completed)]
    [InlineData(ProcessingOutcome.Duplicate, SettlementOutcome.CompletedDuplicate)]
    public async Task HandleAsync_Success_Completes(ProcessingOutcome processing, SettlementOutcome expected)
    {
        (await HandleAsync(Returns(processing))).Should().Be(expected);

        await _settler.Received(1).CompleteAsync(Arg.Any<CancellationToken>());
        _settler.ReceivedCalls().Should().ContainSingle();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task HandleAsync_InvalidBelowTheLimit_Abandons(int deliveryCount)
    {
        var outcome = await HandleAsync(Throws(new InvalidEventException("bad")), deliveryCount);

        outcome.Should().Be(SettlementOutcome.Abandoned);
        await _settler.Received(1).AbandonAsync(Arg.Any<CancellationToken>());
        _settler.ReceivedCalls().Should().ContainSingle();
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task HandleAsync_InvalidAtTheLimit_DeadLettersWithReason(int deliveryCount)
    {
        var outcome = await HandleAsync(Throws(new InvalidEventException("bad")), deliveryCount);

        outcome.Should().Be(SettlementOutcome.DeadLettered);
        await _settler.Received(1).DeadLetterAsync("InvalidEvent", "bad", Arg.Any<CancellationToken>());
        _settler.ReceivedCalls().Should().ContainSingle();
    }

    // Even on the last attempt: only invalid events are dead-lettered by the application.
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task HandleAsync_TransientFailure_Abandons(int deliveryCount)
    {
        var outcome = await HandleAsync(Throws(new TimeoutException("db")), deliveryCount);

        outcome.Should().Be(SettlementOutcome.Abandoned);
        await _settler.Received(1).AbandonAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_ProcessingTimesOut_Abandons()
    {
        var outcome = await HandleAsync(
            async ct => { await Task.Delay(Timeout.Infinite, ct); return ProcessingOutcome.Processed; },
            timeout: TimeSpan.FromMilliseconds(50));

        outcome.Should().Be(SettlementOutcome.Abandoned);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HandleAsync_ShuttingDown_DoesNotSettle(bool processingFails)
    {
        using var shutdown = new CancellationTokenSource();

        var outcome = await HandleAsync(async _ =>
        {
            await shutdown.CancelAsync();
            return processingFails ? throw new OperationCanceledException() : ProcessingOutcome.Processed;
        }, shutdown: shutdown.Token);

        outcome.Should().Be(SettlementOutcome.LeftForRedelivery);
        _settler.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task HandleAsync_CompleteFails_DoesNotThrowOrTryAnotherSettlement()
    {
        _settler.CompleteAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("lock lost"));

        var outcome = await HandleAsync(Returns(ProcessingOutcome.Processed));

        outcome.Should().Be(SettlementOutcome.SettlementFailed);
        _settler.ReceivedCalls().Should().ContainSingle();
    }
}
