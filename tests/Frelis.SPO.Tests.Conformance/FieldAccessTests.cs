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

/// <summary>An employee with a salary some contexts may not read and a note some may not write.</summary>
[SpoEntity("5b1f7c2e-8a3d-4e6f-b0c9-2d4e6f8a1c01")]
public partial class FaEmployee : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Salary { get => GetPropertyValue(nameof(Salary), ref field); set => SetPropertyValue(nameof(Salary), ref field, value); }
    [SpoField(3), SpoMaxLength(40)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
    [SpoField(4)] public int Grade { get; set => SetPropertyValue(ref field, value); }
}

public sealed class FieldAccessModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FaEmployee.SpoMetadata];
}

/// <summary>
/// Field access (card P1.F10.9, D-88): a field not granted for read is left out of every select list, its property throws and a query
/// over it is refused before it runs; a field not granted for write fails the commit that writes it before any statement. Rows are
/// seeded and checked through a model without field access on the same database.
/// </summary>
public abstract class FieldAccessTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace _trace = new();

    /// <summary>Denies the fields named for read and for write; grants everything else. Counts the questions.</summary>
    private sealed class Access(string[] noRead, string[] noWrite) : ISpoFieldAccess
    {
        public int Asked { get; private set; }

        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context)
        {
            Asked++;
            var denied = operation == SpoOperation.Read ? noRead : noWrite;
            return denied.Contains(field.ClrName) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
        }
    }

    private SpoModel Plain() => new SpoModelBuilder().AddModule<FieldAccessModule>().Build(NewProvider());

    private SpoModel Guarded(ISpoFieldAccess access) =>
        new SpoModelBuilder().AddModule<FieldAccessModule>().UseTrace(_trace).UseFieldAccess(access).Build(NewProvider());

    private SpoModel NoSalaryRead() => Guarded(new Access(["Salary"], []));

    private ISpoObjectSpace OpenAs(SpoModel model) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "alice"));

    // Employees 1 (ann, 5000, "n1", grade 3) and 2 (bob, 7000, "n2", grade 4).
    private void Seed()
    {
        using var space = OpenAs(Plain());
        var ann = space.CreateObject<FaEmployee>(1);
        (ann.Name, ann.Salary, ann.Note, ann.Grade) = ("ann", 5000, "n1", 3);
        var bob = space.CreateObject<FaEmployee>(2);
        (bob.Name, bob.Salary, bob.Note, bob.Grade) = ("bob", 7000, "n2", 4);
        space.CommitChanges();
    }

    private FaEmployee Stored(int id)
    {
        using var space = OpenAs(Plain());
        var employee = space.GetObjectByKey<FaEmployee>(id);
        Assert.NotNull(employee);
        return employee;
    }

    // The SQL of every read the trace saw. The checks only look for a column name that must be absent, so a provider's quoting does not matter.
    private List<string> ReadSql() =>
        [.. _trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Get or SpoTraceOperation.Query or SpoTraceOperation.Load })
            .Select(e => e.Command!.Sql)];

    private static void AssertNotGranted(FaEmployee employee)
    {
        var error = Assert.Throws<SpoFieldNotGrantedException>(() => employee.Salary);
        Assert.Equal(SpoFieldNotGrantedException.ErrorCode, error.Code);
        Assert.Equal("Salary", error.Property);
        Assert.Equal(FaEmployee.SpoMetadata.ClrName, error.Entity);
        Assert.DoesNotContain("5000", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AReadDeniedColumnIsNotSelectedAndItsPropertyThrows()
    {
        Seed();
        using var space = OpenAs(NoSalaryRead());

        var byKey = space.GetObjectByKey<FaEmployee>(1)!;
        var queried = space.Query<FaEmployee>().Where(x => x.Name == "bob").ToList().Single();

        Assert.Equal("ann", byKey.Name);
        Assert.Equal(3, byKey.Grade);
        AssertNotGranted(byKey);
        AssertNotGranted(queried);
        Assert.False(space.IsGranted(byKey, nameof(FaEmployee.Salary)));
        Assert.True(space.IsGranted(byKey, nameof(FaEmployee.Name)));
        var reads = ReadSql();
        Assert.True(reads.Count >= 2); // the read by key and the query
        Assert.All(reads, sql => Assert.DoesNotContain("salary", sql, StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceFact]
    public void AReadOnlyQueryAndAKeyedLoadWithholdTheColumnToo()
    {
        Seed();
        using var space = OpenAs(NoSalaryRead());

        var readOnly = space.Query<FaEmployee>().ReadOnly().Where(x => x.Id == 2).ToList().Single();
        FaEmployee? locked = null;
        space.ExecuteInTransaction(_ => locked = space.GetForUpdate<FaEmployee>(1, SpoLockMode.Exclusive));

        Assert.Equal("bob", readOnly.Name);
        AssertNotGranted(readOnly);
        AssertNotGranted(locked!);
        Assert.All(ReadSql(), sql => Assert.DoesNotContain("salary", sql, StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceFact]
    public async Task ACountOrAggregateOverAnOrderByAReadDeniedFieldIsRefused()
    {
        Seed();
        await using var space = OpenAs(NoSalaryRead());
        IQueryable<FaEmployee> Sorted() => space.Query<FaEmployee>().OrderBy(x => x.Salary);

        Assert.Equal("Salary", Assert.Throws<SpoFieldNotGrantedException>(() => Sorted().Count()).Property);
        Assert.Throws<SpoFieldNotGrantedException>(() => Sorted().LongCount());
        Assert.Throws<SpoFieldNotGrantedException>(() => Sorted().Any());
        Assert.Throws<SpoFieldNotGrantedException>(() => Sorted().Max(x => x.Grade));
        await Assert.ThrowsAsync<SpoFieldNotGrantedException>(() => Sorted().CountAsync());
        await Assert.ThrowsAsync<SpoFieldNotGrantedException>(() => Sorted().SumAsync(x => x.Grade));
    }

    private sealed class NoReadOfEmployees : ISpoSpaceQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) => null;

        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context, ISpoObjectSpace space) => null;

        public bool GrantsRead(EntityMetadata type, ISpoExecutionContext context, ISpoObjectSpace space) => type.ClrName != FaEmployee.SpoMetadata.ClrName;
    }

    [ConformanceFact]
    public async Task AClassWithoutAReadGrantIsRefusedBeforeItsWithheldFieldsAreNamed()
    {
        Seed();
        var model = new SpoModelBuilder().AddModule<FieldAccessModule>().UseQueryFilter(new NoReadOfEmployees())
            .UseFieldAccess(new Access(["Salary"], [])).Build(NewProvider());
        using var space = OpenAs(model);
        IQueryable<FaEmployee> All() => space.Query<FaEmployee>();

        var reads = new Dictionary<string, Func<Task>>
        {
            ["filter"] = () => Task.FromResult(All().Where(x => x.Salary > 1).ToList()),
            ["filter async"] = () => All().Where(x => x.Salary > 1).ToListAsync(),
            ["sorted page"] = () => Task.FromResult(All().OrderBy(x => x.Salary).Skip(1).Take(1).ToList()),
            ["projection"] = () => Task.FromResult(All().Select(x => x.Salary).ToList()),
            ["projection async"] = () => All().Select(x => x.Salary).ToListAsync(),
            ["keyset page"] = () => Task.FromResult(All().OrderBy(x => x.Salary).ToPageAfter(null, 2)),
            ["keyset page async"] = () => All().OrderBy(x => x.Salary).ToPageAfterAsync(null, 2),
            ["count"] = () => Task.FromResult(All().Where(x => x.Salary > 1).Count()),
            ["sorted count"] = () => Task.FromResult(All().OrderBy(x => x.Salary).Count()),
            ["sorted count async"] = () => All().OrderBy(x => x.Salary).CountAsync(),
            ["sum"] = () => Task.FromResult(All().Sum(x => x.Salary)),
        };
        foreach (var (name, read) in reads)
        {
            var denied = await Assert.ThrowsAsync<SpoAccessDeniedException>(read);
            Assert.True(SpoAccessDeniedException.TypeNotGranted == denied.ReasonCode, name);
        }
    }

    [ConformanceFact]
    public async Task EvaluateAppliesTheSameFieldGrantsToBothForms()
    {
        Seed();
        await using var space = OpenAs(NoSalaryRead());
        var filter = SpoFilter.FromLambda<FaEmployee>(x => x.Id > 0);
        var typed = Assert.Throws<SpoFieldNotGrantedException>(
            () => space.Evaluate<FaEmployee, int>(filter, source => source.Sum(x => x.Salary)));
        var runtime = await Assert.ThrowsAsync<SpoFieldNotGrantedException>(
            () => space.EvaluateAsync(typeof(FaEmployee), SpoAggregate.Sum, nameof(FaEmployee.Salary), filter, default));
        Assert.Equal(nameof(FaEmployee.Salary), typed.Property);
        Assert.Equal(nameof(FaEmployee.Salary), runtime.Property);
    }

    [ConformanceFact]
    public void AQueryOverAReadDeniedFieldIsRefusedBeforeItRuns()
    {
        Seed();
        using var space = OpenAs(NoSalaryRead());
        var q = space.Query<FaEmployee>();

        var refused = new (string Name, Action Run)[]
        {
            ("Where", () => q.Where(x => x.Salary > 6000).ToList()),
            ("OrderBy", () => q.OrderBy(x => x.Salary).ToList()),
            ("GroupBy", () => q.GroupBy(x => x.Salary).Select(g => new { g.Key, Count = g.Count() }).ToList()),
            // A group condition or group order over an aggregate of the field probes its value as well as the aggregate in the select list.
            ("Group condition", () => q.GroupBy(x => x.Id).Where(g => g.Max(x => x.Salary) > 6000).Select(g => g.Key).ToList()),
            ("Group order", () => q.GroupBy(x => x.Id).OrderBy(g => g.Sum(x => x.Salary)).Select(g => g.Key).ToList()),
            ("Sum",() => q.Sum(x => x.Salary)),
            ("Max", () => q.Max(x => x.Salary)),
            ("Select", () => q.Select(x => x.Salary).ToList()),
            ("Select object", () => q.Select(x => new { x.Name, x.Salary }).ToList()),
            ("FindObject", () => space.FindObject<FaEmployee>(x => x.Salary == 5000)),
        };
        foreach (var (name, run) in refused)
        {
            var before = ReadSql().Count;
            var error = Assert.Throws<SpoFieldNotGrantedException>(run);
            Assert.True(error.Property == "Salary", name);
            Assert.True(ReadSql().Count == before, name); // nothing ran
        }

        Assert.Equal(["ann", "bob"], q.OrderBy(x => x.Name).Select(x => x.Name).ToList());
        Assert.Equal(7, q.Sum(x => x.Grade));
    }

    [ConformanceFact]
    public void PromotedIntegerComparisonsStillRequireTheFieldGrant()
    {
        Seed();
        using var space = OpenAs(NoSalaryRead());
        var q = space.Query<FaEmployee>();
        var value = 3.5;
        double[] impossible = [3.5, 4.5];
        var filter = SpoFilter.FromLambda<FaEmployee>(x => x.Salary != value);
        Assert.Contains(nameof(FaEmployee.Salary), filter.Fields);
        foreach (Action run in new Action[]
        {
            () => q.Where(x => x.Salary == value).ToList(),
            () => q.Where(x => x.Salary != value).ToList(),
            () => q.Where(x => impossible.Contains(x.Salary)).ToList(),
            () => q.Where(filter).ToList(),
        })
        {
            var before = ReadSql().Count;
            var error = Assert.Throws<SpoFieldNotGrantedException>(run);
            Assert.Equal(nameof(FaEmployee.Salary), error.Property);
            Assert.Equal(before, ReadSql().Count);
        }
    }

    [ConformanceFact]
    public void AnObjectWithADeniedFieldCanBeChangedInItsOtherFieldsAndSaved()
    {
        Seed();
        using (var space = OpenAs(NoSalaryRead()))
        {
            var ann = space.GetObjectByKey<FaEmployee>(1)!;
            ann.Name = "anna";
            space.CommitChanges();
            AssertNotGranted(ann);
        }

        var stored = Stored(1);
        Assert.Equal("anna", stored.Name);
        Assert.Equal(5000, stored.Salary);
    }

    [ConformanceFact]
    public void SettingAReadDeniedFieldThatMayBeWrittenWritesItAndItStaysNotGrantedAfterTheCommit()
    {
        Seed();
        using (var space = OpenAs(NoSalaryRead()))
        {
            var ann = space.GetObjectByKey<FaEmployee>(1)!;
            ann.Salary = 5500;
            Assert.Equal(5500, ann.Salary); // the code's own value
            Assert.True(space.IsGranted(ann, nameof(FaEmployee.Salary)));
            space.CommitChanges();
            AssertNotGranted(ann);
        }

        Assert.Equal(5500, Stored(1).Salary);
    }

    [ConformanceFact]
    public void AWriteDeniedFieldFailsTheCommitAndWritesNothing()
    {
        Seed();
        using var space = OpenAs(Guarded(new Access([], ["Note"])));
        var ann = space.GetObjectByKey<FaEmployee>(1)!;
        Assert.Equal("n1", ann.Note); // the read is granted
        ann.Name = "anna";
        ann.Note = "changed";

        var error = Assert.Throws<SpoAccessDeniedException>(space.CommitChanges);

        Assert.Equal(SpoAccessDeniedException.FieldNotGranted, error.ReasonCode);
        Assert.Equal(SpoWriteOperation.Update, error.Operation);
        Assert.Contains(ann, space.ModifiedObjects);
        var stored = Stored(1);
        Assert.Equal(("ann", "n1"), (stored.Name, stored.Note));
    }

    [ConformanceFact]
    public void ANewObjectThatSetsAWriteDeniedFieldIsNotInserted()
    {
        Seed();
        using (var space = OpenAs(Guarded(new Access([], ["Note"]))))
        {
            var cy = space.CreateObject<FaEmployee>(3);
            (cy.Name, cy.Note) = ("cy", "secret");
            var error = Assert.Throws<SpoAccessDeniedException>(space.CommitChanges);
            Assert.Equal(SpoWriteOperation.Insert, error.Operation);

            cy.Note = "";
            var dee = space.CreateObject<FaEmployee>(4);
            dee.Name = "dee";
            space.Delete(cy);
            space.CommitChanges(); // a new object that leaves the field alone is inserted
        }

        using var plain = OpenAs(Plain());
        Assert.Null(plain.GetObjectByKey<FaEmployee>(3));
        Assert.Equal("dee", plain.GetObjectByKey<FaEmployee>(4)!.Name);
    }

    [ConformanceFact]
    public void ReloadAndRollbackReturnTheSlotToNotGranted()
    {
        Seed();
        using var space = OpenAs(NoSalaryRead());
        var ann = space.GetObjectByKey<FaEmployee>(1)!;

        ann.Salary = 1;
        space.Rollback();
        AssertNotGranted(ann);

        ann.Salary = 2;
        ann.Name = "x";
        space.ReloadObject(ann);
        AssertNotGranted(ann);
        Assert.Equal("ann", ann.Name);

        space.Refresh();
        AssertNotGranted(ann);
        Assert.Equal(5000, Stored(1).Salary);
    }

    [ConformanceFact]
    public void TheAnswersAreKeptPerObjectSpaceAndType()
    {
        Seed();
        var access = new Access(["Salary"], []);
        var model = Guarded(access);
        using (var space = OpenAs(model))
        {
            _ = space.GetObjectByKey<FaEmployee>(1);
            _ = space.Query<FaEmployee>().ToList();
            _ = space.GetObjectByKey<FaEmployee>(2);
        }
        var perSpace = access.Asked;
        Assert.True(perSpace > 0);

        using (var other = OpenAs(model))
            _ = other.GetObjectByKey<FaEmployee>(1);
        Assert.Equal(2 * perSpace, access.Asked);
    }

    /// <summary>A gate rule on an original value: a salary may not be lowered.</summary>
    private sealed class NoLowerSalary : ISpoWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) =>
            change.IsChanged(nameof(FaEmployee.Salary)) && change.Current<int>(nameof(FaEmployee.Salary)) < change.Original<int>(nameof(FaEmployee.Salary))
                ? SpoGateResult.Deny("salary-lowered")
                : SpoGateResult.Allow;
    }

    [ConformanceFact]
    public void AGateRuleOnTheOriginalOfAReadDeniedFieldFailsClosed()
    {
        Seed();
        var model = new SpoModelBuilder().AddModule<FieldAccessModule>().UseWriteGate(new NoLowerSalary())
            .UseFieldAccess(new Access(["Salary"], [])).Build(NewProvider());
        using (var space = OpenAs(model))
        {
            var ann = space.GetObjectByKey<FaEmployee>(1)!;
            ann.Salary = 1000; // lower than the stored 5000; a default original of 0 would let the rule pass
            ann.Name = "anna";

            var error = Assert.Throws<SpoFieldNotGrantedException>(space.CommitChanges);

            Assert.Equal("Salary", error.Property);
            Assert.Throws<SpoFieldNotGrantedException>(() => space.GetOriginalValue(ann, nameof(FaEmployee.Salary)));
            Assert.Contains(ann, space.ModifiedObjects); // the changes are kept, as after any failed commit
        }

        var stored = Stored(1);
        Assert.Equal((5000, "ann"), (stored.Salary, stored.Name));
    }

    /// <summary>Updates only employees whose salary is below 10000: a filter the commit evaluates in memory.</summary>
    private sealed class SalaryCap : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Update ? SpoFilter.FromLambda<FaEmployee>(x => x.Salary < 10000) : null;
    }

    [ConformanceFact]
    public void TheEvaluatorInMemoryThrowsOnANotGrantedSlotInsteadOfReadingADefault()
    {
        Seed();
        var model = new SpoModelBuilder().AddModule<FieldAccessModule>().UseQueryFilter(new SalaryCap())
            .UseFieldAccess(new Access(["Salary"], [])).Build(NewProvider());
        using var space = OpenAs(model);
        var ann = space.GetObjectByKey<FaEmployee>(1)!;
        ann.Name = "anna";

        var error = Assert.Throws<SpoFieldNotGrantedException>(space.CommitChanges);

        Assert.Equal("Salary", error.Property);
        Assert.Equal("ann", Stored(1).Name);
    }

    [ConformanceTheory]
    [InlineData("Id")]
    [InlineData("Version")]
    [InlineData("CreatedBy")]
    public void DenyingAFieldTheSaveNeedsIsAnError(string field)
    {
        Seed();
        using var space = OpenAs(Guarded(new Access([field], [])));

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.GetObjectByKey<FaEmployee>(1));

        Assert.Equal(SpoObjectSpaceException.FieldAccessRequired, error.Code);
        Assert.Contains(field, error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void DenyingTheReadOfAHandWrittenGetterIsAnError()
    {
        Seed();
        using var space = OpenAs(Guarded(new Access(["Grade"], [])));

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.Query<FaEmployee>().ToList());

        Assert.Equal(SpoObjectSpaceException.FieldAccessRequired, error.Code);
    }

    [ConformanceFact]
    public void ASystemObjectSpaceDoesNotAskTheFieldAccess()
    {
        Seed();
        var access = new Access(["Salary"], ["Note"]);
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        var definition = new SpoModelBuilder().AddModule<FieldAccessModule>().Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => { o.AllowSystemObjectSpace = true; o.UseFieldAccess(access); }));
        using (var system = factory.CreateSystemObjectSpace("field access test"))
        {
            var ann = system.GetObjectByKey<FaEmployee>(1)!;
            Assert.Equal(5000, ann.Salary);
            ann.Note = "system";
            system.CommitChanges();
        }
        Assert.Equal(0, access.Asked);
        using (var user = factory.CreateObjectSpace())
            AssertNotGranted(user.GetObjectByKey<FaEmployee>(1)!);
        Assert.True(access.Asked > 0);
    }

    [ConformanceFact]
    public void AFieldAccessThatGrantsEverythingChangesNothing()
    {
        Seed();
        using var space = OpenAs(Guarded(new Access([], [])));

        var ann = space.GetObjectByKey<FaEmployee>(1)!;
        ann.Note = "x";
        space.CommitChanges();

        Assert.Equal(5000, ann.Salary);
        Assert.True(space.IsGranted(ann, nameof(FaEmployee.Salary)));
        Assert.Contains(ReadSql(), sql => sql.Contains("salary", StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceFact]
    public void ASoftDeleteThatCarriesAWriteDeniedChangedFieldFailsTheCommitAndWritesNothing()
    {
        Seed();
        using var space = OpenAs(Guarded(new Access([], ["Note"])));
        var ann = space.GetObjectByKey<FaEmployee>(1)!;
        ann.Note = "changed";
        space.Delete(ann);

        var error = Assert.Throws<SpoAccessDeniedException>(space.CommitChanges);

        Assert.Equal(SpoAccessDeniedException.FieldNotGranted, error.ReasonCode);
        Assert.Equal(SpoWriteOperation.Delete, error.Operation);
        Assert.Contains(ann, space.ModifiedObjects);
        var stored = Stored(1); // still there: not deleted, nothing written
        Assert.Equal(("ann", "n1"), (stored.Name, stored.Note));
    }

    [ConformanceFact]
    public void ASoftDeleteWithOnlyGrantedOrUnchangedFieldsWorks()
    {
        Seed();
        using (var space = OpenAs(Guarded(new Access([], ["Note"]))))
        {
            var ann = space.GetObjectByKey<FaEmployee>(1)!;
            ann.Name = "anna"; // granted
            space.Delete(ann);
            space.CommitChanges();
            var bob = space.GetObjectByKey<FaEmployee>(2)!;
            space.Delete(bob); // nothing changed
            space.CommitChanges();
        }

        using var plain = OpenAs(Plain());
        Assert.Null(plain.GetObjectByKey<FaEmployee>(1));
        Assert.Null(plain.GetObjectByKey<FaEmployee>(2));
    }

    [ConformanceFact]
    public void APurgeWritesNoFieldSoAChangedWriteDeniedFieldDoesNotStopIt()
    {
        Seed();
        using (var space = OpenAs(Guarded(new Access([], ["Note"]))))
        {
            var ann = space.GetObjectByKey<FaEmployee>(1)!;
            ann.Note = "changed";
            space.Delete(ann);
            space.Purge(ann);
            space.CommitChanges();
        }

        using var plain = OpenAs(Plain());
        Assert.Null(plain.GetObjectByKey<FaEmployee>(1));
        Assert.NotNull(plain.GetObjectByKey<FaEmployee>(2));
    }
}
