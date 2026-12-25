using System.Collections;
using System.Reflection;
using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000f01"), SpoDataSubject]
[SpoIndex(nameof(Email), Unique = true)]
public partial class SrchPerson : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoGdpr(Searchable = true, Normalize = SpoNormalize.TrimCaseFold)] public string? Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); }
    [SpoField(3), SpoPrivacy(Searchable = true)] public int? Badge { get => GetPropertyValue(nameof(Badge), ref field); set => SetPropertyValue(nameof(Badge), ref field, value); }
    [SpoField(4), SpoPrivacy(Searchable = true)] public decimal? Rate { get => field; set => SetPropertyValue(nameof(Rate), ref field, value); }
    [SpoField(5), SpoPrivacy] public string? Plain { get => field; set => SetPropertyValue(nameof(Plain), ref field, value); }
}

[SpoCompanyOwned, SpoDataSubject]
[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000f02")]
[SpoIndex(nameof(Login), Unique = true)]
public partial class SrchStaff : SPOLiteObject<int>
{
    [SpoField(1), SpoGdpr(Searchable = true, Normalize = SpoNormalize.Trim)] public string? Login { get => field; set => SetPropertyValue(nameof(Login), ref field, value); }
}

public enum SrchLevel
{
    Low = 1,
    High = 2,
}

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000f03")]
public partial class SrchToken : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoPrivacy(Searchable = true)] public Guid? Reference { get => field; set => SetPropertyValue(nameof(Reference), ref field, value); }
    [SpoField(3), SpoPrivacy(Searchable = true)] public SrchLevel? Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
}

public sealed class SrchModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SrchPerson.SpoMetadata, SrchToken.SpoMetadata];
}

public sealed class SrchCompanyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SrchStaff.SpoMetadata];
}

