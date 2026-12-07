namespace Frelis.SPO.Abstractions.Providers;

/// <summary>A runtime capability a provider can declare and a model can require (D-39).</summary>
/// <remarks>A name is added only together with the code that first checks it.</remarks>
public enum SpoCapability
{
    /// <summary>Saving a set of changes either applies all of them or none.</summary>
    AtomicSaveChanges,

    /// <summary>The provider can enforce a tenant restriction in every affected query.</summary>
    /// <remarks>Required by tenant mode and company mode: the scope in every statement, composite foreign keys and the set predicate of the active companies; a model in either mode on a provider without it fails at activation (D-33, rule 10; card P1.F10.10).</remarks>
    TenantPolicy,

    /// <summary>The provider can enforce a row restriction in every affected query.</summary>
    /// <remarks>Required by registered query filters (<c>ISpoQueryFilter</c>) and named global filters; a model with one on a provider without it fails at activation (D-33, rule 10; card P1.F10.10).</remarks>
    RowPolicy,

    /// <summary>The provider can enforce a field restriction in every affected query.</summary>
    /// <remarks>Required by a registered field access (<c>ISpoFieldAccess</c>): a column not granted is selected as <c>NULL</c> in its place; a model with one on a provider without it fails at activation (D-33, rule 10; card P1.F10.10).</remarks>
    FieldPolicy,

    /// <summary>The provider's transactions have savepoints, which <c>ExecuteInTransaction</c> needs for a commit inside a block and for a block inside a block (D-86).</summary>
    /// <remarks>Checked when a block starts; a provider without it refuses the block and opens no transaction.</remarks>
    Savepoints,

    /// <summary>The provider can start a transaction at each <see cref="ObjectSpace.SpoIsolationLevel"/>, or at a stronger level (D-86).</summary>
    /// <remarks>Checked when a block that asks for an isolation level starts; a provider without it refuses that block and opens no transaction.</remarks>
    TransactionIsolation,

    /// <summary>
    /// <c>GetForUpdate</c> gets what its lock mode promises: the provider locks the row, or its transactions already hold a stronger
    /// lock (SQLite's database write lock) (D-86).
    /// </summary>
    /// <remarks>Checked at the call; a provider without it refuses <c>GetForUpdate</c> with a lock mode and reads nothing.</remarks>
    RowLocks,

    /// <summary>The database has named schemas: a table can be in a schema other than the default one (D-135).</summary>
    /// <remarks>Required by a class or a model that names a schema, and by a migration that does; without it activation fails.</remarks>
    Schemas,
}
