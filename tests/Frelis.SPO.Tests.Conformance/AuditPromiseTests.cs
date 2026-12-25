using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("b9e0c6a2-4d1f-4f57-9c33-1a7d5e8f2001")]
[SpoDataSubject]
[SpoAudit(SpoAuditLevel.Values)]
public sealed partial class AuditPromiseDoc : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoGdpr, SpoMaxLength(100)] public string FullName { get => field; set => SetPropertyValue(nameof(FullName), ref field, value); } = "";
    [SpoField(3), SpoPrivacy, SpoMaxLength(100)] public string TaxSecret { get => field; set => SetPropertyValue(nameof(TaxSecret), ref field, value); } = "";
    [SpoField(4), SpoAuditExclude, SpoMaxLength(100)] public string Pin { get => field; set => SetPropertyValue(nameof(Pin), ref field, value); } = "";
    [SpoField(5)] public byte[]? Payload { get => field; set => SetPropertyValue(nameof(Payload), ref field, value); }
    [SpoField(6), SpoPrivacy] public byte[]? Scan { get => field; set => SetPropertyValue(nameof(Scan), ref field, value); }
}

/// <summary>A class without the row's own "by" columns, so the actor is bounded by the audit column alone.</summary>
[SpoEntity("b9e0c6a2-4d1f-4f57-9c33-1a7d5e8f2002")]
[SpoAudit(SpoAuditLevel.Changes)]
public sealed partial class AuditPromiseNote : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(100)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

public sealed class AuditPromiseModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditPromiseDoc.SpoMetadata, AuditPromiseNote.SpoMetadata];
}

