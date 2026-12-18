using System.Text.RegularExpressions;

namespace QueryProjectionExercise;

// Collects the messages written by EF Core's LogTo: the SQL that was actually sent to SQL Server.
public sealed class SqlCapture
{
    private readonly List<string> _messages = [];

    public IReadOnlyList<string> Messages => _messages;

    public void Add(string message) => _messages.Add(message);

    // The single executed command of a query that is expected to run exactly one command.
    public string Single() => _messages.Single();
}

public static partial class SqlInspector
{
    // Column names in the first SELECT list, e.g. "[q].[Id], [q].[Author]" -> ["Id", "Author"].
    // Works for the simple single-table SELECTs of this exercise (no commas inside the list).
    public static IReadOnlyList<string> SelectedColumns(string sql)
    {
        var match = SelectList().Match(sql);
        if (!match.Success)
            throw new ArgumentException("No SELECT ... FROM found in the SQL text.", nameof(sql));

        return match.Groups["list"].Value
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item[(item.LastIndexOf('.') + 1)..].Trim('[', ']'))
            .ToList();
    }

    public static bool HasWhere(string sql) => WhereClause().IsMatch(sql);

    // Drops the "Executed DbCommand (..ms) [Parameters=..." header so only the SQL remains.
    public static string StripLogHeader(string message)
    {
        var index = message.IndexOf("SELECT", StringComparison.Ordinal);
        return index < 0 ? message : message[index..];
    }

    [GeneratedRegex(@"SELECT\s+(?<list>.+?)\s+FROM", RegexOptions.Singleline)]
    private static partial Regex SelectList();

    [GeneratedRegex(@"^\s*WHERE\b", RegexOptions.Multiline)]
    private static partial Regex WhereClause();
}
