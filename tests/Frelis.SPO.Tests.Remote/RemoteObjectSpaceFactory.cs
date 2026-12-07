using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// The factory a remote database gives a suite that builds its own data layer (card P1.F26.12b, the isolation matrix): every ObjectSpace a cell
/// opens is a middle-tier client's, served by a test server over the real database; the system ObjectSpaces, activation and migration, which a
/// suite uses as its oracle and setup and which no client can reach, go to a local factory of the same served definition.
/// </summary>
internal sealed class RemoteObjectSpaceFactory : ISpoObjectSpaceFactory
{
    private readonly RemoteServer server;
    private readonly ISpoObjectSpaceFactory local;

    public RemoteObjectSpaceFactory(SpoModelDefinition definition, Frelis.SPO.Tests.Conformance.ProviderDatabase database, Action<SpoDataLayerOptions>? configure,
        Action<Frelis.SPO.MiddleTier.SpoMiddleTierOptions>? expose = null)
    {
        var provider = database.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : database.ConnectionString;
        server = RemoteServer.Start(definition, provider, connectionString, configure, expose);
        try
        {
            // The oracle serves the same definition as the server, request log included, so either may create the schema first.
            var oracle = database.CreateProvider();
            local = SpoDataLayers.Create(d => d.Default(definition.WithRemoteRequestLog(), oracle, oracle.HasConnectionSource ? null : database.ConnectionString, configure));
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }

    /// <summary>The test server, for raw requests a hostile client could send.</summary>
    public RemoteServer Server => server;

    public IReadOnlyList<string> DataLayers => [];

    public ISpoObjectSpace CreateObjectSpace(string? dataLayer = null) => server.Open(context: null, options: null);

    public ISpoObjectSpace CreateObjectSpace(SpoObjectSpaceOptions options, string? dataLayer = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return server.Open(options.Context, options);
    }

    public ISpoObjectSpace CreateNonPersistentObjectSpace(ISpoObjectSpace? link = null) => link is null ? local.CreateNonPersistentObjectSpace() : link.CreateNonPersistentObjectSpace();

    public ISpoObjectSpace CreateNonPersistentObjectSpace(ISpoExecutionContext context, string? dataLayer = null) => local.CreateNonPersistentObjectSpace(context, dataLayer);

    public ISpoObjectSpace CreateSystemObjectSpace(string reason, string? dataLayer = null) => local.CreateSystemObjectSpace(reason, dataLayer);

    public ISpoObjectSpace CreateSystemObjectSpace(string reason, string? dataLayer, string targetKey) => local.CreateSystemObjectSpace(reason, dataLayer, targetKey);

    public ISpoObjectSpace CreateSystemObjectSpace(string reason, SpoTenantScope scope, string? dataLayer = null) => local.CreateSystemObjectSpace(reason, scope, dataLayer);

    public void Activate() => local.Activate();

    public Task ActivateAsync(CancellationToken cancellationToken = default) => local.ActivateAsync(cancellationToken);

    public void Activate(string? dataLayer, string targetKey) => local.Activate(dataLayer, targetKey);

    public Task ActivateAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken = default) => local.ActivateAsync(dataLayer, targetKey, cancellationToken);

    public void Migrate(string? dataLayer = null) => local.Migrate(dataLayer);

    public Task MigrateAsync(string? dataLayer = null, CancellationToken cancellationToken = default) => local.MigrateAsync(dataLayer, cancellationToken);

    public void Migrate(string? dataLayer, string targetKey) => local.Migrate(dataLayer, targetKey);

    public Task MigrateAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken = default) => local.MigrateAsync(dataLayer, targetKey, cancellationToken);

    public SpoMigrationStatus GetMigrationStatus(string? dataLayer = null) => local.GetMigrationStatus(dataLayer);

    public Task<SpoMigrationStatus> GetMigrationStatusAsync(string? dataLayer = null, CancellationToken cancellationToken = default) =>
        local.GetMigrationStatusAsync(dataLayer, cancellationToken);

    public SpoMigrationStatus GetMigrationStatus(string? dataLayer, string targetKey) => local.GetMigrationStatus(dataLayer, targetKey);

    public Task<SpoMigrationStatus> GetMigrationStatusAsync(string? dataLayer, string targetKey, CancellationToken cancellationToken = default) =>
        local.GetMigrationStatusAsync(dataLayer, targetKey, cancellationToken);

    public void Dispose()
    {
        server.Dispose();
        local.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
