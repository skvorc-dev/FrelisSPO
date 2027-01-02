using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A class that refers to its own kind through an optional reference, so objects can form a cycle.</summary>
[SpoDatabaseKey]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c31")]
public partial class DkRing : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(10)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("DkRing-Next")] public partial DkRing? Next { get; set; }
}

/// <summary>A class with a key the application's side fills (a Guid), referring to a class with a generated key.</summary>
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c32")]
public partial class DkMemo : SPOBaseObject
{
    [SpoField(1), SpoAssociation("DkMemo-Ring")] public partial DkRing? Ring { get; set; }
}

[SpoDatabaseKey]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c33")]
public partial class DkBoss : SPOLiteObject<int>;

/// <summary>Requires a boss. With <see cref="DkLead"/>, a boss that requires a team, two objects can require each other.</summary>
[SpoDatabaseKey]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c34")]
public partial class DkTeam : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("DkTeam-Boss")] public partial DkBoss Boss { get; set; }
}

[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c35")]
public partial class DkLead : DkBoss
{
    [SpoField(1), SpoAssociation("DkLead-Team")] public partial DkTeam Team { get; set; }
}

/// <summary>A data subject whose key the database generates; it has no protected value of its own (SPO1313 would refuse one).</summary>
[SpoDatabaseKey, SpoDataSubject]
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c38")]
public partial class DkSubject : SPOObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A personal-data value whose subject is one reference away.</summary>
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c39")]
public partial class DkRecord : SPOBaseObject
{
    [SpoField(1), SpoAssociation("DkSubject-Records")] public partial DkSubject? Person { get; set; }
    [SpoField(2), SpoGdpr] public string? Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); }
}

/// <summary>A personal-data value whose subject is two references away.</summary>
[SpoEntity("9b1c4e20-6a7d-4f31-8c52-1d0e9a7b3c3a")]
public partial class DkAnnex : SPOBaseObject
{
    [SpoField(1), SpoAssociation("DkRecord-Annexes")] public partial DkRecord? Record { get; set; }
    [SpoField(2), SpoGdpr] public string? Secret { get => field; set => SetPropertyValue(nameof(Secret), ref field, value); }
}

public sealed class DkSubjectModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DkSubject.SpoMetadata, DkRecord.SpoMetadata, DkAnnex.SpoMetadata];
}

public sealed class DkReferenceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        DkOrder.SpoMetadata, DkLine.SpoMetadata, DkTag.SpoMetadata, DkParty.SpoMetadata, DkPerson.SpoMetadata, DkNote.SpoMetadata,
        DkRing.SpoMetadata, DkMemo.SpoMetadata,
    ];
}

public sealed class DkCycleModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DkBoss.SpoMetadata, DkTeam.SpoMetadata, DkLead.SpoMetadata];
}

