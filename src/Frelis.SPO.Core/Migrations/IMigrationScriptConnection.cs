using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Provider-specific SQL generation that performs only catalog and history reads on its connection.</summary>
internal interface IMigrationScriptConnection
{
    MigrationScriptSql ScriptSql { get; }

    MigrationSchemaScript RenderSchemaScript(SchemaModel model, CancellationToken cancellationToken);

    string CreateScriptUpdateTable(SchemaTable table);
}
