using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>Creates ObjectSpaces that work against a middle-tier server instead of a database (D-164, card P1.F26.10).</summary>
/// <remarks>
/// <para>Experimental (D-64). Registered scoped by <c>AddSpoMiddleTierClient</c>: the token callbacks of the options run with the scope's services, so each
/// Blazor Server circuit reads its own token, and the session answer the factory caches is that scope's. Creating an ObjectSpace asks the server
/// for the sealed context of the caller (once per token and companies for <see cref="SpoMiddleTierClientOptions.SessionCacheDuration"/>); the
/// asynchronous form is the one to use on a browser or a phone, where the synchronous forms are <c>SPO1091</c>.</para>
/// <para>Activating, migrating, a named data layer, and a system ObjectSpace do not exist on a client and are refused.</para>
/// </remarks>
public sealed class SpoMiddleTierObjectSpaceFactory : ISpoObjectSpaceFactory
{
    private readonly ClientCore core;
    private readonly IServiceProvider scope;
    private readonly SessionCache cache;
    private readonly PermissionCache permissions = new();

    internal SpoMiddleTierObjectSpaceFactory(ClientCore core, IServiceProvider scope)
    {
        this.core = core;
        this.scope = scope;
        cache = new SessionCache(core.Options.SessionCacheDuration, core.Clock);
    }

    /// <summary>The empty list of named data layers. A client uses the server configured at registration.</summary>
    public IReadOnlyList<string> DataLayers => [];

#pragma warning disable RS0026 // as ISpoObjectSpaceFactory: the data layer is optional on both forms and no call is ambiguous
    /// <summary>Creates an ObjectSpace for the caller without companies (a model without company mode); synchronous.</summary>
    /// <param name="dataLayer">Must be null: a client has no named data layers.</param>
    /// <returns>A new remote ObjectSpace.</returns>
    /// <exception cref="SpoObjectSpaceException">A named data layer was supplied (<c>SPO1216</c>) or the host requires asynchronous calls (<c>SPO1091</c>).</exception>
    public ISpoObjectSpace CreateObjectSpace(string? dataLayer = null) => Open(new SpoMiddleTierObjectSpaceOptions(), dataLayer);

    /// <summary>Creates a remote ObjectSpace for the caller without selecting companies.</summary>
    /// <param name="options">The ObjectSpace options. The server supplies the execution context.</param>
    /// <param name="dataLayer">The default layer, specified as null.</param>
    /// <returns>A new remote ObjectSpace.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="SpoObjectSpaceException">A named data layer or a caller-provided execution context was supplied
    /// (<c>SPO1216</c>), or the host requires asynchronous calls (<c>SPO1091</c>).</exception>
    public ISpoObjectSpace CreateObjectSpace(SpoObjectSpaceOptions options, string? dataLayer = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Open(new SpoMiddleTierObjectSpaceOptions { ObjectSpace = options }, dataLayer);
    }

#pragma warning restore RS0026

#pragma warning disable RS0026, RS0027 // as ISpoObjectSpaceFactory (card P1.F5b.7)
    /// <summary>Creates a non-persistent ObjectSpace; it lives on the client and never calls the server (card P1.F5b.7).</summary>
    /// <param name="link">The ObjectSpace to read through, or null for one that holds only the objects created in it.</param>
    /// <returns>A new non-persistent ObjectSpace.</returns>
    /// <remarks>Without a link it has no database and the empty execution context; a client model in tenant or company mode needs the context form.</remarks>
    public ISpoObjectSpace CreateNonPersistentObjectSpace(ISpoObjectSpace? link = null) =>
        link is null ? core.Model.CreateNonPersistentObjectSpace() : link.CreateNonPersistentObjectSpace();

    /// <summary>Creates a non-persistent ObjectSpace with no link for an execution context; it never calls the server.</summary>
    /// <param name="context">The execution context the ObjectSpace keeps.</param>
    /// <param name="dataLayer">Must be null: a client has no named data layers.</param>
    /// <returns>A new non-persistent ObjectSpace.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    /// <exception cref="SpoObjectSpaceException">A named data layer was supplied (<c>SPO1216</c>).</exception>
    public ISpoObjectSpace CreateNonPersistentObjectSpace(ISpoExecutionContext context, string? dataLayer = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (dataLayer is not null)
            throw Refused("a named data layer");
        return core.Model.CreateNonPersistentObjectSpace(context);
    }
#pragma warning restore RS0026, RS0027

