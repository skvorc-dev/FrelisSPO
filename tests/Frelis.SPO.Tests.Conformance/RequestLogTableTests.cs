using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000b01")]
public partial class RqLogItem : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class RqLogModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RqLogItem.SpoMetadata];
}

/// <summary>
/// The middle tier's request log table <c>spo_requests</c> (cards P1.F26.9 and P1.F26.12a) on every provider: created by the schema and checked
/// like any system table, written and read by key as the commit and <c>outcome</c> routes do, purged by age as the purge does, and created by its
/// own migration stream exactly as the model has it.
/// </summary>
public abstract class RequestLogTableTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Table = "app_spo_requests";
    private static readonly string User = new('a', 64); // the lowercase hex SHA-256 of a user id, as the middle tier stores it
    private static readonly string Hash = new('b', 64);

    private SpoModel Model(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck, IEnumerable<SpoMigrationRegistration>? migrations = null)
    {
        var builder = new SpoModelBuilder().AddModule<RqLogModule>().UseTablePrefix("app_").UseRemoteRequestLog().UseSchemaMode(mode);
        return (migrations is null ? builder : builder.UseMigrations(migrations)).Build(NewProvider());
    }

    private string? ConnectionStringForReplay() => NewProvider().HasConnectionSource ? null : Db.ConnectionString;

    [ConformanceFact]
    public void CreateOrCheckCreatesTheTableWithItsColumnsAndKeyAndCheckOnlyAcceptsIt()
    {
        var model = Model();
        using (Open(model))
        {
        }

        Assert.Contains(Table, Db.TableNames());
        Assert.Equal(model.RequestTable!.Columns.Select(static c => c.Name), Db.ColumnNames(Table));
        Assert.Equal(RequestTable.TenantId, Db.PrimaryKeyColumn(Table));
        Assert.Equal("TEXT", Db.ColumnType(Table, RequestTable.UserId));
        Assert.Equal(RequestTable.UserIdLength, Db.ColumnLength(Table, RequestTable.UserId) ?? RequestTable.UserIdLength);

        using (Open(Model(SpoSchemaMode.CheckOnly)))
        {
        }
    }

    [ConformanceFact]
    public async Task AMarkerTimeIsWholeMicrosecondsAlsoBehindAProviderThatHidesItsPrecision()
    {
        // Card P1.F26.24: the wrapper hides the provider's precision from the model, whose own stamps are then not cut; the marker's time still is,
        // so a PostgreSQL or SQL Server commit does not fail with SPO1022 on the server's own row.
        var clock = new FakeTime(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_567));
        var model = new SpoModelBuilder().AddModule<RqLogModule>().UseTablePrefix("app_").UseRemoteRequestLog().UseTimeProvider(clock)
            .Build(new CommitFaultProvider(NewProvider()));
        using var opened = Open(model);
        var space = (SpoObjectSpace)opened;

        var now = space.RequestLogNow;

        Assert.Equal((0L, DateTimeKind.Utc), (now.Ticks % TimeSpan.TicksPerMicrosecond, now.Kind));
        Assert.Equal(clock.Now.UtcDateTime.AddTicks(-7), now);
        await space.RunOnRequestLogAsync(true, true, async (connection, transaction, ct) =>
        {
            await connection.InsertAsync(transaction!, model.RequestTable!, [Guid.Empty, User, Guid.CreateVersion7(), RequestTable.Void, null, now, null, null, null], ct);
            return 0;
        }, default);
    }

    [ConformanceFact]
    public async Task MarkersAreWrittenAndReadByKeyAKeyIsWrittenOnceAndThePurgeRemovesOnlyOldOnes()
    {
        var model = Model();
        var table = model.RequestTable!;
        using var opened = Open(model);
        var space = (SpoObjectSpace)opened;
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var (committed, voided) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        // The void marker takes its time as the routes do: from the model's clock, cut to what the database stores (SPO1022 otherwise).
        await space.RunOnRequestLogAsync(true, true, async (connection, transaction, ct) =>
        {
            await connection.InsertAsync(transaction!, table, [Guid.Empty, User, committed, RequestTable.Committed, Hash, old, "[]", null, null], ct);
            await connection.InsertAsync(transaction!, table, [Guid.Empty, User, voided, RequestTable.Void, null, space.RequestLogNow, null, null, null], ct);
            return 0;
        }, default);

        var row = await space.RunOnRequestLogAsync(true, false, (connection, _, ct) => connection.ReadRowAsync(table, new SpoKeyValue(Guid.Empty, User, committed), ct), default);
        Assert.NotNull(row);
        Assert.Equal(RequestTable.Committed, Convert.ToInt32(row[3], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Hash, row[4]);
        Assert.Equal("[]", row[6]);
        Assert.Null(await space.RunOnRequestLogAsync(true, false, (connection, _, ct) => connection.ReadRowAsync(table, new SpoKeyValue(Guid.Empty, User, Guid.CreateVersion7()), ct), default));

        // The key is the idempotency of a request id: a second marker for it fails, and the commit that writes it rolls back.
        await Assert.ThrowsAnyAsync<Exception>(() => space.RunOnRequestLogAsync(true, true, async (connection, transaction, ct) =>
        {
            await connection.InsertAsync(transaction!, table, [Guid.Empty, User, committed, RequestTable.Void, null, old, null, null, null], ct);
            return 0;
        }, default));

        // The purge's statements: the oldest first by creation time, then a delete by the three key columns.
        var query = new SpoQuery(table, new SpoComparisonPredicate(RequestTable.Created, SpoComparisonOperator.LessThan, old.AddDays(1)),
            [new SpoOrdering(RequestTable.Created, false)], null, 500, [RequestTable.TenantId, RequestTable.UserId, RequestTable.RequestId]);
        var removed = await space.RunOnRequestLogAsync(true, true, async (connection, transaction, ct) =>
        {
            var rows = await connection.QueryAsync(query, ct);
            foreach (var key in rows)
                await connection.DeleteAsync(transaction!, table, new SpoKeyValue(key[0]!, key[1]!, key[2]!), null, null, ct);
            return rows.Count;
        }, default);

        Assert.Equal(1, removed);
        var left = Assert.Single(Db.Rows($"SELECT \"{RequestTable.RequestId}\" FROM \"{Table}\""));
        Assert.Equal(voided, Db.ToGuid(left[0]!));
    }

    [ConformanceFact]
    public void ItsOwnStreamCreatesTheTableAsTheModelHasIt()
    {
        var app = new SpoMigrationRegistration("app", 1, "M1", new Ops(m =>
        {
            var table = new SpoModelBuilder().AddModule<RqLogModule>().Build(NewProvider()).Schema.Tables.Single(t => t.Name == "RqLogItem");
            m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
            {
                MaxLength = c.MaxLength,
                Format = c.StorageType == SpoStorageType.Guid ? c.GuidFormat.ToString() : null,
            }), table.PrimaryKey);
        }), null, false);
        var model = Model(SpoSchemaMode.Migrate, [app]);

        Assert.Contains(model.MigrationPlan.Migrations, m => m.Stream == RequestTable.Stream && m.Version == 1);
        SpoMigrationVerifier.ReplayMatchesModel(model, ConnectionStringForReplay());
    }

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }
}
