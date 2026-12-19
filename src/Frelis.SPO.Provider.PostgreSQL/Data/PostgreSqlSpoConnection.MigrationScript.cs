using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Provider.PostgreSQL.Migrations;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Data;

internal sealed partial class PostgreSqlSpoConnection : IMigrationScriptConnection
{
    MigrationScriptSql IMigrationScriptConnection.ScriptSql => PostgreSqlMigrationRunner.ScriptSql;

    MigrationSchemaScript IMigrationScriptConnection.RenderSchemaScript(SchemaModel model, CancellationToken cancellationToken) =>
        PostgreSqlMigrationRunner.RenderScript(Connection, model, cancellationToken, Trace);

    string IMigrationScriptConnection.CreateScriptUpdateTable(SchemaTable table) => PostgreSqlDialect.Instance.RenderCreateTable(table);
}
