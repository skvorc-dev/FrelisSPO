using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// PostgreSQL creates numeric(precision,scale) whenever [SpoPrecision] is present, whatever the storage format (D-67).
public sealed class ScaledDecimalColumnTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    private ISpoObjectSpace Open(SpoStorageFormats formats, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<PricedLineModule>().UseStorageFormats(formats).UseSchemaMode(mode).Build(NewProvider()).OpenObjectSpace(Db);

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeclaredSizesBecomeNumericWithPrecisionAndScale(bool scaledInteger)
    {
        using (var space = Open(new SpoStorageFormats { Decimal = scaledInteger ? SpoDecimalFormat.ScaledInteger : SpoDecimalFormat.Text }))
        {
            var pricedLine = space.CreateObject<PricedLine>();
            pricedLine.Amount = 1.5m;
            pricedLine.Rate = 2m;
            space.CommitChanges();
        }

        Assert.Equal("numeric(18,2)", Type("Amount"));
        Assert.Equal("numeric(10,4)", Type("Rate"));
        Assert.Equal(1.50m, (decimal)Db.Scalar("SELECT \"Amount\" FROM \"PricedLine\"")!);
    }

    [ConformanceFact]
    public void CheckOnlyExpectsTheDeclaredSizeAndRejectsAnUnconstrainedNumeric()
    {
        using (var space = Open(new SpoStorageFormats()))
        {
            space.CreateObject<PricedLine>().Amount = 1m;
            space.CommitChanges();
        }
        using (Open(new SpoStorageFormats(), SpoSchemaMode.CheckOnly))
        {
        }

        Db.Execute("ALTER TABLE \"PricedLine\" ALTER COLUMN \"Amount\" TYPE numeric");
        var failure = Assert.Throws<SpoSchemaMismatchException>(() => Open(new SpoStorageFormats(), SpoSchemaMode.CheckOnly));
        Assert.Equal(SpoSchemaMismatchKind.ColumnDiffers, failure.Kind);
        Assert.Equal("Amount", failure.Column);
    }

    [ConformanceFact]
    public void ADecimalWithoutADeclaredSizeStaysUnconstrainedNumeric()
    {
        using (var space = new SpoModelBuilder().AddModule<FreeAmountModule>().Build(NewProvider()).OpenObjectSpace(Db))
        {
            var free = space.CreateObject<FreeAmount>();
            free.Amount = 1.23456789m;
            space.CommitChanges();
        }

        Assert.Equal("numeric", (string)Db.Scalar("SELECT data_type::text FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'FreeAmount' AND column_name = 'Amount'")!);
        Assert.Equal(1.23456789m, Convert.ToDecimal(Db.Scalar("SELECT \"Amount\" FROM \"FreeAmount\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    private string Type(string column) =>
        (string)Db.Scalar($"SELECT data_type::text || '(' || numeric_precision || ',' || numeric_scale || ')' FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'PricedLine' AND column_name = '{column}'")!;
}
