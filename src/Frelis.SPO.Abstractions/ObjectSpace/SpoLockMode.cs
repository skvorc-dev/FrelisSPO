namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>How <c>GetForUpdate</c> locks the row it reads, until the transaction ends (D-86).</summary>
/// <remarks>
/// PostgreSQL and SQL Server lock the row. SQLite has no row locks: a transaction block there holds the database write lock from its
/// start, which is stronger than either mode, so both are satisfied. Experimental (D-64).
/// </remarks>
public enum SpoLockMode
{
    /// <summary>No lock: a plain read of the row as the transaction sees it.</summary>
    None,

    /// <summary>Others may read the row and lock it in this mode too; nobody else may change or delete it.</summary>
    Shared,

    /// <summary>
    /// Nobody else may change, delete or lock the row; they wait. A row that only refers to the locked row can still be inserted,
    /// because the <c>Id</c> of a row never changes (D-110).
    /// </summary>
    Exclusive,
}
