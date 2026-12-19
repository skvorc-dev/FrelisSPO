using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Provider.SQLite.Migrations;
using Frelis.SPO.Provider.SQLite.Sql;

namespace Frelis.SPO.Provider.SQLite.Data;

internal sealed partial class SqliteSpoConnection : IMigrationScriptConnection
{
    MigrationScriptSql IMigrationScriptConnection.ScriptSql => SqliteMigrationRunner.ScriptSql;

    MigrationSchemaScript IMigrationScriptConnection.RenderSchemaScript(SchemaModel model, CancellationToken cancellationToken) =>
        SqliteMigrationRunner.RenderScript(connection, model, cancellationToken, Trace);

    string IMigrationScriptConnection.CreateScriptUpdateTable(SchemaTable table) => SqliteDialect.Instance.RenderCreateTable(table);
}
