using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class MigrationScriptTests(SqliteFixture fixture) : Conformance.MigrationScriptTests(fixture), IClassFixture<SqliteFixture>;

public sealed class SqliteMigrationScriptFileTests
{
    [Fact]
    public async Task ScriptUsesTheNamedLayerWithoutCreatingItsFileOrRunningItsConnectionHook()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spo-migration-export-{Guid.NewGuid():N}.sqlite");
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        var hooked = 0;
        var definition = new SpoModelBuilder().AddModule<VmChainV1Module>().Define();
        using var factory = SpoDataLayers.Create(layers => layers
            .Default(definition, new SqliteProvider(), "Data Source=:memory:")
            .Add("export", definition, options => options.UseSqlite(connectionString, provider => provider.OnConnectionOpened(_ => hooked++))));

        try
        {
            var script = await factory.GenerateMigrationScriptAsync("export");
            Assert.False(script.IsEmpty);
            Assert.False(File.Exists(path));
            Assert.Equal(0, hooked);
            factory.Migrate("export");
            Assert.True(File.Exists(path));
            var afterMigrate = hooked;
            Assert.True(afterMigrate > 0);
            Assert.True(factory.GenerateMigrationScript("export").IsEmpty);
            Assert.Equal(afterMigrate, hooked);
        }
        finally
        {
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
                File.Delete(file);
        }
    }
}
