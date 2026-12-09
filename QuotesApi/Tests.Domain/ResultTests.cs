using FluentAssertions;
using QuotesApi.Models;
using Xunit;

namespace QuotesApi.Tests.Domain;

public sealed class ResultTests
{
    private static readonly DomainError SampleError = new("text", "Text is required.");

    [Fact]
    public void Success_HasValueAndNoErrors()
    {
        var value = Quote.Create("Ada", "Text", "internal:1").Value;

        var result = Result<Quote>.Success(value);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeSameAs(value);
        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public void Success_WithNullValue_Throws()
    {
        var act = () => Result<Quote>.Success(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Failure_HasErrorsAndNoValue()
    {
        var result = Result<Quote>.Failure(new[] { SampleError });

        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Equal(SampleError);
        var act = () => result.Value;
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Failure_WithEmptyErrors_Throws()
    {
        var act = () => Result<Quote>.Failure(Array.Empty<DomainError>());

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Failure_WithNullErrors_Throws()
    {
        var nullList = () => Result<Quote>.Failure(null!);
        var nullItem = () => Result<Quote>.Failure(new DomainError[] { null! });

        nullList.Should().Throw<ArgumentNullException>();
        nullItem.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Failure_CopiesErrorsSoTheCallerCannotChangeThem()
    {
        var errors = new List<DomainError> { SampleError };
        var result = Result<Quote>.Failure(errors);

        errors.Add(new DomainError("author", "Author is required."));

        result.Errors.Should().Equal(SampleError);
    }

    [Fact]
    public void Errors_CannotBeChangedByCastingTheReturnedCollection()
    {
        var result = Result<Quote>.Failure(new[] { SampleError });

        // IReadOnlyList is only a view; casting must not give write access.
        result.Errors.Should().NotBeAssignableTo<DomainError[]>();
        var writable = (IList<DomainError>)result.Errors;
        var act = () => writable[0] = new DomainError("author", "Changed.");

        act.Should().Throw<NotSupportedException>();
        result.Errors.Should().Equal(SampleError);
    }
}
