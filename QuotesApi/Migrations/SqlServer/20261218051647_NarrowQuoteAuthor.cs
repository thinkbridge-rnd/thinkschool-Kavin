using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuotesApi.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class NarrowQuoteAuthor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Never truncate silently: stop with a clear message if any row (soft-deleted ones
            // included) is longer than the 200-character domain rule. LEN() ignores trailing
            // spaces, so a sentinel character is appended to measure the real length.
            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM [Quotes] WHERE LEN([Author] + N'x') - 1 > 200)
    THROW 50010, 'NarrowQuoteAuthor: Quotes.Author has values longer than 200 characters. Fix or shorten those rows, then rerun the migration.', 1;");

            migrationBuilder.AlterColumn<string>(
                name: "Author",
                table: "Quotes",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Author",
                table: "Quotes",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(200)",
                oldMaxLength: 200);
        }
    }
}
