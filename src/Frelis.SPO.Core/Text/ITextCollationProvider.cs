namespace Frelis.SPO.Core.Text;

/// <summary>A provider that keeps FrankenSPO collations (D-154): SQLite registers them on its connections, PostgreSQL and SQL Server map
/// them to native collations in their schema (card P1.F18.20).</summary>
internal interface ITextCollationProvider
{
    /// <summary>Whether the process runs with invariant globalization; a test may say so for one provider.</summary>
    bool InvariantGlobalization { get; }

    /// <summary>Registers <paramref name="collation"/> on every connection the provider opens from now on.</summary>
    void Use(TextCollation collation);

    /// <summary>Whether the provider has a collation for <paramref name="collation"/>; a provider that maps to native collations may not have
    /// one for every culture (SPO1237).</summary>
    bool Supports(TextCollation collation) => true;

    /// <summary>Whether every connection has the general Unicode order (<c>unicode</c>, both case rules) without a declaration: SQLite
    /// registers it; PostgreSQL and SQL Server have only the collations the model declares.</summary>
    bool HasDefaultCollations => false;
}
