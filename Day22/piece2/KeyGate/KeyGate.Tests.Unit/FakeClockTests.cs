using FluentAssertions;
using Xunit;

namespace KeyGate.Tests.Unit;

public class FakeClockTests
{
    [Fact]
    public void Advance_AfterConstruction_MovesUtcNowForwardByTheGivenSpan()
    {
        var start = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeClock(start);

        clock.Advance(TimeSpan.FromMinutes(90));

        clock.UtcNow.Should().Be(start.AddMinutes(90));
    }
}
