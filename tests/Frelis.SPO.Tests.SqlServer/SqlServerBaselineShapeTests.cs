using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Provider.SqlServer.Schema;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>A baseline in tenant or company mode is checked with the key length SQL Server gives the model's own table (card P1.F10.21); needs no server.</summary>
public sealed class SqlServerBaselineShapeTests
{
    private static string Snapshot(bool tenant, bool company) => System.Text.Encoding.UTF8.GetString(StreamSnapshotCodec.Write(
        new StreamSnapshot("app", [new EntitySnapshot(new Guid("0b0f55b5-2f1b-4d3c-9c35-0d6d5b2e7a11"), "TnLabel", [1],
            [new FieldSnapshot(1, "Id", nameof(SpoStorageType.String), false, null, null, null, null)], [], [])])
        { TenantMode = tenant, CompanyMode = company }));

    [Theory]
    [InlineData(false, false, 450)]
    [InlineData(true, false, 442)]
    [InlineData(true, true, 434)]
    [InlineData(false, true, 442)]
    public void AnUndeclaredTextKeyOfABaselineTableHasTheLengthOfTheModelsOwnTable(bool tenant, bool company, int expected)
    {
        var (tables, _) = BaselineSchema.Read(Snapshot(tenant, company), null, () => ("TenantId", "CompanyId", SpoGuidFormat.BlobBigEndian));
        var table = Assert.Single(tables);
        var id = table.Columns.Single(c => c.Name == "Id");

        Assert.Equal(expected, SqlServerIndexSizes.StringLength(table, id));
    }
}
