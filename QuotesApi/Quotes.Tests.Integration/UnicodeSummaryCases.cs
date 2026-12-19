using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Features.Quotes;
using Xunit;

namespace Quotes.Tests.Integration;

// One set of cases, run unchanged on SQLite and on SQL Server 2022: both providers must give the
// same CharacterCount, Preview and IsPreviewTruncated (a character is a Unicode code point).
// Rows are inserted with SQL because the domain would trim the trailing spaces.
internal static class UnicodeSummaryCases
{
    private const int Limit = GetQuoteSummariesQueryHandler.PreviewLength;
    private const string Emoji = "\U0001F600";          // 1 code point, 2 UTF-16 units
    private const string Math = "\U0001D4B3";           // supplementary letter, same shape
    private const string TamilWord = "தமிழ்";            // 5 code points, all in the BMP

    public sealed record Case(string Author, string Text, int Count, string Preview, bool Truncated);

    public static readonly IReadOnlyList<Case> All =
    [
        new("ascii-80", new string('x', Limit), Limit, new string('x', Limit), false),
        new("ascii-81", new string('x', Limit + 1), Limit + 1, new string('x', Limit), true),
        // 79 letters + emoji = 80 code points (81 units): the emoji must be kept whole.
        new("emoji-at-boundary", new string('a', Limit - 1) + Emoji + "b", Limit + 1, new string('a', Limit - 1) + Emoji, true),
        new("emoji-exactly-80", new string('a', Limit - 1) + Emoji, Limit, new string('a', Limit - 1) + Emoji, false),
        new("supplementary-85", string.Concat(Enumerable.Repeat(Math, 85)), 85, string.Concat(Enumerable.Repeat(Math, Limit)), true),
        new("tamil-100", string.Concat(Enumerable.Repeat(TamilWord, 20)), 100, string.Concat(Enumerable.Repeat(TamilWord, 16)), true),
        new("tamil-short", TamilWord, 5, TamilWord, false),
        new("trailing-spaces", "abc   ", 6, "abc   ", false),
        new("mixed-emoji-short", "Hi " + Emoji + Emoji, 5, "Hi " + Emoji + Emoji, false),
    ];

    public static async Task InsertAsync(QuoteDbContext db, CancellationToken ct)
    {
        foreach (var c in All)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO Quotes (Author, Text, IsDeleted, OwnerId) VALUES ({c.Author}, {c.Text}, 0, NULL)", ct);
    }

    public static void AssertMatches(IReadOnlyList<QuoteSummaryDto> summaries)
    {
        Assert.Equal(All.Select(c => c.Author), summaries.Select(s => s.Author));
        for (var i = 0; i < All.Count; i++)
        {
            var expected = All[i];
            var actual = summaries[i];
            Assert.True(expected.Count == actual.CharacterCount, $"{expected.Author}: count {actual.CharacterCount}, expected {expected.Count}");
            Assert.True(expected.Preview == actual.Preview, $"{expected.Author}: preview differs");
            Assert.True(expected.Truncated == actual.IsPreviewTruncated, $"{expected.Author}: truncated flag");
            Assert.False(HasLoneSurrogate(actual.Preview), $"{expected.Author}: preview ends in a split surrogate pair");
        }
    }

    private static bool HasLoneSurrogate(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { i++; continue; }
            if (char.IsSurrogate(s[i])) return true;
        }
        return false;
    }
}
