using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A folder that documents refer to.</summary>
[SpoEntity("3e8b2a71-5c4d-4f0e-9a1b-7d6c5e4f3a01")]
public partial class WgFolder : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A tag with a text key that documents refer to.</summary>
[SpoEntity("3e8b2a71-5c4d-4f0e-9a1b-7d6c5e4f3a02")]
[SpoMaxLength(40)]
public partial class WgTag : SPOLiteObject<string>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A document with an amount, a folder and a tag; its server hook rewrites a title that starts with "hook".</summary>
[SpoEntity("3e8b2a71-5c4d-4f0e-9a1b-7d6c5e4f3a03")]
public partial class WgDoc : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3), SpoAssociation("WgDoc-Folder")] public partial WgFolder? Folder { get; set; }
    [SpoField(4), SpoAssociation("WgDoc-Tag")] public partial WgTag? Tag { get; set; }

    protected override void OnSavingServer(SpoSavingContext save)
    {
        if (Title.StartsWith("hook", StringComparison.Ordinal))
            Title = "hooked";
    }
}

public sealed class WriteGateModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [WgFolder.SpoMetadata, WgTag.SpoMetadata, WgDoc.SpoMetadata];
}

/// <summary>
/// The write gate (card P1.F10.8, D-88, D-78, D-123): registered gates see every change of a commit with its original and new values,
/// inside the transaction, behind <c>OnSavingServer</c> and before the first statement; a denial fails the whole commit with
/// <see cref="SpoAccessDeniedException"/> and writes nothing. The built-in rules refuse a reference to a row the context cannot read,
/// an update or delete outside the query filter of its operation, and an owned row of company mode under an owner of another company.
/// Rows are seeded through a model without gates and filters on the same database.
/// </summary>
public abstract class WriteGateTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Alice = "alice";
    private const string Bob = "bob";

    private readonly RecordingTrace _trace = new();

    /// <summary>A gate that answers with a function and records what it saw.</summary>
    private sealed class Gate(Func<SpoChangeEntry, SpoGateResult> answer) : ISpoWriteGate
    {
        public List<(string Type, SpoWriteOperation Operation)> Seen { get; } = [];

        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context)
        {
            Seen.Add((change.Type.ClrName, change.Operation));
            return answer(change);
        }
    }

    /// <summary>
    /// Folders are read only when created by the current user; tags whose name starts with "hidden" are hidden; documents are updated
    /// and deleted only while their amount is below 100.
    /// </summary>
    private sealed class Rules : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context)
        {
            if (operation == SpoOperation.Read && type.ClrName == WgFolder.SpoMetadata.ClrName)
                return SpoFilter.FromLambda<WgFolder>(x => x.CreatedBy == SpoFilterContext.UserId);
            if (operation == SpoOperation.Read && type.ClrName == WgTag.SpoMetadata.ClrName)
                return SpoFilter.FromLambda<WgTag>(x => !x.Name.StartsWith("hidden", StringComparison.Ordinal));
            if (operation != SpoOperation.Read && type.ClrName == WgDoc.SpoMetadata.ClrName)
                return SpoFilter.FromLambda<WgDoc>(x => x.Amount < 100);
            return null;
        }
    }

    private SpoModel Plain() => new SpoModelBuilder().AddModule<WriteGateModule>().UseTrace(_trace).Build(NewProvider());

    private SpoModel Gated(ISpoQueryFilter? filter, params ISpoWriteGate[] gates)
    {
        var builder = new SpoModelBuilder().AddModule<WriteGateModule>().UseTrace(_trace);
        if (filter is not null)
            builder.UseQueryFilter(filter);
        foreach (var gate in gates)
            builder.UseWriteGate(gate);
        return builder.Build(NewProvider());
    }

    // The read statements the commit ran for one entity class, from the trace's command kind and entity, so the check does not depend
    // on how a provider quotes names or renders a key list.
    private List<SpoTraceCommand> QueriesOn(string entity) =>
        [.. _trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Query } c && c.Entity == entity)
            .Select(e => e.Command!)];

    private ISpoObjectSpace Open(SpoModel model, string user) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = user));

    // Folders 1 and 2 of alice; document 1 (10) in folder 1 and document 2 (500), both of alice.
    private void Seed()
    {
        using var alice = Open(Plain(), Alice);
        alice.CreateObject<WgFolder>(1).Name = "f1";
        alice.CreateObject<WgFolder>(2).Name = "f2";
        var one = alice.CreateObject<WgDoc>(1);
        (one.Title, one.Amount, one.Folder) = ("d1", 10, alice.GetObjectByKey<WgFolder>(1));
        var two = alice.CreateObject<WgDoc>(2);
        (two.Title, two.Amount) = ("d2", 500);
        alice.CommitChanges();
    }

    private WgDoc Stored(int id)
    {
        using var plain = Open(Plain(), Alice);
        var doc = plain.GetObjectByKey<WgDoc>(id);
        Assert.NotNull(doc);
        _ = (doc.Folder?.Name, doc.Tag?.Name); // loaded while the ObjectSpace lives
        return doc;
    }

    [ConformanceFact]
    public void AGateThatDeniesAPropertyFailsTheCommitWritesNothingAndKeepsTheChanges()
    {
        Seed();
        (int Original, int Current)? seen = null;
        var gate = new Gate(change =>
        {
            if (change.Operation != SpoWriteOperation.Update || !change.IsChanged(nameof(WgDoc.Amount)))
                return SpoGateResult.Allow;
            seen = (change.Original<int>(nameof(WgDoc.Amount)), change.Current<int>(nameof(WgDoc.Amount)));
            return SpoGateResult.Deny("amount-locked");
        });
        using var alice = Open(Gated(null, gate), Alice);
        var doc = alice.GetObjectByKey<WgDoc>(1)!;
        doc.Title = "secret-title";
        doc.Amount = 4711;

        var denied = Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);

        Assert.Equal(SpoAccessDeniedException.ErrorCode, denied.Code);
        Assert.Equal(WgDoc.SpoMetadata.ClrName, denied.Entity);
        Assert.Equal(SpoWriteOperation.Update, denied.Operation);
        Assert.Equal("amount-locked", denied.ReasonCode);
        Assert.Contains("SPO1168", denied.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("4711", denied.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-title", denied.Message, StringComparison.Ordinal);
        Assert.Equal((10, 4711), seen);
        var stored = Stored(1);
        Assert.Equal(("d1", 10), (stored.Title, stored.Amount));
        // The failed commit keeps the tracking state (D-123): the changes are still there, and the next commit asks again.
        Assert.Equal((4711, "secret-title"), (doc.Amount, doc.Title));
        Assert.Contains(doc, alice.ModifiedObjects);
        Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);
    }

    [ConformanceFact]
    public void EveryGateSeesEachChangeOnceAndAllGatesMustAllow()
    {
        Seed();
        var first = new Gate(_ => SpoGateResult.Allow);
        var second = new Gate(_ => SpoGateResult.Allow);
        using (var alice = Open(Gated(null, first, second), Alice))
        {
            var created = alice.CreateObject<WgDoc>(3);
            created.Title = "d3";
            alice.GetObjectByKey<WgDoc>(1)!.Title = "d1-changed";
            alice.Delete(alice.GetObjectByKey<WgDoc>(2)!);
            alice.CommitChanges();
        }
        var doc = WgDoc.SpoMetadata.ClrName;
        Assert.Equal([(doc, SpoWriteOperation.Insert), (doc, SpoWriteOperation.Update), (doc, SpoWriteOperation.Delete)],
            first.Seen.OrderBy(s => s.Operation));
        Assert.Equal(first.Seen, second.Seen);

        var denier = new Gate(_ => SpoGateResult.Deny("no"));
        using var bob = Open(Gated(null, new Gate(_ => SpoGateResult.Allow), denier), Bob);
        bob.CreateObject<WgDoc>(4).Title = "d4";
        Assert.Equal("no", Assert.Throws<SpoAccessDeniedException>(bob.CommitChanges).ReasonCode);
        using var check = Open(Plain(), Alice);
        Assert.Null(check.GetObjectByKey<WgDoc>(4));
    }

    [ConformanceFact]
    public void AnAnswerNobodySetIsADenial()
    {
        Seed();
        using var alice = Open(Gated(null, new Gate(_ => default)), Alice);
        alice.CreateObject<WgDoc>(3).Title = "d3";

        Assert.Equal(SpoGateResult.UnspecifiedReason, Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges).ReasonCode);
    }

    [ConformanceFact]
    public void TheGateRunsAfterOnSavingServerAndSeesTheValuesItSet()
    {
        string? title = null;
        var gate = new Gate(change =>
        {
            title = change.Current<string>(nameof(WgDoc.Title));
            return SpoGateResult.Allow;
        });
        using var alice = Open(Gated(null, gate), Alice);
        alice.CreateObject<WgDoc>(5).Title = "hook-me";
        alice.CommitChanges();

        Assert.Equal("hooked", title);
        Assert.Equal("hooked", Stored(5).Title);
    }

    [ConformanceFact]
    public void ADenialInsideATransactionBlockRollsBackThatCommitOnly()
    {
        var gate = new Gate(change => change.Current<string>(nameof(WgDoc.Title)) == "deny" ? SpoGateResult.Deny("titled") : SpoGateResult.Allow);
        using var alice = Open(Gated(null, gate), Alice);

        alice.ExecuteInTransaction(_ =>
        {
            alice.CreateObject<WgDoc>(10).Title = "kept";
            alice.CommitChanges();
            alice.GetObjectByKey<WgDoc>(10)!.Amount = 7;
            var refused = alice.CreateObject<WgDoc>(11);
            refused.Title = "deny";
            Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);
            alice.Rollback(); // gives the refused changes up; what the block wrote stays
        });

        var kept = Stored(10);
        Assert.Equal(("kept", 0), (kept.Title, kept.Amount));
        using var check = Open(Plain(), Alice);
        Assert.Null(check.GetObjectByKey<WgDoc>(11));
    }

    [ConformanceFact]
    public void AReferenceToARowTheFilterHidesIsRefused()
    {
        Seed();
        using var alice = Open(Gated(new Rules()), Alice);
        var doc = alice.GetObjectByKey<WgDoc>(1)!;
        var folder = alice.GetObjectByKey<WgFolder>(2)!;
        // Forged: folder 2 now belongs to bob, so alice can no longer read it.
        Db.Execute("UPDATE \"WgFolder\" SET \"CreatedBy\" = 'bob' WHERE \"Id\" = 2");
        doc.Folder = folder;

        var denied = Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);

        Assert.Equal((WgDoc.SpoMetadata.ClrName, SpoWriteOperation.Update, SpoAccessDeniedException.ReferenceNotReadable),
            (denied.Entity, denied.Operation, denied.ReasonCode));
        Assert.Equal(1, Stored(1).Folder!.Id);
    }

    [ConformanceFact]
    public void AReferenceToARowCreatedInTheSameCommitIsJudgedInMemory()
    {
        Seed();
        using var alice = Open(Gated(new Rules()), Alice);
        var folder = alice.CreateObject<WgFolder>(3);
        folder.Name = "new";
        var doc = alice.CreateObject<WgDoc>(3);
        (doc.Title, doc.Folder) = ("d3", folder);
        var watch = new System.Runtime.CompilerServices.StrongBox<int>();
        FilterEvaluator.Watch.Value = watch;
        _trace.Clear();
        try
        {
            // The new folder is created by alice, as the insert stamps it: allowed, judged by one evaluator in memory.
            alice.CommitChanges();
        }
        finally
        {
            FilterEvaluator.Watch.Value = null;
        }
        Assert.Equal(1, watch.Value);
        Assert.Equal(3, Stored(3).Folder!.Id);

        var tag = alice.CreateObject<WgTag>("t-hidden");
        tag.Name = "hidden-new";
        var other = alice.CreateObject<WgDoc>(4);
        (other.Title, other.Tag) = ("d4", tag);
        var denied = Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);
        Assert.Equal((SpoWriteOperation.Insert, SpoAccessDeniedException.ReferenceNotReadable), (denied.Operation, denied.ReasonCode));
        using var check = Open(Plain(), Alice);
        Assert.Null(check.GetObjectByKey<WgTag>("t-hidden"));
    }

    [ConformanceFact]
    public void TwoHundredChangedReferencesToOneTargetClassRunOneStatement()
    {
        using (var seed = Open(Plain(), Alice))
        {
            for (var i = 1; i <= 50; i++)
                seed.CreateObject<WgFolder>(i).Name = "f" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            seed.CommitChanges();
        }
        using var alice = Open(Gated(new Rules()), Alice);
        var folders = alice.Query<WgFolder>().OrderBy(x => x.Id).ToList();
        for (var i = 0; i < 200; i++)
        {
            var doc = alice.CreateObject<WgDoc>(100 + i);
            (doc.Title, doc.Folder) = ("d", folders[i % folders.Count]);
        }
        _trace.Clear();

        alice.CommitChanges();

        var count = Assert.Single(QueriesOn(WgFolder.SpoMetadata.ClrName));
        Assert.Contains("COUNT", count.Sql, StringComparison.OrdinalIgnoreCase);
        using var check = Open(Plain(), Alice);
        Assert.Equal(200, check.Query<WgDoc>().Count(x => x.Id >= 100));
    }

    [ConformanceTheory]
    [InlineData("x'); DROP TABLE \"WgDoc\"; --")]
    [InlineData("' OR '1'='1")]
    [InlineData("a/*b*/;c")]
    public void HostileKeysStayDataInTheReferenceCheck(string hostile)
    {
        using (var seed = Open(Plain(), Alice))
        {
            seed.CreateObject<WgTag>(hostile).Name = "plain";
            seed.CommitChanges();
        }
        using var alice = Open(Gated(new Rules()), Alice);
        var doc = alice.CreateObject<WgDoc>(7);
        (doc.Title, doc.Tag) = ("d7", alice.GetObjectByKey<WgTag>(hostile));
        _trace.Clear();

        alice.CommitChanges();

        var check = Assert.Single(QueriesOn(WgTag.SpoMetadata.ClrName));
        Assert.DoesNotContain(hostile, check.Sql, StringComparison.Ordinal);
        Assert.Contains(check.Parameters, p => p.Type == typeof(string)); // the key is bound, never inlined
        Assert.Equal(hostile, Stored(7).Tag!.Id);
    }

    [ConformanceFact]
    public void AnUpdateOrDeleteOutsideTheFilterOfItsOperationIsRefused()
    {
        Seed();
        using var alice = Open(Gated(new Rules()), Alice);
        var inside = alice.GetObjectByKey<WgDoc>(1)!;

        inside.Amount = 50;
        alice.CommitChanges();
        Assert.Equal(50, Stored(1).Amount);

        // New values out of the filter: the row would leave the user's reach.
        inside.Amount = 500;
        var moved = Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);
        Assert.Equal((SpoWriteOperation.Update, SpoAccessDeniedException.RowFilter), (moved.Operation, moved.ReasonCode));
        Assert.Equal(50, Stored(1).Amount);
        alice.Rollback();

        // Old values out of the filter: reading is free, changing is not, also back into reach.
        var outside = alice.GetObjectByKey<WgDoc>(2)!;
        outside.Amount = 5;
        Assert.Equal(SpoAccessDeniedException.RowFilter, Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges).ReasonCode);
        alice.Rollback();
        alice.Delete(outside);
        var deleted = Assert.Throws<SpoAccessDeniedException>(alice.CommitChanges);
        Assert.Equal((SpoWriteOperation.Delete, SpoAccessDeniedException.RowFilter), (deleted.Operation, deleted.ReasonCode));
        Assert.Equal(500, Stored(2).Amount);
    }

    [ConformanceFact]
    public void WithoutGatesFiltersOrCompanyModeTheCommitRunsNoExtraStatement()
    {
        Seed();
        using var alice = Open(Plain(), Alice);
        var doc = alice.GetObjectByKey<WgDoc>(1)!;
        doc.Folder = alice.GetObjectByKey<WgFolder>(2);
        _trace.Clear();

        alice.CommitChanges();

        Assert.Empty(QueriesOn(WgFolder.SpoMetadata.ClrName));
    }

    [ConformanceFact]
    public void ASystemObjectSpaceDoesNotAskTheGates()
    {
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        var gate = new Gate(_ => SpoGateResult.Deny("everything"));
        var definition = new SpoModelBuilder().AddModule<WriteGateModule>().Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => { o.AllowSystemObjectSpace = true; o.UseWriteGate(gate); }));

        using (var user = factory.CreateObjectSpace())
        {
            user.CreateObject<WgDoc>(20).Title = "user";
            Assert.Equal("everything", Assert.Throws<SpoAccessDeniedException>(user.CommitChanges).ReasonCode);
        }
        using (var system = factory.CreateSystemObjectSpace("write gate test"))
        {
            system.CreateObject<WgDoc>(21).Title = "system";
            system.CommitChanges();
        }
        Assert.Single(gate.Seen);
        Assert.Equal("system", Stored(21).Title);
    }

    // ---- Company mode ----

    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000002ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000002cb");

    private ISpoObjectSpace OpenCompanies(SpoModel model, Guid current, params Guid[] alsoActive) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.CurrentCompanyId = current;
            foreach (var company in alsoActive)
                b.ActiveCompanyIds.Add(company);
        }));

    [ConformanceFact]
    public void AChildMovedUnderAnOwnerOfAnotherCompanyIsRefused()
    {
        var model = new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().UseTrace(_trace).Build(NewProvider());
        foreach (var (company, at) in new[] { (CompanyA, 1), (CompanyB, 11) })
        {
            using var seed = OpenCompanies(model, company);
            var invoice = seed.CreateObject<CmInvoice>(at);
            invoice.Text = "i" + at.ToString(System.Globalization.CultureInfo.InvariantCulture);
            invoice.Lines.Add(seed.CreateObject<CmLine>(at));
            seed.CreateObject<CmInvoice>(at + 1).Text = "second";
            seed.CommitChanges();
        }
        using var space = OpenCompanies(model, CompanyA, CompanyB);
        var line = space.GetObjectByKey<CmLine>(1)!;

        // Another owner of the same company is fine.
        line.Invoice = space.GetObjectByKey<CmInvoice>(2);
        space.CommitChanges();

        line.Invoice = space.GetObjectByKey<CmInvoice>(11);
        var denied = Assert.Throws<SpoAccessDeniedException>(space.CommitChanges);

        Assert.Equal((CmLine.SpoMetadata.ClrName, SpoWriteOperation.Update, SpoAccessDeniedException.Company),
            (denied.Entity, denied.Operation, denied.ReasonCode));
        using var check = OpenCompanies(model, CompanyA);
        Assert.Equal(2, check.GetObjectByKey<CmLine>(1)!.Invoice!.Id);
    }

    // ---- Company on the change entry ----

    private sealed record Seen(string Type, SpoWriteOperation Operation, Guid? Company, Guid? Original);

    /// <summary>A public gate that records the company values of the entry it is shown.</summary>
    private sealed class CompanyGate(Action<SpoChangeEntry>? inspect = null) : ISpoWriteGate
    {
        public List<Seen> Entries { get; } = [];

        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context)
        {
            Entries.Add(new(change.Type.ClrName, change.Operation, change.CompanyId, change.OriginalCompanyId));
            inspect?.Invoke(change);
            return SpoGateResult.Allow;
        }
    }

    /// <summary>The internal gate of the security package's kind: it receives the company values as arguments.</summary>
    private sealed class CompanySpaceGate : ISpoSpaceWriteGate
    {
        public List<Seen> Entries { get; } = [];

        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) => SpoGateResult.Allow;

        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context, ISpoObjectSpace space, Guid? companyId, Guid? originalCompanyId)
        {
            Entries.Add(new(change.Type.ClrName, change.Operation, companyId, originalCompanyId));
            return SpoGateResult.Allow;
        }
    }

    private (SpoModel Model, CompanyGate Public, CompanySpaceGate Space) CompanyGated(Action<SpoChangeEntry>? inspect = null)
    {
        var gate = new CompanyGate(inspect);
        var spaceGate = new CompanySpaceGate();
        var model = new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().UseWriteGate(spaceGate).UseWriteGate(gate).UseTrace(_trace).Build(NewProvider());
        return (model, gate, spaceGate);
    }

    private void SeedCompanies()
    {
        var model = new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().Build(NewProvider());
        foreach (var (company, at) in new[] { (CompanyA, 1), (CompanyB, 11) })
        {
            using var seed = OpenCompanies(model, company);
            seed.CreateObject<CmInvoice>(at).Text = "i" + at.ToString(System.Globalization.CultureInfo.InvariantCulture);
            seed.CreateObject<CmInvoice>(at + 1).Text = "second";
            seed.CommitChanges();
        }
    }

    [ConformanceFact]
    public void ThePublicGateSeesTheCompanyOfAnInsertAnUpdateAndADeleteAsTheInternalGateDoes()
    {
        SeedCompanies();
        var (model, gate, spaceGate) = CompanyGated();
        using var space = OpenCompanies(model, CompanyA, CompanyB);

        space.CreateObject<CmInvoice>(3).Text = "new";
        space.CommitChanges();
        space.GetObjectByKey<CmInvoice>(1)!.Text = "changed a";
        space.GetObjectByKey<CmInvoice>(11)!.Text = "changed b";
        space.CommitChanges();
        space.Delete(space.GetObjectByKey<CmInvoice>(12)!);
        space.CommitChanges();

        Assert.Contains(new Seen(CmInvoice.SpoMetadata.ClrName, SpoWriteOperation.Insert, CompanyA, null), gate.Entries);
        Assert.Contains(new Seen(CmInvoice.SpoMetadata.ClrName, SpoWriteOperation.Update, CompanyA, CompanyA), gate.Entries);
        Assert.Contains(new Seen(CmInvoice.SpoMetadata.ClrName, SpoWriteOperation.Update, CompanyB, CompanyB), gate.Entries);
        Assert.Contains(new Seen(CmInvoice.SpoMetadata.ClrName, SpoWriteOperation.Delete, CompanyB, CompanyB), gate.Entries);
        Assert.Equal(4, gate.Entries.Count);
        Assert.Equal(spaceGate.Entries, gate.Entries);
    }

    [ConformanceFact]
    public void ThePublicGateSeesNoCompanyForAClassWithoutOne()
    {
        SeedCompanies();
        var (model, gate, spaceGate) = CompanyGated();
        using var space = OpenCompanies(model, CompanyA);

        space.CreateObject<CmCountry>(1).Name = "Land";
        space.CommitChanges();
        space.GetObjectByKey<CmCountry>(1)!.Name = "Country";
        space.CommitChanges();

        Assert.Equal(
            [new Seen(CmCountry.SpoMetadata.ClrName, SpoWriteOperation.Insert, null, null), new Seen(CmCountry.SpoMetadata.ClrName, SpoWriteOperation.Update, null, null)],
            gate.Entries);
        Assert.Equal(spaceGate.Entries, gate.Entries);
    }

    [ConformanceFact]
    public void AMovedChildIsSeenInTheCompanyOfItsNewOwnerAndAReferenceNeedsItsNavigationName()
    {
        SeedCompanies();
        var seedModel = new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().Build(NewProvider());
        using (var seed = OpenCompanies(seedModel, CompanyA))
        {
            seed.GetObjectByKey<CmInvoice>(1)!.Lines.Add(seed.CreateObject<CmLine>(1));
            seed.CommitChanges();
        }
        object? original = null;
        object? current = null;
        Exception? byKeyProperty = null;
        var (model, gate, spaceGate) = CompanyGated(change =>
        {
            if (change.Type.ClrName != CmLine.SpoMetadata.ClrName)
                return;
            original = change.Original<int>(nameof(CmLine.Invoice));
            current = change.Current<int>(nameof(CmLine.Invoice));
            byKeyProperty = Record.Exception(() => change.Original<int>("InvoiceId"));
        });
        using var space = OpenCompanies(model, CompanyA, CompanyB);

        space.GetObjectByKey<CmLine>(1)!.Invoice = space.GetObjectByKey<CmInvoice>(2);
        space.CommitChanges();

        Assert.Equal(new Seen(CmLine.SpoMetadata.ClrName, SpoWriteOperation.Update, CompanyA, CompanyA), Assert.Single(gate.Entries));
        Assert.Equal(spaceGate.Entries, gate.Entries);
        Assert.Equal(1, Assert.IsType<int>(original)); // a reference reads as its key
        Assert.Equal(2, Assert.IsType<int>(current));
        Assert.IsType<ArgumentException>(byKeyProperty);
    }
}
