using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.Security;

[SpoEntity("c3a1f0d2-7b64-4e9a-8f15-2d6b9e4a0c77")]
public partial class IdentifierRecord : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Qty { get => field; set => SetPropertyValue(nameof(Qty), ref field, value); }
}

public sealed class IdentifierModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [IdentifierRecord.SpoMetadata];
}

// Hand-built metadata can carry any string as a name. The model must reject it before any SQL is written.
// The entities are kept per thread: the module is created and read on the thread that calls Build.
public sealed class HostileMetadataModule : ISpoModule
{
    [ThreadStatic] private static EntityMetadata[]? _entities;

    public static void Use(params EntityMetadata[] entities) => _entities = entities;

    public IEnumerable<EntityMetadata> Entities => _entities ?? [];
}

public abstract class IdentifierInjectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly EntityId Entity = new(new Guid("b7e2c4a9-1d3f-4a6e-9c8b-5f0e2d7a1b36"));


    public static TheoryData<string> HostileNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in new[]
                 {
                     "Bad\"Name", "Bad]Name", "Bad;Name", "Bad--Name", "Bad Name", "x\"; DROP TABLE y; --",
                     "1Leading", "Café", "Tab\tName", new string('a', 64), new string('a', 129),
                 })
            data.Add(name);
        return data;
    }

    public static TheoryData<string> BlankNames()
    {
        var data = new TheoryData<string>();
        data.Add("");
        data.Add("   ");
        return data;
    }

    private static EntityMetadata Hostile(string tableName, string columnName) =>
        new(Entity, tableName, [new PropertyMetadata(1, columnName, typeof(string), false)]);

    private void Activate(params EntityMetadata[] entities)
    {
        HostileMetadataModule.Use(entities);
        new SpoModelBuilder().AddModule<HostileMetadataModule>().Build(NewProvider());
    }

    [ConformanceTheory]
    [MemberData(nameof(HostileNames))]
    public void HostileTableNameIsRejectedAtActivation(string name)
    {
        if (IsLegalLength(name))
            return; // a limit above this length (SQL Server's is 128) makes the name legal; the longer case is rejected
        var ex = Assert.Throws<SpoModelException>(() => Activate(Hostile(name, "Name")));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [ConformanceTheory]
    [MemberData(nameof(HostileNames))]
    public void HostileColumnNameIsRejectedAtActivation(string name)
    {
        if (IsLegalLength(name))
            return; // see HostileTableNameIsRejectedAtActivation
        var ex = Assert.Throws<SpoModelException>(() => Activate(Hostile("Customer", name)));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [ConformanceTheory]
    [MemberData(nameof(BlankNames))]
    public void BlankNameIsRejectedWhenMetadataIsBuilt(string name)
    {
        Assert.ThrowsAny<ArgumentException>(() => Hostile(name, "Name"));
        Assert.ThrowsAny<ArgumentException>(() => Hostile("Customer", name));
    }

    [ConformanceFact]
    public void IdentifierAtTheLengthLimitIsAccepted()
    {
        var exception = Record.Exception(() => Activate(Hostile(new string('a', NewProvider().MaxIdentifierLength), new string('b', NewProvider().MaxIdentifierLength))));
        Assert.Null(exception);
    }

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<IdentifierModule>().Build(NewProvider()).OpenObjectSpace(Db);

    private static readonly int[] Quantities = [1, 2, 3, 4, 5, 6, 7];

    private ISpoObjectSpace OpenSeeded()
    {
        using (var space = Open())
        {
            foreach (var qty in Quantities)
                {
                    var identifierRecord = space.CreateObject<IdentifierRecord>();
                    identifierRecord.Name = $"row {qty}";
                    identifierRecord.Qty = qty;
                }
            space.CommitChanges();
        }

        return Open();
    }

    private static void AssertNoSql(string message)
    {
        foreach (var keyword in new[] { "SELECT", "ORDER BY", "FROM", "WHERE", "LIMIT", "OFFSET" })
            Assert.DoesNotContain(keyword, message, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceTheory]
    [InlineData(0, int.MaxValue)]
    [InlineData(-1, 2)]
    [InlineData(2, -1)]
    [InlineData(2, 0)]
    [InlineData(5, int.MaxValue)]
    [InlineData(int.MaxValue, 1)]
    public void SkipAndTakeMatchLinqToObjects(int skip, int take)
    {
        using var space = OpenSeeded();
        var expected = Quantities.OrderBy(q => q).Skip(skip).Take(take).ToList();
        var actual = space.Query<IdentifierRecord>().OrderBy(x => x.Qty).Skip(skip).Take(take).ToList().Select(x => x.Qty).ToList();
        Assert.Equal(expected, actual);
    }

    [ConformanceFact]
    public void CapturedSkipAndTakeMatchLinqToObjects()
    {
        using var space = OpenSeeded();
        int skip = 2;
        int take = 3;
        var expected = Quantities.OrderBy(q => q).Skip(skip).Take(take).ToList();
        var actual = space.Query<IdentifierRecord>().OrderBy(x => x.Qty).Skip(skip).Take(take).ToList().Select(x => x.Qty).ToList();
        Assert.Equal(expected, actual);
    }

    // A total past int.MaxValue saturates and returns no rows, as LINQ does (S-20).
    [ConformanceFact]
    public void StackedSkipOverflowReturnsEmptyResultLikeLinq()
    {
        using var space = OpenSeeded();
        Assert.Empty(space.Query<IdentifierRecord>().Skip(int.MaxValue).Skip(1).ToList());
        Assert.Empty(Quantities.Skip(int.MaxValue).Skip(1));
    }

    private static void AssertOrderingRejected(Func<IQueryable<IdentifierRecord>, IQueryable<IdentifierRecord>> shape, ISpoObjectSpace space)
    {
        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => shape(space.Query<IdentifierRecord>()).ToList());
        Assert.Equal(SpoQueryNotSupportedException.ErrorCode, ex.Code);
        AssertNoSql(ex.Message);
    }

    [ConformanceFact]
    public void OrderByOnLengthOfComputedTextIsRejected()
    {
        using var space = OpenSeeded();
        AssertOrderingRejected(q => q.OrderBy(x => (x.Name + "!").Length), space);
    }

    [ConformanceFact]
    public void OrderByOnMethodCallIsRejected()
    {
        using var space = OpenSeeded();
        AssertOrderingRejected(q => q.OrderBy(x => x.Name.ToUpper(System.Globalization.CultureInfo.InvariantCulture)), space);
    }

    [ConformanceFact]
    public void OrderByOnArithmeticIsRejected()
    {
        using var space = OpenSeeded();
        AssertOrderingRejected(q => q.OrderBy(x => checked(x.Qty + 1)), space);
    }

    [ConformanceFact]
    public void OrderByOnConstantIsRejected()
    {
        using var space = OpenSeeded();
        AssertOrderingRejected(q => q.OrderBy(x => "constant"), space);
    }

    [ConformanceFact]
    public void ThenByOnComputedValueIsRejected()
    {
        using var space = OpenSeeded();
        AssertOrderingRejected(q => q.OrderBy(x => x.Qty).ThenBy(x => checked(x.Name.Length + 1)), space);
    }

    [ConformanceFact]
    public void ThenByDescendingOnStringConversionIsRejected()
    {
        using var space = OpenSeeded();
        AssertOrderingRejected(q => q.OrderBy(x => x.Qty).ThenByDescending(x => x.Qty.ToString()), space);
    }
}
