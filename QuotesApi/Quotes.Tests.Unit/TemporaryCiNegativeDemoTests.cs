using Xunit;

namespace Quotes.Tests.Unit;

// TEMPORARY assessment evidence (Day 4 Piece 1). Fails on purpose to show that a
// failed required CI check blocks the merge. Must never be merged.
public class TemporaryCiNegativeDemoTests
{
    [Fact]
    public void CiNegativeDemo_IntentionalFailure_MustBlockMerge()
    {
        Assert.Fail("INTENTIONAL FAILURE: temporary Day 4 Piece 1 CI merge-protection demonstration.");
    }
}
