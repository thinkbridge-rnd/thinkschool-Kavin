using FluentAssertions;
using QuotesApi.Models;
using Xunit;

namespace QuotesApi.Tests.Domain;

public sealed class QuoteTests
{
    private const string Owner = "internal:1";

    // ---- Ownership ----

    [Fact]
    public void Create_RecordsTheOwner()
    {
        var quote = Quote.Create("Ada", "Small steps count.", "entra:tenant:object").Value;

        quote.OwnerId.Should().Be("entra:tenant:object");
        quote.IsOwnedBy("entra:tenant:object").Should().BeTrue();
    }

    [Theory]
    [InlineData("internal:2")]
    [InlineData("INTERNAL:1")]   // owner keys are compared exactly
    [InlineData("internal:1 ")]
    [InlineData("")]
    public void IsOwnedBy_AnotherKey_IsFalse(string otherOwner)
    {
        var quote = Quote.Create("Ada", "Small steps count.", Owner).Value;

        quote.IsOwnedBy(otherOwner).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithoutOwner_Throws(string? ownerId)
    {
        var act = () => Quote.Create("Ada", "Small steps count.", ownerId!);

        act.Should().Throw<ArgumentException>().WithParameterName("ownerId");
    }

    [Fact]
    public void Create_WithOwnerLongerThanTheLimit_Throws()
    {
        var act = () => Quote.Create("Ada", "Small steps count.", new string('o', Quote.MaxOwnerIdLength + 1));

        act.Should().Throw<ArgumentException>().WithParameterName("ownerId");
    }

    // ---- Validation ----

    [Fact]
    public void Create_ValidInput_ReturnsActiveQuote()
    {
        var result = Quote.Create("Ada Lovelace", "That brain of mine is something more than merely mortal.", Owner);

        result.IsSuccess.Should().BeTrue();
        result.Errors.Should().BeEmpty();
        result.Value.Author.Should().Be("Ada Lovelace");
        result.Value.Text.Should().Be("That brain of mine is something more than merely mortal.");
        result.Value.Id.Should().Be(0, "the database assigns the id when the quote is saved");
        result.Value.IsDeleted.Should().BeFalse();
    }

    [Fact]
    public void Create_TrimsAuthorAndText()
    {
        var result = Quote.Create("  Ada \t", "\n Small steps count.  ", Owner);

        result.IsSuccess.Should().BeTrue();
        result.Value.Author.Should().Be("Ada");
        result.Value.Text.Should().Be("Small steps count.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\n")]
    public void Create_MissingAuthor_ReturnsAuthorRequiredError(string? author)
    {
        var result = Quote.Create(author, "Valid text.", Owner);

        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Equal(new DomainError("author", "Author is required."));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\n")]
    public void Create_MissingText_ReturnsTextRequiredError(string? text)
    {
        var result = Quote.Create("Ada", text, Owner);

        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Equal(new DomainError("text", "Text is required."));
    }

    [Fact]
    public void Create_OneCharacterAuthorAndText_Succeeds()
    {
        var result = Quote.Create("A", "B", Owner);

        result.IsSuccess.Should().BeTrue();
        result.Value.Author.Should().Be("A");
        result.Value.Text.Should().Be("B");
    }

    [Fact]
    public void Create_MaximumLengthAuthorAndText_Succeeds()
    {
        var author = new string('a', Quote.MaxAuthorLength);
        var text = new string('t', Quote.MaxTextLength);

        var result = Quote.Create(author, text, Owner);

        result.IsSuccess.Should().BeTrue();
        result.Value.Author.Should().HaveLength(200);
        result.Value.Text.Should().HaveLength(1000);
    }

    [Fact]
    public void Create_AuthorWith201Characters_ReturnsAuthorLengthError()
    {
        var result = Quote.Create(new string('a', 201), "Valid text.", Owner);

        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Equal(new DomainError("author", "Author must be 200 characters or fewer."));
    }

    [Fact]
    public void Create_TextWith1001Characters_ReturnsTextLengthError()
    {
        var result = Quote.Create("Ada", new string('t', 1001), Owner);

        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Equal(new DomainError("text", "Text must be 1000 characters or fewer."));
    }

    [Fact]
    public void Create_LengthIsCheckedAfterTrimming()
    {
        var result = Quote.Create("  " + new string('a', 200) + "  ", " " + new string('t', 1000) + " ", Owner);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Create_BothFieldsInvalid_ReturnsBothErrors()
    {
        var result = Quote.Create(" ", new string('t', 1001), Owner);

        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Equal(
            new DomainError("author", "Author is required."),
            new DomainError("text", "Text must be 1000 characters or fewer."));
    }

    [Fact]
    public void Create_Failure_HasNoValue()
    {
        var result = Quote.Create(null, null, Owner);

        var act = () => result.Value;

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Text_HasOnlyAPrivateInitAccessor()
    {
        var setter = typeof(Quote).GetProperty(nameof(Quote.Text))!.SetMethod;

        setter.Should().NotBeNull("EF Core needs a backing field to load the value");
        setter!.IsPrivate.Should().BeTrue();

        // The compiler marks an init accessor with the IsExternalInit modifier.
        // A plain "private set" would not have it.
        setter.ReturnParameter.GetRequiredCustomModifiers()
            .Should().Contain(typeof(System.Runtime.CompilerServices.IsExternalInit));
    }

    [Fact]
    public void Quote_HasNoPublicConstructor()
    {
        typeof(Quote).GetConstructors().Should().BeEmpty("quotes must be created through Quote.Create");
    }

    [Fact]
    public void Delete_MarksQuoteAsDeletedAndKeepsItsValues()
    {
        var quote = Quote.Create("Ada", "Small steps count.", Owner).Value;

        quote.Delete();

        quote.IsDeleted.Should().BeTrue();
        quote.Author.Should().Be("Ada");
        quote.Text.Should().Be("Small steps count.");
    }

    [Fact]
    public void Delete_CalledTwice_StaysDeleted()
    {
        var quote = Quote.Create("Ada", "Small steps count.", Owner).Value;
        quote.Delete();

        var act = () => quote.Delete();

        act.Should().NotThrow();
        quote.IsDeleted.Should().BeTrue();
    }
}
