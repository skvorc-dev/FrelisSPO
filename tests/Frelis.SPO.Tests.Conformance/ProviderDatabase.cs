using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>One database (file, schema or catalog) that belongs to a single test, with raw access to inspect or tamper with it.</summary>
/// <remarks>
/// A fixture implements the abstract members first and overrides additional helpers for the suites it registers.
/// Optional helpers raise <see cref="NotSupportedException"/> when called without an override.
/// Raw SQL passed to <see cref="Execute"/> and <see cref="Scalar"/> must be portable: double-quoted identifiers, single-quoted
/// strings, no provider functions. Anything that is not portable goes behind one of the members below.
/// </remarks>
public abstract class ProviderDatabase : IDisposable
{
    /// <summary>The connection string that opens this database through <see cref="CreateProvider"/>.</summary>
    public abstract string ConnectionString { get; }

    /// <summary>Creates a provider for this database.</summary>
    public abstract ISpoProvider CreateProvider();

    /// <summary>
    /// In remote mode, whether the test server runs each request in the async flow of the call that sent it (card P1.F26.24b), so that a hook script
    /// a test keeps in an <see cref="AsyncLocal{T}"/> also steers and records the server's copies of the hooks. Set it before the first ObjectSpace.
    /// </summary>
    /// <remarks>
    /// No effect on a local database. Only for a test whose script records Server hooks and statements alone: a hook without a side (Both) runs on
    /// the client and again on the server, so a shared script lists it twice; and a server hook gets the server's copy of an object, never the test's.
    /// </remarks>
    public bool ServerSharesTheTestFlow { get; set; }

    /// <summary>
    /// In remote mode, how many requests the clients of this database have sent synchronously so far (card P1.F26.35): a test that claims a call is
    /// local (or async-only) asserts that this number does not change. Always 0 on a local database.
    /// </summary>
    public virtual long SyncRoundTrips => 0;

    /// <summary>Opens an ObjectSpace against this database using the provider's connection mode.</summary>
    public virtual ISpoObjectSpace OpenObjectSpace(SpoModel model) =>
        model.OpenObjectSpace(ConnectionString);

    /// <summary>Opens an ObjectSpace with an execution context, using this database's connection mode (CTX-01).</summary>
    public virtual ISpoObjectSpace OpenObjectSpace(SpoModel model, ISpoExecutionContext context) =>
        model.OpenObjectSpace(ConnectionString, context);

    /// <summary>Opens an ObjectSpace with options (per-call timeout, request-aborted token), using this database's connection mode (P1.F5.3).</summary>
    public virtual ISpoObjectSpace OpenObjectSpace(SpoModel model, Frelis.SPO.Abstractions.ObjectSpace.SpoObjectSpaceOptions options) =>
        model.OpenObjectSpace(ConnectionString, options);

