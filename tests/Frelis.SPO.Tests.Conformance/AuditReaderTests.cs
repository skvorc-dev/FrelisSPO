using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("f15a0001-0000-0000-0000-000000000001")]
[SpoDataSubject]
[SpoAudit(SpoAuditLevel.Reads)]
public sealed partial class AuditReadDoc : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoGdpr] public string Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); } = "";
    [SpoField(3), SpoAuditMask] public string Card { get => field; set => SetPropertyValue(nameof(Card), ref field, value); } = "";
    [SpoField(4)] public string Restricted { get => GetPropertyValue(nameof(Restricted), ref field); set => SetPropertyValue(nameof(Restricted), ref field, value); } = "";

    [SpoAssociation("DocLines"), SpoAggregated]
    public partial SpoCollection<AuditReadDocLine> Lines { get; }
}

[SpoEntity("f15a0002-0000-0000-0000-000000000002")]
[SpoAudit(SpoAuditLevel.Values)]
public sealed partial class AuditReadDocLine : SPOBaseObject
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";

    [SpoField(2)]
    [SpoAssociation("DocLines")]
    public partial AuditReadDoc? Document { get; set; }
}

public sealed class AuditReaderTestModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditReadDoc.SpoMetadata, AuditReadDocLine.SpoMetadata];
}

