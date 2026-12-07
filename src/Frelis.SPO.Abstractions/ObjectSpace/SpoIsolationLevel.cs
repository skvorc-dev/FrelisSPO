namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The isolation level a transaction block may ask for (D-86, D-61).</summary>
/// <remarks>
/// A block that asks for none runs at the database's default: read committed on PostgreSQL and SQL Server, SQLite's single writer
/// (which is serializable). A provider gives the level asked for or a stronger one, never a weaker one; a provider that cannot set
/// a level refuses the block before a transaction opens. Experimental (D-64).
/// </remarks>
public enum SpoIsolationLevel
{
    /// <summary>A statement sees only rows committed before it started; two statements of one block may see different data.</summary>
    ReadCommitted,

    /// <summary>
    /// The block reads from one snapshot of the database: a row it has read does not change under it. PostgreSQL: repeatable read;
    /// SQL Server: snapshot isolation, so readers do not block writers. A write that meets a newer row fails with a serialization error.
    /// </summary>
    RepeatableRead,

    /// <summary>The block's result is the one some serial order of the transactions would give; the database may fail it with a serialization error.</summary>
    Serializable,
}
