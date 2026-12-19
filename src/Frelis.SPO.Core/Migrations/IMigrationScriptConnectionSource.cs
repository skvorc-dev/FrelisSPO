using Frelis.SPO.Abstractions.Providers;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Opens a connection for script generation without activating or configuring the database.</summary>
internal interface IMigrationScriptConnectionSource
{
    ISpoConnection OpenForMigrationScript(string? connectionString);

    ValueTask<ISpoConnection> OpenForMigrationScriptAsync(string? connectionString, CancellationToken cancellationToken);
}
