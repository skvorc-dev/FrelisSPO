using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A note with soft delete that other rows may refer to.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b11")]
public partial class BaNote : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

/// <summary>A row that refers to a note.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b12")]
public partial class BaRef : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("BaRef-Note")] public partial BaNote? Note { get; set; }
}

/// <summary>An audited class at level Changes, with soft delete and a version.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b21")]
[SpoAudit(SpoAuditLevel.Changes)]
public partial class BaChanged : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

/// <summary>An audited class at level Values with a masked field.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b22")]
[SpoAudit(SpoAuditLevel.Values)]
public partial class BaValued : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3), SpoAuditMask, SpoMaxLength(40)] public string? Card { get => field; set => SetPropertyValue(nameof(Card), ref field, value); }
}

/// <summary>A class at level Basic: the stamps are its audit.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b23")]
[SpoAudit(SpoAuditLevel.Basic)]
public partial class BaBasic : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

/// <summary>An audited class without soft delete or version: a delete is a real DELETE.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b24")]
[SpoAudit(SpoAuditLevel.Values)]
public partial class BaPlain : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

/// <summary>An audited class in a many-to-many association: a hard delete would remove link rows that no entry records.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b25")]
[SpoAudit(SpoAuditLevel.Changes)]
public partial class BaLinkA : SPOLiteObject<int>
{
    [SpoAssociation("BaLink")] public partial SpoCollection<BaLinkB> Others { get; }
}

/// <summary>The other end of <see cref="BaLinkA"/>'s association, itself at level Basic.</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b26")]
[SpoAudit(SpoAuditLevel.Basic)]
public partial class BaLinkB : SPOLiteObject<int>
{
    [SpoAssociation("BaLink")] public partial SpoCollection<BaLinkA> Others { get; }
}

/// <summary>A company-owned audited class with a personal-data field: protected fields keep it off the typed-row path (no row slot for the company).</summary>
[SpoEntity("2b7e5a10-4c3d-4e8f-9a61-7d0c1f2e3b27")]
[SpoDataSubject]
[SpoCompanyOwned]
[SpoAudit(SpoAuditLevel.Changes)]
public partial class BaCompany : SPOObject<int>
{
    [SpoField(1)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(2), SpoGdpr(Purpose = "ba.contact", LegalBasis = SpoLegalBasis.Contract)] public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }
}

public sealed class BulkAuditCompanyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BaCompany.SpoMetadata];
}

public sealed class BulkAuditedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [BaChanged.SpoMetadata, BaValued.SpoMetadata, BaBasic.SpoMetadata, BaPlain.SpoMetadata, BaLinkA.SpoMetadata, BaLinkB.SpoMetadata];
}

public sealed class BulkAuditModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [BkItem.SpoMetadata, BkRaw.SpoMetadata, BkTag.SpoMetadata, BaNote.SpoMetadata, BaRef.SpoMetadata];
}

