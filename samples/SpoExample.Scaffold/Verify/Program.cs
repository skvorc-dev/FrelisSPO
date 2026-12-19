using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Microsoft.Data.Sqlite;
using Scaffolded;

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: SpoExample.Scaffold.Verify DATABASE.sqlite");
    return 2;
}

var connectionString = new SqliteConnectionStringBuilder
{
    DataSource = Path.GetFullPath(args[0]), Mode = SqliteOpenMode.ReadWrite,
}.ToString();
var provider = new SqliteProvider();
var builder = ScaffoldModule.Configure(new SpoModelBuilder()).UseSchemaMode(SpoSchemaMode.CheckOnly);
var snapshot = builder.Build(provider).ExportSchemaSnapshot();
builder.UseBaseline(new SpoBaselineRegistration("app", 1, "Existing database", snapshot));
using var factory = SpoDataLayers.Create(layers => layers.Default(builder.Define(), provider, connectionString));
factory.Activate();
Console.WriteLine("CheckOnly verified the generated model against the existing database.");
return 0;
