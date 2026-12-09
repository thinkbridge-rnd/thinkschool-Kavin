using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuotesApi.Migrations
{
    /// <inheritdoc />
    public partial class AddQuoteOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Nullable and without a default: existing quotes keep every value they
            // have and get OwnerId NULL, meaning "no known owner". Their real owners
            // were never recorded, so no backfill is possible; nobody can delete them
            // through the API (QuoteOwnerResolver keys never match NULL).
            migrationBuilder.AddColumn<string>(
                name: "OwnerId",
                table: "Quotes",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OwnerId",
                table: "Quotes");
        }
    }
}
