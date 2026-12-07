using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

/// <summary>The text sort (card P1.F18.5): the same <c>OrderBy</c>/<c>ThenBy</c> expression the LINQ form writes; names, limits and typed errors.</summary>
public sealed class SortParserTests
{
    private static readonly IQueryable<FpItem> Source = Array.Empty<FpItem>().AsQueryable();

    private static void Same(IQueryable<FpItem> linq, IQueryable<FpItem> text) => Assert.Equal(linq.Expression.ToString(), text.Expression.ToString());

    private static SpoFilterSyntaxException Fails(string sort, SpoFilterSyntaxError reason, SpoFilterOptions? options = null) =>
        FilterParserTests.Fails(() => Source.OrderBy(sort, options), reason);

    [Fact]
    public void KeysBuildTheExpressionOfTheLinqForm()
    {
        Same(Source.OrderBy(x => x.Rank), Source.OrderBy("Rank"));
        Same(Source.OrderBy(x => x.Rank), Source.OrderBy("Rank asc"));
        Same(Source.OrderByDescending(x => x.Rank), Source.OrderBy("Rank desc"));
        Same(Source.OrderBy(x => x.Title).ThenByDescending(x => x.Size), Source.OrderBy("Title ASC, Size DESC"));
        Same(Source.OrderByDescending(x => x.Due).ThenBy(x => x.Code).ThenBy(x => x.Id), Source.OrderBy(" Due  desc ,Code,Id "));
        Same(Source.OrderBy(x => x.Customer!.Name), Source.OrderBy("Customer.Name"));
        Same(Source.OrderBy(x => x.Customer!.Id), Source.OrderBy("Customer.Id"));
        Same(Source.OrderBy(x => x.CreatedBy).ThenBy(x => x.In), Source.OrderBy("CreatedBy, In"));
        Same(Source.OrderBy(x => x.Rank).ThenByDescending(x => x.Title).ThenBy(x => x.Size), Source.OrderBy("Rank").ThenBy("Title desc, Size"));
        Same(Source.OrderBy(x => x.Rank).ThenBy(x => x.Title), Source.OrderBy(x => x.Rank).ThenBy("Title"));
    }

    [Fact]
    public void NamesAreCheckedAndErrorsGiveThePositionNotTheName()
    {
        var unknown = Fails("Rank, Secret desc", SpoFilterSyntaxError.UnknownName);
        Assert.Equal((6, SpoFilterTokenKind.Name), (unknown.Position, unknown.TokenKind));
        Assert.DoesNotContain("Secret", unknown.Message, StringComparison.Ordinal);
        Fails("rank", SpoFilterSyntaxError.UnknownName);
        Assert.Equal(9, Fails("Customer.Nope", SpoFilterSyntaxError.UnknownName).Position);
        Fails("Children", SpoFilterSyntaxError.CollectionPath);
        Assert.Equal(9, Fails("Customer.Items", SpoFilterSyntaxError.CollectionPath).Position);
        Fails("Display", SpoFilterSyntaxError.NotFilterable);
        Assert.Equal(6, Fails("Title.Length", SpoFilterSyntaxError.NotFilterable).Position);
    }

    [Theory]
    [InlineData("Rank; DROP TABLE FpItem", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("Rank desc --", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("Rank /* x */", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("(SELECT 1)", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("Rank, 1", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("'Rank'", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("\"Rank\"", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("[Rank]", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("Rank descending", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("Rank desc desc", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("Rank,", SpoFilterSyntaxError.UnexpectedToken)]
    [InlineData("random()", SpoFilterSyntaxError.FunctionCall)]
    [InlineData("case when 1=1 then Rank end", SpoFilterSyntaxError.UnknownName)]
    [InlineData("", SpoFilterSyntaxError.Empty)]
    public void MaliciousSortNamesAreTypedErrors(string sort, SpoFilterSyntaxError reason)
    {
        var ex = Fails(sort, reason);
        foreach (var word in new[] { "DROP", "SELECT", "random", "when" })
            Assert.DoesNotContain(word, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LimitsAreEnforcedWhileReading()
    {
        _ = Source.OrderBy("Rank".PadRight(4096));
        Assert.Equal(4096, Fails("Rank".PadRight(4097), SpoFilterSyntaxError.InputTooLong).Position);
        var hundred = string.Join(", ", Enumerable.Repeat("Rank", 100));
        _ = Source.OrderBy(hundred);
        Assert.Equal(hundred.Length + 2, Fails(hundred + ", Rank, ;;;", SpoFilterSyntaxError.TooManyTerms).Position);
        Fails("Rank, Title", SpoFilterSyntaxError.TooManyTerms, new SpoFilterOptions { MaxTerms = 1 });
        Assert.Equal(1024, Fails(new string('R', 1025), SpoFilterSyntaxError.LiteralTooLong).Position);
    }

    [Fact]
    public void NullArgumentsAreRefused()
    {
        Assert.Throws<ArgumentNullException>(() => Source.OrderBy((string)null!));
        Assert.Throws<ArgumentNullException>(() => SpoQueryableExtensions.OrderBy<FpItem>(null!, "Rank"));
    }
}
