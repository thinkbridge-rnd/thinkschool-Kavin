using FluentAssertions;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Unit.Models;

// Quote.Create factory and the Quote domain invariants.
// Moved from Tests.Domain/QuoteTests.cs on Day 3 (unit testing): every original
// assertion is kept; tests were renamed to Method_StateUnderTest_ExpectedBehavior,
// given Arrange/Act/Assert sections, and new cases are marked "(new)".
public sealed class QuoteTests
{
    private const string Owner = "internal:1";

    // ---- Ownership ----

    [Fact]
    public void Create_ValidOwner_RecordsTheOwner()
    {
        // Arrange
        const string ownerId = "entra:tenant:object";

        // Act
        var quote = Quote.Create("Ada", "Small steps count.", ownerId).Value;

        // Assert
        quote.OwnerId.Should().Be("entra:tenant:object");
        quote.IsOwnedBy("entra:tenant:object").Should().BeTrue();
    }

    [Theory]
    [InlineData("internal:2")]
    [InlineData("INTERNAL:1")]   // owner keys are compared exactly
    [InlineData("internal:1 ")]
    [InlineData("")]
    public void IsOwnedBy_AnotherKey_ReturnsFalse(string otherOwner)
    {
        // Arrange
        var quote = Quote.Create("Ada", "Small steps count.", Owner).Value;

        // Act
        var owned = quote.IsOwnedBy(otherOwner);

        // Assert
        owned.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_MissingOwner_ThrowsArgumentException(string? ownerId)
    {
        // Arrange
        const string author = "Ada";

        // Act
        var act = () => Quote.Create(author, "Small steps count.", ownerId!);

        // Assert
        act.Should().Throw<ArgumentException>().WithParameterName("ownerId");
    }

    [Fact]
    public void Create_OwnerLongerThanLimit_ThrowsArgumentException()
    {
        // Arrange
        var ownerId = new string('o', Quote.MaxOwnerIdLength + 1);

        // Act
        var act = () => Quote.Create("Ada", "Small steps count.", ownerId);

        // Assert
        act.Should().Throw<ArgumentException>().WithParameterName("ownerId");
    }

    [Fact]
    public void Create_OwnerAtMaximumLength_Succeeds() // (new) boundary
    {
        // Arrange
        var ownerId = new string('o', Quote.MaxOwnerIdLength);

        // Act
        var result = Quote.Create("Ada", "Small steps count.", ownerId);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.OwnerId.Should().HaveLength(100);
    }

    [Fact]
    public void Create_InvalidOwnerAndInvalidFields_ThrowsBeforeValidatingFields() // (new)
    {
        // Arrange: the owner is a programming error, the fields are user input
        const string blankOwner = " ";

        // Act
        var act = () => Quote.Create(null, null, blankOwner);

        // Assert
        act.Should().Throw<ArgumentException>().WithParameterName("ownerId");
    }

    // ---- Validation ----

    [Fact]
    public void Create_ValidInput_ReturnsActiveQuote()
    {
        // Arrange
        const string author = "Ada Lovelace";
        const string text = "That brain of mine is something more than merely mortal.";

        // Act
        var result = Quote.Create(author, text, Owner);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Errors.Should().BeEmpty();
        result.Value.Author.Should().Be("Ada Lovelace");
        result.Value.Text.Should().Be("That brain of mine is something more than merely mortal.");
        result.Value.Id.Should().Be(0, "the database assigns the id when the quote is saved");
        result.Value.IsDeleted.Should().BeFalse();
    }

    [Fact]
    public void Create_PaddedAuthorAndText_TrimsBoth()
    {
        // Arrange
        const string author = "  Ada \t";
        const string text = "\n Small steps count.  ";

        // Act
        var result = Quote.Create(author, text, Owner);

        // Assert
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
        // Arrange
        const string text = "Valid text.";

        // Act
        var result = Quote.Create(author, text, Owner);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Equal(new DomainError("author", "Author is required."));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\n")]
    public void Create_MissingText_ReturnsTextRequiredError(string? text)
    {
        // Arrange
        const string author = "Ada";

        // Act
        var result = Quote.Create(author, text, Owner);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Equal(new DomainError("text", "Text is required."));
    }

    [Fact]
    public void Create_OneCharacterAuthorAndText_Succeeds()
    {
        // Arrange
        const string author = "A";
        const string text = "B";

        // Act
        var result = Quote.Create(author, text, Owner);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Author.Should().Be("A");
        result.Value.Text.Should().Be("B");
    }

    [Fact]
    public void Create_MaximumLengthAuthorAndText_Succeeds()
    {
        // Arrange
        var author = new string('a', Quote.MaxAuthorLength);
        var text = new string('t', Quote.MaxTextLength);

        // Act
        var result = Quote.Create(author, text, Owner);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.Author.Should().HaveLength(200);
        result.Value.Text.Should().HaveLength(1000);
    }

    [Fact]
    public void Create_AuthorWith201Characters_ReturnsAuthorLengthError()
    {
        // Arrange
        var author = new string('a', 201);

        // Act
        var result = Quote.Create(author, "Valid text.", Owner);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Equal(new DomainError("author", "Author must be 200 characters or fewer."));
    }

    [Fact]
    public void Create_TextWith1001Characters_ReturnsTextLengthError()
    {
        // Arrange
        var text = new string('t', 1001);

        // Act
        var result = Quote.Create("Ada", text, Owner);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Equal(new DomainError("text", "Text must be 1000 characters or fewer."));
    }

    [Fact]
    public void Create_MaximumLengthAfterTrimming_Succeeds()
    {
        // Arrange: over the limits only because of the padding
        var author = "  " + new string('a', 200) + "  ";
        var text = " " + new string('t', 1000) + " ";

        // Act
        var result = Quote.Create(author, text, Owner);

        // Assert
        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Create_BothFieldsInvalid_ReturnsBothErrors()
    {
        // Arrange
        const string author = " ";
        var text = new string('t', 1001);

        // Act
        var result = Quote.Create(author, text, Owner);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Equal(
            new DomainError("author", "Author is required."),
            new DomainError("text", "Text must be 1000 characters or fewer."));
    }

    [Fact]
    public void Create_AuthorTooLongAndTextMissing_ReturnsBothErrorsInFieldOrder() // (new)
    {
        // Arrange
        var author = new string('a', 201);

        // Act
        var result = Quote.Create(author, null, Owner);

        // Assert
        result.Errors.Should().Equal(
            new DomainError("author", "Author must be 200 characters or fewer."),
            new DomainError("text", "Text is required."));
    }

    [Fact]
    public void Value_FailedResult_ThrowsInvalidOperationException()
    {
        // Arrange
        var result = Quote.Create(null, null, Owner);

        // Act
        var act = () => result.Value;

        // Assert
        act.Should().Throw<InvalidOperationException>();
    }

    // ---- Invariants ----

    [Fact]
    public void Text_Setter_IsPrivateInitOnly()
    {
        // Arrange
        var property = typeof(Quote).GetProperty(nameof(Quote.Text))!;

        // Act
        var setter = property.SetMethod;

        // Assert
        setter.Should().NotBeNull("EF Core needs a backing field to load the value");
        setter!.IsPrivate.Should().BeTrue();

        // The compiler marks an init accessor with the IsExternalInit modifier.
        // A plain "private set" would not have it.
        setter.ReturnParameter.GetRequiredCustomModifiers()
            .Should().Contain(typeof(System.Runtime.CompilerServices.IsExternalInit));
    }

    [Fact]
    public void Constructors_PublicAccess_AreNotAvailable()
    {
        // Arrange
        var type = typeof(Quote);

        // Act
        var publicConstructors = type.GetConstructors();

        // Assert
        publicConstructors.Should().BeEmpty("quotes must be created through Quote.Create");
    }

    [Fact]
    public void Delete_ActiveQuote_MarksDeletedAndKeepsValues()
    {
        // Arrange
        var quote = Quote.Create("Ada", "Small steps count.", Owner).Value;

        // Act
        quote.Delete();

        // Assert
        quote.IsDeleted.Should().BeTrue();
        quote.Author.Should().Be("Ada");
        quote.Text.Should().Be("Small steps count.");
    }

    [Fact]
    public void Delete_AlreadyDeletedQuote_StaysDeleted()
    {
        // Arrange
        var quote = Quote.Create("Ada", "Small steps count.", Owner).Value;
        quote.Delete();

        // Act
        var act = () => quote.Delete();

        // Assert
        act.Should().NotThrow();
        quote.IsDeleted.Should().BeTrue();
    }
}
