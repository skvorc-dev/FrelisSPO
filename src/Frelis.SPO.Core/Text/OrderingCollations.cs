namespace Frelis.SPO.Core.Text;

/// <summary>The collations a query of one model may order by (D-154, card P1.F18.12): the ones its provider registers on every connection.</summary>
/// <remarks>
/// A provider registers the collations its models declare, so a query that names another culture would fail in the database with an
/// unknown collation, or on a connection opened earlier. It is refused at translation instead, with a typed error.
/// </remarks>
internal sealed class OrderingCollations
{
    private readonly HashSet<string>? declared;

    private OrderingCollations(HashSet<string>? declared) => this.declared = declared;

    /// <summary>For a provider without FrankenSPO collations: no query may order by one.</summary>
    public static OrderingCollations None { get; } = new(null);

    /// <summary>Whether the provider has FrankenSPO collations at all.</summary>
    public bool Supported => declared is not null;

    /// <summary>For a provider with FrankenSPO collations: the SQL names of <paramref name="collations"/>.</summary>
    public static OrderingCollations Of(IEnumerable<TextCollation> collations) =>
        new(new HashSet<string>(collations.Select(static c => c.SqlName), StringComparer.Ordinal));

    /// <summary>Whether the collation with the SQL name <paramref name="sqlName"/> is registered on the provider's connections.</summary>
    public bool IsDeclared(string sqlName) => declared?.Contains(sqlName) == true;
}
