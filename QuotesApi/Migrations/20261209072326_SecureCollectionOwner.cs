using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuotesApi.Migrations
{
    /// <inheritdoc />
    public partial class SecureCollectionOwner : Migration
    {
        // Collections.OwnerId changes from a client-supplied INTEGER NOT NULL to a
        // nullable TEXT owner key ("internal:{userId}" or "entra:{tid}:{oid}") that the
        // API derives from validated claims.
        //
        // SQLite cannot change a column's type in place, so the table is rebuilt. This
        // is written by hand instead of AlterColumn because EF Core runs its own rebuild
        // at the END of the migration, after any custom SQL, which would copy the old
        // values first. The steps are the ones EF Core generates for a rebuild:
        //   1. create the new table (same primary key, AUTOINCREMENT, columns, Version)
        //   2. copy every row, with the owner chosen explicitly
        //   3. with foreign key checks off (PRAGMA cannot run inside a transaction),
        //      drop the old table and rename the new one, so CollectionItems rows are
        //      neither cascade-deleted nor re-checked; their foreign key refers to the
        //      table by name and keeps working.
        // Collections has no indexes besides its primary key.

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DATA LOSS (intended, not reversible): the old owner values were supplied by
            // clients in the request body and cannot be trusted, so they are not copied
            // (NULL) instead of being converted to "internal:{n}". Existing collections
            // keep their Id, name, Version and items, stay readable, and can no longer be
            // modified through the API (no owner key ever matches NULL).
            RebuildCollections(migrationBuilder, ownerColumn: "\"OwnerId\" TEXT NULL", ownerValue: "NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Rollback restores the INTEGER NOT NULL column, but not the old values: Up
            // discarded them. Owner keys cannot be converted back to integers either, so
            // every collection gets OwnerId 0 (no real user has Id 0).
            RebuildCollections(migrationBuilder, ownerColumn: "\"OwnerId\" INTEGER NOT NULL", ownerValue: "0");
        }

        private static void RebuildCollections(MigrationBuilder migrationBuilder, string ownerColumn, string ownerValue)
        {
            migrationBuilder.Sql($"""
                CREATE TABLE "ef_temp_Collections" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_Collections" PRIMARY KEY AUTOINCREMENT,
                    "Name" TEXT NOT NULL,
                    {ownerColumn},
                    "Version" TEXT NOT NULL
                );

                INSERT INTO "ef_temp_Collections" ("Id", "Name", "OwnerId", "Version")
                SELECT "Id", "Name", {ownerValue}, "Version"
                FROM "Collections";
                """);

            migrationBuilder.Sql("PRAGMA foreign_keys = 0;", suppressTransaction: true);

            migrationBuilder.Sql("""
                DROP TABLE "Collections";

                ALTER TABLE "ef_temp_Collections" RENAME TO "Collections";
                """);

            migrationBuilder.Sql("PRAGMA foreign_keys = 1;", suppressTransaction: true);
        }
    }
}