/// <summary>Conformance tests for <c>space.Audit</c>: reading, permissions, field access, decrypt, and purge (card P1.F15.10).</summary>
public abstract class AuditReaderTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class FixedClock(DateTimeOffset start) : TimeProvider
    {
        private long utcTicks = start.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref utcTicks), TimeSpan.Zero);
        public void Advance(TimeSpan delta) => Interlocked.Add(ref utcTicks, delta.Ticks);
    }

    private sealed class FixedRoot(byte[] root) : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])root.Clone();
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])root.Clone());
    }

    private sealed class GrantAccess(params SpoAuditPermission[] granted) : ISpoAuditAccess
    {
        private readonly HashSet<SpoAuditPermission> set = [.. granted];
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(set.Contains(permission));
    }

    private sealed class SplitAuditAccess : ISpoAuditAccess, ISpoSynchronousAuditAccess
    {
        public bool IsAllowed(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken) =>
            permission == SpoAuditPermission.Read;

        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    [ConformanceFact]
    public async Task SynchronousAuditAccessUsesItsSynchronousDecision()
    {
        var definition = new SpoModelBuilder()
            .AddModule<AuditReaderTestModule>()
            .UseAudit(SpoAuditLevel.Values, audit => audit.NoSeals())
            .Define();
        var model = definition.Bind(NewProvider(), definition.Options with { AuditAccess = new SplitAuditAccess(), TenantKeyProvider = new FixedRoot(new byte[32]) });
        var context = SpoExecutionContext.Create(b => b.UserId = "auditor");

        await AuditReader.EnsurePermissionAsync(false, model, context, false, SpoAuditPermission.Read, "Read", default);
        var denied = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            AuditReader.EnsurePermissionAsync(true, model, context, false, SpoAuditPermission.Read, "Read", default).AsTask());
        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied, denied.Code);
        Assert.False(await AuditReader.HasPermissionAsync(false, model, context, false, SpoAuditPermission.Impersonate, default));
    }

    [ConformanceTheory]
    [InlineData("root", false)]
    [InlineData("nested", false)]
    [InlineData("linked", false)]
    [InlineData("root", true)]
    [InlineData("nested", true)]
    [InlineData("linked", true)]
    public async Task AuditAccessRequiresAnIdentifiedUser(string kind, bool explicitBlankUser)
    {
        var access = new IdentifiedAuditAccess();
        var trace = new RecordingTrace();
        using var factory = ContextAuditFactory(access, trace);
        await factory.ActivateAsync();
        using var root = explicitBlankUser
            ? factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = " ") })
            : factory.CreateObjectSpace();
        using var branch = AuditBranch(root, kind);
        var space = branch ?? root;
        trace.Clear();

        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied,
            Assert.Throws<SpoObjectSpaceException>(() => space.Audit.Query().Count()).Code);
        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied,
            (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Audit.Query().ToListAsync())).Code);
        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied,
            Assert.Throws<SpoObjectSpaceException>(() => space.Audit.Decrypt([])).Code);
        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied,
            (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Audit.DecryptAsync([]))).Code);
        Assert.Equal(0, access.Calls);
        Assert.DoesNotContain(trace.Entries,
            entry => entry.Command?.Sql.Contains("spo_audit", StringComparison.OrdinalIgnoreCase) == true);
    }

    [ConformanceTheory]
    [InlineData("root")]
    [InlineData("nested")]
    [InlineData("linked")]
    public async Task AuditAccessUsesTheIdentifiedReaderAndRetainsSystemAccess(string kind)
    {
        var access = new IdentifiedAuditAccess();
        using var factory = ContextAuditFactory(access, new RecordingTrace());
        using var system = factory.CreateSystemObjectSpace("seed audit entry");
        system.CreateObject<CrNote>().Name = "entry";
        await system.CommitChangesAsync();
        Assert.Equal(1, await system.Audit.Query().ByEntity<CrNote>().ByKind(SpoAuditKind.Create).CountAsync());
        Assert.Equal(0, access.Calls);

        using var root = factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b => b.UserId = "audit-reader"),
        });
        using var branch = AuditBranch(root, kind);
        var space = branch ?? root;
        Assert.Equal(1, space.Audit.Query().ByEntity<CrNote>().ByKind(SpoAuditKind.Create).Count());
        Assert.Single(await space.Audit.Query().ByEntity<CrNote>().ByKind(SpoAuditKind.Create).ToListAsync());
        Assert.Equal(2, access.Calls);
    }

    private ISpoObjectSpaceFactory ContextAuditFactory(IdentifiedAuditAccess access, RecordingTrace trace)
    {
        var definition = new SpoModelBuilder().AddModule<CommitRetryModule>().UseTrace(trace)
            .UseAudit(SpoAuditLevel.Changes, options => options.NoSeals()).Define();
        var provider = NewProvider();
        return SpoDataLayers.Create(layers => layers.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, options =>
            {
                options.AllowSystemObjectSpace = true;
                options.UseAuditAccess(access);
            }));
    }

    private static ISpoObjectSpace? AuditBranch(ISpoObjectSpace root, string kind) => kind switch
    {
        "root" => null,
        "nested" => root.CreateNestedObjectSpace(),
        "linked" => root.CreateNonPersistentObjectSpace(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private sealed class IdentifiedAuditAccess : ISpoAuditAccess, ISpoSynchronousAuditAccess
    {
        public int Calls { get; private set; }

        public bool IsAllowed(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken)
        {
            Calls++;
            return context.UserId == "audit-reader" && permission == SpoAuditPermission.Read;
        }

        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(IsAllowed(context, permission, cancellationToken));
    }

    private sealed class DenyRestrictedFieldAccess : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            field.ClrName == nameof(AuditReadDoc.Restricted) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private sealed class DenyDocReadGate : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == AuditReadDoc.SpoMetadata.Id ? SpoFilter.False : null;
    }

    /// <summary>A row rule that is a predicate: documents titled "hidden" are not the context's to read.</summary>
    private sealed class HideDocByTitle : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == AuditReadDoc.SpoMetadata.Id ? SpoFilter.FromLambda<AuditReadDoc>(x => x.Title != "hidden") : null;
    }

    // Audit entries carry no row the rule could be evaluated on, so a class whose read is restricted by a row rule shows none of its entries.
    [ConformanceFact]
    public async Task AuditReadsOfAClassUnderARowRuleShowNoEntries()
    {
        var definition = new SpoModelBuilder().AddModule<AuditReaderTestModule>().UseAudit(SpoAuditLevel.Values).Define();
        var provider = Db.CreateProvider();
        var root = new byte[32];
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(root));
                o.UseAuditAccess(new GrantAccess(SpoAuditPermission.Read));
                o.UseQueryFilter(new HideDocByTitle());
            }));
        Guid docId;
        using (var sys = factory.CreateSystemObjectSpace("seed"))
        {
            var doc = sys.CreateObject<AuditReadDoc>();
            doc.Title = "hidden";
            await sys.CommitChangesAsync();
            docId = doc.Id;
            _ = await sys.Query<AuditReadDoc>().Where(x => x.Id == docId).ToListAsync();
        }

        using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = new SpoExecutionContextBuilder { UserId = "auditor" }.Build(isSystem: false) });
        Assert.Null(await space.GetObjectByKeyAsync<AuditReadDoc>(docId));
        Assert.Empty(await space.Audit.Query().ByEntity<AuditReadDoc>().ToListAsync());
        Assert.DoesNotContain(await space.Audit.Query().ToListAsync(), e => e.EntityId == AuditReadDoc.SpoMetadata.Id.Value);
        Assert.Equal(0L, await space.Audit.Query().ByEntity<AuditReadDoc>().CountAsync());
        Assert.Empty(await space.Audit.ReadsOfAsync<AuditReadDoc>(docId));
    }

    /// <summary>A rule that lets every document through: <see cref="SpoFilter.True"/> restricts nothing.</summary>
    private sealed class AllowEveryDoc : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == AuditReadDoc.SpoMetadata.Id ? SpoFilter.True : null;
    }

    private ISpoObjectSpaceFactory AuditFactory(ISpoQueryFilter filter)
    {
        var definition = new SpoModelBuilder().AddModule<AuditReaderTestModule>().UseAudit(SpoAuditLevel.Values).Define();
        var provider = Db.CreateProvider();
        var root = new byte[32];
        return SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(root));
                o.UseAuditAccess(new GrantAccess(SpoAuditPermission.Read));
                o.UseQueryFilter(filter);
            }));
    }

    // A rule that matches every row restricts nothing, so the class's entries stay readable.
    [ConformanceFact]
    public async Task AuditReadsOfAClassWhoseRuleMatchesEveryRowShowItsEntries()
    {
        using var factory = AuditFactory(new AllowEveryDoc());
        Guid docId;
        using (var sys = factory.CreateSystemObjectSpace("seed"))
        {
            var doc = sys.CreateObject<AuditReadDoc>();
            doc.Title = "open";
            await sys.CommitChangesAsync();
            docId = doc.Id;
        }

        using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = new SpoExecutionContextBuilder { UserId = "auditor" }.Build(isSystem: false) });
        Assert.NotNull(await space.GetObjectByKeyAsync<AuditReadDoc>(docId));
        Assert.NotEmpty(await space.Audit.Query().ByEntity<AuditReadDoc>().ToListAsync());
        Assert.True(await space.Audit.Query().ByEntity<AuditReadDoc>().CountAsync() > 0);
    }

    // An entry about no object (a custom entry without one) is no class's, so hiding a class leaves it in the reads and in the count alike.
    [ConformanceFact]
    public async Task AuditCountKeepsEntriesAboutNoObjectWhenAClassIsHidden()
    {
        using var factory = AuditFactory(new HideDocByTitle());
        using (var sys = factory.CreateSystemObjectSpace("seed"))
        {
            var doc = sys.CreateObject<AuditReadDoc>();
            doc.Title = "hidden";
            sys.Audit.Stage("note.free");
            await sys.CommitChangesAsync();
        }

        using var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = new SpoExecutionContextBuilder { UserId = "auditor" }.Build(isSystem: false) });
        var entries = await space.Audit.Query().ToListAsync();
        Assert.Contains(entries, e => e.EntityId is null);
        Assert.Equal(entries.Count, await space.Audit.Query().CountAsync());
    }

    [ConformanceFact]
    public async Task ForObjectQueryReadsOfDecryptAndPermissionsWorkEndToEnd()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var root = new byte[32];
        for (var i = 0; i < root.Length; i++) root[i] = (byte)(i + 11);

        var definition = new SpoModelBuilder()
            .AddModule<AuditReaderTestModule>()
            .UseTimeProvider(clock)
            .UseAudit(SpoAuditLevel.Values)
            .Define();

        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(root));
            }));

        Guid docId;
        using (var sys = factory.CreateSystemObjectSpace("seed"))
        {
            var doc = sys.CreateObject<AuditReadDoc>();
            doc.Title = "Contract-1";
            doc.Secret = "Sensitive-PII-Value";
            doc.Card = "4111222233334444";
            doc.Restricted = "TopSecretField";
            var line = sys.CreateObject<AuditReadDocLine>();
            line.Text = "Line A";
            line.Document = doc;
            await sys.CommitChangesAsync();
            docId = doc.Id;

            clock.Advance(TimeSpan.FromSeconds(5));
            doc.Title = "Contract-1-v2";
            await sys.CommitChangesAsync();

            // Trigger a level-Reads entry on AuditReadDoc
            _ = await sys.Query<AuditReadDoc>().Where(x => x.Id == docId).ToListAsync();
        }

        // 1. Normal space without ISpoAuditAccess fails closed (SPO1385)
        using (var noAccessSpace = factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = new SpoExecutionContextBuilder { UserId = "alice" }.Build(isSystem: false),
        }))
        {
            var loaded = await noAccessSpace.GetObjectByKeyAsync<AuditReadDoc>(docId);
            Assert.NotNull(loaded);
            var ex = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => noAccessSpace.Audit.ForObjectAsync(loaded!));
            Assert.Equal(SpoObjectSpaceException.AuditAccessDenied, ex.Code);
            var purgeEx = Assert.Throws<SpoObjectSpaceException>(() => noAccessSpace.Audit.Purge(clock.GetUtcNow().UtcDateTime));
            Assert.Equal(SpoObjectSpaceException.AuditAccessDenied, purgeEx.Code);
        }

        // 2. Normal space with Read permission + DenyRestrictedFieldAccess
        using var readOnlyFactory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(root));
                o.UseAuditAccess(new GrantAccess(SpoAuditPermission.Read));
                o.UseFieldAccess(new DenyRestrictedFieldAccess());
            }));

        using (var reader = readOnlyFactory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = new SpoExecutionContextBuilder { UserId = "auditor" }.Build(isSystem: false),
        }))
        {
            var loaded = await reader.GetObjectByKeyAsync<AuditReadDoc>(docId);
            Assert.NotNull(loaded);

            var ownOnly = await reader.Audit.ForObjectAsync(loaded!, includeAggregated: false);
            Assert.Equal(2, ownOnly.Count);
            Assert.Equal(SpoAuditKind.Update, ownOnly[0].Kind); // newest first
            Assert.Equal(SpoAuditKind.Create, ownOnly[1].Kind);

            var latest = await reader.Audit.GetStateAtAsync(loaded!, clock.GetUtcNow().UtcDateTime);
            var prior = await reader.Audit.GetStateAtAsync(loaded!, ownOnly[0].OccurredAtUtc.AddSeconds(-1));
            Assert.Equal("Contract-1-v2", latest?.GetField(nameof(AuditReadDoc.Title))?.Value);
            foreach (var snapshot in new[] { latest, prior })
            {
                var restricted = snapshot?.GetField(nameof(AuditReadDoc.Restricted));
                Assert.Equal(SpoAuditFieldStatus.Unknown, restricted?.Status);
                Assert.Null(restricted?.Value);
            }

            // Shown form: protected is [gdpr], masked is ****4444, denied field is [denied]
            var createEntry = ownOnly[1];
            var secretVal = Assert.Single(createEntry.Values, v => v.FieldName == nameof(AuditReadDoc.Secret));
            Assert.Equal("[gdpr]", secretVal.NewValue);
            var cardVal = Assert.Single(createEntry.Values, v => v.FieldName == nameof(AuditReadDoc.Card));
            Assert.Equal("****4444", cardVal.NewValue);
            var restrictedVal = Assert.Single(createEntry.Values, v => v.FieldName == nameof(AuditReadDoc.Restricted));
            Assert.Equal("[denied]", restrictedVal.NewValue);

            // With aggregated children
            var withChildren = await reader.Audit.ForObjectAsync(loaded!, includeAggregated: true);
            Assert.Equal(3, withChildren.Count);

            // Query by kind & entity
            var updates = await reader.Audit.Query().ByEntity<AuditReadDoc>().ByKind(SpoAuditKind.Update).ToListAsync();
            Assert.Single(updates);

            // ReadsOf<T> finds the level-Reads entries
            var reads = await reader.Audit.ReadsOfAsync<AuditReadDoc>(docId);
            Assert.NotEmpty(reads);

            // Decrypt without Decrypt permission fails closed (SPO1385)
            var decEx = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => reader.Audit.DecryptAsync(ownOnly));
            Assert.Equal(SpoObjectSpaceException.AuditAccessDenied, decEx.Code);
        }

        // 3. Read gate denying AuditReadDoc hides its entries
        using var gateFactory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.UseTenantKeys(new FixedRoot(root));
                o.UseAuditAccess(new GrantAccess(SpoAuditPermission.Read));
                o.UseQueryFilter(new DenyDocReadGate());
            }));
        using (var gated = gateFactory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = new SpoExecutionContextBuilder { UserId = "restricted-user" }.Build(isSystem: false),
        }))
        {
            var queryResult = await gated.Audit.Query().ByEntity<AuditReadDoc>().ToListAsync();
            Assert.Empty(queryResult);
            var reads = await gated.Audit.ReadsOfAsync<AuditReadDoc>(docId);
            Assert.Empty(reads);
        }

        // 4. Decrypt with Decrypt permission + field access still hides denied field + writes ONE AuditDecrypt entry
        using var decryptFactory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(root));
                o.UseAuditAccess(new GrantAccess(SpoAuditPermission.Read, SpoAuditPermission.Decrypt));
                o.UseFieldAccess(new DenyRestrictedFieldAccess());
            }));

        using (var decSpace = decryptFactory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = new SpoExecutionContextBuilder { UserId = "dpo" }.Build(isSystem: false),
        }))
        {
            var loaded = await decSpace.GetObjectByKeyAsync<AuditReadDoc>(docId);
            var entries = await decSpace.Audit.ForObjectAsync(loaded!);
            var decrypted = await decSpace.Audit.DecryptAsync(entries);
            var createEntry = decrypted.Single(e => e.Kind == SpoAuditKind.Create);
            var secretVal = Assert.Single(createEntry.Values, v => v.FieldName == nameof(AuditReadDoc.Secret));
            Assert.True(secretVal.IsDecrypted);
            Assert.Equal("Sensitive-PII-Value", secretVal.NewValue);
            var cardVal = Assert.Single(createEntry.Values, v => v.FieldName == nameof(AuditReadDoc.Card));
            Assert.True(cardVal.IsDecrypted);
            Assert.Equal("4111222233334444", cardVal.NewValue);
            // Denied field MUST stay [denied] even after Decrypt!
            var restrictedVal = Assert.Single(createEntry.Values, v => v.FieldName == nameof(AuditReadDoc.Restricted));
            Assert.Equal("[denied]", restrictedVal.NewValue);

            var decryptAudits = await decSpace.Audit.Query().ByKind(SpoAuditKind.AuditDecrypt).ToListAsync();
            Assert.Single(decryptAudits);
            Assert.Contains(createEntry.Id.ToString("D"), decryptAudits[0].Reason!, StringComparison.Ordinal);
        }
    }

    [ConformanceFact]
    public async Task PurgeRemovesOnlyWholeSealedRangesKeepsItsOwnEntryAndVerifies()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var root = new byte[32];
        for (var i = 0; i < root.Length; i++) root[i] = (byte)(i + 33);

        var definition = new SpoModelBuilder()
            .AddModule<AuditReaderTestModule>()
            .UseTimeProvider(clock)
            // The background worker honors the lag. The clock moves by five minutes in this test, so only the explicit seals can see these entries.
            .UseAudit(SpoAuditLevel.Values, a => a.SealLag(TimeSpan.FromMinutes(10)))
            .Define();

        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(root));
            }));

        using var sys = factory.CreateSystemObjectSpace("maintenance");
        var d1 = sys.CreateObject<AuditReadDoc>();
        d1.Title = "Old";
        d1.Secret = "s1";
        d1.Card = "1111222233334444";
        d1.Restricted = "r1";
        await sys.CommitChangesAsync();

        // Seal batch 1
        clock.Advance(TimeSpan.FromMinutes(2));
        var seal1 = await sys.Audit.SealAsync(ignoreLag: true);
        Assert.True(seal1.EntriesSealed > 0);

        var firstCreation = Assert.Single(await sys.Audit.Query().ByEntity<AuditReadDoc>().ByKind(SpoAuditKind.Create).ToListAsync());
        var cutoff = firstCreation.OccurredAtUtc.AddTicks(7);

        // Write a newer entry in seal batch 2
        clock.Advance(TimeSpan.FromMinutes(1));
        var d2 = sys.CreateObject<AuditReadDoc>();
        d2.Title = "New";
        d2.Secret = "s2";
        d2.Card = "5555666677778888";
        d2.Restricted = "r2";
        await sys.CommitChangesAsync();

        clock.Advance(TimeSpan.FromMinutes(2));
        var seal2 = await sys.Audit.SealAsync(ignoreLag: true);
        Assert.True(seal2.EntriesSealed > 0);

        // A whole batch exactly at the boundary stays; an additional seven ticks permits that batch, but not the newer seal.
        Assert.Equal(0L, (await sys.Audit.PurgeAsync(firstCreation.OccurredAtUtc)).EntriesRemoved);
        var purge = await sys.Audit.PurgeAsync(cutoff);
        Assert.Equal(seal1.EntriesSealed, purge.EntriesRemoved);
        Assert.Equal(seal1.FromSequence, purge.FromSequence);
        Assert.Equal(seal1.ToSequence, purge.ToSequence);
        Assert.NotNull(purge.PurgeSealNumber);
        Assert.NotNull(purge.PurgeEntryId);

        // AuditPurge entry itself must still exist
        var purgeEntries = await sys.Audit.Query().ByKind(SpoAuditKind.AuditPurge).ToListAsync();
        Assert.Single(purgeEntries);
        Assert.Equal(purge.PurgeEntryId, purgeEntries[0].Id);

        // Log still verifies cleanly after purge!
        var report = await sys.Audit.VerifyAsync();
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => $"{f.Kind}:{f.Detail}")));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AllTenantsSystemSpaceRefusesSingleTenantAuditCallsAndKeepsChainOperations(bool useAsync)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero));
        var root = new byte[32];
        for (var i = 0; i < root.Length; i++) root[i] = (byte)(i + 17);
        var definition = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .AddModule<AuditReaderTestModule>()
            .UseTenantMode()
            .UseAudit(SpoAuditLevel.Reads, a => a.SealLag(TimeSpan.FromSeconds(30)))
            .Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new FixedRoot(root));
            }));

        var tenantA = Guid.CreateVersion7();
        AuditReadDoc detachedDoc;
        Guid docId;
        IReadOnlyList<SpoAuditEntry> tenantEntries;
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => { b.UserId = "u1"; b.TenantId = tenantA; }) }))
        {
            var doc = space.CreateObject<AuditReadDoc>();
            doc.Title = "T1";
            doc.Secret = "s1";
            doc.Card = "1111222233334444";
            doc.Restricted = "r1";
            await space.CommitChangesAsync();
            docId = doc.Id;
            detachedDoc = doc;
        }
        using (var tenantSys = factory.CreateSystemObjectSpace("inspect", SpoTenantScope.ForTenant(tenantA)))
            tenantEntries = await tenantSys.Audit.Query().ByEntity<AuditReadDoc>().ToListAsync();

        using var allSys = factory.CreateSystemObjectSpace("model-chain", SpoTenantScope.AllTenants);

        // Tenant-independent model chain operations must keep working on AllTenants.
        var queried = useAsync ? await allSys.Audit.Query().ToListAsync() : allSys.Audit.Query().ToList();
        var counted = useAsync ? await allSys.Audit.Query().CountAsync() : allSys.Audit.Query().Count();
        Assert.Equal(queried.Count, counted);
        var sealedResult = useAsync ? await allSys.Audit.SealAsync(ignoreLag: true) : allSys.Audit.Seal(ignoreLag: true);
        Assert.NotNull(sealedResult);
        var verify = useAsync ? await allSys.Audit.VerifyAsync() : allSys.Audit.Verify();
        Assert.True(verify.IsValid);
        var purged = useAsync ? await allSys.Audit.PurgeAsync(clock.GetUtcNow().UtcDateTime.AddYears(-1)) : allSys.Audit.Purge(clock.GetUtcNow().UtcDateTime.AddYears(-1));
        Assert.Equal(0L, purged.EntriesRemoved);

        // Single-tenant operations must be refused with AllTenantsReadOnly (SPO1181).
        static void AssertAllTenantsRefused(SpoObjectSpaceException ex) =>
            Assert.Equal(SpoObjectSpaceException.AllTenantsReadOnly, ex.Code);

        AssertAllTenantsRefused(useAsync
            ? await Assert.ThrowsAsync<SpoObjectSpaceException>(() => allSys.Audit.ForObjectAsync(detachedDoc))
            : Assert.Throws<SpoObjectSpaceException>(() => allSys.Audit.ForObject(detachedDoc)));
        AssertAllTenantsRefused(useAsync
            ? await Assert.ThrowsAsync<SpoObjectSpaceException>(() => allSys.Audit.ReadsOfAsync<AuditReadDoc>(new SpoKeyValue(docId)))
            : Assert.Throws<SpoObjectSpaceException>(() => allSys.Audit.ReadsOf<AuditReadDoc>(new SpoKeyValue(docId))));
        AssertAllTenantsRefused(useAsync
            ? await Assert.ThrowsAsync<SpoObjectSpaceException>(() => allSys.Audit.DecryptAsync(tenantEntries))
            : Assert.Throws<SpoObjectSpaceException>(() => allSys.Audit.Decrypt(tenantEntries)));
        AssertAllTenantsRefused(useAsync
            ? await Assert.ThrowsAsync<SpoObjectSpaceException>(() => allSys.Audit.GetStateAtAsync(detachedDoc, clock.GetUtcNow().UtcDateTime))
            : Assert.Throws<SpoObjectSpaceException>(() => allSys.Audit.GetStateAt(detachedDoc, clock.GetUtcNow().UtcDateTime)));
        AssertAllTenantsRefused(useAsync
            ? await Assert.ThrowsAsync<SpoObjectSpaceException>(() => allSys.Audit.RevertAsync(detachedDoc, Guid.CreateVersion7()))
            : Assert.Throws<SpoObjectSpaceException>(() => allSys.Audit.Revert(detachedDoc, Guid.CreateVersion7())));
        AssertAllTenantsRefused(Assert.Throws<SpoObjectSpaceException>(() => allSys.Audit.Stage("custom.op", "note")));
        AssertAllTenantsRefused(useAsync
            ? await Assert.ThrowsAsync<SpoObjectSpaceException>(() => allSys.Audit.WriteNowAsync("custom.op", "note"))
            : Assert.Throws<SpoObjectSpaceException>(() => allSys.Audit.WriteNow("custom.op", "note")));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsOfReturnsOverTwoThousandReadEntriesInDescendingOrder(bool useAsync)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 7, 2, 10, 0, 0, TimeSpan.Zero));
        var provider = Db.CreateProvider();
        var definition = new SpoModelBuilder()
            .UseTimeProvider(clock)
            .AddModule<AuditReadsModule>()
            .UseAudit(SpoAuditLevel.Reads, a => a.NoSeals())
            .Define();
        var model = definition.Bind(provider);
        using var factory = SpoDataLayers.Create(d => d.Default(
            definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
        await factory.ActivateAsync();

        var patientKey = Guid.CreateVersion7();
        var keyText = patientKey.ToString("D");
        const int totalEntries = 2200;
        var baseUtc = new DateTime(2026, 7, 2, 10, 0, 0, DateTimeKind.Utc);
        var batch = new List<ReadAuditRecord>(totalEntries);
        for (var i = 0; i < totalEntries; i++)
        {
            batch.Add(new ReadAuditRecord(
                Id: Guid.CreateVersion7(),
                TenantId: Guid.Empty,
                CompanyId: null,
                OccurredAtUtc: baseUtc.AddMilliseconds(i),
                ActorId: null,
                Actor: "bulk-reader",
                EntityId: AuditPatient.SpoMetadata.Id.Value,
                EntityName: AuditPatient.SpoMetadata.ClrName,
                FilterText: "query",
                RowCount: 1,
                Truncated: false,
                Keys: [keyText],
                CorrelationId: null,
                ClientInfo: null));
        }

        using (var conn = Db.OpenConnection(provider))
            ReadAuditRecorder.WriteBatchSync(model, conn, batch);

        using var sys = factory.CreateSystemObjectSpace("reads-many");
        var reads = useAsync
            ? await sys.Audit.ReadsOfAsync<AuditPatient>(new SpoKeyValue(patientKey))
            : sys.Audit.ReadsOf<AuditPatient>(new SpoKeyValue(patientKey));

        Assert.Equal(totalEntries, reads.Count);
        Assert.Equal(baseUtc.AddMilliseconds(totalEntries - 1), reads[0].OccurredAtUtc);
        Assert.Equal(baseUtc, reads[^1].OccurredAtUtc);
        for (var i = 1; i < reads.Count; i++)
            Assert.True(reads[i - 1].OccurredAtUtc >= reads[i].OccurredAtUtc);
    }
}
