namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Creates ObjectSpaces on the data layers of an application: the default layer and named ones (D-85, D-113), fixed or resolved at run time (D-129).</summary>
/// <remarks>
/// <para>
/// Experimental (D-64). One factory serves the whole application and is safe to use from several threads; each ObjectSpace it creates
/// is used by one flow at a time. Creating an ObjectSpace does no database work: it opens its connection at its first database call,
/// and a layer that is not activated yet is activated then, on the same sync or async path as that call.
/// </para>
/// <para>
/// The schema mode controls activation. With <c>Migrate</c>, activation applies pending migrations. An application can also apply
/// them explicitly with <see cref="MigrateAsync(string, CancellationToken)"/>. A resolved layer chooses its database per ObjectSpace through its resolver. The
/// forms that take a target key work on one of its databases. Disposing the factory releases what it created (for example the database of an in-memory SQLite layer), never
/// a provider or connection source the application passed in.
/// </para>
/// </remarks>
public interface ISpoObjectSpaceFactory : IDisposable, IAsyncDisposable
{
    /// <summary>Whether the factory has ended its lifetime. Factories without an owned lifetime report false.</summary>
    bool IsDisposed => false;

    /// <summary>The names of the named data layers, in registration order; the default layer has no name and is not listed.</summary>
    IReadOnlyList<string> DataLayers { get; }

#pragma warning disable RS0026 // D-113: the layer name is optional on both forms; the second has a required options parameter, so no call is ambiguous
    /// <summary>Creates an ObjectSpace on a data layer.</summary>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <returns>A new ObjectSpace; dispose it when the unit of work ends. It never commits by itself.</returns>
    ISpoObjectSpace CreateObjectSpace(string? dataLayer = null);

    /// <summary>Creates an ObjectSpace on a data layer, with options: execution context, per-call timeout, request-aborted token and loading mode.</summary>
    /// <param name="options">The options of the ObjectSpace.</param>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <returns>A new ObjectSpace; dispose it when the unit of work ends. It never commits by itself.</returns>
    ISpoObjectSpace CreateObjectSpace(SpoObjectSpaceOptions options, string? dataLayer = null);
#pragma warning restore RS0026

#pragma warning disable RS0026, RS0027 // card P1.F5b.7: the link form and the context form are told apart by their first parameter, so no call but one with a bare null is ambiguous
    /// <summary>Creates a non-persistent ObjectSpace: it holds any objects, persistent classes included, and never writes (card P1.F5b.7, D-112).</summary>
    /// <param name="link">The ObjectSpace to read through, or null for one with no database. A linked one has the link's model and the same context instance.</param>
    /// <returns>A new non-persistent ObjectSpace; dispose it when the unit of work ends.</returns>
    /// <remarks>
    /// With a link this is <see cref="ISpoObjectSpace.CreateNonPersistentObjectSpace"/> of the link. Without one it is made on the default data layer's
    /// model with the empty execution context, so a model in tenant or company mode refuses it: use <see cref="CreateNonPersistentObjectSpace(ISpoExecutionContext, string?)"/>.
    /// It is a local object: on a middle-tier client it never calls the server.
    /// </remarks>
    ISpoObjectSpace CreateNonPersistentObjectSpace(ISpoObjectSpace? link = null);

    /// <summary>Creates a non-persistent ObjectSpace with no link for the tenant and companies of an execution context (card P1.F5b.7).</summary>
    /// <param name="context">The context the ObjectSpace keeps; a model in tenant mode needs a tenant in it and one in company mode a current company.</param>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer; its model decides which classes the objects can be.</param>
    /// <returns>A new non-persistent ObjectSpace with no database: only objects created in it exist there.</returns>
    /// <remarks>A layer resolved at run time has no model before a target is chosen, so it needs a link instead (<c>SPO1175</c>). Experimental (D-64).</remarks>
    ISpoObjectSpace CreateNonPersistentObjectSpace(ISpoExecutionContext context, string? dataLayer = null);
#pragma warning restore RS0026, RS0027

#pragma warning disable RS0026, RS0027 // D-113, card P1.F10.13: the scope and target-key forms have a required parameter, so no call is ambiguous
    /// <summary>Creates a system ObjectSpace: one the application uses for its own work, not on behalf of a user.</summary>
    /// <param name="reason">Why it is needed, for the record: at most 200 characters after it is trimmed and control characters are removed, and not empty.</param>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <returns>A new ObjectSpace marked as a system ObjectSpace that carries <paramref name="reason"/>.</returns>
    /// <remarks>A system space skips application access policies. Use the scope overload for a tenant or company. An invalid reason
    /// is refused (SPO1130), and a layer that disables system ObjectSpaces refuses creation (SPO1131).</remarks>
    ISpoObjectSpace CreateSystemObjectSpace(string reason, string? dataLayer = null);

