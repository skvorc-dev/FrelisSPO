using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The SQLite text formats of D-65 and the fail-closed read of a malformed stored date or time, which only SQLite can write by hand.
public sealed class DateOnlyTimeOnlyStorageTests(SqliteFixture fixture) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    private ISpoObjectSpace Open() =>
        new SpoModelBuilder().AddModule<VisitModule>().Build(NewProvider()).OpenObjectSpace(Db);

    [Fact]
    public void StoresDateAsFixedWidthTextAndTimeAsSevenDigitText()
    {
        Guid id;
        using (var space = Open())
        {
            var visit = space.CreateObject<Visit>();
            visit.Day = new DateOnly(2026, 1, 5);
            visit.Start = new TimeOnly(7, 30).Add(TimeSpan.FromTicks(1_234_567));
            space.CommitChanges();
            id = visit.Id;
        }

        Assert.Equal("TEXT", Db.ColumnType("Visit", "Day"));
        Assert.Equal("TEXT", Db.ColumnType("Visit", "Start"));
        Assert.Equal("2026-01-05", Db.Scalar("SELECT \"Day\" FROM \"Visit\""));
        Assert.Equal("07:30:00.1234567", Db.Scalar("SELECT \"Start\" FROM \"Visit\""));
        using var check = Open();
        Assert.Equal(id, check.GetObjectByKey<Visit>(id)!.Id);
    }

    [Theory]
    [InlineData("Day", "2026-1-5")]
    [InlineData("Day", "2026-02-30")]
    [InlineData("Day", "2026-01-05T00:00:00")]
    [InlineData("Start", "7:30:00.0000000")]
    [InlineData("Start", "24:00:00.0000000")]
    [InlineData("Start", "07:30:00")]
    public void MalformedStoredValueFailsTheReadWithSPO1036(string column, string stored)
    {
        Guid id;
        using (var space = Open())
        {
            var visit = space.CreateObject<Visit>();
            visit.Day = new DateOnly(2026, 1, 5);
            visit.Start = new TimeOnly(7, 30);
            space.CommitChanges();
            id = visit.Id;
        }

        Db.Execute($"UPDATE \"Visit\" SET \"{column}\" = '{stored}'");

        using var check = Open();
        var failure = ThrowsValueError(() => check.GetObjectByKey<Visit>(id));
        Assert.Equal("SPO1036", failure.Code);
        Assert.Equal("Visit", failure.Table);
        Assert.Equal(column, failure.Column);
    }
}
