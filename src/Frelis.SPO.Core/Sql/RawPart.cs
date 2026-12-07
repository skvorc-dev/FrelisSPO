using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Sql;

/// <summary>One piece of a raw SQL statement (D-136, card P1.F21.1): text the application wrote, a value, a list of values, or an identifier.</summary>
internal abstract record RawPart;

/// <summary>SQL text written by the application (trusted).</summary>
internal sealed record RawText(string Text) : RawPart;

/// <summary>A value: it is converted for <paramref name="Column"/> by the provider and sent as a parameter.</summary>
internal sealed record RawValue(object? Value, SchemaColumn Column) : RawPart
{
    /// <summary>The caller wrapped the value in <c>SpoSql.Loggable</c>, so diagnostics may show it (card P1.F23.4).</summary>
    public bool Loggable { get; init; }
}

/// <summary>A list: one parameter per item, in one comma-separated run; an empty list renders <c>NULL</c> so <c>IN ({list})</c> is false.</summary>
internal sealed record RawList(IReadOnlyList<object?> Values, SchemaColumn Column) : RawPart
{
    /// <summary>The caller wrapped the list in <c>SpoSql.Loggable</c> (card P1.F23.4).</summary>
    public bool Loggable { get; init; }
}

/// <summary>An identifier that was validated or taken from the model; the dialect quotes it.</summary>
internal sealed record RawIdentifier(string Name, bool IsTable) : RawPart;
