using System.Data.Common;
using Dapper;
using MediatR;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Authorization;
using QuotesApi.Data;

namespace QuotesApi.Features.Quotes;

// Day 12 piece 2: the same read model as GetQuoteSummariesQuery, written as hand-tuned SQL for
// Dapper. EF Core stays the default (the HTTP endpoint still sends GetQuoteSummariesQuery); this
// query exists so the two can be compared on the same database. SQL Server only: the SQL uses
// OFFSET/FETCH and the _SC collation, which SQLite does not have.
public sealed record GetQuoteSummariesDapperQuery(int Page, int Size)
    : IRequest<IReadOnlyList<QuoteSummaryDto>>;

public sealed class GetQuoteSummariesDapperQueryHandler(QuoteDbContext db)
    : IRequestHandler<GetQuoteSummariesDapperQuery, IReadOnlyList<QuoteSummaryDto>>
{
    // The page of quotes is cut first (cheap: clustered key order), then the derived columns are
    // computed for those rows only. Text is read under the _SC collation so LEN and SUBSTRING count
    // Unicode code points, as in the EF version. Appending "." keeps trailing spaces in LEN.
    // Every value is a parameter; the only text in the statement is this constant.
    public const string Sql = """
        SELECT
            p.Id                                                  AS Id,
            p.Author                                              AS Author,
            SUBSTRING(p.Text, 1, @PreviewLength)                  AS Preview,
            CAST(CASE WHEN LEN(p.Text + N'.') - 1 > @PreviewLength THEN 1 ELSE 0 END AS bit) AS IsPreviewTruncated,
            CAST(LEN(p.Text + N'.') - 1 AS int)                   AS CharacterCount,
            (SELECT COUNT(*) FROM Collections c
              WHERE EXISTS (SELECT 1 FROM CollectionItems i
                             WHERE i.CollectionId = c.Id AND i.QuoteId = p.Id)) AS CollectionCount,
            CASE WHEN p.OwnerId IS NULL THEN N'unknown'
                 WHEN p.OwnerId LIKE @InternalPattern THEN N'internal'
                 WHEN p.OwnerId LIKE @EntraPattern THEN N'entra'
                 ELSE N'unknown' END                              AS OwnerType
        FROM (
            SELECT q.Id, q.Author, q.OwnerId, q.Text COLLATE Latin1_General_100_CI_AS_SC AS Text
            FROM Quotes AS q
            WHERE q.IsDeleted = 0
            ORDER BY q.Id
            OFFSET @Offset ROWS FETCH NEXT @Size ROWS ONLY
        ) AS p
        ORDER BY p.Id
        """;

    public async Task<IReadOnlyList<QuoteSummaryDto>> Handle(GetQuoteSummariesDapperQuery query, CancellationToken ct)
    {
        if (!PaginationRules.IsValid(query.Page, query.Size))
            throw new ArgumentOutOfRangeException(nameof(query),
                $"Page must be at least 1 and size between 1 and {PaginationRules.MaxSize}.");
        if (!db.Database.IsSqlServer())
            throw new NotSupportedException("The Dapper summaries query is written for SQL Server only.");

        // The DbContext owns the connection (same connection string, pool and lifetime as EF).
        // If it is closed, Dapper opens it for this one command and closes it afterwards.
        DbConnection connection = db.Database.GetDbConnection();
        var parameters = new
        {
            PreviewLength = GetQuoteSummariesQueryHandler.PreviewLength,
            Offset = (query.Page - 1) * query.Size,
            query.Size,
            InternalPattern = OwnerResolver.InternalPrefix + "%",
            EntraPattern = OwnerResolver.EntraPrefix + "%"
        };

        var rows = await connection.QueryAsync<QuoteSummaryDto>(
            new CommandDefinition(Sql, parameters, cancellationToken: ct));
        return rows.AsList();
    }
}
