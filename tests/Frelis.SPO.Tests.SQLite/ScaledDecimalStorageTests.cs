using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// How SQLite stores a decimal (D-44, D-67): the default text, and the scaled integer that makes it queryable.
public sealed class ScaledDecimalStorageTests(SqliteFixture fixture) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    private static readonly SpoStorageFormats Scaled = new() { Decimal = SpoDecimalFormat.ScaledInteger };

    private ISpoObjectSpace Open(SpoStorageFormats formats, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<PricedLineModule>().UseStorageFormats(formats).UseSchemaMode(mode).Build(NewProvider()).OpenObjectSpace(Db);

    [Fact]
    public void AScaledIntegerIsStoredAsTheValueTimesTenToTheScaleInAnIntegerColumn()
    {
        using (var space = Open(Scaled))
        {
            var pricedLine = space.CreateObject<PricedLine>();
            pricedLine.Amount = 12.5m;
            pricedLine.Rate = -0.0725m;
            space.CommitChanges();
        }

        Assert.Equal("INTEGER", Db.ColumnType("PricedLine", "Amount"));
        Assert.Equal("INTEGER", Db.ColumnType("PricedLine", "Rate"));
        Assert.Equal(1250L, Db.Scalar("SELECT \"Amount\" FROM \"PricedLine\""));
        Assert.Equal(-725L, Db.Scalar("SELECT \"Rate\" FROM \"PricedLine\""));
    }

    [Fact]
    public void TheDefaultTextFormatStaysTextAndKeepsTheDeclaredScale()
    {
        using (var space = Open(new SpoStorageFormats()))
        {
            space.CreateObject<PricedLine>().Amount = 12.5m;
            space.CommitChanges();
        }

        Assert.Equal("TEXT", Db.ColumnType("PricedLine", "Amount"));
        Assert.Equal("12.50", Db.Scalar("SELECT \"Amount\" FROM \"PricedLine\""));
    }

    [Fact]
    public void TextDecimalsStillCannotBeFilteredOrSummedAndAreRefusedWithSpo1013()
    {
        using var space = Open(new SpoStorageFormats());
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<PricedLine>().Where(x => x.Amount > 1m).ToList()).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<PricedLine>().Sum(x => x.Amount)).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<PricedLine>().OrderBy(x => x.Amount).ToList()).Code);
    }

    [Theory]
    [InlineData(SpoDecimalFormat.Text, SpoDecimalFormat.ScaledInteger)]
    [InlineData(SpoDecimalFormat.ScaledInteger, SpoDecimalFormat.Text)]
    public void CheckOnlyUsesThePhysicalFormatOfAnExistingDecimalColumn(SpoDecimalFormat created, SpoDecimalFormat checkOnly)
    {
        Guid id;
        using (var space = Open(new SpoStorageFormats { Decimal = created }))
        {
            var line = space.CreateObject<PricedLine>();
            line.Amount = 1.25m;
            id = line.Id;
            space.CommitChanges();
        }

        using var check = Open(new SpoStorageFormats { Decimal = checkOnly }, SpoSchemaMode.CheckOnly);
        var loaded = Assert.IsType<PricedLine>(check.GetObjectByKey<PricedLine>(id));
        Assert.Equal(1.25m, loaded.Amount);
        loaded.Amount = 2.50m;
        check.CommitChanges();

        object stored = created == SpoDecimalFormat.ScaledInteger ? 250L : "2.50";
        Assert.Equal(stored, Db.Scalar("""SELECT "Amount" FROM "PricedLine" """));
        if (created == SpoDecimalFormat.Text)
            Assert.Throws<SpoQueryNotSupportedException>(() => check.Query<PricedLine>().Where(x => x.Amount > 1m).ToList());
    }

    [Theory]
    [InlineData(SpoDecimalFormat.Text)]
    [InlineData(SpoDecimalFormat.ScaledInteger)]
    public void AStoredDecimalReloadsEqualAndAnotherScaleOfItIsNoChange(SpoDecimalFormat format)
    {
        var formats = new SpoStorageFormats { Decimal = format };
        Guid id;
        using (var space = Open(formats))
        {
            var line = space.CreateObject<PricedLine>();
            (line.Amount, line.Rate) = (1.1m, 0m);
            space.CommitChanges();
            id = line.Id;
        }

        using var reload = Open(formats);
        var loaded = reload.GetObjectByKey<PricedLine>(id)!;
        Assert.Equal((1.1m, 0m), (loaded.Amount, loaded.Rate));
        (loaded.Amount, loaded.Rate) = (1.1000m, 0.00m);

        Assert.False(reload.IsModified);
        Assert.Empty(reload.CommitChanges().Updated);
    }

    [Fact]
    public void ARowWrittenOutsideFrankenSpoIsReadWithTheDeclaredScale()
    {
        Guid id;
        using (var space = Open(Scaled))
        {
            var line = space.CreateObject<PricedLine>();
            line.Amount = 1m;
            space.CommitChanges();
            id = line.Id;
        }

        Db.Execute($"UPDATE \"PricedLine\" SET \"Amount\" = -5 WHERE \"Id\" = {Db.GuidLiteral(id)}");
        using var check = Open(Scaled);
        Assert.Equal("-0.05", check.GetObjectByKey<PricedLine>(id)!.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
