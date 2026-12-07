using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance.Isolation;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Card P1.F18.10: the list paths (page, totals, cursor page, stream, lookup, server-mode collection) run through the same security
/// pipeline as every other read: tenant, companies, read filters, field access, and the context in the cursor. Each cell of the matrix is
/// an ObjectSpace of one tenant and one company, as in the isolation matrix.
/// </summary>
public abstract class ListWiringTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private ISpoObjectSpaceFactory CreateFactory()
    {
        var definition = new SpoModelBuilder().AddModule<IsolationModule>().UseTenantMode().UseCompanyMode().Define();
        var provider = Db.CreateProvider();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
    }

    private static ISpoObjectSpace Open(ISpoObjectSpaceFactory factory, int tenant, int[] companies, long securityVersion = 0) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b =>
            {
                b.TenantId = IsolationScenario.Tenants[tenant];
                b.CurrentCompanyId = IsolationScenario.Companies[companies[0]];
                foreach (var company in companies)
                    b.ActiveCompanyIds.Add(IsolationScenario.Companies[company]);
                b.SecurityVersion = securityVersion;
            }),
        });

    [ConformanceFact]
    public void ACursorOfAnotherTenantCompanySetOrSecurityVersionIsNotThisQuery()
    {
        using var factory = CreateFactory();
        using var scenario = new IsolationScenario(factory, 0, 0);
        scenario.Seed();
        using var own = Open(factory, 0, [0], securityVersion: 1);
        var cursor = own.Query<IxDoc>().OrderBy("Id").ToPageAfter(null, 1).NextCursor;
        Assert.NotNull(cursor);
        Assert.NotNull(own.Query<IxDoc>().OrderBy("Id").ToPageAfter(cursor, 1)); // the same context accepts it

        void Refused(ISpoObjectSpace other)
        {
            var error = Assert.Throws<SpoCursorException>(() => other.Query<IxDoc>().OrderBy("Id").ToPageAfter(cursor, 1));
            Assert.Equal(SpoCursorFailure.NotThisQuery, error.Failure);
            Assert.Equal("SPO1284", error.Code);
            scenario.AssertNoLeak(error.Message);
        }

        using (var otherTenant = Open(factory, 1, [0], securityVersion: 1))
            Refused(otherTenant);
        using (var otherCompany = Open(factory, 0, [1], securityVersion: 1))
            Refused(otherCompany);
        using (var moreCompanies = Open(factory, 0, [0, 1], securityVersion: 1))
            Refused(moreCompanies);
        using (var otherVersion = Open(factory, 0, [0], securityVersion: 2))
            Refused(otherVersion);
        // The order of the active companies is not part of the context: the same set in another order is the same query.
        using (var one = Open(factory, 0, [0, 1], securityVersion: 1))
        using (var two = Open(factory, 0, [1, 0], securityVersion: 1))
        {
            var both = one.Query<IxDoc>().OrderBy("Id").ToPageAfter(null, 1).NextCursor;
            Assert.NotNull(two.Query<IxDoc>().OrderBy("Id").ToPageAfter(both, 1));
        }
    }

    /// <summary>Hides the documents whose name starts with "hidden" from the context of the user "reader".</summary>
    private sealed class HideFromReader : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == IxDoc.SpoMetadata.ClrName && operation == SpoOperation.Read && context.UserId == "reader"
                ? SpoFilter.FromLambda<IxDoc>(d => !d.Name.StartsWith("hidden"))
                : null;
    }

    [ConformanceFact]
    public void ATargetHiddenByAFilterActsAsANullReferenceThroughAPathInEveryListAndLeaksNothing()
    {
        var definition = new SpoModelBuilder().AddModule<IsolationModule>().UseTenantMode().UseCompanyMode().Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.UseQueryFilter(new HideFromReader())));
        ISpoObjectSpace As(int tenant, string user) => factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b =>
            {
                b.TenantId = IsolationScenario.Tenants[tenant];
                b.CurrentCompanyId = IsolationScenario.Companies[0];
                b.ActiveCompanyIds.Add(IsolationScenario.Companies[0]);
                b.UserId = user;
            }),
        });
        using (var writer = As(0, "writer"))
        {
            var root = writer.CreateObject<IxDoc>(1);
            root.Name = "A-root";
            var hidden = writer.CreateObject<IxDoc>(2);
            hidden.Name = "hidden-secret";
            var child = writer.CreateObject<IxDoc>(3);
            (child.Name, child.Parent) = ("A-child", root);
            var orphan = writer.CreateObject<IxDoc>(4);
            (orphan.Name, orphan.Parent) = ("A-orphan", hidden); // its parent is hidden from the reader
            writer.CommitChanges();
        }
        using (var other = As(1, "writer"))
        {
            other.CreateObject<IxDoc>(2).Name = "B-hidden-twin"; // the same key in another tenant
            other.CommitChanges();
        }

        using var reader = As(0, "reader");
        var docs = reader.Query<IxDoc>().Where(x => x.Name.StartsWith("A-"));
        Assert.Equal(3, docs.Count());
        Assert.Equal(1, docs.Count(x => x.Parent!.Name == "A-root"));
        Assert.Equal(2, docs.Count(x => x.Parent!.Name == null)); // the root and the document whose parent is hidden
        Assert.Empty(docs.Where(x => x.Parent!.Name == "hidden-secret"));
        Assert.Empty(docs.Where(SpoFilter.Parse<IxDoc>("Parent.Name eq 'hidden-secret'")));
        Assert.Empty(docs.Where(SpoFilter.Parse<IxDoc>("Parent.Name startswith 'hidden'")));
        Assert.Empty(docs.Where(x => x.Parent!.Name == "B-hidden-twin"));
        Assert.Equal([1, 4, 3], docs.OrderBy(x => x.Parent!.Name).ThenBy(x => x.Id).Select(x => x.Id).ToList());
        Assert.Equal([3, 4, 1], docs.OrderBy("Parent.Name desc, Id desc").Select(x => x.Id).ToList());
        var page = docs.OrderBy(x => x.Parent!.Name).ThenBy(x => x.Id).ToPage(1, 2);
        Assert.Equal(3L, page.TotalCount);
        Assert.Equal([1, 4], page.Items.Select(x => x.Id).ToList());
        var walk = new List<int>();
        string? cursor = null;
        do
        {
            var step = docs.OrderBy(x => x.Parent!.Name).ThenBy(x => x.Id).ToPageAfter(cursor, 1);
            walk.AddRange(step.Items.Select(x => x.Id));
            cursor = step.NextCursor;
        }
        while (cursor is not null);
        Assert.Equal([1, 4, 3], walk);
        Assert.Equal([1, 4, 3], docs.OrderBy(x => x.Parent!.Name).ThenBy(x => x.Id).AsEnumerable(1).Select(x => x.Id).ToList());
        using (var collection = reader.CreateServerCollection<IxDoc>(q => q.Where(x => x.Name.StartsWith("A-")).OrderBy(x => x.Parent!.Name).ThenBy(x => x.Id), 2))
            Assert.Equal([1, 4, 3], Enumerable.Range(0, collection.Count).Select(i => collection[i].Id).ToList());
        // ToSqlString shows the statement that runs: the joined class's restriction is in the join's ON, and no value is in the text.
        var sql = docs.OrderBy(x => x.Parent!.Name).ToSqlString();
        var join = sql.Text[sql.Text.IndexOf("LEFT JOIN", StringComparison.Ordinal)..sql.Text.IndexOf("WHERE", StringComparison.Ordinal)];
        Assert.Contains("Name", join, StringComparison.Ordinal);
        Assert.Contains("NOT", join, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hidden", sql.Text, StringComparison.Ordinal);
        // The key stored on the base row is base-row data: it says a reference is set, nothing about the target.
        Assert.Equal(2, docs.Count(x => x.Parent != null));
        // The writer, whom the filter does not touch, reads the parent's name.
        using var writerSpace = As(0, "writer");
        Assert.Equal(1, writerSpace.Query<IxDoc>().Count(x => x.Parent!.Name == "hidden-secret"));
        // A cursor of the writer does not work for the reader (another user is another context only when the filter differs; here the seam's
        // restriction is part of the query and so of the fingerprint).
        var writerCursor = writerSpace.Query<IxDoc>().Where(x => x.Name.StartsWith("A-")).OrderBy("Parent.Name, Id").ToPageAfter(null, 1).NextCursor;
        Assert.Equal(SpoCursorFailure.NotThisQuery, Assert.Throws<SpoCursorException>(() => docs.OrderBy("Parent.Name, Id").ToPageAfter(writerCursor, 1)).Failure);
    }

    /// <summary>Denies the field <c>Salary</c> for read.</summary>
    private sealed class NoSalary : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(FaEmployee.Salary) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public void AReadDeniedFieldIsRefusedInTextAndJsonFiltersSortsCursorKeysAndTotals()
    {
        var plain = new SpoModelBuilder().AddModule<FieldAccessModule>().Build(NewProvider());
        using (var seed = Db.OpenObjectSpace(plain, SpoExecutionContext.Create(b => b.UserId = "alice")))
        {
            for (var i = 1; i <= 3; i++)
            {
                var employee = seed.CreateObject<FaEmployee>(i);
                (employee.Name, employee.Salary, employee.Note, employee.Grade) = ($"e{i}", 1000 * i, "n", i);
            }
            seed.CommitChanges();
        }
        var model = new SpoModelBuilder().AddModule<FieldAccessModule>().UseFieldAccess(new NoSalary()).Build(NewProvider());
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "alice"));
        var employees = space.Query<FaEmployee>();
        var lambda = SpoFilter.FromLambda<FaEmployee>(x => x.Salary > 1500);
        Action[] probes =
        [
            () => employees.Where(x => x.Salary > 1500).ToList(),
            () => employees.Where(SpoFilter.Parse<FaEmployee>("Salary gt 1500")).ToList(),
            () => employees.Where(SpoFilter.FromJson<FaEmployee>(lambda.ToJson())).ToList(),
            () => employees.OrderBy("Salary").ToList(),
            () => employees.OrderBy("Salary desc, Id").ToPage(1, 10),
            () => employees.OrderBy("Salary").ToPageAfter(null, 1),
            () => employees.OrderBy(x => x.Id).ToPage(1, 10, q => q.Sum(x => x.Salary)),
            () => employees.OrderBy(x => x.Id).ToPage(1, 10, q => q.Max(x => x.Salary)),
        ];
        foreach (var probe in probes)
        {
            var error = Assert.Throws<SpoFieldNotGrantedException>(probe);
            Assert.Equal(SpoFieldNotGrantedException.ErrorCode, error.Code);
            Assert.Equal("Salary", error.Property);
            Assert.DoesNotContain("1500", error.Message, StringComparison.Ordinal);
        }
        // A granted field of the same class works in every form.
        Assert.Equal(3, employees.OrderBy("Grade").ToPage(1, 10).TotalCount);
        Assert.Equal(["e1", "e2"], employees.OrderBy("Grade").ToPageAfter(null, 2).Items.Select(x => x.Name).ToArray());
    }

    [ConformanceFact]
    public void ATwoKeyRingReadsOldCursorsAndSignsWithTheFirstKey()
    {
        var oldKey = new byte[32];
        var newKey = new byte[32];
        oldKey.AsSpan().Fill(1);
        newKey.AsSpan().Fill(2);
        SpoModel Keyed(params byte[][] keys) => new SpoModelBuilder().AddModule<FieldAccessModule>().UseCursorKeys(keys.Select(k => (ReadOnlyMemory<byte>)k)).Build(NewProvider());
        var before = Keyed(oldKey);
        using (var seed = Db.OpenObjectSpace(before))
        {
            for (var i = 1; i <= 3; i++)
                seed.CreateObject<FaEmployee>(i).Name = $"e{i}";
            seed.CommitChanges();
        }
        string? cursor;
        using (var space = Db.OpenObjectSpace(before))
            cursor = space.Query<FaEmployee>().OrderBy("Id").ToPageAfter(null, 1).NextCursor;
        using var rotated = Db.OpenObjectSpace(Keyed(newKey, oldKey));
        var next = rotated.Query<FaEmployee>().OrderBy("Id").ToPageAfter(cursor, 1);
        Assert.Equal(["e2"], next.Items.Select(x => x.Name).ToArray());
        // The old key retired: its cursor is expired, never silently accepted.
        using var retired = Db.OpenObjectSpace(Keyed(newKey));
        Assert.Equal(SpoCursorFailure.Expired, Assert.Throws<SpoCursorException>(() => retired.Query<FaEmployee>().OrderBy("Id").ToPageAfter(cursor, 1)).Failure);
    }
}
