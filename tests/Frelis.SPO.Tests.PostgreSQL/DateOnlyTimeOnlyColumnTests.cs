using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// PostgreSQL maps DateOnly to date and TimeOnly to time without time zone (D-65).
public sealed class DateOnlyTimeOnlyColumnTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    [ConformanceFact]
    public void DateOnlyIsDateAndTimeOnlyIsTimeWithoutTimeZone()
    {
        using (var space = new SpoModelBuilder().AddModule<VisitModule>().Build(NewProvider()).OpenObjectSpace(Db))
        {
            var visit = space.CreateObject<Visit>();
            visit.Day = new DateOnly(2026, 1, 5);
            visit.Start = new TimeOnly(7, 30);
            space.CommitChanges();
        }

        Assert.Equal("date", DataType("Day"));
        Assert.Equal("time without time zone", DataType("Start"));
    }

    private string DataType(string column) =>
        (string)Db.Scalar($"SELECT data_type::text FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'Visit' AND column_name = '{column}'")!;
}