/// <summary>Promises of the audit guide (site/audit.md) about what is kept, refused and shown.</summary>
public abstract class AuditPromiseTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        private readonly byte[] root = [.. Enumerable.Range(41, 32).Select(static i => (byte)i)];
        public byte[]? GetRootKey(Guid tenantId) => (byte[])root.Clone();
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(GetRootKey(tenantId));
    }

    private sealed class AllowAll : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class DenyName : ISpoWriteGate
    {
        public bool Armed { get; set; }

        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) =>
            Armed && change.Object is AuditPromiseDoc ? SpoGateResult.Deny("policy.frozen") : SpoGateResult.Allow;
    }

    private ISpoObjectSpaceFactory Factory(Action<SpoDataLayerOptions>? configure = null, Action<SpoAuditOptions>? audit = null)
    {
        var definition = new SpoModelBuilder().AddModule<AuditPromiseModule>()
            .UseAudit(SpoAuditLevel.Changes, a =>
            {
                // The background sealer runs on a real timer: out of the way of the tests.
                a.SealInterval(TimeSpan.FromDays(1));
                audit?.Invoke(a);
            })
            .Define();
        var provider = NewProvider();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseTenantKeys(new FixedRoot());
            configure?.Invoke(o);
        }));
    }

    private static SpoObjectSpaceOptions User(string? userId, Action<SpoExecutionContextBuilder>? more = null) =>
        new()
        {
            Context = SpoExecutionContext.Create(b =>
            {
                b.UserId = userId;
                more?.Invoke(b);
            }),
        };

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), CultureInfo.InvariantCulture);

    // Activation writes its own LevelChanged entries; these are the others.
    private long Entries() => Convert.ToInt64(
        Db.Scalar($"SELECT count(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" <> {(int)SpoAuditKind.LevelChanged}"), CultureInfo.InvariantCulture);

    private string? Text(string sql)
    {
        var v = Db.Scalar(sql);
        return v is null || v is DBNull ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    // "a commit never succeeds without its required change entries": the second audit table fails after the row and the entry are written.
    [ConformanceFact]
    public void ACommitWhoseAuditCannotBeWrittenSavesNothing()
    {
        using var factory = Factory();
        using (var warm = factory.CreateObjectSpace())
            _ = warm.Query<AuditPromiseDoc>().Count();
        Db.Execute($"DROP TABLE \"{AuditTables.ValueName}\"");
        using var space = factory.CreateObjectSpace();
        var doc = space.CreateObject<AuditPromiseDoc>();
        doc.Name = "must not be saved";

        Assert.ThrowsAny<Exception>(() => space.CommitChanges());

        Assert.Equal(0L, Count(nameof(AuditPromiseDoc)));
        Assert.Equal(0L, Entries());
        Assert.True(space.IsNewObject(doc));
        Assert.True(space.IsModified);
    }

    // "committed atomically with CommitChanges (cleared on Rollback)" and "WriteNow/WriteAsync writes immediately".
    [ConformanceFact]
    public void ACustomEntryOfAFailedCommitIsNotWrittenAndGoesWithTheRetryWhileWriteNowWritesAtOnce()
    {
        using var factory = Factory();
        Guid taken;
        using (var seed = factory.CreateSystemObjectSpace("seed"))
        {
            var doc = seed.CreateObject<AuditPromiseDoc>();
            seed.CommitChanges();
            taken = doc.Id;
        }
        using var space = factory.CreateSystemObjectSpace("custom");
        var clash = space.CreateObject<AuditPromiseDoc>(taken);
        space.Audit.Write("order.sent", "pending");

        Assert.ThrowsAny<Exception>(() => space.CommitChanges());

        Assert.Empty(space.Audit.Query().ByCode("order.sent").ToList());

        space.Audit.WriteNow("order.seen", "at once");
        Assert.Single(space.Audit.Query().ByCode("order.seen").ToList());
        Assert.Empty(space.Audit.Query().ByCode("order.sent").ToList());

        space.Delete(clash); // the cause goes away
        space.CommitChanges();

        Assert.Single(space.Audit.Query().ByCode("order.sent").ToList());
        Assert.Single(space.Audit.Query().ByCode("order.seen").ToList());
    }

    // "Purge: System-only", and seal and verify need a system ObjectSpace: no granted permission replaces it.
    [ConformanceFact]
    public void PurgeSealAndVerifyAreRefusedOutsideASystemObjectSpaceEvenWithEveryPermission()
    {
        using var factory = Factory(o => o.UseAuditAccess(new AllowAll()));
        using var space = factory.CreateObjectSpace(User("auditor"));
        space.CreateObject<AuditPromiseDoc>().Name = "kept";
        space.CommitChanges();

        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied, Assert.Throws<SpoObjectSpaceException>(() => space.Audit.Purge(DateTime.UtcNow.AddDays(1))).Code);
        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied, Assert.Throws<SpoObjectSpaceException>(() => space.Audit.Seal(ignoreLag: true)).Code);
        Assert.Equal(SpoObjectSpaceException.AuditAccessDenied, Assert.Throws<SpoObjectSpaceException>(() => space.Audit.Verify()).Code);
        Assert.Equal(1L, Entries());
        Assert.Equal(0L, Count(AuditTables.SealName));
    }

    // "Purge removes only whole sealed ranges": an entry that no seal covers yet stays, however old the cutoff makes it.
    [ConformanceFact]
    public void PurgeKeepsEntriesThatAreNotSealedYet()
    {
        using var factory = Factory();
        using var sys = factory.CreateSystemObjectSpace("purge");
        sys.CreateObject<AuditPromiseDoc>().Name = "sealed";
        sys.CommitChanges();
        var sealedEntries = sys.Audit.Seal(ignoreLag: true).EntriesSealed; // the activation's entries among them
        sys.CreateObject<AuditPromiseDoc>().Name = "not sealed";
        sys.CommitChanges();

        var purge = sys.Audit.Purge(DateTime.UtcNow.AddDays(1));

        Assert.Equal(sealedEntries, purge.EntriesRemoved);
        var created = sys.Audit.Query().ByKind(SpoAuditKind.Create).ToList();
        Assert.Equal("not sealed", Assert.Single(created).Values.Single(v => v.FieldName == nameof(AuditPromiseDoc.Name)).NewValue);
    }

    // The "Shown in space.Audit" column of the treatment table.
    [ConformanceFact]
    public void ProtectedExcludedAndBinaryValuesAreShownOnlyAsTheirMarkers()
    {
        using var factory = Factory();
        using var sys = factory.CreateSystemObjectSpace("shown");
        var doc = sys.CreateObject<AuditPromiseDoc>();
        doc.FullName = "Ann Secret";
        doc.TaxSecret = "TAX-42";
        doc.Pin = "9876";
        doc.Payload = new byte[2048];
        doc.Scan = new byte[3];
        sys.CommitChanges();

        var values = Assert.Single(sys.Audit.ForObject(doc)).Values.ToDictionary(static v => v.FieldName, static v => v.NewValue);

        Assert.Equal("[gdpr]", values[nameof(AuditPromiseDoc.FullName)]);
        Assert.Equal("[privacy]", values[nameof(AuditPromiseDoc.TaxSecret)]);
        Assert.Equal("[excluded]", values[nameof(AuditPromiseDoc.Pin)]);
        Assert.Equal("[2 KB]", values[nameof(AuditPromiseDoc.Payload)]);
        Assert.Equal("[3 B, gdpr]", values[nameof(AuditPromiseDoc.Scan)]);
    }

    // "destroyed keys return [erased] (IsErased = true)" and "force: true ... never erased/excluded/hashed values".
    [ConformanceFact]
    public void AfterErasureDecryptShowsErasedAndNoForcedRevertBringsAnErasedOrHashedValueBack()
    {
        using var factory = Factory();
        using var sys = factory.CreateSystemObjectSpace("erase");
        var doc = sys.CreateObject<AuditPromiseDoc>();
        doc.FullName = "Ann Before";
        doc.Payload = [1];
        sys.CommitChanges();
        doc.FullName = "Ann After";
        sys.CommitChanges();
        var renamed = sys.Audit.ForObject(doc)[0].TransactionId;
        doc.Payload = [2];
        sys.CommitChanges();
        var replaced = sys.Audit.ForObject(doc)[0].TransactionId;

        var hashed = Assert.Throws<SpoObjectSpaceException>(() => sys.Audit.Revert(doc, replaced, force: true));
        Assert.Equal(SpoObjectSpaceException.AuditRevertRefused, hashed.Code);

        sys.PersonalData.EraseSubject<AuditPromiseDoc>(doc.Id, "request");

        using var after = factory.CreateSystemObjectSpace("after");
        var stored = after.GetObjectByKey<AuditPromiseDoc>(doc.Id)!;
        var decrypted = after.Audit.Decrypt(after.Audit.ForObject(stored));
        var names = decrypted.SelectMany(static e => e.Values).Where(static v => v.FieldName == nameof(AuditPromiseDoc.FullName)).ToList();
        Assert.Equal(2, names.Count(static v => v.IsErased));
        Assert.All(names, static v =>
        {
            Assert.DoesNotContain("Ann", v.NewValue ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("Ann", v.OldValue ?? "", StringComparison.Ordinal);
        });
        Assert.Contains(names, static v => v.NewValue == "[erased]");
        var erased = Assert.Throws<SpoObjectSpaceException>(() => after.Audit.Revert(stored, renamed, force: true));
        Assert.Equal(SpoObjectSpaceException.AuditRevertRefused, erased.Code);
    }

    // "Revert applies ... through normal setters so the next commit runs ... write gates".
    [ConformanceFact]
    public void ARevertIsStoppedByTheWriteGateLikeAnyOtherChange()
    {
        var gate = new DenyName();
        using var factory = Factory(o =>
        {
            o.UseAuditAccess(new AllowAll());
            o.UseWriteGate(gate);
        });
        using var sys = factory.CreateObjectSpace(User("editor"));
        var doc = sys.CreateObject<AuditPromiseDoc>();
        doc.Name = "old";
        sys.CommitChanges();
        doc.Name = "new";
        sys.CommitChanges();
        var update = sys.Audit.ForObject(doc)[0].TransactionId;

        gate.Armed = true;
        sys.Audit.Revert(doc, update);

        Assert.Equal("policy.frozen", Assert.Throws<SpoAccessDeniedException>(() => sys.CommitChanges()).ReasonCode);
        Assert.Equal("new", Text($"SELECT \"Name\" FROM \"{nameof(AuditPromiseDoc)}\""));
        Assert.Empty(sys.Audit.Query().ByKind(SpoAuditKind.Revert).ToList());
    }

    // "actor: Context.UserId (capped at 250 chars) ... or anonymous when unset".
    [ConformanceFact]
    public void TheActorIsTheUserCappedAt250CharactersOrAnonymous()
    {
        using var factory = Factory();
        using (var nobody = factory.CreateObjectSpace(User(null)))
        {
            nobody.CreateObject<AuditPromiseNote>().Title = "anonymous";
            nobody.CommitChanges();
        }
        using (var longName = factory.CreateObjectSpace(User(new string('u', 300))))
        {
            longName.CreateObject<AuditPromiseNote>().Title = "long";
            longName.CommitChanges();
        }

        using var sys = factory.CreateSystemObjectSpace("read");
        var actors = sys.Audit.Query().ByKind(SpoAuditKind.Create).ToList().Select(static e => e.Actor).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["anonymous", new string('u', 250)], actors);
    }

    // "client_info: Off by default because IP addresses are personal data".
    [ConformanceFact]
    public void ClientInformationIsNotStoredUnlessTheModelAsksForIt()
    {
        using var factory = Factory();
        using var space = factory.CreateObjectSpace(User("ann", b => b.SetItem(AuditEntryBuilder.ClientInfoItemKey, "203.0.113.7")));
        space.CreateObject<AuditPromiseNote>().Title = "x";
        space.CommitChanges();

        Assert.Equal(1L, Entries());
        Assert.Null(Text($"SELECT \"client_info\" FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create}"));
    }

    // "A value set here wins over the context's item; a reason Frelis SPO writes itself (a revert) stays."
    [ConformanceFact]
    public void TheCommitsReasonWinsOverTheContextsButNeverOverARevertsOwn()
    {
        using var factory = Factory();
        using var space = factory.CreateSystemObjectSpace("reasons");
        using var user = factory.CreateObjectSpace(User("ann", b =>
        {
            b.SetItem(AuditEntryBuilder.ReasonItemKey, "from the context");
            b.SetItem(AuditEntryBuilder.CorrelationItemKey, "context-id");
        }));
        var doc = user.CreateObject<AuditPromiseDoc>();
        doc.Name = "old";
        (user.AuditReason, user.AuditCorrelationId) = ("from the commit", "commit-id");
        user.CommitChanges();
        doc.Name = "new";
        user.CommitChanges(); // the commit's values are gone: the context's apply again

        var entries = space.Audit.Query().ByEntity<AuditPromiseDoc>().ToList();
        Assert.Equal(("from the context", "context-id"), (entries[0].Reason, entries[0].CorrelationId));
        Assert.Equal(("from the commit", "commit-id"), (entries[1].Reason, entries[1].CorrelationId));

        var seen = space.GetObjectByKey<AuditPromiseDoc>(doc.Id)!;
        space.Audit.Revert(seen, entries[0].TransactionId);
        space.AuditReason = "my own words";
        space.CommitChanges();

        var revert = Assert.Single(space.Audit.Query().ByKind(SpoAuditKind.Revert).ToList());
        Assert.Contains(entries[0].TransactionId.ToString("D"), revert.Reason!, StringComparison.Ordinal);
    }
}
