using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000a01")]
public partial class RqItem : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class RqModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RqItem.SpoMetadata];
}

/// <summary>The middle tier's request log table (card P1.F26.9) on SQLite: only on opt-in, created by the schema or by its own stream, checked like any system table.</summary>
public sealed class RequestTableTests : IDisposable
{
    private readonly SqliteDatabase db = new();

    public void Dispose() => db.Dispose();

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoModelBuilder Builder(bool requestLog)
    {
        var builder = new SpoModelBuilder().AddModule<RqModule>().UseTablePrefix("app_");
        return requestLog ? builder.UseRemoteRequestLog() : builder;
    }

    [Fact]
    public void OnlyAModelThatOptsInHasTheTableAndItsStreamAndTheFingerprintStaysTheSame()
    {
        var plain = Builder(false).Build(new SqliteProvider());
        var logged = Builder(true).Build(new SqliteProvider());

        Assert.Null(plain.RequestTable);
        Assert.DoesNotContain(plain.Schema.Tables, t => t.Name.EndsWith(RequestTable.Name, StringComparison.Ordinal));
        Assert.DoesNotContain(RequestTable.Stream, plain.Streams);
        Assert.Equal("app_spo_requests", logged.RequestTable!.Name);
        Assert.Equal([RequestTable.TenantId, RequestTable.UserId, RequestTable.RequestId], logged.RequestTable.PrimaryKey);
        Assert.Contains(RequestTable.Stream, logged.Streams);
        Assert.Equal(SpoModelFingerprint.Of(Builder(false).Define()), SpoModelFingerprint.Of(Builder(true).Define()));
    }

    [Fact]
    public void CreateOrCheckCreatesTheTableAndCheckOnlyAcceptsIt()
    {
        using (db.OpenObjectSpace(Builder(true).Build(new SqliteProvider())))
        {
        }
        Assert.Contains("app_spo_requests", db.TableNames());

        using (db.OpenObjectSpace(Builder(true).UseSchemaMode(SpoSchemaMode.CheckOnly).Build(new SqliteProvider())))
        {
        }
    }

    [Fact]
    public void ItsOwnStreamCreatesTheTableAsTheModelHasIt()
    {
        var app = new SpoMigrationRegistration("app", 1, "M1", new Ops(m =>
        {
            var table = new SpoModelBuilder().AddModule<RqModule>().Build(new SqliteProvider()).Schema.Tables.Single(t => t.Name == "RqItem");
            m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
            {
                MaxLength = c.MaxLength,
                Format = c.StorageType == SpoStorageType.Guid ? c.GuidFormat.ToString() : null,
            }), table.PrimaryKey);
        }), null, false);
        var model = Builder(true).UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([app]).Build(new SqliteProvider());

        Assert.Contains(model.MigrationPlan.Migrations, m => m.Stream == RequestTable.Stream && m.Version == 1);
        SpoMigrationVerifier.ReplayMatchesModel(model, db.ConnectionString);
    }
}
