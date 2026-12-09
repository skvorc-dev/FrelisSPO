namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>When the database fills a column marked with <see cref="SpoDatabaseValueAttribute"/>, and so when it is read back (D-135).</summary>
public enum SpoDatabaseValueOn
{
    /// <summary>At the insert: read back after an insert, not after an update. Also the form for a column that is only read.</summary>
    Insert,

    /// <summary>At the insert and at every update: read back after both.</summary>
    InsertOrUpdate,
}
