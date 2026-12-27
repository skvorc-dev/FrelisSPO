namespace Frelis.SPO.Tooling;

/// <summary>One unsupported or incomplete mapping reported during scaffolding.</summary>
public sealed class SpoScaffoldIssue
{
    internal SpoScaffoldIssue(string schema, string table, string? column, string reason)
    {
        Schema = schema;
        Table = table;
        Column = column;
        Reason = reason;
    }

    /// <summary>The physical database schema.</summary>
    public string Schema { get; }

    /// <summary>The physical table or view name.</summary>
    public string Table { get; }

    /// <summary>The affected column, when the issue applies to one.</summary>
    public string? Column { get; }

    /// <summary>The reason the catalog item could not be mapped.</summary>
    public string Reason { get; }
}
