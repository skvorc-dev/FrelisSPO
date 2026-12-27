using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019b5c00-0010-7000-8000-000000000010")]
[SpoDataSubject]
[SpoCompanyOwned]
[SpoAudit(SpoAuditLevel.Reads)]
public sealed partial class CompanyReadRecord : SPOBaseObject
{
    [SpoField(1)]
    public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";

    [SpoField(2)]
    public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }

    [SpoField(3), SpoDelayed]
    public partial string? Detail { get; set; }
}

public sealed class CompanyReadAuditModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CompanyReadRecord.SpoMetadata];
}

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

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedLookupAuditsTheDatabaseReadOnceAndReusesParentCopies(bool useAsync)
    {
        using var factory = await ReadsFactoryAsync<AuditReadsModule>();
        using var owner = factory.CreateObjectSpace(Nurse());
        var patient = owner.CreateObject<AuditPatient>();
        patient.Code = "P-1";
        await owner.CommitChangesAsync();

        using (var child = owner.CreateNestedObjectSpace())
        {
            var copy = await Find(child);
            Assert.NotNull(copy);
            Assert.NotSame(patient, copy);
            Assert.Same(copy, await Find(child));
        }
        Assert.Equal(0L, Count(ByKey));

        using (var other = factory.CreateObjectSpace(Nurse()))
        using (var child = other.CreateNestedObjectSpace())
        {
            var loaded = await Find(child);
            Assert.NotNull(loaded);
            Assert.Same(loaded, await Find(child));
        }
        Assert.Equal(1L, Count(ByKey));

        async Task<AuditPatient?> Find(ISpoObjectSpace space) => useAsync
            ? await space.GetObjectByKeyAsync<AuditPatient>(patient.Id)
            : space.GetObjectByKey<AuditPatient>(patient.Id);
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

    private sealed class FixedReadRoot : ISpoTenantKeyProvider
    {
        private static readonly byte[] Key = [.. Enumerable.Range(81, 32).Select(static i => (byte)i)];
        public byte[]? GetRootKey(Guid tenantId) => (byte[])Key.Clone();
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult(GetRootKey(tenantId));
    }

    private sealed class AllowAuditRead : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(permission == SpoAuditPermission.Read);
    }

    private sealed class QueryCounterTrace : ISpoTrace
    {
        public int QueryCount;
        public bool IsActive => true;
        public void CommandStart(SpoTraceCommand command)
        {
            if (command.Sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
                Interlocked.Increment(ref QueryCount);
        }
        public void FirstRow(SpoTraceCommand command) { }
        public void CommandFinish(SpoTraceCommand command) { }
        public void Error(SpoTraceEvent @event, SpoTraceCommand? command, Type exceptionType) { }
        public void Message(SpoTraceEvent @event, string message) { }
        public void Reset() => Interlocked.Exchange(ref QueryCount, 0);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompanyScopedReadsRecordRowCompanyAcrossPathsAndActiveCompaniesWhenRowless(bool useAsync)
    {
        var trace = new QueryCounterTrace();
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<CompanyReadAuditModule>()
            .UseCompanyMode()
            .UseAudit(SpoAuditLevel.Reads, o => o.NoSeals())
            .UseTrace(trace)
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition,
            provider,
            provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedReadRoot());
                o.UseAuditAccess(new AllowAuditRead());
            }));
        await factory.ActivateAsync();

        var c1 = Guid.CreateVersion7();
        var c2 = Guid.CreateVersion7();
        var ctxC1 = SpoExecutionContext.Create(b => { b.UserId = "auditor-c1"; b.CurrentCompanyId = c1; b.ActiveCompanyIds.Add(c1); });
        var ctxC2 = SpoExecutionContext.Create(b => { b.UserId = "auditor-c2"; b.CurrentCompanyId = c2; b.ActiveCompanyIds.Add(c2); });
        var ctxBoth = SpoExecutionContext.Create(b => { b.UserId = "reader"; b.CurrentCompanyId = c1; b.ActiveCompanyIds.Add(c1); b.ActiveCompanyIds.Add(c2); });

        Guid idC1, idC2A, idC2B;
        using (var s1 = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxC1 }))
        {
            var r1 = s1.CreateObject<CompanyReadRecord>();
            r1.Code = "C1-1";
            r1.Email = "c1@example.com";
            r1.Detail = "detail-c1";
            s1.CommitChanges();
            idC1 = r1.Id;
        }
        using (var s2 = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxC2 }))
        {
            var r2a = s2.CreateObject<CompanyReadRecord>();
            r2a.Code = "C2-A";
            r2a.Email = "c2a@example.com";
            r2a.Detail = "detail-c2a";
            var r2b = s2.CreateObject<CompanyReadRecord>();
            r2b.Code = "C2-B";
            r2b.Email = "c2b@example.com";
            r2b.Detail = "detail-c2b";
            s2.CommitChanges();
            idC2A = r2a.Id;
            idC2B = r2b.Id;
        }

        // 1. Multi-company query returning rows from both C1 and C2 writes one entry per company with per-company counts and keys.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxBoth }))
        {
            trace.Reset();
            var all = useAsync
                ? await space.Query<CompanyReadRecord>().OrderBy(r => r.Code).ToListAsync()
                : space.Query<CompanyReadRecord>().OrderBy(r => r.Code).ToList();
            Assert.Equal(3, all.Count);
            Assert.Equal(1, trace.QueryCount); // company comes from the loaded row, no extra SELECT statement
        }

        using (var aud1 = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxC1 }))
        using (var aud2 = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxC2 }))
        {
            var readsC1 = useAsync
                ? await aud1.Audit.ReadsOfAsync<CompanyReadRecord>(new SpoKeyValue(idC1))
                : aud1.Audit.ReadsOf<CompanyReadRecord>(new SpoKeyValue(idC1));
            var readsC2 = useAsync
                ? await aud2.Audit.ReadsOfAsync<CompanyReadRecord>(new SpoKeyValue(idC2A))
                : aud2.Audit.ReadsOf<CompanyReadRecord>(new SpoKeyValue(idC2A));
            Assert.Single(readsC1);
            Assert.Equal(c1, readsC1[0].CompanyId);
            Assert.Equal(1, readsC1[0].RowCount);
            Assert.Single(readsC2);
            Assert.Equal(c2, readsC2[0].CompanyId);
            Assert.Equal(2, readsC2[0].RowCount);
            // C1's auditor must not see C2's reads.
            Assert.Empty(aud1.Audit.ReadsOf<CompanyReadRecord>(new SpoKeyValue(idC2A)));
        }

        // 2. Multi-company query returning only C2 rows (while CurrentCompanyId = C1) writes 1 entry stamped with C2.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxBoth }))
        {
            trace.Reset();
            var onlyC2 = useAsync
                ? await space.Query<CompanyReadRecord>().Where(r => r.Code == "C2-B").ToListAsync()
                : space.Query<CompanyReadRecord>().Where(r => r.Code == "C2-B").ToList();
            Assert.Single(onlyC2);
            Assert.Equal(1, trace.QueryCount);
        }
        using (var aud2 = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxC2 }))
        {
            var reads = aud2.Audit.ReadsOf<CompanyReadRecord>(new SpoKeyValue(idC2B));
            Assert.Equal(2, reads.Count);
            Assert.All(reads, r => Assert.Equal(c2, r.CompanyId));
        }

        // 3. GetObjectByKey, ReloadObject, LoadDelayed, and Stream on a C2 row while CurrentCompanyId = C1 stamp C2.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxBoth }))
        {
            var row = useAsync
                ? await space.GetObjectByKeyAsync<CompanyReadRecord>(new SpoKeyValue(idC2A))
                : space.GetObjectByKey<CompanyReadRecord>(new SpoKeyValue(idC2A));
            Assert.NotNull(row);
            if (useAsync)
                await space.ReloadObjectAsync(row!);
            else
                space.ReloadObject(row!);
            if (useAsync)
                await space.LoadDelayedAsync(row!, r => r.Detail);
            else
                space.LoadDelayed(row!, r => r.Detail);
        }
        using (var aud2 = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxC2 }))
        {
            var reads = aud2.Audit.ReadsOf<CompanyReadRecord>(new SpoKeyValue(idC2A));
            // 1 initial query + 1 get-by-key + 1 refresh + 1 load (delayed) = 4 entries, all stamped with c2.
            Assert.Equal(4, reads.Count);
            Assert.All(reads, r => Assert.Equal(c2, r.CompanyId));
        }

        // 4. Rowless aggregate (Count) while ActiveCompanyIds = [C1, C2] writes one entry for C1 and one for C2.
        var beforeAgg = Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE 'aggregate%'");
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxBoth }))
        {
            var count = useAsync
                ? await space.Query<CompanyReadRecord>().CountAsync()
                : space.Query<CompanyReadRecord>().Count();
            Assert.Equal(3, count);
        }
        Assert.Equal(beforeAgg + 2, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE 'aggregate%'"));

        // A nonempty projection is logged under its source rows' companies and keeps the original result shape.
        var projectionRows = $"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE 'projection%'";
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxBoth }))
        {
            var onlyC2 = space.Query<CompanyReadRecord>().Where(r => r.Code.StartsWith("C2")).OrderBy(r => r.Code).Select(r => r.Code);
            Assert.Equal(["C2-A", "C2-B"], useAsync ? await onlyC2.ToListAsync() : onlyC2.ToList());
            Assert.Equal(1, Count(projectionRows));
            Assert.Equal(1, Count(projectionRows + $" AND \"company_id\" = {Db.GuidLiteral(c2)} AND \"row_count\" = 2"));

            var all = space.Query<CompanyReadRecord>().OrderBy(r => r.Code).Select(r => r.Code);
            Assert.Equal(["C1-1", "C2-A", "C2-B"], useAsync ? await all.ToListAsync() : all.ToList());
            Assert.Equal(3, Count(projectionRows));
            Assert.Equal(1, Count(projectionRows + $" AND \"company_id\" = {Db.GuidLiteral(c1)} AND \"row_count\" = 1"));
            Assert.Equal(2, Count(projectionRows + $" AND \"company_id\" = {Db.GuidLiteral(c2)} AND \"row_count\" = 2"));
        }

        // 5. Single-company query still runs 1 SELECT statement and writes 1 read entry.
        var beforeSingle = Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\"");
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxC1 }))
        {
            trace.Reset();
            var rows = useAsync
                ? await space.Query<CompanyReadRecord>().ToListAsync()
                : space.Query<CompanyReadRecord>().ToList();
            Assert.Single(rows);
            Assert.Equal(1, trace.QueryCount);
        }
        Assert.Equal(beforeSingle + 1, Count($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\""));

        // 6. ExportSubject on a C2 subject stamps privacy-export read audit with C2.
        using (var sys = factory.CreateSystemObjectSpace("export-check"))
        {
            if (useAsync)
                await sys.PersonalData.ExportSubjectAsync<CompanyReadRecord>(new SpoKeyValue(idC2A));
            else
                sys.PersonalData.ExportSubject<CompanyReadRecord>(new SpoKeyValue(idC2A));
        }
        using (var aud2 = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctxC2 }))
        {
            var reads = aud2.Audit.ReadsOf<CompanyReadRecord>(new SpoKeyValue(idC2A));
            Assert.Contains(reads, r => r.FilterText == "privacy-export" && r.CompanyId == c2);
        }
    }
}
