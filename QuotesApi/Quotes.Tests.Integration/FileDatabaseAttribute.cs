namespace Quotes.Tests.Integration;

// Opts one test into QuotesApiFactory's file-backed SQLite database. Use it only when
// the test depends on file-level behaviour that a shared-cache in-memory database does
// not have: SQLite's database write lock between connections (SQLITE_BUSY), which
// production uses, or deleting the database file. The reason is required so every
// opt-in documents itself.
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
internal sealed class FileDatabaseAttribute(string reason) : Attribute
{
    public string Reason { get; } = reason;
}
