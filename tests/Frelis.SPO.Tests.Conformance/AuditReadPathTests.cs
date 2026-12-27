using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Conformance tests for level Reads B: Log mode (never fails read, flushes on dispose), GetByKey, Streaming,
/// and raw SQL read auditing &amp; fail-closed Tables requirement (D-92, card P1.F15.9).
/// </summary>
public abstract class AuditReadPathTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private long Count(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    [ConformanceFact]
    public async Task GetByKeyStreamAndRawSqlReadsFollowLevelReadsRules()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditReadsModule>()
            .UseAudit(SpoAuditLevel.Basic, o => o.NoSeals())
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await factory.ActivateAsync();
        var ctx = SpoExecutionContext.Create(b => b.UserId = "nurse");

        Guid p1Id;
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var p1 = space.CreateObject<AuditPatient>();
            p1.Code = "P-1";
            var p2 = space.CreateObject<AuditPatient>();
            p2.Code = "P-2";
            var n = space.CreateObject<AuditNonReadItem>();
            n.Title = "Item-1";
            await space.CommitChangesAsync();
            p1Id = p1.Id;
        }

        // 1. Fresh GetObjectByKey writes 1 get-by-key row; second call in same space is an identity-map hit (0 new rows).
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var loaded = await space.GetObjectByKeyAsync<AuditPatient>(p1Id);
            Assert.NotNull(loaded);
            Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" = 'get-by-key'"));

            var hit = await space.GetObjectByKeyAsync<AuditPatient>(p1Id);
            Assert.Same(loaded, hit);
            Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" = 'get-by-key'"));
        }

        // A row read by key inside a block, with or without a lock, is a read like any other: for a fresh object and for a tracked one.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            await space.ExecuteInTransactionAsync(async _ =>
            {
                Assert.NotNull(await space.GetForUpdateAsync<AuditPatient>(p1Id, SpoLockMode.None));
                Assert.NotNull(await space.GetForUpdateAsync<AuditPatient>(p1Id, SpoLockMode.None));
            });
        }
        Assert.Equal(3L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" = 'get-by-key'"));

        // 2. Streaming writes a zero-row start before the query and an end with final count = 2.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var streamed = 0;
            await foreach (var _ in space.Query<AuditPatient>().AsAsyncEnumerable())
                streamed++;
            Assert.Equal(2, streamed);
        }
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE (\"filter_text\" = 'stream' OR \"filter_text\" LIKE 'stream: %') AND \"row_count\" = 2"));
        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE 'stream-start%' AND \"row_count\" = 0"));
        Assert.Equal(2L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE 'stream%'"));

        // 3. Raw SQL read WITHOUT Tables on a model with a Reads-level class -> SPO1384 before any SQL.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
                space.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Table<AuditPatient>()}").ToListAsync());
            Assert.Equal(SpoObjectSpaceException.RawReadTablesRequired, ex.Code);

            // Raw SQL read naming the Reads-level table writes 1 raw-read entry with hash and zero keys.
            var rawRows = await space.SqlQuery<int>(
                $"SELECT COUNT(*) FROM {SpoSql.Table<AuditPatient>()}",
                new SpoSqlOptions
                {
                    Tables = [typeof(AuditPatient)],
                    AcceptNotEnforcedReadOnly = true,
                    Reason = "ops-count",
                }).ToListAsync();
            Assert.Single(rawRows);

            // Raw SQL read naming only an unaudited (Values) table writes 0 read entries.
            var beforeUnaudited = Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\"");
            _ = await space.SqlQuery<int>(
                $"SELECT COUNT(*) FROM {SpoSql.Table<AuditNonReadItem>()}",
                new SpoSqlOptions
                {
                    Tables = [typeof(AuditNonReadItem)],
                    AcceptNotEnforcedReadOnly = true,
                }).ToListAsync();
            Assert.Equal(beforeUnaudited, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\""));
        }

        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE 'raw-read: hash=%'"));
    }

    private const string ByKey = $"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" = 'get-by-key'";

    private async Task<ISpoObjectSpaceFactory> ReadsFactoryAsync<TModule>() where TModule : Frelis.SPO.Abstractions.Modules.ISpoModule, new()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder().AddModule<TModule>().UseAudit(SpoAuditLevel.Reads, o => o.NoSeals()).Define();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await factory.ActivateAsync();
        return factory;
    }

    private static SpoObjectSpaceOptions Nurse() => new() { Context = SpoExecutionContext.Create(b => b.UserId = "nurse") };

    [ConformanceFact]
    public async Task GetObjectWritesTheEntryOfAReadByKeyWhenItReadsTheRowAgain()
    {
        using var factory = await ReadsFactoryAsync<AuditReadsModule>();
        using var owner = factory.CreateObjectSpace(Nurse());
        var patient = owner.CreateObject<AuditPatient>();
        patient.Code = "P-1";
        await owner.CommitChangesAsync();

        // Tracked here and copied from the parent: no read of the database, no entry.
        Assert.Same(patient, owner.GetObject(patient));
        using (var child = owner.CreateNestedObjectSpace())
            Assert.NotNull(child.GetObject(patient));
        Assert.Equal(0L, Count(ByKey));

        using (var space = factory.CreateObjectSpace(Nurse()))
        {
            var mine = space.GetObject(patient);
            Assert.Same(mine, space.GetObject(patient));
        }
        Assert.Equal(1L, Count(ByKey));
        using (var space = factory.CreateObjectSpace(Nurse()))
            Assert.NotNull(await space.GetObjectAsync(patient));
        Assert.Equal(2L, Count(ByKey));

        Db.Execute($"DROP TABLE \"{AuditTables.ReadName}\"");
        using (var space = factory.CreateObjectSpace(Nurse()))
            Assert.ThrowsAny<Exception>(() => space.GetObject(patient));
        using (var space = factory.CreateObjectSpace(Nurse()))
            await Assert.ThrowsAnyAsync<Exception>(() => space.GetObjectAsync(patient));
    }

    [ConformanceFact]
    public async Task ViewRowsReadByKeysWriteOneEntryWithTheirCount()
    {
        using var factory = await ReadsFactoryAsync<ViewQueryModule>();
        using (var seed = factory.CreateObjectSpace(Nurse()))
        {
            foreach (var id in new[] { 1, 2 })
                seed.CreateObject<VqInvoice>(id).Number = "INV-" + id;
            await seed.CommitChangesAsync();
        }
        SpoKeyValue[] keys = [new(1), new(2), new(1), new(999)];

        using (var space = factory.CreateObjectSpace(Nurse()))
        {
            Assert.Empty(space.GetObjectsByKey<VqInvoiceView>([new SpoKeyValue(999)]));
            Assert.Empty(space.GetObjectsByKey<VqInvoiceView>([]));
            Assert.Equal(0L, Count(ByKey));
            Assert.Equal(3, space.GetObjectsByKey<VqInvoiceView>(keys).Count);
            Assert.Equal(1L, Count(ByKey));
            Assert.Equal(3, (await space.GetObjectsByKeyAsync<VqInvoiceView>(keys)).Count);
            Assert.Equal(2L, Count(ByKey));
        }
        Assert.Equal(2L, Count(ByKey + " AND \"row_count\" = 2"));

        Db.Execute($"DROP TABLE \"{AuditTables.ReadName}\"");
        using (var space = factory.CreateObjectSpace(Nurse()))
            Assert.ThrowsAny<Exception>(() => space.GetObjectsByKey<VqInvoiceView>(keys));
        using (var space = factory.CreateObjectSpace(Nurse()))
            await Assert.ThrowsAnyAsync<Exception>(() => space.GetObjectsByKeyAsync<VqInvoiceView>(keys));
    }

    [ConformanceFact]
    public async Task LogModeBuffersReadsAndFlushesOnDispose()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditReadsModule>()
            .UseAudit(SpoAuditLevel.Basic, o => o.ReadAuditFailure(SpoAuditFailure.Log).NoSeals())
            .Define();
        var ctx = SpoExecutionContext.Create(b => b.UserId = "nurse");

        using (var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString)))
        {
            await factory.ActivateAsync();
            using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
            {
                var p = space.CreateObject<AuditPatient>();
                p.Code = "LOG-1";
                await space.CommitChangesAsync();
            }

            using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
            {
                var rows = space.Query<AuditPatient>().ToList();
                Assert.Single(rows);
            }
        } // Dispose flushes the ReadAuditChannel!

        Assert.True(Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\"") >= 1);
    }
}
