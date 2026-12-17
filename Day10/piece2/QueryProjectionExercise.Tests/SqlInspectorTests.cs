using FluentAssertions;
using QueryProjectionExercise;
using Xunit;

namespace QueryProjectionExercise.Tests;

// Pure unit tests: no database needed.
public sealed class SqlInspectorTests
{
    [Fact]
    public void SelectedColumns_QualifiedColumnList_ReturnsBareNames()
    {
        const string sql = "SELECT [q].[Id], [q].[Author], [q].[Text]\r\nFROM [Quotes] AS [q]\r\nWHERE [q].[IsDeleted] = CAST(0 AS bit)";

        SqlInspector.SelectedColumns(sql).Should().Equal("Id", "Author", "Text");
    }

    [Fact]
    public void HasWhere_SelectWithoutWhere_ReturnsFalse() =>
        SqlInspector.HasWhere("SELECT [q].[Id]\r\nFROM [Quotes] AS [q]\r\nORDER BY [q].[Id]").Should().BeFalse();

    [Fact]
    public void SelectedColumns_NoSelect_Throws()
    {
        var act = () => SqlInspector.SelectedColumns("DELETE FROM [Quotes]");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ConnectionStringFor_NameWithoutExercisePrefix_IsRejected()
    {
        var act = () => ExerciseDatabase.ConnectionStringFor("QuotesDb");

        act.Should().Throw<ArgumentException>().WithMessage("*ThinkschoolDay10Piece2*");
    }
}