    /// <summary>Creates a system ObjectSpace on one target of a data layer resolved at run time (card P1.F10.13).</summary>
    /// <param name="reason">Why it is needed, as for <see cref="CreateSystemObjectSpace(string, string?)"/>.</param>
    /// <param name="dataLayer">The name of a resolved layer, or null for a resolved default layer.</param>
    /// <param name="targetKey">The target's key; the layer's resolver is asked for it.</param>
    /// <returns>A new system ObjectSpace on that target's database.</returns>
    /// <remarks>A system ObjectSpace has no tenant to resolve from, so a resolved layer needs the key; a layer that is not resolved refuses it (<c>SPO1175</c>).</remarks>
    ISpoObjectSpace CreateSystemObjectSpace(string reason, string? dataLayer, string targetKey);

    /// <summary>Creates a system ObjectSpace for one tenant, and all or some of its companies (card P1.F10.10).</summary>
    /// <param name="reason">Why it is needed, for the record, as for <see cref="CreateSystemObjectSpace(string, string?)"/>.</param>
    /// <param name="scope">The tenant (required in tenant mode) and the companies; see <see cref="SpoTenantScope"/>.</param>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <returns>A new system ObjectSpace: the query filters, the write gates and field access are skipped; the tenant scope stays.</returns>
    /// <remarks>
    /// A tenant on a model without tenant mode, or companies on one without company mode, is <c>SPO1171</c>. A layer may forbid system
    /// ObjectSpaces (<c>SPO1131</c>). Without a tenant in tenant mode creation fails (<c>SpoExecutionContextException</c>). Experimental (D-64).
    /// </remarks>
    ISpoObjectSpace CreateSystemObjectSpace(string reason, SpoTenantScope scope, string? dataLayer = null);

    /// <summary>Activates all fixed data layers using their configured schema modes.</summary>
    /// <remarks>
    /// The first database call also activates its layer if needed. A failed activation can be tried again.
    /// Call <see cref="Activate(string, string)"/> to activate a particular target of a resolved layer.
    /// </remarks>
    void Activate();

    /// <summary>Asynchronously activates all fixed data layers using their configured schema modes.</summary>
    /// <inheritdoc cref="Activate()" path="/remarks"/>
    /// <param name="cancellationToken">Cancels the activation.</param>
    /// <returns>A task that completes when the fixed layers have activated.</returns>
    Task ActivateAsync(CancellationToken cancellationToken = default);

    /// <summary>Activates one target of a data layer resolved at run time: checks (or creates) its database's schema once (card P1.F10.13).</summary>
    /// <param name="dataLayer">The name of a resolved layer, or null for a resolved default layer.</param>
    /// <param name="targetKey">The target's key; the layer's resolver is asked for it.</param>
    /// <remarks><see cref="Activate()"/> leaves resolved layers out: their databases are not known at startup.</remarks>
    void Activate(string? dataLayer, string targetKey);