    /// <summary>Creates an ObjectSpace for the companies in <paramref name="options"/>; synchronous (desktop; <c>SPO1091</c> on a browser or a phone).</summary>
    /// <param name="options">The companies and ObjectSpace options.</param>
    /// <returns>A new remote ObjectSpace.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="SpoObjectSpaceException">A caller-provided execution context was supplied (<c>SPO1216</c>)
    /// or the host requires asynchronous calls (<c>SPO1091</c>).</exception>
    public ISpoObjectSpace CreateObjectSpace(SpoMiddleTierObjectSpaceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Open(options, null);
    }

    /// <summary>Creates an ObjectSpace for the caller and the companies in <paramref name="options"/>.</summary>
    /// <param name="options">The companies (from the list the server's identity allows) and ObjectSpace options; null for none.</param>
    /// <param name="cancellationToken">Cancels the session call.</param>
    /// <returns>A new remote ObjectSpace.</returns>
    /// <exception cref="SpoObjectSpaceException">A caller-provided execution context was supplied (<c>SPO1216</c>).</exception>
    public async ValueTask<ISpoObjectSpace> CreateObjectSpaceAsync(SpoMiddleTierObjectSpaceOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new SpoMiddleTierObjectSpaceOptions();
        return await SpoObjectSpace.OpenRemoteAsync(true, core.Model, Operations(options.CompanyIds), options.CompanyIds, options.ObjectSpace, core.AsyncOnlyHost,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asks the server what became of a commit whose answer was lost, by the <see cref="Frelis.SPO.Core.ObjectSpace.SpoCommitUncertainException.RequestId"/> of the exception.</summary>
    /// <param name="requestId">The request ID.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether the commit happened. An unseen request still within the request log retention period can be
    /// voided by this call, after which that request cannot commit.</returns>
    /// <exception cref="SpoMiddleTierClientException">The server refused the request, for example when the request ID has
    /// expired and its outcome is unavailable (<c>SPO1239</c>).</exception>
    public async ValueTask<SpoCommitOutcome> GetCommitOutcomeAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        var outcome = await Operations([]).OutcomeAsync(true, requestId, cancellationToken).ConfigureAwait(false);
        return outcome.Status switch
        {
            SpoRemoteOutcomeStatus.Committed => SpoCommitOutcome.Committed,
            SpoRemoteOutcomeStatus.NotCommitted => SpoCommitOutcome.NotCommitted,
            _ => SpoCommitOutcome.Voided,
        };
    }

    /// <summary>
    /// Asks the server for a read-only permission snapshot of the caller for <paramref name="companyIds"/> (D-178 (3), card P1.F14.16).
    /// </summary>
    /// <param name="companyIds">The company selection (the first ID is the current company); null or empty outside company mode.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>
    /// A snapshot of the caller's permissions per exposed class, protected fields, and named operations at the tenant's security version.
    /// Cached for the bearer token and company selection within the current factory. A response carrying a different
    /// security version, a <c>401</c> or <c>403</c> response, or a request for permissions under another token or company
    /// selection clears that snapshot.
    /// </returns>
    /// <remarks>
    /// Experimental (D-64). The snapshot is a hint for the user interface, never a security boundary: the server still decides every request, row, and field.
    /// </remarks>
    public ValueTask<SpoPermissionSnapshot> GetPermissionsAsync(IReadOnlyList<Guid>? companyIds = null, CancellationToken cancellationToken = default) =>
        Operations(companyIds ?? []).GetPermissionsAsync(cancellationToken);

    /// <summary>Pings the server now (card P1.F26.44, D-185): the anonymous <c>GET</c> ping route, no token and no body.</summary>
    /// <param name="dataLayer">Must be null: a client has no named data layers.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>Available when the server answers <c>200</c>. <c>SPO1244</c> when it cannot be reached (or answers something that is not the ping); <c>SPO1352</c> when it answers <c>503</c>, the server up and its database down.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    /// <exception cref="SpoObjectSpaceException">A named data layer was supplied (<c>SPO1216</c>).</exception>
    /// <remarks>
    /// The result is shared with the monitor: a check in flight is joined, and a started monitor takes the result as a real call. It holds the code only, no address
    /// or message. The check is bounded by <see cref="SpoAvailabilityOptions.CheckTimeout"/> of <see cref="SpoMiddleTierClientOptions.Availability"/>.
    /// </remarks>
    public Task<SpoAvailabilityResult> CheckAvailabilityAsync(string? dataLayer = null, CancellationToken cancellationToken = default)
    {
        if (dataLayer is not null)
            throw Refused("a named data layer");
        return core.Monitor.CheckAsync(cancellationToken);
    }

    /// <summary>The availability monitor of the server (card P1.F26.44, D-185); one per client, shared by every scope.</summary>
    /// <param name="dataLayer">Must be null: a client has no named data layers.</param>
    /// <returns>The monitor. It does nothing until <see cref="ISpoAvailabilityMonitor.Start"/>. A client app starts while the server is down: start the monitor and it reports the retries and the state. Real calls feed it: a call that finds the server unreachable starts the retries at once, a successful one ends them. It is stopped when the client is disposed with its container, not with the scoped factory.</returns>
    /// <exception cref="SpoObjectSpaceException">A named data layer was supplied (<c>SPO1216</c>).</exception>
    public ISpoAvailabilityMonitor Availability(string? dataLayer = null)
    {
        if (dataLayer is not null)
            throw Refused("a named data layer");
        return core.Monitor;
    }

    /// <inheritdoc />
    ISpoObjectSpace ISpoObjectSpaceFactory.CreateSystemObjectSpace(string reason, string? dataLayer) => throw Refused("CreateSystemObjectSpace");

    /// <inheritdoc />
    ISpoObjectSpace ISpoObjectSpaceFactory.CreateSystemObjectSpace(string reason, string? dataLayer, string targetKey) => throw Refused("CreateSystemObjectSpace");

    /// <inheritdoc />
    ISpoObjectSpace ISpoObjectSpaceFactory.CreateSystemObjectSpace(string reason, SpoTenantScope scope, string? dataLayer) => throw Refused("CreateSystemObjectSpace");

    /// <inheritdoc />
    void ISpoObjectSpaceFactory.Activate() => throw SpoRemoteProvider.NoDatabase();

    /// <inheritdoc />
    Task ISpoObjectSpaceFactory.ActivateAsync(CancellationToken cancellationToken) => throw SpoRemoteProvider.NoDatabase();

    /// <inheritdoc />
    void ISpoObjectSpaceFactory.Activate(string? dataLayer, string targetKey) => throw SpoRemoteProvider.NoDatabase();

    /// <inheritdoc />
    Task ISpoObjectSpaceFactory.ActivateAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken) => throw SpoRemoteProvider.NoDatabase();

