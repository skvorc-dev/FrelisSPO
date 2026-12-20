using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Availability;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Model;

/// <summary>One data layer of a factory: a definition bound to a provider with the layer's options (D-85, D-113, P1.F9.1b).</summary>
/// <remarks>
/// It opens the connections of its ObjectSpaces at their first database call. The first open activates the layer: the schema check
/// in the layer's mode, once per database (D-122), behind a gate so that concurrent first calls activate once. A failed activation is
/// not remembered. A driver exception from opening or activating is wrapped in SPO1132, which names the layer and the setting and never
/// any part of the connection string.
/// </remarks>
internal sealed class SpoDataLayer : ISpoConnectionOpener, IDisposable, IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Lock anchorGate = new();
    private readonly bool needsAnchor;
    // What the layer created and so disposes with the factory (D-59): never the provider or connection source the application gave.
    private readonly List<object> owned = [];
    private IDisposable? anchor;
    private int activated;
    private int activations;
    private bool disposed;

    public SpoDataLayer(string? name, SpoModelDefinition definition, ISpoProvider provider, string? connectionString, SpoDataLayerOptions options, bool ownsProvider = false,
        string? targetKey = null)
    {
        OwnsProvider = ownsProvider;
        Name = name;
        TargetKey = targetKey;
        Definition = definition;
        Provider = provider;
        Options = options;
        var settings = definition.Options with
        {
            DataLayerName = name,
            SchemaMode = options.SchemaMode ?? definition.Options.SchemaMode,
            LockWait = options.LockWait ?? definition.Options.LockWait,
            BulkAuditRowLimit = options.BulkAuditRowLimit ?? definition.Options.BulkAuditRowLimit,
            StatementCacheSize = options.StatementCacheSize ?? definition.Options.StatementCacheSize,
            BatchSize = options.BatchSize ?? definition.Options.BatchSize,
            TransientRetry = options.TransientRetry ?? definition.Options.TransientRetry,
            RepeatedStatementThreshold = options.RepeatedStatementThreshold ?? definition.Options.RepeatedStatementThreshold,
            StatementSpans = options.StatementSpans ?? definition.Options.StatementSpans,
            SlowStatementThreshold = options.SlowStatementThreshold ?? definition.Options.SlowStatementThreshold,
            ExplicitLoading = options.ExplicitLoading ?? definition.Options.ExplicitLoading,
            MaxPageSize = options.MaxPageSize ?? definition.Options.MaxPageSize,
            CursorKeys = options.CursorKeys ?? definition.Options.CursorKeys,
            CheckSchemaOnEveryOpen = options.CheckSchemaOnEveryOpen ?? definition.Options.CheckSchemaOnEveryOpen,
            RunUpdateScripts = options.RunUpdateScripts ?? definition.Options.RunUpdateScripts,
            ApplicationVersion = options.ApplicationVersion ?? definition.Options.ApplicationVersion,
            UpdateScopes = options.UpdateScopes ?? definition.Options.UpdateScopes,
            UpdateTargetKey = targetKey,
            TenantKeyProvider = options.TenantKeyProvider ?? definition.Options.TenantKeyProvider,
            TenantKeyCacheTime = options.TenantKeyCacheTime ?? definition.Options.TenantKeyCacheTime,
            TenantKeyCheckInterval = options.TenantKeyCheckInterval ?? definition.Options.TenantKeyCheckInterval,
            Trace = options.Trace ?? definition.Options.Trace,
            LogRuntimeSqlText = options.LogsRuntimeSqlText || definition.Options.LogRuntimeSqlText,
            LogParameterValues = options.LogsParameterValues || definition.Options.LogParameterValues,
            QueryFilters = options.QueryFilters.Count == 0 ? definition.Options.QueryFilters : [.. definition.Options.QueryFilters, .. options.QueryFilters],
            WriteGates = options.WriteGates.Count == 0 ? definition.Options.WriteGates : [.. definition.Options.WriteGates, .. options.WriteGates],
            FieldAccess = options.FieldAccess.Count == 0 ? definition.Options.FieldAccess : [.. definition.Options.FieldAccess, .. options.FieldAccess],
            AuditAccess = options.AuditAccess ?? definition.Options.AuditAccess,
            RawReadObservers = options.RawReadObservers.Count == 0 ? definition.Options.RawReadObservers : [.. definition.Options.RawReadObservers, .. options.RawReadObservers],
            ServerChangeSinks = options.ServerChangeSinks.Count == 0 ? definition.Options.ServerChangeSinks : [.. definition.Options.ServerChangeSinks, .. options.ServerChangeSinks],
            SecurityChangeSinks = options.SecurityChangeSinks.Count == 0 ? definition.Options.SecurityChangeSinks : [.. definition.Options.SecurityChangeSinks, .. options.SecurityChangeSinks],
        };
        // Card P1.F23.4: while the layer lives, a value on its way to the driver is told what it is. Held before the model is bound, so the
        // views compiled by it keep the link of each column to its field.
        var marks = settings.LogParameterValues ? Diagnostics.ValueMarks.Lease() : null;
        try
        {
            Model = definition.Bind(provider, settings);
        }
        catch
        {
            marks?.Dispose();
            throw;
        }
        if (marks is not null)
            owned.Add(marks);
        // The layer's cached keys are zeroed when the layer goes (card P1.F16.3c).
        if (Model.TenantKeys is { } keyChain)
            owned.Add(keyChain);
        // Buffered read-audit channel for Log mode (card P1.F15.9); disposed (flushed) before pool/anchor when the layer goes.
        if (Model.AuditReadTable is not null && Model.AuditOptions.FailureMode == Frelis.SPO.Abstractions.Audit.SpoAuditFailure.Log)
        {
            var channel = new Audit.ReadAuditChannel(Model, () => ConnectionString is null ? Provider.Open() : Provider.Open(ConnectionString));
            Model.ReadAuditChannel = channel;
            owned.Add(channel);
        }
        ConnectionString = connectionString;
        Availability = new SpoAvailabilityMonitor(provider is ISpoAvailabilityProbe ? CheckAsync : null, options.Availability, SpoModelException.AvailabilityCheckFailed);
        if (connectionString is not null && provider is ISpoLayerDatabase memory)
        {
            // Parsing a malformed connection string throws a driver exception that may quote it: wrapped, as an open is.
            try
            {
                ConnectionString = memory.PrepareLayerConnectionString(connectionString, out needsAnchor);
                // Before the anchor is added, so a dispose closes the pooled connections first and the anchor last.
                owned.Add(memory.OpenLayerPool(ConnectionString));
            }
            catch (Exception ex) when (IsDriverException(ex))
            {
                throw OpenFailed(ex);
            }
        }
    }

    /// <summary>Whether the layer created its provider (from a factory or a connection string) and so releases it with the factory (D-59).</summary>
    public bool OwnsProvider { get; }

    /// <summary>The layer's name; null for the default layer.</summary>
    public string? Name { get; }

    /// <summary>The target key of one database of a layer resolved at run time (card P1.F10.13); null for a fixed layer.</summary>
    public string? TargetKey { get; }

    public SpoModelDefinition Definition { get; }

    public ISpoProvider Provider { get; }

    public SpoDataLayerOptions Options { get; }

    /// <summary>The layer's availability monitor (D-185, card P1.F9.6); it watches a layer whose provider can be probed (PostgreSQL, SQL Server) once it is started.</summary>
    internal SpoAvailabilityMonitor Availability { get; }

    // The check seam: the provider's probe, reduced to a result. Whatever the driver throws is dropped here, since its text may quote the
    // connection string; only the error code leaves. A cancelled probe is the monitor's timeout or its disposal and is left to it.
    private async ValueTask<SpoAvailabilityResult> CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            await ((ISpoAvailabilityProbe)Provider).ProbeAsync(cancellationToken).ConfigureAwait(false); // Safe: only a probing provider gets this check.
            return new SpoAvailabilityResult(true, null, TimeSpan.Zero);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // See above: the exception text is dropped on purpose.
        catch (Exception)