    /// <summary>The async twin of <see cref="Activate(string?, string)"/>.</summary>
    /// <param name="dataLayer">The name of a resolved layer, or null for a resolved default layer.</param>
    /// <param name="targetKey">The target's key.</param>
    /// <param name="cancellationToken">Cancels the activation.</param>
    /// <returns>A task that completes when the target is activated.</returns>
    Task ActivateAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken = default);

    /// <summary>Applies the pending migrations of a data layer, under the database's migration lock (D-68).</summary>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <remarks>The default layer applies its modules' streams and the application's; a named layer applies the streams of its modules.</remarks>
    void Migrate(string? dataLayer = null);

    /// <summary>The async twin of <see cref="Migrate(string?)"/>.</summary>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <param name="cancellationToken">Cancels the call before the migrations start.</param>
    /// <returns>A task that completes when the migrations are applied.</returns>
    Task MigrateAsync(string? dataLayer = null, CancellationToken cancellationToken = default);

    /// <summary>Applies the pending migrations of one target of a data layer resolved at run time (card P1.F10.13).</summary>
    /// <param name="dataLayer">The name of a resolved layer, or null for a resolved default layer.</param>
    /// <param name="targetKey">The target's key; the layer's resolver is asked for it.</param>
    /// <remarks>Only that target's database is migrated; the application loops over its own list of keys.</remarks>
    void Migrate(string? dataLayer, string targetKey);

    /// <summary>The async twin of <see cref="Migrate(string?, string)"/>.</summary>
    /// <param name="dataLayer">The name of a resolved layer, or null for a resolved default layer.</param>
    /// <param name="targetKey">The target's key.</param>
    /// <param name="cancellationToken">Cancels the call before the migrations start.</param>
    /// <returns>A task that completes when the migrations are applied.</returns>
    Task MigrateAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken = default);

    /// <summary>Reads the migration state of a data layer's database without writing anything (card P1.F9.4).</summary>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <returns>The overall state and, per stream, the current and latest version and the number of pending migrations.</returns>
    /// <remarks>
    /// It never creates, stamps, adopts or migrates, and it does not activate the layer: the history is read and the structure is not
    /// checked. An application calls it before <see cref="Migrate(string?)"/> to show what is pending, and after it to confirm the database is current.
    /// </remarks>
    Frelis.SPO.Abstractions.Migrations.SpoMigrationStatus GetMigrationStatus(string? dataLayer = null);

    /// <summary>The async twin of <see cref="GetMigrationStatus(string?)"/>: the connection opens asynchronously, then the history is read.</summary>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <param name="cancellationToken">Cancels the call before the history is read.</param>
    /// <returns>A task with the migration state.</returns>
    Task<Frelis.SPO.Abstractions.Migrations.SpoMigrationStatus> GetMigrationStatusAsync(string? dataLayer = null, CancellationToken cancellationToken = default);

    /// <summary>Reads the migration state of one target of a data layer resolved at run time, without writing anything (card P1.F10.13).</summary>
    /// <param name="dataLayer">The name of a resolved layer, or null for a resolved default layer.</param>
    /// <param name="targetKey">The target's key; the layer's resolver is asked for it.</param>
    /// <returns>The overall state and the state per stream.</returns>
    Frelis.SPO.Abstractions.Migrations.SpoMigrationStatus GetMigrationStatus(string? dataLayer, string targetKey);

    /// <summary>The async twin of <see cref="GetMigrationStatus(string?, string)"/>.</summary>
    /// <param name="dataLayer">The name of a resolved layer, or null for a resolved default layer.</param>
    /// <param name="targetKey">The target's key.</param>
    /// <param name="cancellationToken">Cancels the call before the history is read.</param>
    /// <returns>A task with the migration state.</returns>
    Task<Frelis.SPO.Abstractions.Migrations.SpoMigrationStatus> GetMigrationStatusAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken = default);

    /// <summary>Generates the forward migration script of a data layer without activating it or executing the script (D-204).</summary>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <exception cref="Migrations.SpoMigrationScriptException">A pending step cannot be scripted for the configured provider.</exception>
    /// <exception cref="NotSupportedException">This factory cannot generate a migration script.</exception>
    /// <remarks>Experimental (D-64). A layer resolved at run time has no single database to inspect and is refused (SPO1175).</remarks>
    Migrations.SpoMigrationScript GenerateMigrationScript(string? dataLayer = null) => throw new NotSupportedException();

    /// <summary>Asynchronously generates a forward migration script without activating the layer or executing the script.</summary>
    /// <inheritdoc cref="GenerateMigrationScript(string?)" path="/exception|/remarks"/>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <param name="cancellationToken">Cancels opening the connection or planning the script.</param>
    Task<Migrations.SpoMigrationScript> GenerateMigrationScriptAsync(string? dataLayer = null, CancellationToken cancellationToken = default) =>
        Task.FromException<Migrations.SpoMigrationScript>(new NotSupportedException());

    /// <summary>Generates the forward migration script for one target of a resolved layer, without activating the target or executing the script.</summary>
    /// <param name="dataLayer">The name of a resolved layer, or null for a resolved default layer.</param>
    /// <param name="targetKey">The target's key; the layer's resolver is asked for it.</param>
    /// <exception cref="Migrations.SpoMigrationScriptException">A pending step cannot be scripted for the configured provider.</exception>
    /// <exception cref="NotSupportedException">This factory cannot generate a migration script for a resolved target.</exception>
    Migrations.SpoMigrationScript GenerateMigrationScript(string? dataLayer, string targetKey) => throw new NotSupportedException();

    /// <summary>The async form of <see cref="GenerateMigrationScript(string?, string)"/>.</summary>
    /// <param name="dataLayer">The name of a resolved layer, or null for a resolved default layer.</param>
    /// <param name="targetKey">The target's key.</param>
    /// <param name="cancellationToken">Cancels opening the connection or planning the script.</param>
    /// <exception cref="Migrations.SpoMigrationScriptException">A pending step cannot be scripted for the configured provider.</exception>
    /// <exception cref="NotSupportedException">This factory cannot generate a migration script for a resolved target.</exception>
    Task<Migrations.SpoMigrationScript> GenerateMigrationScriptAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken = default) =>
        Task.FromException<Migrations.SpoMigrationScript>(new NotSupportedException());

    /// <summary>Runs the pending update scripts and seeders of a data layer for one tenant or company (D-187).</summary>
    /// <param name="unit">The tenant and/or company to update; must match the model's tenant and company modes (<c>SPO1366</c>).</param>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <remarks>Intended for a tenant or company created after the last update; runs under the database's update lock. Experimental (D-64).</remarks>
    /// <exception cref="NotSupportedException">This factory does not support running pending updates.</exception>
    void RunPendingUpdates(Frelis.SPO.Abstractions.Updates.SpoUpdateUnit unit, string? dataLayer = null) => throw new NotSupportedException();

    /// <summary>The async twin of <see cref="RunPendingUpdates(Frelis.SPO.Abstractions.Updates.SpoUpdateUnit, string?)"/>.</summary>
    /// <param name="unit">The tenant and/or company to update.</param>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <param name="cancellationToken">Cancels the call before or during the update.</param>
    /// <returns>A task that completes when the pending scripts and seeders for <paramref name="unit"/> finish.</returns>
    /// <exception cref="NotSupportedException">This factory does not support running pending updates.</exception>
    Task RunPendingUpdatesAsync(Frelis.SPO.Abstractions.Updates.SpoUpdateUnit unit, string? dataLayer = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>Runs the pending update scripts and seeders of one target of a data layer resolved at run time for one tenant or company (D-187).</summary>
    /// <param name="unit">The tenant and/or company to update.</param>
    /// <param name="dataLayer">The name of a resolved layer, or null for a resolved default layer.</param>
    /// <param name="targetKey">The target's key; the layer's resolver is asked for it.</param>
    /// <exception cref="NotSupportedException">This factory does not support running pending updates.</exception>
    void RunPendingUpdates(Frelis.SPO.Abstractions.Updates.SpoUpdateUnit unit, string? dataLayer, string targetKey) => throw new NotSupportedException();

    /// <summary>The async twin of <see cref="RunPendingUpdates(Frelis.SPO.Abstractions.Updates.SpoUpdateUnit, string?, string)"/>.</summary>
    /// <param name="unit">The tenant and/or company to update.</param>
    /// <param name="dataLayer">The name of a resolved layer, or null for a resolved default layer.</param>
    /// <param name="targetKey">The target's key.</param>
    /// <param name="cancellationToken">Cancels the call before or during the update.</param>
    /// <returns>A task that completes when the pending scripts and seeders for <paramref name="unit"/> finish.</returns>
    /// <exception cref="NotSupportedException">This factory does not support running pending updates.</exception>
    Task RunPendingUpdatesAsync(Frelis.SPO.Abstractions.Updates.SpoUpdateUnit unit, string? dataLayer, string targetKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
#pragma warning restore RS0026, RS0027

    /// <summary>Checks now whether the database of a data layer answers (D-185): a pooled connection and a trivial statement with a short timeout. It never touches the schema.</summary>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <param name="cancellationToken">Cancels the wait for the check.</param>
    /// <returns>
    /// A result: available, or the error code of the failure and how long the check took. A server that cannot be reached is a result, never
    /// an exception. A layer that is not watched (SQLite) reports available without a check. A check already running for the layer is shared.
    /// </returns>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    /// <exception cref="NotSupportedException">The factory cannot check (a custom implementation without its own check; the Core factory and the middle-tier client factory implement it).</exception>
    /// <remarks>
    /// Experimental (D-64). The result and every event hold the error code only, never a connection string, a host name or the driver's message.
    /// A layer resolved at run time has no single database to check and is refused as a call without a target key (<c>SPO1175</c>).
    /// </remarks>
    Task<Frelis.SPO.Abstractions.Availability.SpoAvailabilityResult> CheckAvailabilityAsync(string? dataLayer = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>The availability monitor of a data layer (D-185); one per layer.</summary>
    /// <param name="dataLayer">The name of a named layer, or null for the default layer.</param>
    /// <returns>The monitor. It does nothing until <see cref="Frelis.SPO.Abstractions.Availability.ISpoAvailabilityMonitor.Start"/>; disposing the factory stops it.</returns>
    /// <exception cref="NotSupportedException">The factory cannot watch (a custom implementation without its own monitor; the Core factory and the middle-tier client factory implement it).</exception>
    /// <remarks>Experimental (D-64). A generic host starts the monitors itself before it starts (card P1.F9.6); an application without a host calls <c>Start</c>.</remarks>
    Frelis.SPO.Abstractions.Availability.ISpoAvailabilityMonitor Availability(string? dataLayer = null) => throw new NotSupportedException();

    /// <summary>Maintenance of the keys that protect personal and confidential values: rotation and a key check (D-93, card P1.F16.3b).</summary>
    /// <exception cref="NotSupportedException">The factory has no keys of its own: a custom implementation, or the factory of a middle-tier client, whose server holds the keys.</exception>
    /// <remarks>Experimental (D-64). The Core factory implements it; every call is system work and needs a reason.</remarks>
    ISpoKeyMaintenance Keys => throw new NotSupportedException();
}
