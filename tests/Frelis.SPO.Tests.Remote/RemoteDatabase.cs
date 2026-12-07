using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// A test database whose ObjectSpaces are remote (card P1.F26.12a): opening one for a model starts, once per model, a test server that serves that
/// model over this database, and returns a client ObjectSpace of the same model without a provider. Everything else (raw SQL, schema inspection,
/// migrations through the model) goes to the real database unchanged.
/// </summary>
public sealed class RemoteDatabase(ProviderDatabase inner, bool providerHoldsConnection) : ProviderDatabase
{
    private readonly Dictionary<SpoModel, RemoteServer> servers = new(ReferenceEqualityComparer.Instance);
    private readonly Lock gate = new();

    /// <summary>The real database.</summary>
    public ProviderDatabase Inner { get; } = inner;

    /// <inheritdoc />
    public override long SyncRoundTrips
    {
        get
        {
            lock (gate)
                return servers.Values.Sum(static s => s.SyncRoundTrips);
        }
    }

    /// <inheritdoc />
    public override ISpoObjectSpace OpenObjectSpace(SpoModel model) => Server(model).Open(context: null, options: null);

    /// <inheritdoc />
    /// <remarks>A null context opens as the default user, as a local open takes null for the empty context.</remarks>
    public override ISpoObjectSpace OpenObjectSpace(SpoModel model, ISpoExecutionContext context) => Server(model).Open(context, options: null);

    /// <inheritdoc />
    public override ISpoObjectSpace OpenObjectSpace(SpoModel model, SpoObjectSpaceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Server(model).Open(options.Context, options);
    }

    /// <summary>A factory whose ObjectSpaces are remote and whose system ObjectSpaces stay local (card P1.F26.12b).</summary>
    public override ISpoObjectSpaceFactory CreateFactory(SpoModelDefinition definition, Action<SpoDataLayerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new RemoteObjectSpaceFactory(definition, Inner, configure);
    }

    private RemoteServer Server(SpoModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        lock (gate)
        {
            if (!servers.TryGetValue(model, out var server))
            {
                AddRequestLog(model);
                server = RemoteServer.Start(model, providerHoldsConnection ? null : Inner.ConnectionString, ServerSharesTheTestFlow);
                servers.Add(model, server);
            }
            return server;
        }
    }

    // The served model adds the middle tier's request log, which a database the suite made by hand or with its local model lacks: the server's
    // schema check (CreateOrCheck on a database that is not empty, CheckOnly) would refuse the missing table before the suite's own check runs.
    // The fixture creates it as the deployment of a middle tier would, with the built-in migration's operations and no history row; a database
    // that Migrate runs on gets it from the stream itself.
    private void AddRequestLog(SpoModel model)
    {
        if (model.SchemaMode is not (SpoSchemaMode.CreateOrCheck or SpoSchemaMode.CheckOnly) || model.Definition is not { } definition)
            return;
        var tables = Inner.TableNames();
        if (tables.Count > 0 && !HasRequestLog(definition, tables))
            ApplyOperationsOf(Inner, definition.RequestLogOperations(), definition.Options.TablePrefix);
    }

    private static string RequestLogName(SpoModelDefinition definition) => (definition.Options.TablePrefix ?? string.Empty) + RequestTable.Name;

    private static bool HasRequestLog(SpoModelDefinition definition, IReadOnlyList<string> tables) =>
        tables.Contains(RequestLogName(definition), StringComparer.OrdinalIgnoreCase);

    // A database the test server migrated holds the stream of the request log, which the suite's model does not know (it would read as a newer
    // database): the migrations of a suite's model run with the request log there, as the served model's do.
    private SpoModel WithRequestLogWhereServed(SpoModel model) =>
        model.Definition is { } definition && HasRequestLog(definition, Inner.TableNames()) ? definition.WithRemoteRequestLog().Bind(model.Provider) : model;

    // ---- Everything below reaches the real database ----

    /// <inheritdoc />
    public override string ConnectionString => Inner.ConnectionString;

    /// <inheritdoc />
    public override ISpoProvider CreateProvider() => Inner.CreateProvider();

    /// <summary>The real database's status without the request log's stream, which the fixture adds for the served model (see <c>AddRequestLog</c>).</summary>
    public override SpoMigrationStatus GetMigrationStatus(SpoModel model)
    {
        var status = Inner.GetMigrationStatus(WithRequestLogWhereServed(model));
        return status with { Streams = [.. status.Streams.Where(static s => s.Stream != RequestTable.Stream)] };
    }

    /// <inheritdoc />
    public override ISpoConnection OpenConnection(ISpoProvider provider) => Inner.OpenConnection(provider);

    /// <inheritdoc />
    public override void Execute(string sql) => Inner.Execute(sql);

    /// <inheritdoc />
    public override object? Scalar(string sql) => Inner.Scalar(sql);

    /// <inheritdoc />
    public override IReadOnlyList<IReadOnlyList<object?>> Rows(string sql) => Inner.Rows(sql);

    /// <inheritdoc />
    public override string QueryPlan(string sql) => Inner.QueryPlan(sql);

    /// <inheritdoc />
    public override string GuidLiteral(Guid id) => Inner.GuidLiteral(id);

