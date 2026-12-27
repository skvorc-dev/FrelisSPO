namespace Frelis.SPO.Tooling;

/// <summary>How an existing database generates a column used as a key.</summary>
public enum SpoCatalogKeyGeneration
{
    /// <summary>The catalog did not report key generation.</summary>
    None,

    /// <summary>The key aliases a SQLite rowid.</summary>
    RowId,

    /// <summary>The SQLite key uses AUTOINCREMENT.</summary>
    AutoIncrement,

    /// <summary>The column is declared as an identity.</summary>
    Identity,

    /// <summary>The column receives a value from a sequence default.</summary>
    Sequence,
}
