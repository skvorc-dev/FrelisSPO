using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.Isolation;

/// <summary>
/// Two tenants (A, B) with two companies each (c1, c2) hold documents with the same kind of rows: tenant T, company c has the document
/// <c>c</c> (named <c>T-c{c}</c>, key 1 or 2), its child (key 3 or 4, named <c>T-c{c}-child</c>) and the tag <c>tag{c}</c>. One cell of the
/// matrix is an ObjectSpace of one tenant and one company; the rows of every other tenant and company must stay unseen and unchanged.
/// </summary>
internal sealed class IsolationScenario : IDisposable
{
    public static readonly Guid[] Tenants = [new("0195f3a0-0000-7000-8000-0000000005a1"), new("0195f3a0-0000-7000-8000-0000000005b2")];
    public static readonly Guid[] Companies = [new("0195f3a0-0000-7000-8000-0000000005c1"), new("0195f3a0-0000-7000-8000-0000000005c2")];

    private readonly ISpoObjectSpaceFactory factory;
    private List<string>? untouched;

    private readonly Func<int, int, ISpoExecutionContext>? contexts;

    /// <param name="contexts">Makes the context of a cell (tenant, company); null for the plain context. A variant that runs the matrix under a security service passes its sealed contexts.</param>
    public IsolationScenario(ISpoObjectSpaceFactory factory, int tenant, int company, Func<int, int, ISpoExecutionContext>? contexts = null)
    {
        this.factory = factory;
        this.contexts = contexts;
        (Tenant, Company) = (tenant, company);
    }

    public int Tenant { get; }

    public int Company { get; }

    /// <summary>Every own row starts with this text; no foreign row does.</summary>
    public string Prefix => $"{Letter(Tenant)}-c{Company + 1}";

    /// <summary>The document and the child of the own company.</summary>
    public int[] OwnIds => [Company + 1, Company + 3];

    public string OwnTag => $"tag{Company + 1}";

    /// <summary>The document, child and tag of the other company of the own tenant.</summary>
    public int ForeignCompanyDoc => 2 - Company;

    /// <summary>What no text of an error or a result may contain.</summary>
    public string[] ForeignMarkers => [.. new[] { 0, 1 }.SelectMany(t => new[] { 1, 2 }.Select(c => $"{Letter(t)}-c{c}")).Where(p => p != Prefix)];

    public static string Letter(int tenant) => tenant == 0 ? "A" : "B";

    public ISpoObjectSpace Open(int tenant, int company) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = contexts?.Invoke(tenant, company) ?? SpoExecutionContext.Create(b =>
            {
                b.TenantId = Tenants[tenant];
                b.CurrentCompanyId = Companies[company];
                b.ActiveCompanyIds.Add(Companies[company]);
            }),
        });

    /// <summary>An ObjectSpace of the cell.</summary>
    public ISpoObjectSpace User() => Open(Tenant, Company);

    /// <summary>The same company in the other tenant.</summary>
    public ISpoObjectSpace OtherTenant() => Open(1 - Tenant, Company);

    /// <summary>The read-only system ObjectSpace across tenants.</summary>
    public ISpoObjectSpace AllTenants() => factory.CreateSystemObjectSpace("isolation check", SpoTenantScope.AllTenants);

    private ISpoObjectSpace Oracle(int tenant) => factory.CreateSystemObjectSpace("isolation check", SpoTenantScope.ForTenant(Tenants[tenant]));

    public void Seed()
    {
        for (var t = 0; t < 2; t++)
            for (var c = 0; c < 2; c++)
            {
                using var space = Open(t, c);
                var tag = space.CreateObject<IxTag>(new SpoKeyValue($"tag{c + 1}"));
                tag.Name = $"{Letter(t)}-c{c + 1}-tag";
                var doc = space.CreateObject<IxDoc>(c + 1);
                (doc.Name, doc.Amount) = ($"{Letter(t)}-c{c + 1}", (t == 0 ? 10 : 100) + c);
                doc.Tags.Add(tag);
                var child = space.CreateObject<IxDoc>(c + 3);
                (child.Name, child.Amount, child.Parent) = ($"{Letter(t)}-c{c + 1}-child", (t == 0 ? 10 : 100) + c + 2, doc);
                space.CommitChanges();
            }
    }

    // Every row outside the cell, with its links: the rows created by a path (keys 50 and up in the cell, 90 and up anywhere) are left out.
    private List<string> Snapshot()
    {
        var lines = new List<string>();
        for (var t = 0; t < 2; t++)
        {
            using var oracle = Oracle(t);
            foreach (var doc in oracle.Query<IxDoc>().IncludeDeleted().Include(x => x.Tags).OrderBy(x => x.Id).ToList())
            {
                if (doc.Id >= 90 || (t == Tenant && (OwnIds.Contains(doc.Id) || doc.Id >= 50)))
                    continue;
                lines.Add($"{t}|doc|{doc.Id}|{doc.Name}|{doc.Amount}|{doc.Number}|{doc.IsDeleted}|{string.Join(',', doc.Tags.Select(x => x.Id).Order())}");
            }
            foreach (var tag in oracle.Query<IxTag>().OrderBy(x => x.Id).ToList())
                if (!(t == Tenant && tag.Id == OwnTag))
                    lines.Add($"{t}|tag|{tag.Id}|{tag.Name}");
        }
        return lines;
    }

    public void Remember() => untouched = Snapshot();

    /// <summary>Everything outside the cell is as it was when <see cref="Remember"/> ran.</summary>
    public void AssertOthersUntouched() => Assert.Equal(untouched, Snapshot());

    /// <summary>Nothing of a foreign tenant or company in a text (a result, a message).</summary>
    public void AssertNoLeak(string? text)
    {
        foreach (var marker in ForeignMarkers)
            Assert.DoesNotContain(marker, text ?? "", StringComparison.Ordinal);
        foreach (var tenant in Tenants)
            Assert.DoesNotContain(tenant.ToString(), text ?? "", StringComparison.OrdinalIgnoreCase);
    }

    public void AssertOwn(IEnumerable<string> names)
    {
        foreach (var name in names)
            Assert.StartsWith(Prefix, name, StringComparison.Ordinal);
    }

    /// <summary>Runs <paramref name="action"/>, which must fail, and checks that the message leaks nothing.</summary>
    public void AssertFailsWithoutLeak(Action action)
    {
        var failure = Assert.ThrowsAny<Exception>(action);
        for (var e = failure; e is not null; e = e.InnerException)
            AssertNoLeak(e.Message);
    }

    public void Dispose()
    {
    }
}