/// <summary>References to new objects whose key the database generates (card P1.F20.2b, D-135): order, cycles, failures and blocks.</summary>
public abstract class DatabaseKeyReferenceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace _trace = new();

    private SpoModel Model<TModule>() where TModule : ISpoModule, new() => new SpoModelBuilder().AddModule<TModule>().UseTrace(_trace).Build(NewProvider());

    private long Number(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private static (DkOrder Order, DkLine[] Lines) Order(ISpoObjectSpace space)
    {
        // The lines first, so the order of creation is not the order of the inserts.
        var lines = new[] { space.CreateObject<DkLine>(), space.CreateObject<DkLine>(), space.CreateObject<DkLine>() };
        var order = space.CreateObject<DkOrder>();
        order.Code = "A";
        foreach (var line in lines)
            line.Order = order;
        return (order, lines);
    }

    private IReadOnlyList<string> Statements() =>
        [.. _trace.Entries.Where(static e => e.Id == SpoTraceEvent.CommandStart).Select(static e => e.Command!.Sql)];

    private void AssertSaved(DkOrder order, DkLine[] lines)
    {
        Assert.True(order.Id > 0);
        Assert.All(lines, l => Assert.Same(order, l.Order));
        Assert.Equal(3L, Number($"SELECT count(*) FROM \"DkLine\" WHERE \"Order\" = {order.Id.ToString(CultureInfo.InvariantCulture)}"));
        Assert.Equal(3L, Number("SELECT count(*) FROM \"DkLine\""));
        Assert.Equal(1L, Number("SELECT count(*) FROM \"DkOrder\""));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AParentIsInsertedFirstAndItsChildrenCarryItsKey(bool async)
    {
        using var space = Open(Model<DkReferenceModule>());
        var (order, lines) = Order(space);
        Assert.All(lines, l => Assert.Same(order, l.Order));
        _trace.Clear();

        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();

        Assert.Contains("DkOrder", Statements()[0], StringComparison.Ordinal);
        AssertSaved(order, lines);
        Assert.Empty(space.ModifiedObjects);
        Assert.Equal(3, order.Lines.Count);
    }

    [ConformanceFact]
    public void ACycleOfOptionalReferencesAndAReferenceToItselfAreSetBehindTheInserts()
    {
        var model = Model<DkReferenceModule>();
        using var space = Open(model);
        var (a, b, self) = (space.CreateObject<DkRing>(), space.CreateObject<DkRing>(), space.CreateObject<DkRing>());
        (a.Name, b.Name, self.Name) = ("a", "b", "self");
        (a.Next, b.Next, self.Next) = (b, a, self);

        space.CommitChanges();

        Assert.True(a.Id > 0 && b.Id > 0 && self.Id > 0);
        using var check = Open(model);
        Assert.Equal(b.Id, check.GetObjectByKey<DkRing>(a.Id)!.Next!.Id);
        Assert.Equal(a.Id, check.GetObjectByKey<DkRing>(b.Id)!.Next!.Id);
        Assert.Equal(self.Id, check.GetObjectByKey<DkRing>(self.Id)!.Next!.Id);
        Assert.Empty(space.ModifiedObjects);
    }

    [ConformanceFact]
    public void AChangeFromOnePendingTargetToAnotherIsAChangeAndSavedRowsTakeNewTargets()
    {
        var model = Model<DkReferenceModule>();
        using var space = Open(model);
        var (first, second) = (space.CreateObject<DkOrder>(), space.CreateObject<DkOrder>());
        (first.Code, second.Code) = ("1", "2");
        var line = space.CreateObject<DkLine>();
        line.Order = first;
        line.Order = second;

        Assert.Same(second, line.Order);
        Assert.Empty(first.Lines);
        Assert.Same(line, Assert.Single(second.Lines));
        space.CommitChanges();
        Assert.Equal((long)second.Id, Number("SELECT \"Order\" FROM \"DkLine\""));

        // A row that is saved already moves to a new one: the insert comes first, the update carries the new key. So do a link row and
        // many rows of a class with a key of its own.
        var third = space.CreateObject<DkOrder>();
        third.Code = "3";
        line.Order = third;
        var tag = space.CreateObject<DkTag>();
        tag.Id = 7;
        third.Tags.Add(tag);
        var ring = space.CreateObject<DkRing>();
        var memos = Enumerable.Range(0, 20).Select(_ => space.CreateObject<DkMemo>()).ToList();
        memos.ForEach(m => m.Ring = ring);
        space.CommitChanges();

        Assert.Equal((long)third.Id, Number("SELECT \"Order\" FROM \"DkLine\""));
        Assert.Equal((long)third.Id, Number("SELECT \"DkOrder\" FROM \"DkOrderTags\""));
        Assert.Equal(20L, Number($"SELECT count(*) FROM \"DkMemo\" WHERE \"Ring\" = {ring.Id.ToString(CultureInfo.InvariantCulture)}"));
    }

    [ConformanceFact]
    public void ACommitThatFailsBehindTheParentLeavesTheChildrenHoldingItAndTheRetryWritesItsNewKey()
    {
        var model = Model<DkReferenceModule>();
        using var space = Open(model);
        var (order, lines) = Order(space);
        var (one, two) = (space.CreateObject<DkNote>(), space.CreateObject<DkNote>());
        (one.Title, two.Title) = ("same", "same");
        _trace.Clear();

        Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());

        Assert.Contains(Statements(), static s => s.Contains("DkOrder", StringComparison.Ordinal));
        Assert.Equal(0, order.Id);
        Assert.All(lines, l => Assert.Same(order, l.Order));
        Assert.All(lines, static l => Assert.Equal(0L, l.Id));
        Assert.Equal(0L, Number("SELECT count(*) FROM \"DkLine\""));

        two.Title = "other";
        space.CommitChanges();
        AssertSaved(order, lines);
    }

    [ConformanceTheory]
    [InlineData("constraint")]
    [InlineData("conflict")]
    [InlineData("timeout")]
    [InlineData("handler")]
    public async Task AFailedSaveKeepsThePendingGraphAndRetryWritesItOnce(string failure)
    {
        var model = Model<DkReferenceModule>();
        int existingId;
        using (var seed = Open(model))
        {
            var existing = seed.CreateObject<DkOrder>();
            existing.Code = "stored";
            seed.CreateObject<DkTag>().Id = 7;
            seed.CommitChanges();
            existingId = existing.Id;
        }

        var timeout = TimeSpan.FromSeconds(30);
        var clock = new DeadlineClock();
        await using var space = Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { Timeout = timeout });
        ((SpoObjectSpace)space).CallTimeoutClock = clock;
        var prior = space.GetObjectByKey<DkOrder>(existingId)!;
        var tag = space.GetObjectByKey<DkTag>(7)!;
        prior.Code = "pending update";
        if (failure == "conflict")
        {
            using var concurrent = Open(model);
            concurrent.GetObjectByKey<DkOrder>(existingId)!.Code = "concurrent update";
            concurrent.CommitChanges();
        }

        var (order, lines) = Order(space);
        order.Tags.Add(tag);
        var first = space.CreateObject<DkNote>();
        var second = space.CreateObject<DkNote>();
        first.Title = "first";
        second.Title = failure == "constraint" ? "first" : "second";
        var modified = space.ModifiedObjects.ToArray();
        var keyNotifications = 0;
        order.PropertyChanged += (_, e) => keyNotifications += e.PropertyName == nameof(DkOrder.Id) ? 1 : 0;
        _trace.Clear();

        switch (failure)
        {
            case "constraint":
                await Assert.ThrowsAsync<SpoUniqueViolationException>(() => space.CommitChangesAsync());
                Assert.Contains(Statements(), static sql => sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)
                    && sql.Contains("DkOrder", StringComparison.Ordinal));
                break;
            case "conflict":
                var conflict = await Assert.ThrowsAsync<SpoConcurrencyException>(() => space.CommitChangesAsync());
                Assert.Same(prior, conflict.Object);
                break;
            case "timeout":
                space.Committing += Expire;
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.CommitChangesAsync());
                space.Committing -= Expire;
                Assert.True(((SpoObjectSpace)space).LastCommitWasCancelled);
                break;
            case "handler":
                space.Committing += Reject;
                Assert.Equal("stop this save", (await Assert.ThrowsAsync<InvalidOperationException>(
                    () => space.CommitChangesAsync())).Message);
                space.Committing -= Reject;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(failure));
        }

        Assert.Equal("pending update", prior.Code);
        Assert.Equal(0, order.Id);
        Assert.Equal(0, keyNotifications);
        Assert.All(lines, line =>
        {
            Assert.Equal(0L, line.Id);
            Assert.Same(order, line.Order);
        });
        Assert.Equal(lines, order.Lines.ToArray());
        Assert.Same(tag, Assert.Single(order.Tags));
        Assert.Same(order, Assert.Single(tag.Orders));
        Assert.Equal(modified.Length, space.ModifiedObjects.Count);
        Assert.All(modified, obj => Assert.Contains(obj, space.ModifiedObjects));
        Assert.Equal(1L, Number("SELECT count(*) FROM \"DkOrder\""));
        Assert.Equal(0L, Number("SELECT count(*) FROM \"DkLine\""));
        Assert.Equal(0L, Number("SELECT count(*) FROM \"DkOrderTags\""));
        Assert.Equal(0L, Number("SELECT count(*) FROM \"DkNote\""));

        if (failure == "conflict")
        {
            await space.ReloadObjectAsync(prior);
            prior.Code = "pending update";
        }
        second.Title = "second";
        var result = await space.CommitChangesAsync();

        Assert.Equal(6, result.Inserted.Count);
        Assert.Same(prior, Assert.Single(result.Updated));
        Assert.Single(result.LinkChanges);
        Assert.Equal(1, keyNotifications);
        Assert.True(order.Id > 0);
        Assert.All(lines, line => Assert.True(line.Id > 0));
        Assert.Empty(space.ModifiedObjects);
        Assert.True((await space.CommitChangesAsync()).IsEmpty);
        Assert.Equal(2L, Number("SELECT count(*) FROM \"DkOrder\""));
        Assert.Equal(3L, Number("SELECT count(*) FROM \"DkLine\""));
        Assert.Equal(1L, Number("SELECT count(*) FROM \"DkOrderTags\""));
        Assert.Equal(2L, Number("SELECT count(*) FROM \"DkNote\""));
        using var fresh = Open(model);
        var savedPrior = fresh.GetObjectByKey<DkOrder>(existingId)!;
        Assert.Equal("pending update", savedPrior.Code);
        Assert.Equal(failure == "conflict" ? 3L : 2L, savedPrior.Version);
        var stored = fresh.GetObjectByKey<DkOrder>(order.Id)!;
        Assert.Equal(lines.Select(line => line.Id).Order(), stored.Lines.Select(line => line.Id).Order());
        Assert.Equal(tag.Id, Assert.Single(stored.Tags).Id);

        void Expire(object? sender, SpoCommittingEventArgs e) => clock.Advance(timeout);
        static void Reject(object? sender, SpoCommittingEventArgs e) => throw new InvalidOperationException("stop this save");
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOuterRollbackMakesTheKeysPendingAgainAndALaterCommitWorks(bool async)
    {
        var model = Model<DkReferenceModule>();
        using var space = Open(model);
        var (order, lines) = Order(space);
        var announced = 0;
        order.PropertyChanged += (_, e) => announced += e.PropertyName == "Id" ? 1 : 0;
        var inside = 0;
        DkLine? late = null;

        void Body()
        {
            space.CommitChanges();
            inside = order.Id;
            Assert.True(inside > 0);
            Assert.Same(order, space.GetObjectByKey<DkOrder>(inside));
            // A second commit of the block refers to the object the first one inserted.
            late = space.CreateObject<DkLine>();
            late.Order = order;
            space.CommitChanges();
            throw new InvalidOperationException("undo");
        }

        if (async)
            await Assert.ThrowsAsync<InvalidOperationException>(() => space.ExecuteInTransactionAsync(_ =>
            {
                Body();
                return Task.CompletedTask;
            }));
        else
            Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ => Body()));

        Assert.Equal(0, order.Id);
        Assert.Equal(0L, late!.Id);
        Assert.Equal(0, announced);
        Assert.All(lines.Append(late), l => Assert.Same(order, l.Order));
        Assert.All(lines, l => Assert.True(space.IsNewObject(l)));
        Assert.Null(space.GetObjectByKey<DkOrder>(inside));
        Assert.Equal(0L, Number("SELECT count(*) FROM \"DkOrder\""));

        space.ExecuteInTransaction(_ => space.CommitChanges());

        Assert.Equal(1, announced);
        Assert.Equal(4L, Number($"SELECT count(*) FROM \"DkLine\" WHERE \"Order\" = {order.Id.ToString(CultureInfo.InvariantCulture)}"));
        Assert.Empty(space.ModifiedObjects);
    }

    [ConformanceFact]
    public void AnInnerRollbackUndoesItsOwnKeysAndTheOuterBlockKeepsItsOwn()
    {
        var model = Model<DkReferenceModule>();
        using var space = Open(model);
        var outer = space.CreateObject<DkOrder>();
        outer.Code = "outer";
        DkOrder? inner = null;

        space.ExecuteInTransaction(_ =>
        {
            space.CommitChanges();
            var kept = outer.Id;
            Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
            {
                inner = space.CreateObject<DkOrder>();
                inner.Code = "inner";
                space.CommitChanges();
                Assert.True(inner.Id > 0);
                throw new InvalidOperationException("undo");
            }));
            Assert.Equal(0, inner!.Id);
            Assert.Equal(kept, outer.Id);
        });

        Assert.True(outer.Id > 0);
        space.CommitChanges();
        Assert.True(inner!.Id > 0);
        Assert.Equal(2L, Number("SELECT count(*) FROM \"DkOrder\""));
    }

    [ConformanceFact]
    public void ATargetTheCommitDoesNotInsertIsRefusedBeforeAnythingIsWritten()
    {
        using var space = Open(Model<DkReferenceModule>());
        var order = space.CreateObject<DkOrder>();
        var line = space.CreateObject<DkLine>();
        line.Order = order;
        void Excluding(object? sender, SpoCommittingEventArgs e) => e.Exclude(order);
        space.Committing += Excluding;
        _trace.Clear();

        var excluded = AssertCode("SPO1501", () => space.CommitChanges());
        Assert.Contains(nameof(DkLine), excluded.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(DkOrder), excluded.Message, StringComparison.Ordinal);
        space.Committing -= Excluding;

        // A new target that was deleted again is nowhere, though the reference still holds it.
        space.Delete(order);
        line.Order = order;
        AssertCode("SPO1501", () => space.CommitChanges());
        Assert.Empty(Statements());
        Assert.Equal(0L, Number("SELECT count(*) FROM \"DkLine\""));
    }

    [ConformanceFact]
    public void ALinkToATargetTheCommitDoesNotInsertAndATargetOfAnotherObjectSpaceAreRefused()
    {
        var model = Model<DkReferenceModule>();
        using var space = Open(model);
        var order = space.CreateObject<DkOrder>();
        var tag = space.CreateObject<DkTag>();
        tag.Id = 9;
        order.Tags.Add(tag);
        void Excluding(object? sender, SpoCommittingEventArgs e) => e.Exclude(order);
        space.Committing += Excluding;
        _trace.Clear();

        AssertCode("SPO1501", () => space.CommitChanges());

        Assert.Empty(Statements());
        space.Committing -= Excluding;
        space.CommitChanges();
        Assert.Equal(1L, Number("SELECT count(*) FROM \"DkOrderTags\""));

        // A new object of another ObjectSpace has no key here, and this commit will never give it one.
        using var other = Open(model);
        var foreign = other.CreateObject<DkOrder>();
        var line = space.CreateObject<DkLine>();
        line.Order = foreign;
        _trace.Clear();
        AssertCode("SPO1501", () => space.CommitChanges());
        Assert.Empty(Statements());
    }

    private sealed class SubjectRoot : ISpoTenantKeyProvider
    {
        private static byte[] Root() => [.. Enumerable.Range(11, 32).Select(static i => (byte)i)];

        public byte[]? GetRootKey(Guid tenantId) => Root();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(Root());
    }

    [ConformanceFact]
    public void AProtectedValueWhoseSubjectHasNoKeyYetIsRefusedOneAndTwoReferencesAway()
    {
        var model = new SpoModelBuilder().AddModule<DkSubjectModule>().UseTenantKeys(new SubjectRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10))
            .UseTrace(_trace).Build(NewProvider());
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(static b => b.UserId = "alice"));
        var subject = space.CreateObject<DkSubject>();
        var record = space.CreateObject<DkRecord>();
        (record.Person, record.Secret) = (subject, "hidden");
        _trace.Clear();

        // The value is encrypted for its subject in front of the inserts, so the subject's key has to exist.
        var direct = AssertCode("SPO1501", () => space.CommitChanges());
        Assert.Contains(nameof(DkRecord), direct.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(DkSubject), direct.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden", direct.Message, StringComparison.Ordinal);

        // Two references away: the record is left out of the commit, so only the annex's path leads to the pending subject.
        var annex = space.CreateObject<DkAnnex>();
        (annex.Record, annex.Secret) = (record, "further");
        void Excluding(object? sender, SpoCommittingEventArgs e) => e.Exclude(record);
        space.Committing += Excluding;
        var further = AssertCode("SPO1501", () => space.CommitChanges());
        Assert.Contains(nameof(DkAnnex), further.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(DkSubject), further.Message, StringComparison.Ordinal);
        space.Committing -= Excluding;
        Assert.Empty(Statements());
        Assert.Equal(0L, Number("SELECT count(*) FROM \"DkSubject\""));

        // Saved first, the subject is like any other, and the values read back.
        space.Delete(annex);
        space.Delete(record);
        space.CommitChanges();
        var (later, more) = (space.CreateObject<DkRecord>(), space.CreateObject<DkAnnex>());
        (later.Person, later.Secret, more.Record, more.Secret) = (subject, "hidden", later, "further");
        space.CommitChanges();

        using var check = Db.OpenObjectSpace(model, SpoExecutionContext.Create(static b => b.UserId = "alice"));
        Assert.Equal("hidden", check.GetObjectByKey<DkRecord>(later.Id)!.Secret);
        Assert.Equal("further", check.GetObjectByKey<DkAnnex>(more.Id)!.Secret);
    }

    [ConformanceFact]
    public void ACycleOfRequiredReferencesBetweenPendingObjectsIsRefusedBeforeAnyStatement()
    {
        using var space = Open(Model<DkCycleModule>());
        var (team, lead) = (space.CreateObject<DkTeam>(), space.CreateObject<DkLead>());
        team.Boss = lead;
        lead.Team = team;
        _trace.Clear();

        var error = AssertCode("SPO1500", () => space.CommitChanges());

        Assert.Contains("Dk", error.Message, StringComparison.Ordinal);
        Assert.Empty(Statements());
        Assert.Equal((0, 0), (team.Id, lead.Id));
    }

    [ConformanceFact]
    public void OnlyAGeneratedKeyIsUnknownBeforeTheInsert()
    {
        Assert.All(new[] { DkOrder.SpoMetadata, DkLead.SpoMetadata, DkPerson.SpoMetadata }, static m => Assert.False(m.KeyKnownBeforeInsert));
        Assert.All(new[] { DkMemo.SpoMetadata, DkTag.SpoMetadata }, static m => Assert.True(m.KeyKnownBeforeInsert));
    }

    private static SpoObjectSpaceException AssertCode(string code, Action action)
    {
        var error = Assert.Throws<SpoObjectSpaceException>(action);
        Assert.Equal(code, error.Code);
        return error;
    }
}
