using System.Globalization;
using Frelis.SPO.Abstractions.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Schema;

public sealed class SpoSchemaMismatchExceptionTests
{
    [Fact]
    public void SingleDifferenceKeepsTheFirstPropertiesAndListsOneDifference()
    {
        var ex = new SpoSchemaMismatchException(SpoSchemaMismatchKind.MissingColumn, "Order", "Total");

        Assert.Equal((SpoSchemaMismatchKind.MissingColumn, "Order", "Total"), (ex.Kind, ex.Table, ex.Column));
        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "Order", "Total")], ex.Differences);
    }

    [Fact]
    public void SeveralDifferencesAreCountedAndOnlyTheFirstThreeAreNamed()
    {
        var ex = Culture(() => new SpoSchemaMismatchException(
        [
            new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, "Depot"),
            new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "Order", "Total"),
            new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, "Order", "Id"),
            new SpoSchemaDifference(SpoSchemaMismatchKind.ExtraColumn, "Order", "Note"),
            new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, "Customer"),
        ]));

        Assert.Equal(SpoSchemaMismatchKind.MissingTable, ex.Kind);
        Assert.Equal(5, ex.Differences.Count);
        Assert.Contains("5 differences: MissingTable Depot; MissingColumn Order.Total; ColumnDiffers Order.Id; and 2 more.", ex.Message);
        Assert.DoesNotContain("Note", ex.Message);
    }

    [Fact]
    public void EmptyListIsRejected()
    {
        Assert.Throws<ArgumentException>(() => new SpoSchemaMismatchException(Array.Empty<SpoSchemaDifference>()));
        Assert.Throws<ArgumentNullException>(() => new SpoSchemaMismatchException(null!));
    }

    // The summary is English in the invariant culture; the test does not depend on the machine's language.
    private static SpoSchemaMismatchException Culture(Func<SpoSchemaMismatchException> create)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            return create();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
