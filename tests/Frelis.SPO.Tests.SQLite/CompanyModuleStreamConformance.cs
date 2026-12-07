using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The two-module application in company mode on SQLite (card P1.F9.12).</summary>
public sealed class CompanyModuleStreamTests(SqliteFixture fixture) : Conformance.CompanyModuleStreamTests(fixture), IClassFixture<SqliteFixture>
{
    // The call the card names: the factory's status, on the data layer of a two-module application in tenant and company mode.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetMigrationStatusAsyncOfTheFactoryReportsEachStream(bool tenantMode)
    {
        var releases = Ship();
        Db.ApplyMigrations(Old(releases, tenantMode));
        var release = Mode(Both(), tenantMode).UseSchemaMode(SpoSchemaMode.Migrate)
            .UseMigrations([releases.Parties1, releases.Parties2, releases.Orders1]).Define();
        await using var factory = SpoDataLayers.Create(d => d.Default(release, o => o.UseSqlite(Db.ConnectionString)));

        var status = await factory.GetMigrationStatusAsync();

        Assert.Equal(SpoMigrationState.Pending, status.State);
        Assert.Equal(1, status.Streams.Single(static s => s.Stream == CompanyPartiesModule.Id).PendingCount);
        Assert.Equal(1, status.Streams.Single(static s => s.Stream == CompanyOrdersModule.Id).PendingCount);
    }
}
