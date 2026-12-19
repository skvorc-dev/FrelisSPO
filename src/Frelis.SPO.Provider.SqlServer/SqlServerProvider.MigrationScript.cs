using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Provider.SqlServer.Data;

namespace Frelis.SPO.Provider.SqlServer;

public sealed partial class SqlServerProvider : IMigrationScriptConnectionSource
{
    ISpoConnection IMigrationScriptConnectionSource.OpenForMigrationScript(string? connectionString) =>
        new SqlServerSpoConnection(this, OpenConnection(runHook: false));

    async ValueTask<ISpoConnection> IMigrationScriptConnectionSource.OpenForMigrationScriptAsync(
        string? connectionString, CancellationToken cancellationToken) =>
        new SqlServerSpoConnection(this, await OpenConnectionAsync(cancellationToken, runHook: false).ConfigureAwait(false));
}