    /// <inheritdoc />
    public override Guid ToGuid(object stored) => Inner.ToGuid(stored);

    /// <inheritdoc />
    public override bool ToBoolean(object stored) => Inner.ToBoolean(stored);

    /// <inheritdoc />
    public override DateTime ToUtc(object stored) => Inner.ToUtc(stored);

    /// <inheritdoc />
    public override string Ddl(string neutralSql) => Inner.Ddl(neutralSql);

    /// <inheritdoc />
    public override bool ForeignKeysAreDeferred => Inner.ForeignKeysAreDeferred;

    /// <inheritdoc />
    public override string EnumTextColumnType => Inner.EnumTextColumnType;

    /// <inheritdoc />
    public override string NativeSql(string portableSql) => Inner.NativeSql(portableSql);

    /// <inheritdoc />
    public override int? IndexableTextLength => Inner.IndexableTextLength;

    /// <summary>The real database's fingerprint without the lines of the request log, which the fixture adds for the served model (see <c>AddRequestLog</c>).</summary>
    public override string SchemaFingerprint() => string.Join("\n",
        Inner.SchemaFingerprint().Split('\n').Where(static line => !line.Contains(RequestTable.Name, StringComparison.OrdinalIgnoreCase)));

    /// <inheritdoc />
    public override IReadOnlyList<string> TableNames() => Inner.TableNames();

    /// <inheritdoc />
    protected override void CreateStampedSchema(SchemaModel schema) => CreateStampedSchemaOf(Inner, schema);

    /// <inheritdoc />
    protected override void ApplyOperationsCore(IReadOnlyList<SpoMigrationOperation> operations, string? tablePrefix) => ApplyOperationsOf(Inner, operations, tablePrefix);

    /// <inheritdoc />
    public override void ApplyMigrations(SpoModel model) => Inner.ApplyMigrations(WithRequestLogWhereServed(model));

    /// <inheritdoc />
    public override Task ApplyMigrationsAsync(SpoModel model) => Inner.ApplyMigrationsAsync(WithRequestLogWhereServed(model));

    /// <inheritdoc />
    public override void Adopt(SpoModel model) => Inner.Adopt(model);

    /// <inheritdoc />
    protected override IDisposable HoldMigrationLockCore() => HoldMigrationLockOf(Inner);

    /// <inheritdoc />
    public override void RepairChecksum(SpoModel model, string stream, long version) => Inner.RepairChecksum(model, stream, version);

    /// <inheritdoc />
    protected override ApplicationConnection OpenApplicationConnectionCore() => OpenApplicationConnectionOf(Inner);

    /// <inheritdoc />
    public override IReadOnlyList<string> ColumnNames(string table) => Inner.ColumnNames(table);

    /// <inheritdoc />
    public override void RenameForeignKey(string table, string name, string newName) => Inner.RenameForeignKey(table, name, newName);

    /// <inheritdoc />
    public override void DropForeignKeys(string table) => Inner.DropForeignKeys(table);

    /// <inheritdoc />
    public override void ExecuteWithForeignKeys(string sql) => Inner.ExecuteWithForeignKeys(sql);

    /// <inheritdoc />
    public override void ExecuteWithoutForeignKeys(string table, string sql) => Inner.ExecuteWithoutForeignKeys(table, sql);

    /// <inheritdoc />
    public override IndexShape? IndexDescription(string table, string name) => Inner.IndexDescription(table, name);

    /// <inheritdoc />
    public override string UnrebuiltIndexSql(string name, string table, string column, string otherColumn) => Inner.UnrebuiltIndexSql(name, table, column, otherColumn);

    /// <inheritdoc />
    public override bool TryAddCascadingForeignKey(string table, string name, string column, string referencedTable, string referencedColumn) =>
        Inner.TryAddCascadingForeignKey(table, name, column, referencedTable, referencedColumn);

    /// <inheritdoc />
    public override string? PrimaryKeyColumn(string table) => Inner.PrimaryKeyColumn(table);

    /// <inheritdoc />
    public override long StoredLength(string table, string column) => Inner.StoredLength(table, column);

    /// <inheritdoc />
    public override int? ColumnLength(string table, string column) => Inner.ColumnLength(table, column);

    /// <inheritdoc />
    public override string ColumnType(string table, string column) => Inner.ColumnType(table, column);

    /// <inheritdoc />
    public override ValueFailure CaptureValueError(Action action) => Inner.CaptureValueError(action);

    /// <inheritdoc />
    public override bool KeyListsAreArrays => Inner.KeyListsAreArrays;

    /// <inheritdoc />
    public override bool StoresOffsets => Inner.StoresOffsets;

    /// <inheritdoc />
    public override bool StoresTimeAsText => Inner.StoresTimeAsText;

    /// <inheritdoc />
    public override long TimestampResolutionTicks => Inner.TimestampResolutionTicks;

    /// <summary>Stops the test servers, then removes the real database.</summary>
    public override void Dispose()
    {
        lock (gate)
        {
            foreach (var server in servers.Values)
                server.Dispose();
            servers.Clear();
        }
        Inner.Dispose();
    }
}