#pragma warning restore CA1031
        {
            return new SpoAvailabilityResult(false, SpoModelException.AvailabilityCheckFailed, TimeSpan.Zero);
        }
    }

    // A real call that cannot reach the server starts the retries; one that opens makes the layer available again (D-185 (3)).
    private void ReportOpenFailure(Exception exception)
    {
        if (Provider is ISpoAvailabilityProbe probe && (exception is SpoTransientException || probe.IsUnreachable(exception)))
            Availability.ReportFailure(SpoModelException.AvailabilityCheckFailed);
    }

    /// <summary>The model the definition gave for this layer's provider and options.</summary>
    public SpoModel Model { get; }

    /// <summary>The connection string the layer opens with: the application's, or the shared in-memory name made from it; for the tests.</summary>
    internal string? ConnectionString { get; }

    /// <summary>How many times the layer ran its activation; for the tests.</summary>
    internal int Activations => Volatile.Read(ref activations);

    /// <summary>Whether the layer is disposed (an evicted target of a resolved layer); for the tests.</summary>
    internal bool IsDisposed => disposed;

    /// <summary>Whether the layer is activated.</summary>
    internal bool IsActivated => Volatile.Read(ref activated) != 0;

    // A target of a resolved layer is named by its key, never by any part of its connection (card P1.F10.13).
    internal string DisplayName => TargetKey is null ? Name ?? CoreMessages.DefaultDataLayer : $"{Name ?? CoreMessages.DefaultDataLayer} [{TargetKey}]";

    public ISpoObjectSpace CreateObjectSpace(SpoObjectSpaceOptions? options, bool isSystem = false, string? systemReason = null,
        Frelis.SPO.Abstractions.ObjectSpace.SpoTenantScope systemScope = default, ISpoConnectionOpener? opener = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return Model.CreateLazy(opener ?? this, options, isSystem, systemReason, systemScope);
    }

    public ISpoConnection Open()
    {
        var connection = OpenRaw();
        try
        {
            WrapActivation(connection, () =>
            {
                if (IsActivated)
                {
                    Model.PrepareLayerConnection(connection);
                    return;
                }
                gate.Wait();
                try
                {
                    Model.PrepareLayerConnection(connection);
                    if (Model.AuditTable is not null && !Model.TenantMode)
                        Audit.AuditWriter.RecordLevelChangesAsync(false, Model, connection, CancellationToken.None).GetAwaiter().GetResult();
                    MarkActivated();
                }
                finally
                {
                    gate.Release();
                }
            });
            Availability.ReportSuccess();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public async ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = await OpenRawAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            try
            {
                if (IsActivated)
                {
                    await Model.PrepareLayerConnectionAsync(connection, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        await Model.PrepareLayerConnectionAsync(connection, cancellationToken).ConfigureAwait(false);
                        if (Model.AuditTable is not null && !Model.TenantMode)
                            await Audit.AuditWriter.RecordLevelChangesAsync(true, Model, connection, cancellationToken).ConfigureAwait(false);
                        MarkActivated();
                    }
                    finally
                    {
                        gate.Release();
                    }
                }
            }
            catch (Exception ex) when (IsDriverException(ex))
            {
                throw LockTimeoutOf(connection, ex) ?? OpenFailed(ex);
            }
            Availability.ReportSuccess();
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // Under the gate the first successful check counts as the activation; a later check of an already activated layer (a database
    // without a stable identity, or the per-open check) is not one.
    private void MarkActivated()
    {
        if (Interlocked.Exchange(ref activated, 1) == 0)
        {
            Interlocked.Increment(ref activations);
            // Card P1.F15.13: start background sealer once schema/tables are activated (single-tenant; multi-tenant seals via systemSpace.Audit.Seal).
            if (Model.AuditTable is not null && !Model.AuditOptions.SealsDisabled && Model.TenantKeys is not null && !Model.TenantMode)
            {
                var worker = new Audit.AuditSealerWorker(Model, () => ConnectionString is null ? Provider.Open() : Provider.Open(ConnectionString));
                owned.Insert(0, worker);
            }
        }
    }

    public void Activate()
    {
        if (IsActivated)
            return;
        Open().Dispose();
    }

    public async Task ActivateAsync(CancellationToken cancellationToken)
    {
        if (IsActivated)
            return;
        await (await OpenAsync(cancellationToken).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false);
    }

    public void Migrate()
    {
        using var connection = OpenRaw();
        Wrap(() => Model.Migrate(connection));
    }

    public async Task MigrateAsync(CancellationToken cancellationToken)
    {
        var connection = await OpenRawAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            try
            {
                await Model.MigrateAsync(connection, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsDriverException(ex))
            {
                throw OpenFailed(ex);
            }
        }
    }

    public SpoMigrationStatus GetMigrationStatus()
    {
        using var connection = OpenRaw();
        SpoMigrationStatus? status = null;
        Wrap(() => status = Model.ReadMigrationStatus(connection));
        return status!; // Safe: Wrap either ran the read or threw.
    }

    // The open is async; the read itself is one short sync look at the history, as in GetMigrationStatus (no provider reads it async).
    public async Task<SpoMigrationStatus> GetMigrationStatusAsync(CancellationToken cancellationToken)
    {
        var connection = await OpenRawAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return Model.ReadMigrationStatus(connection);
            }
            catch (Exception ex) when (IsDriverException(ex))
            {
                throw OpenFailed(ex);
            }
        }
    }

    public SpoMigrationScript GenerateMigrationScript()
    {
        var source = Provider as IMigrationScriptConnectionSource ?? throw new NotSupportedException();
        using var connection = OpenForMigrationScript(source);
        try
        {
            return Model.GenerateMigrationScript(connection, default);
        }
        catch (Exception ex) when (IsDriverException(ex))
        {
            throw OpenFailed(ex);
        }
    }

    public async Task<SpoMigrationScript> GenerateMigrationScriptAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = Provider as IMigrationScriptConnectionSource ?? throw new NotSupportedException();
        var connection = await OpenForMigrationScriptAsync(source, cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            try
            {
                return Model.GenerateMigrationScript(connection, cancellationToken);
            }
            catch (Exception ex) when (IsDriverException(ex))
            {
                throw OpenFailed(ex);
            }
        }
    }

    private ISpoConnection OpenForMigrationScript(IMigrationScriptConnectionSource provider)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        EnsureAnchor();
        try
        {
            return provider.OpenForMigrationScript(ConnectionString);
        }
        catch (Exception ex) when (IsOpenFailure(ex))
        {
            ReportOpenFailure(ex);
            throw OpenFailed(ex);
        }
    }

    private async ValueTask<ISpoConnection> OpenForMigrationScriptAsync(
        IMigrationScriptConnectionSource provider, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        EnsureAnchor();
        try
        {
            return await provider.OpenForMigrationScriptAsync(ConnectionString, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsOpenFailure(ex))
        {
            ReportOpenFailure(ex);
            throw OpenFailed(ex);
        }
    }

    public void RunPendingUpdates(SpoUpdateUnit unit)
    {
        using var connection = OpenRaw();
        Wrap(() => Model.RunPendingUpdates(connection, unit));
    }

    public async Task RunPendingUpdatesAsync(SpoUpdateUnit unit, CancellationToken cancellationToken)
    {
        var connection = await OpenRawAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            try
            {
                await Model.RunPendingUpdatesAsync(connection, unit, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsDriverException(ex))
            {
                throw OpenFailed(ex);
            }
        }
    }

    private ISpoConnection OpenRaw()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        EnsureAnchor();
        try
        {
            return ConnectionString is null ? Provider.Open() : Provider.Open(ConnectionString);
        }
        catch (Exception ex) when (IsOpenFailure(ex))
        {
            ReportOpenFailure(ex);
            throw OpenFailed(ex);
        }
    }

    private async ValueTask<ISpoConnection> OpenRawAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureAnchor();
        try
        {
            return ConnectionString is null
                ? await Provider.OpenAsync(cancellationToken).ConfigureAwait(false)
                : await Provider.OpenAsync(ConnectionString, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsOpenFailure(ex))
        {
            ReportOpenFailure(ex);
            throw OpenFailed(ex);
        }
    }

    // The anchor keeps an in-memory database alive between ObjectSpaces; it is opened before the layer's first connection, in process.
    private void EnsureAnchor()
    {
        if (!needsAnchor || Volatile.Read(ref anchor) is not null)
            return;
        lock (anchorGate)
        {
            if (anchor is not null)
                return;
            try
            {
                var opened = ((ISpoLayerDatabase)Provider).OpenAnchor(ConnectionString!); // Safe: needsAnchor is set only for such a provider with a connection string.
                owned.Add(opened);
                Volatile.Write(ref anchor, opened);
            }
            catch (Exception ex) when (IsDriverException(ex))
            {
                throw OpenFailed(ex);
            }
        }
    }

    // The first open of a layer checks the schema, which on SQLite takes the write lock. Another connection holding it past the busy timeout is
    // a lock timeout (SPO1113, a retry usually succeeds), not a database that cannot be opened.
    private static Exception? LockTimeoutOf(ISpoConnection connection, Exception ex) =>
        (connection as ISqlDialectProvider)?.Dialect.MapLockError(ex) is SpoLockTimeoutException timeout ? timeout : null;

    private void WrapActivation(ISpoConnection connection, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (IsDriverException(ex))
        {
            throw LockTimeoutOf(connection, ex) ?? OpenFailed(ex);
        }
    }

    private void Wrap(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (IsDriverException(ex))
        {
            throw OpenFailed(ex);
        }
    }

    // FrankenSPO's own exceptions (a schema mismatch, a pending migration, a hook failure) pass unchanged: they name what failed and
    // never carry a connection string. Everything else came from the driver, whose message may quote the connection string.
    internal static bool IsDriverException(Exception ex) =>
        ex is not OperationCanceledException and not ObjectDisposedException
        && ex.GetType().Namespace?.StartsWith("Frelis.SPO", StringComparison.Ordinal) != true;

    // Card P1.F23.5c: a server provider reports a server it cannot reach as the typed transient error; through a layer it stays SPO1132, with
    // that error inside. (SQLite's transient open, card P1.F23.5b, passes unchanged.)
    private bool IsOpenFailure(Exception ex) => IsDriverException(ex) || (ex is SpoTransientException && Provider is ISpoAvailabilityProbe);

    private SpoModelException OpenFailed(Exception inner) =>
        new(SpoModelException.DataLayerOpenFailed,
            CoreMessages.ModelDataLayerOpenFailed(DisplayName, ConnectionString is null ? "Provider" : "ConnectionString",
                (inner is SpoTransientException { InnerException: { } driver } ? driver : inner).GetType().Name), inner);

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        Availability.Dispose();
        foreach (var resource in owned)
            (resource as IDisposable)?.Dispose();
        owned.Clear();
        ReleasePool();
        if (OwnsProvider)
            Release(Provider);
        gate.Dispose();
    }

    // An evicted target of a resolved layer closes the pooled connections of its database (card P1.F10.13); a fixed layer leaves the
    // pool to the driver, as before.
    private void ReleasePool()
    {
        if (TargetKey is null || ConnectionString is null || Provider is not ISpoLayerDatabase database)
            return;
        try
        {
            database.ReleaseLayerPool(ConnectionString);
        }
        catch (Exception ex) when (IsDriverException(ex))
        {
            // Releasing is best effort: the pool closes its connections when they are next returned or the process ends.
        }
    }

    // Releases a provider the layer created: what it made itself (a data source), or the provider when it is disposable (D-59).
    internal static void Release(ISpoProvider provider)
    {
        if (provider is ISpoOwnedProviderResources resources)
            resources.ReleaseOwned();
        else if (provider is IDisposable disposable)
            disposable.Dispose();
        else if (provider is IAsyncDisposable asyncDisposable)
            asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult(); // a provider with only an async disposal; Dispose has no async path
    }

    internal static async ValueTask ReleaseAsync(ISpoProvider provider)
    {
        if (provider is ISpoOwnedProviderResources resources)
            await resources.ReleaseOwnedAsync().ConfigureAwait(false);
        else if (provider is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        else if (provider is IDisposable disposable)
            disposable.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
            return;
        disposed = true;
        Availability.Dispose();
        foreach (var resource in owned)
        {
            if (resource is IAsyncDisposable async)
                await async.DisposeAsync().ConfigureAwait(false);
            else
                (resource as IDisposable)?.Dispose();
        }
        owned.Clear();
        ReleasePool();
        if (OwnsProvider)
            await ReleaseAsync(Provider).ConfigureAwait(false);
        gate.Dispose();
    }
}