    /// <inheritdoc />
    void ISpoObjectSpaceFactory.Migrate(string? dataLayer) => throw SpoRemoteProvider.NoDatabase();

    /// <inheritdoc />
    Task ISpoObjectSpaceFactory.MigrateAsync(string? dataLayer, CancellationToken cancellationToken) => throw SpoRemoteProvider.NoDatabase();

    /// <inheritdoc />
    void ISpoObjectSpaceFactory.Migrate(string? dataLayer, string targetKey) => throw SpoRemoteProvider.NoDatabase();

    /// <inheritdoc />
    Task ISpoObjectSpaceFactory.MigrateAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken) => throw SpoRemoteProvider.NoDatabase();

    /// <inheritdoc />
    SpoMigrationStatus ISpoObjectSpaceFactory.GetMigrationStatus(string? dataLayer) => throw SpoRemoteProvider.NoDatabase();

    /// <inheritdoc />
    Task<SpoMigrationStatus> ISpoObjectSpaceFactory.GetMigrationStatusAsync(string? dataLayer, CancellationToken cancellationToken) => throw SpoRemoteProvider.NoDatabase();

    /// <inheritdoc />
    SpoMigrationStatus ISpoObjectSpaceFactory.GetMigrationStatus(string? dataLayer, string targetKey) => throw SpoRemoteProvider.NoDatabase();

    /// <inheritdoc />
    Task<SpoMigrationStatus> ISpoObjectSpaceFactory.GetMigrationStatusAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken) => throw SpoRemoteProvider.NoDatabase();

    /// <summary>Completes disposal of the scoped factory. The shared transport and monitor are owned by the service provider.</summary>
    public void Dispose()
    {
    }

    /// <summary>Completes disposal of the scoped factory asynchronously. The shared transport and monitor are owned by the service provider.</summary>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    internal RemoteOperations Operations(IReadOnlyList<Guid> companies) => new(core, scope, cache, permissions, companies);

    // The sync open runs the same code with async false, which never awaits (the seam's contract), so GetResult cannot block.
    private ISpoObjectSpace Open(SpoMiddleTierObjectSpaceOptions options, string? dataLayer)
    {
        if (dataLayer is not null)
            throw Refused("a named data layer");
        return SpoObjectSpace.OpenRemoteAsync(false, core.Model, Operations(options.CompanyIds), options.CompanyIds, options.ObjectSpace, core.AsyncOnlyHost,
            CancellationToken.None).AsTask().GetAwaiter().GetResult();
    }

    private static SpoObjectSpaceException Refused(string member) =>
        new(SpoObjectSpaceException.RemoteRefused, CoreMessages.RemoteMemberRefused(member));
}