/// <summary>
/// Searchable protected fields (card P1.F16.5, D-93): a keyed-hash column per field, a normalization, and equality that goes to the hash. On every provider,
/// with a real database and the real key chain.
/// </summary>
public abstract class SearchableFieldTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Marker = "marker.plain@example.test";

    private static readonly Guid TenantA = new("aaaaaaaa-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantB = new("bbbbbbbb-0000-7000-8000-0000000000b1");
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000002ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000002cb");

    private static readonly byte[] RootKey = [.. Enumerable.Range(41, 32).Select(i => (byte)i)];

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])RootKey.Clone());
    }

    private sealed class Recorder : ISpoTrace
    {
        public List<string> Texts { get; } = [];

        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command) => Texts.Add(command.Sql + string.Join(',', command.Parameters.Select(static p => p.Name + p.Type)));

        public void FirstRow(SpoTraceCommand command)
        {
        }

        public void CommandFinish(SpoTraceCommand command)
        {
        }

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception) => Texts.Add(exception.Name);

        public void Message(SpoTraceEvent id, string message) => Texts.Add(message);
    }

    private readonly Recorder trace = new();

    private sealed class Deny(string field) : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata property, SpoOperation operation, ISpoExecutionContext context) =>
            property.ClrName == field && operation == SpoOperation.Read ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private SpoModel Model(bool tenants = false) =>
        (tenants ? new SpoModelBuilder().AddModule<SrchModule>().UseTablePrefix("sr_").UseTenantMode() : new SpoModelBuilder().AddModule<SrchModule>().UseTablePrefix("sr_"))
        .UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).UseTrace(trace).Build(NewProvider());

    private SpoModel CompanyModel() =>
        new SpoModelBuilder().AddModule<SrchCompanyModule>().UseTablePrefix("sr_").UseCompanyMode()
            .UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).Build(NewProvider());

    private ISpoObjectSpace Space(SpoModel model, Guid? tenant = null, Guid? company = null) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
            if (company is { } current)
            {
                b.CurrentCompanyId = current;
                b.ActiveCompanyIds.Add(current);
            }
        }));

    private static Guid Add(ISpoObjectSpace space, string name, string? email, int? badge = null)
    {
        var person = space.CreateObject<SrchPerson>();
        (person.Name, person.Email, person.Badge) = (name, email, badge);
        return person.Id;
    }

    private static string[] Names(IEnumerable<SrchPerson> people) => [.. people.Select(static p => p.Name).Order(StringComparer.Ordinal)];

    // The stored row, past the ObjectSpace: the hash column is one only the stored table has.
    private (SchemaTable Table, IReadOnlyList<object?> Row) Raw<T>(SpoModel model, Guid id, Guid? tenant = null)
        where T : SPOLiteObject
    {
        var info = model.FindEntity(typeof(T).FullName!)!;
        var table = info.Table.StoredTable ?? info.Table;
        using var connection = OpenConnection(model.Provider);
        var row = connection.ReadRow(table, tenant is null ? new SpoKeyValue(id) : new SpoKeyValue(tenant.Value, id));
        return (table, row ?? throw new InvalidOperationException("no row"));
    }

    private byte[]? Hash<T>(SpoModel model, Guid id, string column, Guid? tenant = null)
        where T : SPOLiteObject
    {
        var (table, row) = Raw<T>(model, id, tenant);
        return (byte[]?)row[table.Columns.ToList().FindIndex(c => c.Name == column)];
    }

    // The hash decides which rows match, so a filter on a field the context may not read would confirm a guessed value.
    [ConformanceFact]
    public async Task AFieldTheContextMayNotReadIsNotFoundThroughItsHash()
    {
        using (var seed = Space(Model()))
        {
            Add(seed, "alice", "alice@example.test", 7);
            await seed.CommitChangesAsync();
        }
        var model = new SpoModelBuilder().AddModule<SrchModule>().UseTablePrefix("sr_").UseFieldAccess(new Deny(nameof(SrchPerson.Badge)))
            .UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).Build(NewProvider());
        using var space = Space(model);
        int?[] badges = [7, 9];
        var refused = new Func<object?>[]
        {
            () => space.Query<SrchPerson>().Where(p => p.Badge == 7).ToList(),
            () => space.Query<SrchPerson>().Count(p => p.Badge != 7),
            () => space.Query<SrchPerson>().Any(p => badges.Contains(p.Badge)),
            () => space.FindObject<SrchPerson>(p => p.Badge == 7),
            () => space.Query<SrchPerson>().Where(SpoFilter.Parse<SrchPerson>("Badge eq 7")).ToList(),
            () => space.Query<SrchPerson>().Where(SpoFilter.Parse<SrchPerson>("Name eq 'alice' and not (Badge in (7, 9))")).ToList(),
            () => space.Query<SrchPerson>().Where(p => p.Badge == 7).ExecuteUpdate(s => s.Set(p => p.Name, "probed")),
        };
        foreach (var probe in refused)
        {
            var error = Assert.Throws<SpoFieldNotGrantedException>(() => probe());
            Assert.Contains(nameof(SrchPerson.Badge), error.Message, StringComparison.Ordinal);
        }
        await Assert.ThrowsAsync<SpoFieldNotGrantedException>(() => space.Query<SrchPerson>().Where(p => p.Badge == 7).ToListAsync());
        Assert.Equal(["alice"], Names(space.Query<SrchPerson>().Where(p => p.Email == "alice@example.test")));
    }

    [ConformanceFact]
    public async Task EqualityInequalityAndAFilterFindRowsThroughTheHash()
    {
        var model = Model();
        using (var space = Space(model))
        {
            Add(space, "alice", "alice@example.test", 7);
            Add(space, "bob", "bob@example.test", 8);
            Add(space, "none", null);
            await space.CommitChangesAsync();
        }

        using (var space = Space(model))
        {
            var email = "alice@example.test";
            Assert.Equal(["alice"], Names(space.Query<SrchPerson>().Where(p => p.Email == email)));
            Assert.Equal(["alice"], Names(await space.Query<SrchPerson>().Where(p => "alice@example.test" == p.Email).ToListAsync()));
            Assert.Equal(["bob", "none"], Names(space.Query<SrchPerson>().Where(p => p.Email != email)));
            Assert.Equal(["none"], Names(space.Query<SrchPerson>().Where(p => p.Email == null)));
            Assert.Equal(["alice", "bob"], Names(space.Query<SrchPerson>().Where(p => p.Email != null)));
            Assert.Equal(["bob"], Names(space.Query<SrchPerson>().Where(p => p.Badge == 8)));
            Assert.Equal("alice", space.FindObject<SrchPerson>(p => p.Email == email)!.Name);
            Assert.Equal("alice", (await space.FindObjectAsync<SrchPerson>(p => p.Email == email))!.Name);
            Assert.Null(space.FindObject<SrchPerson>(p => p.Email == "nobody@example.test"));
            Assert.Equal(1, space.Query<SrchPerson>().Count(p => p.Email == email));

            // The same shape with another constant must not reuse the first one's hash.
            foreach (var (value, expected) in new[] { ("bob@example.test", "bob"), ("alice@example.test", "alice"), ("bob@example.test", "bob") })
                Assert.Equal([expected], Names(space.Query<SrchPerson>().Where(p => p.Email == value)));

            // SpoFilter: equality, inequality and membership.
            Assert.Equal(["alice"], Names(space.Query<SrchPerson>().Where(SpoFilter.Parse<SrchPerson>("Email eq 'alice@example.test'"))));
            Assert.Equal(["bob", "none"], Names(space.Query<SrchPerson>().Where(SpoFilter.Parse<SrchPerson>("Email ne 'alice@example.test'"))));
            Assert.Equal(["alice", "bob"], Names(space.Query<SrchPerson>().Where(SpoFilter.Parse<SrchPerson>("Email in ('alice@example.test','bob@example.test','x@example.test')"))));
            Assert.Equal(["bob"], Names(space.Query<SrchPerson>().Where(SpoFilter.Parse<SrchPerson>("Badge in (8, 9)"))));
            Assert.Equal("bob", space.FindObject<SrchPerson>(SpoFilter.Parse<SrchPerson>("Email eq 'bob@example.test'"))!.Name);
        }
    }

    [ConformanceFact]
    public async Task AGuidAndAnEnumAreSearchableThroughALambdaAndThroughSpoFilterText()
    {
        var model = Model();
        var one = new Guid("0199c000-0000-7000-8000-000000000001");
        var two = new Guid("0199c000-0000-7000-8000-000000000002");
        using (var space = Space(model))
        {
            foreach (var (name, reference, level) in new (string, Guid?, SrchLevel?)[] { ("a", one, SrchLevel.Low), ("b", two, SrchLevel.High), ("c", one, SrchLevel.High), ("n", null, null) })
            {
                var token = space.CreateObject<SrchToken>();
                (token.Name, token.Reference, token.Level) = (name, reference, level);
            }
            await space.CommitChangesAsync();
        }

        static string[] Of(IEnumerable<SrchToken> tokens) => [.. tokens.Select(static t => t.Name).Order(StringComparer.Ordinal)];
        using (var space = Space(model))
        {
            Assert.Equal(["a", "c"], Of(space.Query<SrchToken>().Where(t => t.Reference == one)));
            Assert.Equal(["b", "c"], Of(space.Query<SrchToken>().Where(t => t.Level == SrchLevel.High)));
            Assert.Equal(["a", "c"], Of(space.Query<SrchToken>().Where(SpoFilter.Parse<SrchToken>("Reference eq '" + one + "'"))));
            Assert.Equal(["b", "n"], Of(space.Query<SrchToken>().Where(SpoFilter.Parse<SrchToken>("Reference ne '" + one + "'"))));
            Assert.Equal(["a", "b", "c"], Of(space.Query<SrchToken>().Where(SpoFilter.Parse<SrchToken>("Reference in ('" + one + "','" + two + "')"))));
            Assert.Equal(["b", "c"], Of(space.Query<SrchToken>().Where(SpoFilter.Parse<SrchToken>("Level eq 'High'"))));
            Assert.Equal(["a", "n"], Of(space.Query<SrchToken>().Where(SpoFilter.Parse<SrchToken>("Level ne 'High'"))));
            Assert.Equal(["c"], Of(space.Query<SrchToken>().Where(SpoFilter.Parse<SrchToken>("Level eq 'High' and Reference eq '" + one + "'"))));
            Assert.Empty(space.Query<SrchToken>().Where(SpoFilter.Parse<SrchToken>("Reference eq '" + Guid.NewGuid() + "'")).ToList());
        }
        Assert.DoesNotContain(trace.Texts, text => text.Contains(one.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceFact]
    public async Task EveryOtherUseOfASearchableFieldIsRefusedAndNothingIsEvaluatedInMemory()
    {
        var model = Model();
        using var space = Space(model);
        Add(space, "alice", "alice@example.test", 7);
        await space.CommitChangesAsync();

        foreach (var query in new Func<object>[]
        {
            () => space.Query<SrchPerson>().Where(p => p.Email!.StartsWith("a")).ToList(),
            () => space.Query<SrchPerson>().Where(p => p.Email!.Contains("a")).ToList(),
            () => space.Query<SrchPerson>().Where(p => string.Compare(p.Email, "a") > 0).ToList(),
            () => space.Query<SrchPerson>().Where(p => p.Badge > 3).ToList(),
            () => space.Query<SrchPerson>().Where(p => p.Badge == 3.5).ToList(),
            () => space.Query<SrchPerson>().Where(p => p.Badge != 3.5).ToList(),
            () => SpoFilter.FromLambda<SrchPerson>(p => p.Badge != 3.5),
            () => SpoFilter.Parse<SrchPerson>("Badge eq 3.5"),
            () => SpoFilter.Parse<SrchPerson>("Badge in (3.5, 7)"),
            () => space.Query<SrchPerson>().Where(p => p.Badge + 1 > 3).ToList(),
            () => space.Query<SrchPerson>().OrderBy(p => p.Email).ToList(),
            () => space.Query<SrchPerson>().GroupBy(p => p.Email).Select(g => g.Key).ToList(),
            () => space.Query<SrchPerson>().Select(p => p.Email).ToList(),
            () => space.Query<SrchPerson>().Where(p => p.Plain == "x").ToList(),
            () => space.Query<SrchPerson>().Where(p => p.Email!.ToLower() == "a").ToList(),
            () => space.Query<SrchPerson>().Where(SpoFilter.FromLambda<SrchPerson>(p => p.Email!.Length == 4)).ToList(),
            () => space.Query<SrchPerson>().OrderBy(p => p.Plain!.Trim()).ToList(),
            () => space.FindObject<SrchPerson>(p => p.Email!.StartsWith("a"))!,
            () => space.Query<SrchPerson>().Where(SpoFilter.Parse<SrchPerson>("Email startswith 'a'")).ToList(),
            () => space.Query<SrchPerson>().Where(SpoFilter.Parse<SrchPerson>("Badge gt 1")).ToList(),
            () => space.Query<SrchPerson>().Where(SpoFilter.Parse<SrchPerson>("Plain eq 'x'")).ToList(),
            () => space.Query<SrchPerson>().OrderBy("Email").ToList(),
        })
        {
            var failure = Assert.Throws<SpoQueryNotSupportedException>(() => query());
            Assert.Equal("SPO1013", failure.Code);
        }
    }

    [ConformanceFact]
    public async Task TheColumnHoldsOnlyTheHashAndNoPlainConstantIsInAnyCommandOrParameter()
    {
        var model = Model();
        Guid id;
        using (var space = Space(model))
        {
            id = Add(space, "alice", Marker);
            await space.CommitChangesAsync();
        }

        using (var space = Space(model))
        {
            Assert.Single(space.Query<SrchPerson>().Where(p => p.Email == Marker));
            Assert.Single(space.Query<SrchPerson>().Where(SpoFilter.Parse<SrchPerson>("Email eq '" + Marker + "'")));
        }

        var hash = Hash<SrchPerson>(model, id, "Email__h")!;
        Assert.Equal(32, hash.Length);
        Assert.DoesNotContain(trace.Texts, text => text.Contains(Marker, StringComparison.OrdinalIgnoreCase));
        var (table, row) = Raw<SrchPerson>(model, id);
        foreach (var value in row.OfType<byte[]>())
            Assert.False(value.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Marker)) >= 0);
        Assert.Equal(SpoStorageType.Binary, table.Columns.Single(c => c.Name == "Email__h").StorageType);
        // The ObjectSpace's view of the table has no hash column.
        Assert.DoesNotContain(model.FindEntity(typeof(SrchPerson).FullName!)!.Table.Columns, c => c.Name.EndsWith("__h", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public async Task TrimCaseFoldMatchesComposedAndDecomposedFormsCaseAndSurroundingSpace()
    {
        var model = Model();
        using (var space = Space(model))
        {
            Add(space, "composed", "  José@Example.Test ");
            await space.CommitChangesAsync();
        }

        using (var space = Space(model))
        {
            foreach (var spelling in new[] { "josé@example.test", "JOSÉ@EXAMPLE.TEST", "\tJosé@example.test\n", "José@Example.Test" })
                Assert.Equal(["composed"], Names(space.Query<SrchPerson>().Where(p => p.Email == spelling)));
            Assert.Empty(space.Query<SrchPerson>().Where(p => p.Email == "jose@example.test").ToList());
            // A plain Trim or no normalization would not match another case: the field above declares TrimCaseFold, the one below Trim only.
        }
    }

    [ConformanceFact]
    public async Task AValueThatChangesOrBecomesNullChangesOrClearsItsHash()
    {
        var model = Model();
        Guid id;
        using (var space = Space(model))
        {
            id = Add(space, "alice", "first@example.test");
            await space.CommitChangesAsync();
        }
        var first = Hash<SrchPerson>(model, id, "Email__h")!;

        using (var space = Space(model))
        {
            (await space.GetObjectByKeyAsync<SrchPerson>(id))!.Email = "second@example.test";
            await space.CommitChangesAsync();
        }
        var second = Hash<SrchPerson>(model, id, "Email__h")!;
        Assert.NotEqual(first, second);
        using (var space = Space(model))
        {
            Assert.Empty(space.Query<SrchPerson>().Where(p => p.Email == "first@example.test").ToList());
            Assert.Single(space.Query<SrchPerson>().Where(p => p.Email == "second@example.test"));
            // An unrelated change leaves the hash alone.
            (await space.GetObjectByKeyAsync<SrchPerson>(id))!.Name = "renamed";
            await space.CommitChangesAsync();
        }
        Assert.Equal(second, Hash<SrchPerson>(model, id, "Email__h"));

        using (var space = Space(model))
        {
            (await space.GetObjectByKeyAsync<SrchPerson>(id))!.Email = null;
            await space.CommitChangesAsync();
        }
        Assert.Null(Hash<SrchPerson>(model, id, "Email__h"));
        Assert.Null(Hash<SrchPerson>(model, id, "Email"));
    }

    [ConformanceFact]
    public async Task TwoTenantsHoldDifferentHashesOfTheSameValueAndNeverSeeEachOther()
    {
        var model = Model(tenants: true);
        Guid a, b;
        using (var space = Space(model, TenantA))
        {
            a = Add(space, "in-a", "same@example.test");
            await space.CommitChangesAsync();
        }
        using (var space = Space(model, TenantB))
        {
            b = Add(space, "in-b", "same@example.test");
            await space.CommitChangesAsync();
        }

        Assert.NotEqual(Hash<SrchPerson>(model, a, "Email__h", TenantA), Hash<SrchPerson>(model, b, "Email__h", TenantB));
        using (var space = Space(model, TenantA))
            Assert.Equal(["in-a"], Names(space.Query<SrchPerson>().Where(p => p.Email == "same@example.test")));
        using (var space = Space(model, TenantB))
            Assert.Equal(["in-b"], Names(space.Query<SrchPerson>().Where(p => p.Email == "same@example.test")));
        // A tenant without a search key yet has nothing to match, and the search makes no key.
        using (var space = Space(model, Guid.CreateVersion7()))
        {
            Assert.Empty(space.Query<SrchPerson>().Where(p => p.Email == "same@example.test").ToList());
            Assert.Equal(3, space.Query<SrchPerson>().Count(p => p.Email != "same@example.test") + 3);
        }
    }

    [ConformanceFact]
    public async Task AListContainsOnASearchableFieldHashesEachValueIsNeverCachedAndStaysPerTenant()
    {
        var model = Model(tenants: true);
        using (var space = Space(model, TenantA))
        {
            Add(space, "a-one", "one@example.test", 1);
            Add(space, "a-two", "two@example.test", 2);
            Add(space, "a-none", null);
            await space.CommitChangesAsync();
        }
        using (var space = Space(model, TenantB))
        {
            Add(space, "b-one", "one@example.test", 1);
            await space.CommitChangesAsync();
        }

        var cache = model.StatementCache!;
        List<string?> pair = ["ONE@example.test ", "two@example.test"];
        List<string?> withNull = ["one@example.test", null];
        List<int?> badges = [2, 9];
        string?[] other = ["unknown@example.test"];
        string?[] none = [];

        using (var space = Space(model, TenantA))
        {
            var before = (cache.Hits, cache.Uncacheable);
            // The same shape three times with other lists: never served from the plan cache, and the values of one list never leak into the next.
            Assert.Equal(["a-one", "a-two"], Names(space.Query<SrchPerson>().Where(p => pair.Contains(p.Email))));
            Assert.Equal(["a-none", "a-one"], Names(space.Query<SrchPerson>().Where(p => withNull.Contains(p.Email))));
            Assert.Equal([], Names(space.Query<SrchPerson>().Where(p => other.Contains(p.Email))));
            Assert.Equal([], Names(space.Query<SrchPerson>().Where(p => none.Contains(p.Email))));
            Assert.Equal(["a-none", "a-one", "a-two"], Names(space.Query<SrchPerson>().Where(p => !other.Contains(p.Email))));
            Assert.Equal(["a-two"], Names(space.Query<SrchPerson>().Where(p => badges.Contains(p.Badge))));
            // Card P1.F5e.10b: a list of hashes longer than the parameter limit goes as one parameter and finds the same rows.
            List<string?> many = [.. Enumerable.Range(0, NewProvider().MaxParameters + 10).Select(i => (string?)$"no{i}@example.test"), .. pair];
            Assert.Equal(["a-one", "a-two"], Names(space.Query<SrchPerson>().Where(p => many.Contains(p.Email))));
            Assert.Equal(["a-none"], Names(space.Query<SrchPerson>().Where(p => !many.Contains(p.Email))));
            Assert.Equal("a-two", space.FindObject<SrchPerson>(p => pair.Contains(p.Email) && p.Badge == 2)!.Name);
            Assert.Equal(2, space.Query<SrchPerson>().Count(p => pair.Contains(p.Email)));
            var after = (cache.Hits, cache.Uncacheable);
            Assert.Equal(before.Hits, after.Hits);
            Assert.True(after.Uncacheable >= before.Uncacheable + 8, $"uncacheable {before.Uncacheable} -> {after.Uncacheable}");
        }

        // Another tenant: its own hash key, so the same list finds its own row only.
        using (var space = Space(model, TenantB))
            Assert.Equal(["b-one"], Names(space.Query<SrchPerson>().Where(p => pair.Contains(p.Email))));
        // A tenant without a search key has nothing to match.
        using (var space = Space(model, Guid.CreateVersion7()))
            Assert.Empty(space.Query<SrchPerson>().Where(p => pair.Contains(p.Email)).ToList());

        // A list of another type than the field, and no plain value in any command.
        trace.Texts.Clear();
        using (var space = Space(model, TenantA))
        {
            object[] mixed = [42];
            Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<SrchPerson>().Where(p => mixed.Contains(p.Email)).ToList()).Code);
            Assert.Equal(["a-one"], Names(space.Query<SrchPerson>().Where(p => new[] { "one@example.test" }.Contains(p.Email))));
        }
        Assert.DoesNotContain(trace.Texts, t => t.Contains("one@example.test", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void NeitherSearchHashesNorCurrentOperandsAreReachableFromCachedPlans()
    {
        const string searchValue = "plan-retention-sentinel@example.test";
        const string firstName = "first-call-operand-bb7fc3cb";
        const string laterName = "later-call-operand-d8f5446b";
        var model = Model(tenants: true);
        Guid firstId;
        Guid secondId;
        using (var seed = Space(model, TenantA))
        {
            firstId = Add(seed, firstName, searchValue);
            seed.CommitChanges();
        }
        using (var seed = Space(model, TenantB))
        {
            secondId = Add(seed, laterName, searchValue);
            seed.CommitChanges();
        }

        var hashes = new[] { Hash<SrchPerson>(model, firstId, "Email__h", TenantA)!, Hash<SrchPerson>(model, secondId, "Email__h", TenantB)! };
        Assert.All(hashes, hash => Assert.NotEmpty(hash));
        Assert.NotEqual(hashes[0], hashes[1]);
        var forbiddenText = new[] { searchValue, firstName, laterName, TenantA.ToString(), TenantB.ToString() }
            .Concat(hashes.SelectMany(hash => new[] { Convert.ToHexString(hash), Convert.ToBase64String(hash) })).ToArray();
        var cache = model.StatementCache!;

        for (var round = 0; round < 2; round++)
        {
            foreach (var (tenant, name) in new[] { (TenantA, firstName), (TenantB, laterName) })
            {
                using var space = Space(model, tenant);
                var ordinary = space.Query<SrchPerson>().Where(person => person.Name == name).OrderBy(person => person.Name);
                Assert.Equal([name], Names(ordinary.Skip(0).Take(54821)));
                Assert.Equal([name], Names(ordinary.Skip(0).Take(54822)));
                Assert.Equal(name, space.FindObject<SrchPerson>(SpoFilter.FromLambda<SrchPerson>(person => person.Name == name))!.Name);
                var shapeCount = cache.Count(StatementPartition.Queries);
                var savedSearch = SpoFilter.Parse<SrchPerson>("Email eq ?", [searchValue]);
                Assert.Equal([name], Names(space.Query<SrchPerson>().Where(savedSearch).OrderBy(person => person.Id).ToPage(1, 5).Items));
                Assert.Equal([name], Names(space.Query<SrchPerson>().Where(person => person.Email == searchValue).OrderBy(person => person.Id)));
                Assert.Equal(name, space.FindObject<SrchPerson>(savedSearch)!.Name);
                Assert.Equal(name, space.FindObject<SrchPerson>(person => person.Email == searchValue)!.Name);
                Assert.Equal(shapeCount, cache.Count(StatementPartition.Queries));

                var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
                var entries = cache.Snapshot(StatementPartition.Queries);
                Assert.NotEmpty(entries);
                Assert.True(cache.RenderedWarm > 0);
                foreach (var (key, entry) in entries)
                {
                    AssertClean(key.Bytes.ToArray());
                    AssertClean(entry);
                }

                void AssertClean(object? value)
                {
                    if (value is null || !visited.Add(value))
                        return;
                    switch (value)
                    {
                        case string text:
                            Assert.All(forbiddenText, item => Assert.DoesNotContain(item, text, StringComparison.OrdinalIgnoreCase));
                            return;
                        case byte[] bytes:
                            Assert.All(hashes, hash => Assert.True(bytes.AsSpan().IndexOf(hash) < 0));
                            Assert.All(forbiddenText, item => Assert.True(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(item)) < 0));
                            Assert.True(bytes.AsSpan().IndexOf(tenant.ToByteArray()) < 0);
                            return;
                        case int count:
                            Assert.NotEqual(54821, count);
                            return;
                        case Guid id:
                            Assert.NotEqual(TenantA, id);
                            Assert.NotEqual(TenantB, id);
                            return;
                        case Delegate or MemberInfo or SqlRenderer or ISqlDialect or SchemaTable or SchemaColumn:
                            return;
                        case IDictionary dictionary:
                            foreach (DictionaryEntry item in dictionary)
                            {
                                AssertClean(item.Key);
                                AssertClean(item.Value);
                            }
                            return;
                        case IEnumerable items:
                            foreach (var item in items)
                                AssertClean(item);
                            return;
                    }
                    var type = value.GetType();
                    if (type.Assembly != typeof(SpoStatementCache).Assembly && type.Assembly != typeof(SpoQuery).Assembly)
                        return;
                    foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                        AssertClean(field.GetValue(value));
                }
            }
        }
    }

    [ConformanceFact]
    public async Task AUniqueIndexOnASearchableFieldRefusesADuplicateNormalizedValueAndAllowsSeveralNulls()
    {
        var model = Model();
        using (var space = Space(model))
        {
            Add(space, "one", "dup@example.test");
            Add(space, "null-1", null);
            Add(space, "null-2", null);
            await space.CommitChangesAsync();
        }

        using (var space = Space(model))
        {
            Add(space, "two", " DUP@example.test");
            Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
        }

        var index = model.Schema.Tables.Single(t => t.Name.EndsWith("SrchPerson", StringComparison.Ordinal)).Indexes.Single(i => i.IsUnique);
        Assert.Equal("Email__h", index.Columns[^1]);
    }

    // Card P1.F12.12a: erasure clears the hashes, and the unique index must take any number of cleared ones (SQL Server needs it filtered).
    [ConformanceFact]
    public async Task TwoErasedSubjectsKeepTheirClearedHashesUnderTheUniqueIndex()
    {
        var model = Model();
        Guid first, second;
        using (var space = Space(model))
        {
            first = Add(space, "first", "first@example.test");
            second = Add(space, "second", "second@example.test");
            await space.CommitChangesAsync();
        }

        var definition = new SpoModelBuilder().AddModule<SrchModule>().UseTablePrefix("sr_").Define();
        using var factory = Db.CreateFactory(definition, o =>
        {
            o.UseTenantKeys(new FixedRoot());
            o.AllowSystemObjectSpace = true;
        });
        foreach (var id in new[] { first, second })
        {
            using var system = factory.CreateSystemObjectSpace("erasure test");
            await system.PersonalData.DestroySubjectKeyAsync(system.GetObjectByKey<SrchPerson>(id)!, "subject asked to be forgotten");
        }

        Assert.Null(Hash<SrchPerson>(model, first, "Email__h"));
        Assert.Null(Hash<SrchPerson>(model, second, "Email__h"));
    }

    [ConformanceFact]
    public async Task AUniqueIndexIsPerCompany()
    {
        var model = CompanyModel();
        using (var space = Space(model, company: CompanyA))
        {
            space.CreateObject<SrchStaff>(1).Login = "same";
            await space.CommitChangesAsync();
        }
        using (var space = Space(model, company: CompanyB))
        {
            space.CreateObject<SrchStaff>(2).Login = "same";
            await space.CommitChangesAsync();
        }
        using (var space = Space(model, company: CompanyA))
        {
            space.CreateObject<SrchStaff>(3).Login = " same ";
            Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
        }
        using (var space = Space(model, company: CompanyB))
            Assert.Equal([2], space.Query<SrchStaff>().Where(s => s.Login == "same").Select(s => s.Id).ToList());
    }

    [ConformanceFact]
    public async Task ADecimalMatchesWhateverItsScale()
    {
        var model = Model();
        using (var space = Space(model))
        {
            var person = space.CreateObject<SrchPerson>();
            (person.Name, person.Rate) = ("rated", 1.50m);
            await space.CommitChangesAsync();
        }
        using (var space = Space(model))
        {
            Assert.Single(space.Query<SrchPerson>().Where(p => p.Rate == 1.5m));
            Assert.Single(space.Query<SrchPerson>().Where(p => p.Rate == 1.500000m));
            Assert.Empty(space.Query<SrchPerson>().Where(p => p.Rate == 1.51m).ToList());
        }
    }
}
