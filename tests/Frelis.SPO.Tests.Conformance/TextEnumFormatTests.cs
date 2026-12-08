using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

// Declared in value order (Triangle 0, Square 1, Circle 2) but in name order Circle, Square, Triangle, so ordering by name is visible.
public enum Shape { Triangle, Square, Circle }

[SpoEntity("b7d4a3e2-1c5f-4e8a-9b6d-2f0c8e4a1d37")]
public partial class Roster : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public Shape Kind { get => field; set => SetPropertyValue(nameof(Kind), ref field, value); }

    // The model default is the integer; this property overrides it to the declared name (TY-03).
    [SpoField(3)]
    [SpoEnumFormat(SpoEnumFormat.TextPascalCase)]
    public Shape Form { get => field; set => SetPropertyValue(nameof(Form), ref field, value); }
}

public sealed class RosterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Roster.SpoMetadata];
}

public abstract class TextEnumFormatTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private ISpoObjectSpace Open() => new SpoModelBuilder().AddModule<RosterModule>().Build(NewProvider()).OpenObjectSpace(Db);

    private string Raw(string sql) => Convert.ToString(Db.Scalar(sql), System.Globalization.CultureInfo.InvariantCulture)!;

    [ConformanceFact]
    public void OverrideStoresTheDeclaredNameAndWinsOverTheModelDefault()
    {
        using (var space = Open())
        {
            var roster = space.CreateObject<Roster>();
            roster.Name = "r1";
            roster.Kind = Shape.Square;
            roster.Form = Shape.Circle;
            space.CommitChanges();
        }

        Assert.Equal("Circle", Raw("SELECT \"Form\" FROM \"Roster\" WHERE \"Name\" = 'r1'"));
        Assert.Equal("1", Raw("SELECT \"Kind\" FROM \"Roster\" WHERE \"Name\" = 'r1'"));
    }

    [ConformanceFact]
    public void RoundTripsAndFiltersByEquality()
    {
        using (var space = Open())
        {
            var roster = space.CreateObject<Roster>();
            roster.Name = "r1";
            roster.Form = Shape.Circle;
            var roster2 = space.CreateObject<Roster>();
            roster2.Name = "r2";
            roster2.Form = Shape.Triangle;
            space.CommitChanges();
        }

        using var check = Open();
        Assert.Equal(Shape.Circle, check.Query<Roster>().Where(r => r.Name == "r1").ToList().Single().Form);
        Assert.Equal(["r2"], check.Query<Roster>().Where(r => r.Form == Shape.Triangle).ToList().Select(r => r.Name));
        Assert.Equal(["r1"], check.Query<Roster>().Where(r => r.Form != Shape.Triangle).ToList().Select(r => r.Name));
    }

    [ConformanceFact]
    public void OrdersByNameNotByValue()
    {
        using (var space = Open())
        {
            var roster = space.CreateObject<Roster>();
            roster.Name = "r1";
            roster.Form = Shape.Triangle;
            var roster2 = space.CreateObject<Roster>();
            roster2.Name = "r2";
            roster2.Form = Shape.Square;
            var roster3 = space.CreateObject<Roster>();
            roster3.Name = "r3";
            roster3.Form = Shape.Circle;
            space.CommitChanges();
        }

        using var check = Open();
        Assert.Equal(["r3", "r2", "r1"], check.Query<Roster>().OrderBy(r => r.Form).ToList().Select(r => r.Name));
    }

    [ConformanceFact]
    public void AStoredNameThatDiffersInCaseFailsTheRead()
    {
        Guid id;
        using (var space = Open())
        {
            var roster = space.CreateObject<Roster>();
            roster.Name = "r1";
            roster.Form = Shape.Circle;
            id = roster.Id;
            space.CommitChanges();
        }

        Db.Execute("UPDATE \"Roster\" SET \"Form\" = 'circle' WHERE \"Name\" = 'r1'");
        using var check = Open();
        var ex = ThrowsValueError(() => check.GetObjectByKey<Roster>(id));
        Assert.Equal(("SPO1019", "Roster", "Form"), (ex.Code, ex.Table, ex.Column));
    }
}
