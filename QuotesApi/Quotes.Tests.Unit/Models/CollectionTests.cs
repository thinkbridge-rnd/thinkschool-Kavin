using NSubstitute;
using QuotesApi.Models;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Models;

public sealed class CollectionTests
{
    private static readonly DateTimeOffset SampleTimestamp = DateTimeOffset.UnixEpoch;

    [Fact]
    public void CreateCollection_SetsNameAndOwnerAndStartsEmpty()
    {
        var collection = new Collection("Favorite quotes", "internal:42");

        Assert.Equal("Favorite quotes", collection.Name);
        Assert.Equal("internal:42", collection.OwnerId);
        Assert.Empty(collection.Items);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \t")]
    public void CreateCollection_RejectsBlankName(string name)
    {
        Assert.Throws<CollectionDomainException>(() => new Collection(name, "internal:42"));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(81)]
    public void CreateCollection_RejectsNamesOutsideLengthRange(int length)
    {
        var name = new string('a', length);

        Assert.Throws<CollectionDomainException>(() => new Collection(name, "internal:42"));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(80)]
    public void CreateCollection_AcceptsNameLengthBoundaries(int length)
    {
        var name = new string('a', length);

        Assert.Equal(name, new Collection(name, "internal:42").Name);
    }

    [Fact]
    public void AddItem_StoresQuoteIdAndTimestamp()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var collection = new Collection("Favorite quotes", "internal:42");

        collection.AddItem(7, clock.UtcNow);

        var item = Assert.Single(collection.Items);
        Assert.Equal(7, item.QuoteId);
        Assert.Equal(clock.UtcNow, item.AddedAt);
        Assert.Equal(TimeSpan.Zero, item.AddedAt.Offset);
    }

    [Fact]
    public void AddItem_NormalizesSuppliedTimestampToUtc()
    {
        var collection = new Collection("Favorite quotes", "internal:42");
        var suppliedTime = SampleTimestamp.ToOffset(TimeSpan.FromHours(5.5));

        collection.AddItem(7, suppliedTime);

        var item = Assert.Single(collection.Items);
        Assert.Equal(SampleTimestamp, item.AddedAt);
        Assert.Equal(TimeSpan.Zero, item.AddedAt.Offset);
    }

    [Fact]
    public void AddItem_RejectsDuplicateQuoteId()
    {
        var collection = new Collection("Favorite quotes", "internal:42");
        collection.AddItem(7, SampleTimestamp);
        var original = Assert.Single(collection.Items);

        Assert.Throws<CollectionDomainException>(() => collection.AddItem(7, SampleTimestamp));

        Assert.Same(original, Assert.Single(collection.Items));
    }

    [Fact]
    public void AddItem_AcceptsExactlyFiftyItems()
    {
        var collection = CreateFullCollection();

        Assert.Equal(50, collection.Items.Count);
    }

    [Fact]
    public void AddItem_RejectsFiftyFirstItem()
    {
        var collection = CreateFullCollection();

        Assert.Throws<CollectionDomainException>(() => collection.AddItem(51, SampleTimestamp));

        Assert.Equal(50, collection.Items.Count);
        Assert.DoesNotContain(collection.Items, item => item.QuoteId == 51);
    }

    [Fact]
    public void RemoveItem_RemovesOnlyTheRequestedItem()
    {
        var collection = new Collection("Favorite quotes", "internal:42");
        collection.AddItem(7, SampleTimestamp);
        collection.AddItem(8, SampleTimestamp);

        collection.RemoveItem(7);

        Assert.False(collection.ContainsItem(7));
        Assert.Equal(8, Assert.Single(collection.Items).QuoteId);
    }

    [Fact]
    public void RemoveItem_ThrowsForMissingItem()
    {
        var collection = new Collection("Favorite quotes", "internal:42");
        collection.AddItem(7, SampleTimestamp);

        var ex = Assert.Throws<CollectionDomainException>(() => collection.RemoveItem(8));

        Assert.Equal("This quote is not in the collection.", ex.Message);
        Assert.Equal(7, Assert.Single(collection.Items).QuoteId);
    }

    [Fact]
    public void CollectionItem_ComparesBothValues()
    {
        var timestamp = DateTimeOffset.UnixEpoch;
        var item = new CollectionItem(7, timestamp);
        var equalItem = new CollectionItem(7, timestamp);

        Assert.Equal(item, equalItem);
        Assert.Equal(item.GetHashCode(), equalItem.GetHashCode());
        Assert.NotEqual(item, new CollectionItem(8, timestamp));
        Assert.NotEqual(item, new CollectionItem(7, timestamp.AddSeconds(1)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateCollection_WithoutOwner_Throws(string? ownerId)
    {
        var exception = Assert.Throws<ArgumentException>(() => new Collection("Favorite quotes", ownerId!));
        Assert.Equal("ownerId", exception.ParamName);
    }

    [Fact]
    public void CreateCollection_WithOwnerLongerThanTheLimit_Throws()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => new Collection("Favorite quotes", new string('o', Collection.MaxOwnerIdLength + 1)));
        Assert.Equal("ownerId", exception.ParamName);
    }

    [Theory]
    [InlineData("internal:42", true)]
    [InlineData("internal:4", false)]
    [InlineData("INTERNAL:42", false)]   // owner keys are compared exactly
    [InlineData("internal:42 ", false)]
    [InlineData("entra:internal:42", false)]
    public void IsOwnedBy_MatchesOnlyTheExactOwnerKey(string candidate, bool expected)
    {
        Assert.Equal(expected, new Collection("Favorite quotes", "internal:42").IsOwnedBy(candidate));
    }

    [Fact]
    public void LegacyCollectionWithoutOwner_IsOwnedByNobody()
    {
        // As loaded from a row whose OwnerId the SecureCollectionOwner migration cleared.
        var legacy = (Collection)Activator.CreateInstance(typeof(Collection), nonPublic: true)!;

        Assert.Null(legacy.OwnerId);
        Assert.False(legacy.IsOwnedBy("internal:42"));
        Assert.False(legacy.IsOwnedBy(""));
    }

    private static Collection CreateFullCollection()
    {
        var collection = new Collection("Favorite quotes", "internal:42");
        for (var quoteId = 1; quoteId <= 50; quoteId++)
            collection.AddItem(quoteId, SampleTimestamp);

        return collection;
    }
}
