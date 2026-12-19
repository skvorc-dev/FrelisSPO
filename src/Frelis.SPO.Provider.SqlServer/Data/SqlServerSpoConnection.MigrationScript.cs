using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Provider.SqlServer.Migrations;

namespace Frelis.SPO.Provider.SqlServer.Data;

internal sealed partial class SqlServerSpoConnection : IMigrationScriptConnection
{
    MigrationScriptSql IMigrationScriptConnection.ScriptSql => SqlServerMigrationRunner.ScriptSql(provider.Dialect);

    MigrationSchemaScript IMigrationScriptConnection.RenderSchemaScript(SchemaModel model, CancellationToken cancellationToken) =>
        SqlServerMigrationRunner.RenderScript(Connection, model, provider.Dialect, cancellationToken, Trace);

    string IMigrationScriptConnection.CreateScriptUpdateTable(SchemaTable table) => provider.Dialect.RenderCreateTable(table);
}
