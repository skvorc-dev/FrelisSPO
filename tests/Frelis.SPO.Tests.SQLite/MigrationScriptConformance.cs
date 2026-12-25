using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class MigrationScriptTests(SqliteFixture fixture) : Conformance.MigrationScriptTests(fixture), IClassFixture<SqliteFixture>;
public sealed class MigrationScriptTenantTests(SqliteFixture fixture) : Conformance.MigrationScriptTenantTests(fixture), IClassFixture<SqliteFixture>;
public sealed class MigrationScriptUpdateStepTests(SqliteFixture fixture) : Conformance.MigrationScriptUpdateStepTests(fixture), IClassFixture<SqliteFixture>;

public sealed class SqliteMigrationScriptFileTests
{
    [Fact]
    public async Task ScriptUsesTheNamedLayerWithoutCreatingItsFileOrRunningItsConnectionHookForAMissingFile()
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
            // D-57: the hook runs on every connection the provider opens, so reading an existing catalog sees the application's registrations.
            Assert.True(hooked > afterMigrate);
        }
        finally
        {
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
                File.Delete(file);
        }
    }
}