    /// <summary>
    /// Creates a factory with one default data layer for <paramref name="definition"/> over this database. A remote database (card P1.F26.12b)
    /// serves the factory's ObjectSpaces from a middle-tier test server; its system ObjectSpaces, which a suite uses as the oracle, stay local.
    /// </summary>
    public virtual ISpoObjectSpaceFactory CreateFactory(SpoModelDefinition definition, Action<SpoDataLayerOptions>? configure = null)
    {
        var provider = CreateProvider();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : ConnectionString, configure));
    }

    /// <summary>Reads the migration status without writing, using this database's connection mode (CTX-01).</summary>
    public virtual Frelis.SPO.Abstractions.Migrations.SpoMigrationStatus GetMigrationStatus(SpoModel model) => model.GetMigrationStatus(ConnectionString);

    /// <summary>Opens a raw provider connection using this database's connection mode.</summary>
    public virtual ISpoConnection OpenConnection(ISpoProvider provider) =>
        provider.Open(ConnectionString);

    /// <summary>Runs a statement outside Frelis SPO.</summary>
    public abstract void Execute(string sql);

    /// <summary>Runs a query outside Frelis SPO and returns the first column of the first row.</summary>
    public abstract object? Scalar(string sql);

    /// <summary>Runs a query outside Frelis SPO and returns every row.</summary>
    public abstract IReadOnlyList<IReadOnlyList<object?>> Rows(string sql);

    /// <summary>
    /// The plan the database chooses for a query, as text that names the indexes it uses. The statement is written by the test
    /// with literals; where a small table would make the database prefer a scan, the provider asks it not to.
    /// </summary>
    public virtual string QueryPlan(string sql) => throw new NotSupportedException();

    /// <summary>The stored form of a GUID key as a SQL literal, for raw statements that address one row.</summary>
    public abstract string GuidLiteral(Guid id);

    /// <summary>Converts a stored GUID key read by <see cref="Rows"/> back to a <see cref="Guid"/>.</summary>
    public abstract Guid ToGuid(object stored);

    /// <summary>Converts a stored boolean read by <see cref="Rows"/>.</summary>
    public abstract bool ToBoolean(object stored);

    /// <summary>Converts a stored point in time read by <see cref="Rows"/> to a UTC <see cref="DateTime"/> (tick precision).</summary>
    public abstract DateTime ToUtc(object stored);

    /// <summary>
    /// Translates hand-written DDL that uses the neutral column types into this database's types. The default returns the statement unchanged.
    /// <list type="bullet">
    /// <item><c>TEXT</c>, <c>INTEGER</c> (64 bit), <c>BLOB</c> (a GUID key), <c>GUIDTEXT</c> (a GUID key with the <c>TextLower</c> format:
    /// text where the database has no native Guid type, the native type elsewhere, D-153), <c>BYTES</c> (binary)</item>
    /// <item><c>INT32</c> (an <c>int</c> or an enum stored as integer), <c>BOOL</c>, <c>DECIMAL</c> (a <c>decimal</c> declared as
    /// <c>[SpoPrecision(18, 4)]</c>, the size the shared entities use)</item>
    /// <item><c>TICKS</c> (a <c>DateTime</c> in the default format), <c>UTCTEXT</c> (a <c>DateTime</c> or <c>DateTimeOffset</c> stored as text where
    /// the database has no native time type)</item>
    /// </list>
    /// </summary>
    public virtual string Ddl(string neutralSql) => neutralSql;

    /// <summary>
    /// Whether a foreign key is checked at the end of a migration, so that raw SQL in it may break the key for a moment. SQL Server has no
    /// deferred constraints: there a key is checked at each statement.
    /// </summary>
    public virtual bool ForeignKeysAreDeferred => true;

    /// <summary>
    /// The type, in this database's own DDL, of a column that holds an enum in a text format. The default is the neutral <c>TEXT</c>; SQL Server
    /// bounds such a column (<c>nvarchar(128)</c>), so a hand-made table has to say so to pass the schema check.
    /// </summary>
    public virtual string EnumTextColumnType => "TEXT";

    /// <summary>
    /// Translates portable SQL that a test hands to the provider itself (raw SQL of a migration, an adoption reader) into this database's
    /// form, the way the test's own statements are. The default returns the statement unchanged.
    /// </summary>
    public virtual string NativeSql(string portableSql) => portableSql;

    /// <summary>
    /// The length a text column of a migration needs to take part in an index, or null where an unbounded text can be indexed. A provider
    /// that cannot index an unbounded text refuses the index rather than guessing a length, so the test declares one.
    /// </summary>
    public virtual int? IndexableTextLength => null;

    /// <summary>Tables and indexes with their definitions, sorted, for tests that compare two schemas (names are provider-neutral).</summary>
    public virtual string SchemaFingerprint() => throw new NotSupportedException();

    /// <summary>The names of all tables Frelis SPO created, sorted.</summary>
    public virtual IReadOnlyList<string> TableNames() => throw new NotSupportedException();

    /// <summary>Creates the model's tables and the migration history with its install stamp, in an empty database (MG-03).</summary>
    public void CreateStamped(SpoModel model) => CreateStampedSchema(model.Schema);

    /// <summary>The provider's own creation of a stamped schema.</summary>
    protected virtual void CreateStampedSchema(Frelis.SPO.Abstractions.Schema.SchemaModel schema) => throw new NotSupportedException();

    /// <summary>
    /// Runs migration operations through the provider's own internal executor in one transaction: all of them, or none (MG-05).
    /// <paramref name="tablePrefix"/> is the application prefix added to table names.
    /// </summary>
    public void ApplyOperations(IReadOnlyList<Frelis.SPO.Abstractions.Migrations.SpoMigrationOperation> operations, string? tablePrefix = null) =>
        ApplyOperationsCore(operations, tablePrefix);

    /// <summary>The provider's executor; a provider that cannot run migration operations yet leaves the default, and registers no migration suites.</summary>
    protected virtual void ApplyOperationsCore(IReadOnlyList<Frelis.SPO.Abstractions.Migrations.SpoMigrationOperation> operations, string? tablePrefix) =>
        throw new NotSupportedException("This provider does not run migration operations yet.");

    /// <summary>Applies the model's pending migrations through the public call, using this database's connection mode (MG-07).</summary>
    public virtual void ApplyMigrations(SpoModel model) => model.ApplyMigrations(ConnectionString);

    /// <summary>Applies the model's migrations asynchronously, the way <see cref="ApplyMigrations"/> does.</summary>
    public virtual Task ApplyMigrationsAsync(SpoModel model) => model.ApplyMigrationsAsync(ConnectionString);

    /// <summary>Adopts the model's database at its baseline through the public call, using this database's connection mode (MG-12).</summary>
    public virtual void Adopt(SpoModel model) => model.Adopt(ConnectionString);

    /// <summary>
    /// Holds the migration upgrade lock from a second connection until disposed, so an upgrade cannot get it (MG-07). A provider that cannot
    /// do this leaves the default and the test is not registered.
    /// </summary>
    public IDisposable HoldMigrationLock() => HoldMigrationLockCore();

    /// <summary>The provider's way of holding the lock.</summary>
    protected virtual IDisposable HoldMigrationLockCore() => throw new NotSupportedException();

    /// <summary>Repairs one stored migration checksum through the public call, using this database's connection mode (MG-07).</summary>
    public virtual void RepairChecksum(SpoModel model, string stream, long version) => model.RepairMigrationChecksum(stream, version, ConnectionString);

    /// <summary>Opens a connection the application owns, for the suite that opens an ObjectSpace on it (CONN-01).</summary>
    public ApplicationConnection OpenApplicationConnection() => OpenApplicationConnectionCore();

    /// <summary>The provider's way of opening an application connection; the default leaves the suite unregistered.</summary>
    protected virtual ApplicationConnection OpenApplicationConnectionCore() => throw new NotSupportedException();

    /// <summary>The columns of a table in declaration order.</summary>
    public virtual IReadOnlyList<string> ColumnNames(string table) => throw new NotSupportedException();

    /// <summary>Gives a foreign key of a table another name and keeps its shape, rows and indexes, as an adopted schema may name it (P1.F10.2).</summary>
    public virtual void RenameForeignKey(string table, string name, string newName) => throw new NotSupportedException();

    /// <summary>Removes every foreign key of a table and keeps its columns, rows and indexes, as a database made by hand may lack them (card P1.F14.20).</summary>
    public virtual void DropForeignKeys(string table) => throw new NotSupportedException();

    /// <summary>Runs a statement with foreign-key enforcement on, as an application connection has it (SQLite turns it on per connection).</summary>
    public virtual void ExecuteWithForeignKeys(string sql) => Execute(sql);

    /// <summary>
    /// Runs a statement while the foreign keys of <paramref name="table"/> do not check it, so it can write a row that refers to nothing.
    /// The keys stay on the table afterwards, without checking the rows that are there (card P1.F10.3b-2).
    /// </summary>
    public virtual void ExecuteWithoutForeignKeys(string table, string sql) => throw new NotSupportedException();

    /// <summary>The columns of each foreign key of a table as the catalog reports them, one comma-separated entry per key.</summary>
    public virtual IReadOnlyList<string> ForeignKeyDescriptions(string table) => throw new NotSupportedException();

    /// <summary>The key columns and the condition text of an index, as the catalog reports them, or null when the table has no index of that name.</summary>
    public virtual IndexShape? IndexDescription(string table, string name) => throw new NotSupportedException();

    /// <summary>
    /// A statement that creates an index the tenant switch does not rebuild: an expression index where the database has no
    /// <c>INCLUDE</c>, else one with an included column (card P1.F10.3b-2).
    /// </summary>
    public virtual string UnrebuiltIndexSql(string name, string table, string column, string otherColumn) => throw new NotSupportedException();

    /// <summary>
    /// Adds a foreign key with <c>ON DELETE CASCADE</c> to an existing table, which Frelis SPO never writes; false where the database
    /// cannot add a foreign key to an existing table (SQLite).
    /// </summary>
    public virtual bool TryAddCascadingForeignKey(string table, string name, string column, string referencedTable, string referencedColumn)
    {
        Execute($"ALTER TABLE \"{table}\" ADD CONSTRAINT \"{name}\" FOREIGN KEY (\"{column}\") REFERENCES \"{referencedTable}\" (\"{referencedColumn}\") ON DELETE CASCADE");
        return true;
    }

    /// <summary>The name of the first primary-key column of a table.</summary>
    public virtual string? PrimaryKeyColumn(string table) => throw new NotSupportedException();

    /// <summary>The stored length of the first row's value: bytes for binary columns, characters for text.</summary>
    public virtual long StoredLength(string table, string column) => throw new NotSupportedException();

    /// <summary>The declared length of a text column in the database, or null when the column is not bounded (always on SQLite, whose text has no length).</summary>
    public virtual int? ColumnLength(string table, string column) => null;

    /// <summary>The stored type of a column as one of the neutral names <c>TEXT</c>, <c>INTEGER</c> or <c>BLOB</c> (binary or native GUID).</summary>
    public virtual string ColumnType(string table, string column) => throw new NotSupportedException();

    /// <summary>Runs an action that must fail with the provider's value error (D-42) and describes that failure.</summary>
    public virtual ValueFailure CaptureValueError(Action action) => throw new NotSupportedException();

    /// <summary>False if the database keeps only the instant of a <c>DateTimeOffset</c> and reads it back with offset zero.</summary>
    /// <summary>Whether the provider sends a one-column key list as one array parameter (card P1.F5c.2); then a keyed load is one statement for any number of owners.</summary>
    public virtual bool KeyListsAreArrays => false;

    public virtual bool StoresOffsets => true;

    /// <summary>
    /// True if the database has no native time type, so formats that are text or ticks are visible in raw SQL (SQLite). False if it
    /// stores every time as a native type that keeps the instant (PostgreSQL <c>timestamptz</c>); format-specific assertions then check the instant.
    /// </summary>
    public virtual bool StoresTimeAsText => true;

    /// <summary>The finest time step the database stores exactly, in ticks; finer ticks are rejected (SPO1022, SPO1018).</summary>
    public virtual long TimestampResolutionTicks => 1;

    /// <summary>The offset a <c>DateTimeOffset</c> is read back with after it was saved with <paramref name="offset"/>.</summary>
    public TimeSpan Offset(TimeSpan offset) => StoresOffsets ? offset : TimeSpan.Zero;

    /// <summary>The value as the database keeps it: the same instant, cut to <see cref="TimestampResolutionTicks"/>.</summary>
    public DateTimeOffset Fit(DateTimeOffset value) => value.AddTicks(-(value.Ticks % TimestampResolutionTicks));

    /// <summary>The value as the database keeps it: cut to <see cref="TimestampResolutionTicks"/>.</summary>
    public DateTime Fit(DateTime value) => value.AddTicks(-(value.Ticks % TimestampResolutionTicks));

    /// <summary>Removes the database and everything it holds.</summary>
    public abstract void Dispose();

    // Card P1.F26.12a: a database that wraps another (the remote fixture's) forwards the protected members of the one it wraps.

    /// <summary>Runs <paramref name="inner"/>'s own creation of a stamped schema.</summary>
    protected static void CreateStampedSchemaOf(ProviderDatabase inner, Frelis.SPO.Abstractions.Schema.SchemaModel schema)
    {
        ArgumentNullException.ThrowIfNull(inner);
        inner.CreateStampedSchema(schema);
    }

    /// <summary>Runs <paramref name="inner"/>'s migration executor.</summary>
    protected static void ApplyOperationsOf(ProviderDatabase inner, IReadOnlyList<Frelis.SPO.Abstractions.Migrations.SpoMigrationOperation> operations, string? tablePrefix)
    {
        ArgumentNullException.ThrowIfNull(inner);
        inner.ApplyOperationsCore(operations, tablePrefix);
    }

    /// <summary>Holds <paramref name="inner"/>'s migration lock.</summary>
    protected static IDisposable HoldMigrationLockOf(ProviderDatabase inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return inner.HoldMigrationLockCore();
    }

    /// <summary>Opens an application connection to <paramref name="inner"/>.</summary>
    protected static ApplicationConnection OpenApplicationConnectionOf(ProviderDatabase inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return inner.OpenApplicationConnectionCore();
    }
}

/// <summary>The key columns of an index and its condition as the database's own text, or null without one.</summary>
public sealed record IndexShape(IReadOnlyList<string> Columns, string? Condition);

/// <summary>What a provider's value error says: a stable code and the table and column, never the value.</summary>
public readonly record struct ValueFailure(string Code, string Table, string Column);

/// <summary>Extension methods for opening ObjectSpaces in conformance tests.</summary>
public static class ConformanceModelExtensions
{
    /// <summary>Opens an ObjectSpace against the test database using the database's connection mode.</summary>
    public static ISpoObjectSpace OpenObjectSpace(this SpoModel model, ProviderDatabase db)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(db);
        return db.OpenObjectSpace(model);
    }
}