/// <summary>
/// The row limit, the event and the purge of bulk calls (card P1.F22.3, D-137). Audit itself is step F15 and does not exist yet: a class has
/// no audit level, so there is no entry to write and nothing to refuse; the stamps of P1.F22.1 are the audit of level Basic.
/// </summary>
public abstract class BulkAuditTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private ISpoObjectSpaceFactory Factory(int? limit = null)
    {
        var definition = new SpoModelBuilder().AddModule<BulkAuditModule>().Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.BulkAuditRowLimit = limit));
    }

    private static void SeedItems(ISpoObjectSpaceFactory factory, int count)
    {
        using var space = factory.CreateObjectSpace();
        for (var i = 1; i <= count; i++)
            space.CreateObject<BkItem>(i).Name = "i" + i;
        space.CommitChanges();
    }

    [ConformanceFact]
    public void MoreRowsThanTheLimitRollTheCallBackAndSayHowManyMatched()
    {
        using var factory = Factory(limit: 3);
        SeedItems(factory, 4);
        using var space = factory.CreateObjectSpace();

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 7)));
        Assert.Equal("SPO1178", error.Code);
        Assert.Contains('4', error.Message);
        Assert.Contains('3', error.Message);
        Assert.Equal("SPO1178", Assert.Throws<SpoObjectSpaceException>(() => space.Query<BkItem>().ExecuteDelete()).Code);
        Assert.Equal(0, space.Query<BkItem>().Where(x => x.Amount == 7).Count());
        Assert.Equal(4, space.Query<BkItem>().Count());

        // Within the limit it runs; narrowing the call is the way out.
        Assert.Equal(3, space.Query<BkItem>().Where(x => x.Id <= 3).ExecuteUpdate(s => s.Set(x => x.Amount, 7)));
    }

    [ConformanceFact]
    public void ARaisedLimitLetsTheCallRunAndTheDefaultIsTenThousand()
    {
        using (var raised = Factory(limit: 4))
        {
            SeedItems(raised, 4);
            using var space = raised.CreateObjectSpace();
            Assert.Equal(4, space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 1)));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoDataLayerOptions().BulkAuditRowLimit = 0);
        Assert.Null(new SpoDataLayerOptions().BulkAuditRowLimit); // null takes the default of 10 000
    }

    [ConformanceFact]
    public void ATooLargeCallInsideABlockIsUndoneAndTheBlockStaysUsable()
    {
        using var factory = Factory(limit: 3);
        SeedItems(factory, 4);
        using var space = factory.CreateObjectSpace();
        space.ExecuteInTransaction(_ =>
        {
            Assert.Equal(2, space.Query<BkItem>().Where(x => x.Id <= 2).ExecuteUpdate(s => s.Set(x => x.Amount, 5)));
            Assert.Equal("SPO1178", Assert.Throws<SpoObjectSpaceException>(() => space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 6))).Code);
            Assert.Equal(2, space.Query<BkItem>().Where(x => x.Amount == 5).Count());
        });
        using var read = factory.CreateObjectSpace();
        Assert.Equal(2, read.Query<BkItem>().Where(x => x.Amount == 5).Count());
        Assert.Equal(0, read.Query<BkItem>().Where(x => x.Amount == 6).Count());
    }

    [ConformanceFact]
    public void BulkExecutedFiresOnceForEachCallWithTheOperationAndTheCount()
    {
        using var factory = Factory();
        SeedItems(factory, 3);
        using var space = factory.CreateObjectSpace();
        var seen = new List<(string Type, SpoWriteOperation Operation, int Rows)>();
        space.BulkExecuted += (_, e) => seen.Add((e.Type.ClrName, e.Operation, e.RowsAffected));

        space.Query<BkItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 1));
        space.Query<BkItem>().Where(x => x.Id == 1).ExecuteDelete();
        space.Query<BkItem>().OnlyDeleted().ExecuteDelete(purge: true);
        space.Query<BkItem>().Where(x => x.Id == 99).ExecuteDelete(); // nothing matched: it still ran, with a count of 0

        Assert.Equal([(BkItem.SpoMetadata.ClrName, SpoWriteOperation.Update, 3), (BkItem.SpoMetadata.ClrName, SpoWriteOperation.Delete, 1),
            (BkItem.SpoMetadata.ClrName, SpoWriteOperation.Purge, 1), (BkItem.SpoMetadata.ClrName, SpoWriteOperation.Delete, 0)], seen);
    }

    [ConformanceFact]
    public void PurgeDeletesSoftDeletedRowsAndTheirLinkRowsForGood()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            var tag = seed.CreateObject<BkTag>(new SpoKeyValue("t"));
            tag.Name = "tag";
            for (var i = 1; i <= 3; i++)
            {
                var item = seed.CreateObject<BkItem>(i);
                item.Name = "i" + i;
                item.Tags.Add(tag);
            }
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace();
        Assert.Equal(2, space.Query<BkItem>().Where(x => x.Id <= 2).ExecuteDelete());
        Assert.Equal(2, space.Query<BkItem>().IncludeDeleted().Where(x => x.Id <= 2).Count());

        Assert.Equal(2, space.Query<BkItem>().OnlyDeleted().ExecuteDelete(purge: true));
        Assert.Equal(1, space.Query<BkItem>().IncludeDeleted().Count());
        Assert.Equal([3], space.Query<BkTag>().Include(x => x.Items).Single().Items.Select(x => x.Id).ToArray());
    }

    [ConformanceFact]
    public void PurgeNeedsOnlyDeletedAndASoftDeleteClass()
    {
        using var factory = Factory();
        SeedItems(factory, 2);
        using var space = factory.CreateObjectSpace();

        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkItem>().ExecuteDelete(purge: true));
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BkRaw>().ExecuteDelete(purge: true));
        Assert.Equal(2, space.Query<BkItem>().Count()); // nothing ran
    }

    [ConformanceFact]
    public void APurgeOfAReferencedRowFailsAndNothingIsDeleted()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            var kept = seed.CreateObject<BaNote>(1);
            kept.Text = "referenced";
            seed.CreateObject<BaNote>(2).Text = "free";
            seed.CreateObject<BaRef>(1).Note = kept;
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace();
        Assert.Equal(2, space.Query<BaNote>().ExecuteDelete()); // soft: the row stays, so no foreign key complains

        Assert.Throws<SpoForeignKeyViolationException>(() => space.Query<BaNote>().OnlyDeleted().ExecuteDelete(purge: true));
        Assert.Equal(2, space.Query<BaNote>().OnlyDeleted().Count()); // the whole call rolled back: the free row is still there too
    }

    // --- Audit per affected row (card P1.F22.3 reopened, D-92) ---

    private ISpoObjectSpaceFactory AuditedFactory(SpoAuditLevel level, int? limit = null, Action<SpoAuditOptions>? configure = null,
        TimeProvider? clock = null)
    {
        var builder = new SpoModelBuilder().AddModule<BulkAuditedModule>().UseAudit(level, a => { a.NoSeals(); configure?.Invoke(a); });
        if (clock is not null)
            builder.UseTimeProvider(clock);
        var definition = builder.Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o =>
        {
            o.BulkAuditRowLimit = limit;
            o.AllowSystemObjectSpace = true;
        }));
    }

    private static void SeedAudited(ISpoObjectSpaceFactory factory, int count)
    {
        using var space = factory.CreateObjectSpace();
        for (var i = 1; i <= count; i++)
        {
            var changed = space.CreateObject<BaChanged>(i);
            changed.Text = "c" + i;
            var valued = space.CreateObject<BaValued>(i);
            valued.Text = "v" + i;
            valued.Card = "4111111111111111";
            space.CreateObject<BaBasic>(i).Text = "b" + i;
            space.CreateObject<BaPlain>(i).Text = "p" + i;
        }
        space.CommitChanges();
    }

    private static List<SpoAuditEntry> Entries<T>(ISpoObjectSpaceFactory factory, SpoAuditKind kind) where T : SPOLiteObject
    {
        using var reader = factory.CreateSystemObjectSpace("bulk-audit-test");
        return [.. reader.Audit.Query().ByEntity<T>().ByKind(kind).IncludeValues().ToList().OrderBy(static e => e.EntityKey, StringComparer.Ordinal)];
    }

    [ConformanceTheory]
    [InlineData(0)]
    [InlineData(1)]
    public void EmptyAndSingleRowWritesReportExactCountsAndAuditEntries(int rowCount)
    {
        using var factory = AuditedFactory(SpoAuditLevel.Changes);
        using var space = factory.CreateObjectSpace();
        var events = new List<(SpoWriteOperation Operation, int Count)>();
        space.BulkExecuted += (_, e) => events.Add((e.Operation, e.RowsAffected));

        if (rowCount == 1)
            space.CreateObject<BaChanged>(1).Text = "seed";
        Assert.Equal(rowCount, space.CommitChanges().Inserted.Count);

        var rows = space.Query<BaChanged>().Where(row => row.Id == 1);
        Assert.Equal(rowCount, rows.ExecuteUpdate(set => set.Set(row => row.Amount, 7)));
        Assert.Equal(rowCount, rows.ExecuteDelete());

        using var read = factory.CreateObjectSpace();
        Assert.Empty(read.Query<BaChanged>().ToList());
        Assert.Equal(Enumerable.Repeat(7, rowCount), read.Query<BaChanged>().OnlyDeleted().Select(row => row.Amount).ToList());
        foreach (var kind in new[] { SpoAuditKind.Create, SpoAuditKind.BulkUpdate, SpoAuditKind.BulkDelete })
            Assert.Equal(Enumerable.Repeat("1", rowCount), Entries<BaChanged>(factory, kind).Select(entry => entry.EntityKey));
        Assert.Equal([(SpoWriteOperation.Update, rowCount), (SpoWriteOperation.Delete, rowCount)], events);
    }

    [ConformanceFact]
    public void AStatementThatOverflowsWritesNoAuditEntry()
    {
        using var factory = AuditedFactory(SpoAuditLevel.Changes);
        SeedAudited(factory, 3);
        using var space = factory.CreateObjectSpace();
        var error = Assert.Throws<SpoValueException>(() => space.Query<BaChanged>().ExecuteUpdate(s => s.Set(x => x.Amount, x => x.Id * 1_000_000_000)));
        Assert.Equal("SPO1262", error.Code);
        Assert.Empty(Entries<BaChanged>(factory, SpoAuditKind.BulkUpdate));
        using var read = factory.CreateObjectSpace();
        Assert.Equal([0, 0, 0], read.Query<BaChanged>().OrderBy(x => x.Id).ToList().Select(x => x.Amount).ToList());
    }

    [ConformanceFact]
    public void LevelChangesWritesOneBulkEntryPerChangedRowInOneTransactionWithTheNewVersion()
    {
        using var factory = AuditedFactory(SpoAuditLevel.Changes);
        SeedAudited(factory, 4);
        using var space = factory.CreateObjectSpace();
        var events = new List<int>();
        space.BulkExecuted += (_, e) => events.Add(e.RowsAffected);

        Assert.Equal(3, space.Query<BaChanged>().Where(x => x.Id <= 3).ExecuteUpdate(s => s.Set(x => x.Text, "bulk")));

        var entries = Entries<BaChanged>(factory, SpoAuditKind.BulkUpdate);
        Assert.Equal(["1", "2", "3"], entries.Select(e => e.EntityKey));
        Assert.All(entries, e =>
        {
            Assert.Equal(SpoAuditKind.BulkUpdate, e.Kind);
            Assert.Null(e.Reason); // the reason stays the plain reason: none was given
            Assert.Equal(2L, e.RowVersion); // seeded at 1, the statement raised it
            Assert.Empty(e.Values); // level Changes records no values
        });
        Assert.Single(entries.Select(e => e.TransactionId).Distinct());
        Assert.Equal([3], events); // the event fires once, with the count
        Assert.Empty(Entries<BaChanged>(factory, SpoAuditKind.BulkDelete));
    }

    [ConformanceFact]
    public void ABulkEntryCarriesTheReasonTheObjectSpaceWasGiven()
    {
        using var factory = AuditedFactory(SpoAuditLevel.Changes);
        SeedAudited(factory, 1);
        using var space = factory.CreateObjectSpace();
        space.AuditReason = "month end";
        space.Query<BaChanged>().ExecuteUpdate(s => s.Set(x => x.Amount, 5));
        Assert.Equal("month end", Assert.Single(Entries<BaChanged>(factory, SpoAuditKind.BulkUpdate)).Reason);
    }

    [ConformanceFact]
    public void LevelValuesRecordsTheNewConstantAndMarksTheOldValueNotRecordedAndKeepsAMaskedFieldOut()
    {
        using var factory = AuditedFactory(SpoAuditLevel.Values);
        SeedAudited(factory, 2);
        using var space = factory.CreateObjectSpace();

        Assert.Equal(2, space.Query<BaValued>().ExecuteUpdate(s => s.Set(x => x.Text, "new").Set(x => x.Amount, x => x.Amount + 1).Set(x => x.Card, "5500000000000004")));

        var entries = Entries<BaValued>(factory, SpoAuditKind.BulkUpdate);
        Assert.Equal(2, entries.Count);
        foreach (var entry in entries)
        {
            var text = Assert.Single(entry.Values, v => v.FieldName == "Text");
            Assert.Equal(SpoAuditTreatment.Plain, text.Treatment);
            Assert.Equal("new", text.NewValue);
            Assert.Null(text.OldValue);
            Assert.Equal("not recorded", text.OldHint);
            // A field set from an expression has no one value, a masked field is never written: both are recorded as changed, without a value.
            foreach (var name in new[] { "Amount", "Card" })
            {
                var other = Assert.Single(entry.Values, v => v.FieldName == name);
                Assert.Equal(SpoAuditTreatment.Exclude, other.Treatment);
                Assert.DoesNotContain("5500000000000004", other.NewValue ?? "", StringComparison.Ordinal);
            }
        }
    }

    [ConformanceFact]
    public void ADeleteWritesDeleteEntriesAPurgeWritesPurgeEntriesAndAHardDeleteLeavesNoVersion()
    {
        using var factory = AuditedFactory(SpoAuditLevel.Values);
        SeedAudited(factory, 3);
        using var space = factory.CreateObjectSpace();

        Assert.Equal(2, space.Query<BaChanged>().Where(x => x.Id <= 2).ExecuteDelete()); // soft: an update of the deleted columns
        Assert.Equal(["1", "2"], Entries<BaChanged>(factory, SpoAuditKind.BulkDelete).Select(e => e.EntityKey));
        Assert.Equal(2, space.Query<BaChanged>().OnlyDeleted().ExecuteDelete(purge: true));
        Assert.Equal(["1", "2"], Entries<BaChanged>(factory, SpoAuditKind.BulkPurge).Select(e => e.EntityKey));

        Assert.Equal(3, space.Query<BaPlain>().ExecuteDelete());
        var hard = Entries<BaPlain>(factory, SpoAuditKind.BulkDelete);
        Assert.Equal(["1", "2", "3"], hard.Select(e => e.EntityKey));
        Assert.All(hard, e => Assert.Null(e.RowVersion));
        Assert.Equal(0, space.Query<BaPlain>().Count());
    }

    [ConformanceFact]
    public void LevelBasicWritesNoEntryAndTheStampsStayTheAudit()
    {
        using var factory = AuditedFactory(SpoAuditLevel.Values);
        SeedAudited(factory, 2);
        using var space = factory.CreateObjectSpace();
        Assert.Equal(2, space.Query<BaBasic>().ExecuteUpdate(s => s.Set(x => x.Text, "x")));
        Assert.Equal(2, space.Query<BaBasic>().ExecuteDelete());
        using var reader = factory.CreateSystemObjectSpace("bulk-audit-test");
        Assert.Empty(reader.Audit.Query().ByEntity<BaBasic>().ByKind(SpoAuditKind.BulkUpdate).ToList());
        Assert.Empty(reader.Audit.Query().ByEntity<BaBasic>().ByKind(SpoAuditKind.BulkDelete).ToList());
        Assert.Equal(2, space.Query<BaBasic>().OnlyDeleted().Count());
    }

    [ConformanceFact]
    public void MoreAuditedRowsThanTheLimitRollTheCallBackWithoutAChangeOrAnEntry()
    {
        using var factory = AuditedFactory(SpoAuditLevel.Changes, limit: 3);
        SeedAudited(factory, 4);
        using var space = factory.CreateObjectSpace();

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.Query<BaChanged>().ExecuteUpdate(s => s.Set(x => x.Amount, 9)));
        Assert.Equal("SPO1178", error.Code);
        Assert.Contains('4', error.Message);
        Assert.Equal(0, space.Query<BaChanged>().Where(x => x.Amount == 9).Count());
        Assert.Empty(Entries<BaChanged>(factory, SpoAuditKind.BulkUpdate));

        Assert.Equal(3, space.Query<BaChanged>().Where(x => x.Id <= 3).ExecuteUpdate(s => s.Set(x => x.Amount, 9)));
        Assert.Equal(3, Entries<BaChanged>(factory, SpoAuditKind.BulkUpdate).Count);
    }

    [ConformanceFact]
    public void TheEntriesAndTheChangesStandOrFallTogetherInsideABlock()
    {
        using var factory = AuditedFactory(SpoAuditLevel.Changes);
        SeedAudited(factory, 2);
        using var space = factory.CreateObjectSpace();

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            Assert.Equal(2, space.Query<BaChanged>().ExecuteUpdate(s => s.Set(x => x.Amount, 4)));
            throw new InvalidOperationException("the block fails after the statement");
        }));
        Assert.Equal(0, space.Query<BaChanged>().Where(x => x.Amount == 4).Count());
        Assert.Empty(Entries<BaChanged>(factory, SpoAuditKind.BulkUpdate));

        space.ExecuteInTransaction(_ => space.Query<BaChanged>().ExecuteUpdate(s => s.Set(x => x.Amount, 4)));
        Assert.Equal(2, Entries<BaChanged>(factory, SpoAuditKind.BulkUpdate).Count);
    }

    [ConformanceFact]
    public void AHardDeleteThatRemovesLinkRowsOfAnAuditedAssociationIsRefusedAndNothingChanges()
    {
        using var factory = AuditedFactory(SpoAuditLevel.Changes);
        using (var seed = factory.CreateObjectSpace())
        {
            var a = seed.CreateObject<BaLinkA>(1);
            a.Others.Add(seed.CreateObject<BaLinkB>(1));
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace();
        Assert.Equal(SpoObjectSpaceException.UnauditedWriteRefused, Assert.Throws<SpoObjectSpaceException>(() => space.Query<BaLinkA>().ExecuteDelete()).Code);
        Assert.Equal(1, space.Query<BaLinkA>().Count());
        Assert.Single(space.Query<BaLinkA>().Include(x => x.Others).Single().Others);
    }

    [ConformanceFact]
    public void AHardDeleteOfABasicClassWhoseLinkOtherEndIsAuditedIsRefusedAndTheLinksStay()
    {
        using var factory = AuditedFactory(SpoAuditLevel.Changes);
        using (var seed = factory.CreateObjectSpace())
        {
            var a = seed.CreateObject<BaLinkA>(1);
            a.Others.Add(seed.CreateObject<BaLinkB>(1));
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace();
        Assert.Equal(SpoObjectSpaceException.UnauditedWriteRefused, Assert.Throws<SpoObjectSpaceException>(() => space.Query<BaLinkB>().ExecuteDelete()).Code);
        Assert.Equal(1, space.Query<BaLinkB>().Count());
        Assert.Single(space.Query<BaLinkA>().Include(x => x.Others).Single().Others);
    }

    private sealed class BulkAuditReadAccess : ISpoAuditAccess, ISpoSynchronousAuditAccess
    {
        public bool IsAllowed(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken) =>
            permission == SpoAuditPermission.Read;

        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(IsAllowed(context, permission, cancellationToken));
    }

    [ConformanceFact]
    public void ABulkEntryOfAClassWithAProtectedFieldCarriesTheCompanyOfTheRowNotTheCurrentOne()
    {
        var tenantA = Guid.CreateVersion7();
        var tenantB = Guid.CreateVersion7();
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        var root = new byte[32];
        for (var i = 0; i < root.Length; i++) root[i] = (byte)(i + 5);
        var definition = new SpoModelBuilder().AddModule<BulkAuditCompanyModule>().UseTenantMode().UseCompanyMode()
            .UseAudit(SpoAuditLevel.Changes, a => a.NoSeals()).Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.UseAuditAccess(new BulkAuditReadAccess());
                o.UseTenantKeys(new BulkRootKey(root));
            }));
        SpoObjectSpaceOptions Options(Guid tenant, Guid current, params Guid[] active) => new()
        {
            Context = SpoExecutionContext.Create(b =>
            {
                b.UserId = "reader";
                b.TenantId = tenant;
                b.CurrentCompanyId = current;
                foreach (var company in active)
                    b.ActiveCompanyIds.Add(company);
            }),
        };
        var companies = new[] { (Company: companyA, Key: 1), (Company: companyB, Key: 2) };
        foreach (var tenant in new[] { tenantA, tenantB })
        {
            foreach (var (company, key) in companies)
            {
                using var seed = factory.CreateObjectSpace(Options(tenant, company));
                seed.CreateObject<BaCompany>(key).Amount = tenant == tenantA ? 1 : 2;
                seed.CommitChanges();
            }
        }

        using (var space = factory.CreateObjectSpace(Options(tenantA, companyA, companyB)))
            Assert.Equal(2, space.Query<BaCompany>().ExecuteUpdate(s => s.Set(x => x.Amount, 9)));

        foreach (var (company, key) in companies)
        {
            using var changed = factory.CreateObjectSpace(Options(tenantA, company));
            var changedRow = changed.Query<BaCompany>().Select(x => new { x.Id, x.Amount }).Single();
            Assert.Equal((key, 9), (changedRow.Id, changedRow.Amount));

            using var untouched = factory.CreateObjectSpace(Options(tenantB, company));
            var untouchedRow = untouched.Query<BaCompany>().Select(x => new { x.Id, x.Amount }).Single();
            Assert.Equal((key, 2), (untouchedRow.Id, untouchedRow.Amount));

            var entry = Assert.Single(changed.Audit.Query().ByEntity<BaCompany>().ByKind(SpoAuditKind.BulkUpdate).ToList());
            Assert.Equal(company, entry.CompanyId);
            Assert.Equal(key.ToString(System.Globalization.CultureInfo.InvariantCulture), entry.EntityKey);

            Assert.Empty(untouched.Audit.Query().ByEntity<BaCompany>().ByKind(SpoAuditKind.BulkUpdate).ToList());
        }
    }

    [ConformanceFact]
    public async Task BulkEntriesVerifyInTheSealChainAndAGetStateAtThroughThemIsUnknownNotWrong()
    {
        var clock = new AuditTestClock();
        var definition = new SpoModelBuilder().AddModule<BulkAuditedModule>().UseTimeProvider(clock)
            .UseAudit(SpoAuditLevel.Values, a => a.SealLag(TimeSpan.FromSeconds(30)).SealInterval(TimeSpan.FromDays(1))).Define();
        var provider = Db.CreateProvider();
        var root = new byte[32];
        for (var i = 0; i < root.Length; i++) root[i] = (byte)(i + 17);
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o =>
            {
                o.AllowSystemObjectSpace = true;
                o.UseTenantKeys(new BulkRootKey(root));
            }));
        SeedAudited(factory, 2);
        using var space = factory.CreateObjectSpace();
        var before = clock.Advance();
        clock.Advance();
        await space.Query<BaValued>().ExecuteUpdateAsync(s => s.Set(x => x.Text, "later"));

        using var sys = factory.CreateSystemObjectSpace("bulk-audit-seal");
        await sys.Audit.SealAsync(ignoreLag: true);
        var report = await sys.Audit.VerifyAsync();
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => $"{f.Kind}:{f.Detail}")));

        var row = sys.GetObjectByKey<BaValued>(1);
        var state = await sys.Audit.GetStateAtAsync(row!, before);
        Assert.NotNull(state);
        // The bulk entry holds no old value, so the text of that time is not known; it is not read as an empty text.
        Assert.NotEqual(SpoAuditFieldStatus.Known, state!.GetField("Text")!.Status);
    }

    [ConformanceFact]
    public async Task AGetStateAtThroughABulkUpdateAtLevelChangesKnowsNoFieldBeforeTheWrite()
    {
        var clock = new AuditTestClock();
        using var factory = AuditedFactory(SpoAuditLevel.Changes, clock: clock);
        SeedAudited(factory, 1);
        using var space = factory.CreateObjectSpace();
        var before = clock.Advance();
        clock.Advance();
        await space.Query<BaChanged>().ExecuteUpdateAsync(s => s.Set(x => x.Amount, 9));

        using var sys = factory.CreateSystemObjectSpace("bulk-state-changes");
        var state = await sys.Audit.GetStateAtAsync(sys.GetObjectByKey<BaChanged>(1)!, before);
        Assert.NotNull(state);
        // The entry has no field rows at this level, so which fields the statement set is not known: none of them is read from the row after it.
        Assert.NotEqual(SpoAuditFieldStatus.Known, state!.GetField("Amount")!.Status);
        Assert.NotEqual(SpoAuditFieldStatus.Known, state.GetField("Text")!.Status);
    }

    // The bulk marker is the entry kind, which no caller text can set: a commit whose reason says "bulk" is an ordinary commit.
    [ConformanceFact]
    public async Task ACommitWhoseReasonStartsWithBulkIsNotTreatedAsBulk()
    {
        var clock = new AuditTestClock();
        using var factory = AuditedFactory(SpoAuditLevel.Values, clock: clock);
        using var space = factory.CreateObjectSpace();
        var row = space.CreateObject<BaValued>(1);
        row.Text = "first";
        space.CommitChanges();
        var before = clock.Advance();
        clock.Advance();
        space.AuditReason = "bulk import";
        row.Text = "second";
        space.CommitChanges();

        using var sys = factory.CreateSystemObjectSpace("bulk-reason");
        var history = await sys.Audit.ForObjectAsync(sys.GetObjectByKey<BaValued>(1)!);
        var update = Assert.Single(history, e => e.Kind == SpoAuditKind.Update);
        Assert.Equal("bulk import", update.Reason);
        Assert.Equal("first", Assert.Single(update.Values, v => v.FieldName == "Text").OldValue);

        var obj = sys.GetObjectByKey<BaValued>(1)!;
        var state = await sys.Audit.GetStateAtAsync(obj, before);
        Assert.Equal(SpoAuditFieldStatus.Known, state!.GetField("Text")!.Status);
        Assert.Equal("first", state.GetField("Text")!.Value);

        await sys.Audit.RevertAsync(obj, update.TransactionId);
        Assert.Equal("first", obj.Text);
    }

    private sealed class BulkRootKey(byte[] root) : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])root.Clone();
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])root.Clone());
    }
}
