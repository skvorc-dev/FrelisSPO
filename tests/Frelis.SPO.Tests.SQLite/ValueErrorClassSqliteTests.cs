using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The root of a hierarchy whose classes share one table, for the class a value error is about (card P1.F26.42).</summary>
[SpoEntity("5b8c9d21-3e4f-4a61-9b72-c3d4e5f6a101")]
public partial class VeRecord : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(10)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2)] public DateTime At { get => field; set => SetPropertyValue(nameof(At), ref field, value); } = DateTime.UnixEpoch;
}

[SpoEntity("5b8c9d21-3e4f-4a61-9b72-c3d4e5f6a102"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class VeSpecial : VeRecord
{
    [SpoField(3)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

/// <summary>A class outside a hierarchy: its rows are written by the generated typed row code.</summary>
[SpoEntity("5b8c9d21-3e4f-4a61-9b72-c3d4e5f6a103")]
public partial class VePlain : SPOBaseObject
{
    [SpoField(1)] public DateTime At { get => field; set => SetPropertyValue(nameof(At), ref field, value); } = DateTime.UnixEpoch;
}

public sealed class ValueErrorClassModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VeRecord.SpoMetadata, VeSpecial.SpoMetadata, VePlain.SpoMetadata];
}

/// <summary>A value error knows the class whose values were being written, also where several classes share the table (card P1.F26.42).</summary>
public sealed class ValueErrorClassSqliteTests
{
    private static readonly DateTime NotUtc = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified);

    private static void WithSpace(Action<ISpoObjectSpace> test)
    {
        using var database = new SqliteFixture().CreateDatabase();
        var model = new SpoModelBuilder().AddModule<ValueErrorClassModule>().Build(database.CreateProvider());
        database.CreateStamped(model);
        using var space = database.OpenObjectSpace(model);
        test(space);
    }

    private static void Names<T>(string code, Action commit)
    {
        var error = Assert.Throws<SpoValueException>(commit);
        Assert.Equal((code, typeof(T).FullName), (error.Code, error.Entity));
    }

    [Fact]
    public void ATooLongTextNamesTheClass() => WithSpace(space =>
    {
        space.CreateObject<VeSpecial>().Code = "12345678901";
        Names<VeSpecial>(SpoValueException.TextTooLongCode, () => space.CommitChanges());
    });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AValueTheProviderRefusesOnInsertNamesTheClass(int objects) => WithSpace(space =>
    {
        for (var i = 0; i < objects; i++)
            space.CreateObject<VeSpecial>().At = NotUtc;
        Names<VeSpecial>(SpoValueException.DateTimeNotUtcCode, () => space.CommitChanges());
    });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AValueTheProviderRefusesInATypedRowNamesTheClass(int objects) => WithSpace(space =>
    {
        for (var i = 0; i < objects; i++)
            space.CreateObject<VePlain>().At = NotUtc;
        Names<VePlain>(SpoValueException.DateTimeNotUtcCode, () => space.CommitChanges());
    });

    [Fact]
    public void AValueTheProviderRefusesOnUpdateNamesTheClass() => WithSpace(space =>
    {
        var special = space.CreateObject<VeSpecial>();
        var plain = space.CreateObject<VePlain>();
        space.CommitChanges();

        special.At = NotUtc;
        Names<VeSpecial>(SpoValueException.DateTimeNotUtcCode, () => space.CommitChanges());
        special.At = DateTime.UnixEpoch;
        plain.At = NotUtc;
        Names<VePlain>(SpoValueException.DateTimeNotUtcCode, () => space.CommitChanges());
    });
}
