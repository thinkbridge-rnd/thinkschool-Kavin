using FluentAssertions;
using QuotesApi.Models;
using Xunit;

namespace QuotesApi.Tests.Domain;

public sealed class CollectionTests
{
    [Fact]
    public void Constructor_EmptyName_ThrowsDomainException()
    {
        var act = () => new Collection("", ownerId: "internal:1");

        act.Should().Throw<CollectionDomainException>()
            .Which.Message.Should().Be("Collection name is required.");
    }

    [Fact]
    public void Constructor_NameLongerThan80Characters_ThrowsDomainException()
    {
        var name = new string('a', 81);

        var act = () => new Collection(name, ownerId: "internal:1");

        act.Should().Throw<CollectionDomainException>()
            .Which.Message.Should().Be("Collection name must be between 3 and 80 characters.");
    }

    [Fact]
    public void AddItem_FiftyFirstItem_ThrowsAndKeepsFiftyItems()
    {
        var collection = new Collection("Favourites", ownerId: "internal:1");
        for (var quoteId = 1; quoteId <= 50; quoteId++) collection.AddItem(quoteId, DateTimeOffset.UnixEpoch);
        var originalItems = collection.Items.ToArray();

        var act = () => collection.AddItem(51, DateTimeOffset.UnixEpoch);

        act.Should().Throw<CollectionDomainException>().Which.Message.Should().Be("A collection can contain at most 50 items.");
        collection.Items.Should().Equal(originalItems);
    }

    [Fact]
    public void AddItem_DuplicateQuoteId_ThrowsAndKeepsOneItem()
    {
        var collection = new Collection("Favourites", ownerId: "internal:1");
        collection.AddItem(7, DateTimeOffset.UnixEpoch);

        var act = () => collection.AddItem(7, DateTimeOffset.UnixEpoch);

        act.Should().Throw<CollectionDomainException>().Which.Message.Should().Be("This quote is already in the collection.");
        collection.Items.Should().Equal(new CollectionItem(7, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void AddThenRemoveItem_LeavesZeroItems()
    {
        var collection = new Collection("Favourites", ownerId: "internal:1");
        collection.AddItem(7, DateTimeOffset.UnixEpoch);

        collection.RemoveItem(7);

        collection.Items.Should().BeEmpty();
    }

    [Fact]
    public void RemoveItem_MissingQuoteId_ThrowsAndKeepsExistingItem()
    {
        var collection = new Collection("Favourites", ownerId: "internal:1");
        collection.AddItem(7, DateTimeOffset.UnixEpoch);

        var act = () => collection.RemoveItem(8);

        act.Should().Throw<CollectionDomainException>().Which.Message.Should().Be("This quote is not in the collection.");
        collection.Items.Should().Equal(new CollectionItem(7, DateTimeOffset.UnixEpoch));
    }
}
