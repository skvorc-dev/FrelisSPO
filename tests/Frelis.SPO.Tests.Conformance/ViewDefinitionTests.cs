using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum VdState
{
    Draft = 0,
    Open = 1,
    Paid = 2,
}

[SpoEntity("0199e3b0-19a2-7c00-8000-000000000001")]
public partial class VdCountry : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("0199e3b0-19a2-7c00-8000-000000000002")]
public partial class VdCustomer : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("VdCustomer-Country")] public partial VdCountry? Country { get; set; }
}

/// <summary>An invoice with soft delete: every kind of value a definition compares, and two references deep to a country.</summary>
[SpoEntity("0199e3b0-19a2-7c00-8000-000000000003")]
public partial class VdInvoice : SPOObject<int>
{
    [SpoField(1), SpoMaxLength(60)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2), SpoAssociation("VdInvoice-Customer")] public partial VdCustomer? Customer { get; set; }
    [SpoField(3), SpoPrecision(12, 2)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(4)] public VdState State { get => field; set => SetPropertyValue(nameof(State), ref field, value); }
    [SpoField(5), SpoEnumFormat(SpoEnumFormat.TextCamelCase)] public VdState Mood { get => field; set => SetPropertyValue(nameof(Mood), ref field, value); }
    [SpoField(6)] public DateTime Issued { get => field; set => SetPropertyValue(nameof(Issued), ref field, value); }
    [SpoField(7), SpoMaxLength(20)] public string Region { get => field; set => SetPropertyValue(nameof(Region), ref field, value); } = "";
    [SpoField(8)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
    [SpoField(9)] public int Qty { get => field; set => SetPropertyValue(nameof(Qty), ref field, value); }
    [SpoField(10)] public DateOnly Due { get => field; set => SetPropertyValue(nameof(Due), ref field, value); }
    [SpoField(11)] public DateTimeOffset Instant { get => field; set => SetPropertyValue(nameof(Instant), ref field, value); }
}

/// <summary>A class with a global filter: a view may not read it until rules for views exist (card P1.F19.4).</summary>
[SpoEntity("0199e3b0-19a2-7c00-8000-000000000004")]
public partial class VdHidden : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public bool Visible { get => field; set => SetPropertyValue(nameof(Visible), ref field, value); }

    [SpoGlobalFilter("visible")]
    public static SpoFilter OnlyVisible { get; } = SpoFilter.FromLambda<VdHidden>(x => x.Visible);
}

/// <summary>A class that is not part of any model: a view that reads it is refused.</summary>
public sealed class VdUnmapped
{
    public int Id { get; set; }
}

[SpoView("0199e3b0-19a2-7c00-8000-000000000010")]
public partial class VdOpenView : SPOBaseView<int>, ISpoView<VdOpenView>
{
    public partial string Number { get; init; }
    public partial int Qty { get; init; }

    public static IQueryable<VdOpenView> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().Where(i => i.State == VdState.Open).Select(i => new VdOpenView { Id = i.Id, Number = i.Number, Qty = i.Qty });
}

[SpoView("0199e3b0-19a2-7c00-8000-000000000011")]
public partial class VdOpenAnyView : SPOBaseView<int>, ISpoView<VdOpenAnyView>
{
    public partial string Number { get; init; }

    public static IQueryable<VdOpenAnyView> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().IncludeDeleted().Where(i => i.State == VdState.Open).Select(i => new VdOpenAnyView { Id = i.Id, Number = i.Number });
}

/// <summary>A view over a view; listed before its inner view in the module, so the creation order is the dependency order and not the list order.</summary>
[SpoView("0199e3b0-19a2-7c00-8000-000000000012")]
public partial class VdBigOpenView : SPOBaseView<int>, ISpoView<VdBigOpenView>
{
    public partial string Number { get; init; }

    public static IQueryable<VdBigOpenView> Define(ISpoViewSource s) =>
        s.Query<VdOpenView>().Where(v => v.Qty > 5).Select(v => new VdBigOpenView { Id = v.Id, Number = v.Number });
}

[SpoView("0199e3b0-19a2-7c00-8000-000000000013")]
public partial class VdTextView : SPOBaseView<int>, ISpoView<VdTextView>
{
    public partial string Number { get; init; }

    public static IQueryable<VdTextView> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().Where(i => i.Number == "o'brien /* c */ -- ; \\ \"q\" é中").Select(i => new VdTextView { Id = i.Id, Number = i.Number });
}

[SpoView("0199e3b0-19a2-7c00-8000-000000000014")]
public partial class VdLikeView : SPOBaseView<int>, ISpoView<VdLikeView>
{
    public partial string Number { get; init; }

    public static IQueryable<VdLikeView> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().Where(i => i.Number.StartsWith("x%_[")).Select(i => new VdLikeView { Id = i.Id, Number = i.Number });
}

[SpoView("0199e3b0-19a2-7c00-8000-000000000015")]
public partial class VdDecimalView : SPOBaseView<int>, ISpoView<VdDecimalView>
{
    public partial decimal Total { get; init; }

    public static IQueryable<VdDecimalView> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().Where(i => i.Total == 12.50m).Select(i => new VdDecimalView { Id = i.Id, Total = i.Total });
}

[SpoView("0199e3b0-19a2-7c00-8000-000000000016")]
public partial class VdEnumView : SPOBaseView<int>, ISpoView<VdEnumView>
{
    public partial VdState State { get; init; }

    public static IQueryable<VdEnumView> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().Where(i => i.State == VdState.Paid).Select(i => new VdEnumView { Id = i.Id, State = i.State });
}

[SpoView("0199e3b0-19a2-7c00-8000-000000000017")]
public partial class VdMoodView : SPOBaseView<int>, ISpoView<VdMoodView>
{
    public partial VdState Mood { get; init; }

    public static IQueryable<VdMoodView> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().Where(i => i.Mood == VdState.Paid).Select(i => new VdMoodView { Id = i.Id, Mood = i.Mood });
}

[SpoView("0199e3b0-19a2-7c00-8000-000000000018")]
public partial class VdPathView : SPOBaseView<int>, ISpoView<VdPathView>
{
    public partial string? Customer { get; init; }
    public partial string? Country { get; init; }

    public static IQueryable<VdPathView> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().Select(i => new VdPathView { Id = i.Id, Customer = i.Customer!.Name, Country = i.Customer!.Country!.Name });
}

[SpoView("0199e3b0-19a2-7c00-8000-000000000019")]
public partial class VdAliasView : SPOBaseView<int>, ISpoView<VdAliasView>
{
    public partial string InvoiceNumber { get; init; }

    public static IQueryable<VdAliasView> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().Select(i => new VdAliasView { Id = i.Id, InvoiceNumber = i.Number });
}

[SpoView("0199e3b0-19a2-7c00-8000-00000000001a")]
public partial class VdRegionTotals : SPOBaseView<string>, ISpoView<VdRegionTotals>
{
    public partial int Qty { get; init; }
    public partial int Invoices { get; init; }

    public static IQueryable<VdRegionTotals> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().GroupBy(i => i.Region).Select(g => new VdRegionTotals { Id = g.Key, Qty = g.Sum(i => i.Qty), Invoices = g.Count() });
}

/// <summary>A grouped view whose Id is built from two key columns.</summary>
[SpoView("0199e3b0-19a2-7c00-8000-00000000001b")]
public partial class VdPairView : SPOBaseView<string>, ISpoView<VdPairView>
{
    public partial string Region { get; init; }
    public partial string Number { get; init; }
    public partial int Invoices { get; init; }

    public static IQueryable<VdPairView> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().GroupBy(i => new { i.Region, i.Number }).Select(g => new VdPairView
        {
            Id = SpoViewKey.Of(g.Key.Region, g.Key.Number),
            Region = g.Key.Region,
            Number = g.Key.Number,
            Invoices = g.Count(),
        });
}

/// <summary>A view that breaks the promise of a unique Id: every invoice of a region has the region as its Id.</summary>
[SpoView("0199e3b0-19a2-7c00-8000-00000000001c")]
public partial class VdDuplicateIdView : SPOBaseView<string>, ISpoView<VdDuplicateIdView>
{
    public partial string Number { get; init; }

    public static IQueryable<VdDuplicateIdView> Define(ISpoViewSource s) =>
        s.Query<VdInvoice>().Select(i => new VdDuplicateIdView { Id = i.Region, Number = i.Number });
}

/// <summary>A view over a polymorphic source: the refunds of the documents hierarchy; their type is a Guid literal in the view's text.</summary>
[SpoView("0199e3b0-19a2-7c00-8000-00000000001d")]
public partial class VdRefundView : SPOBaseView, ISpoView<VdRefundView>
{
    public partial string Bank { get; init; }

    public static IQueryable<VdRefundView> Define(ISpoViewSource s) =>
        s.Query<HqDocument>().OfType<HqRefund>().Select(r => new VdRefundView { Id = r.Id, Bank = r.Bank });
}

[SpoView("0199e3b0-19a2-7c00-8000-00000000001e")]
public partial class VdNoteView : SPOBaseView, ISpoView<VdNoteView>
{
    public partial string Number { get; init; }

    public static IQueryable<VdNoteView> Define(ISpoViewSource s) =>
        s.Query<HqDocument>().OfType<HqCreditNote>().Select(c => new VdNoteView { Id = c.Id, Number = c.Number });
}

/// <summary>The row of the views a test builds by hand (a definition with a captured value or a refused operator, which the generator would not accept).</summary>
public sealed class VdRow : SPOBaseView<int>
{
    public string Number { get; init; } = "";
}

/// <summary>The row of a grouped view a test builds by hand: the group key and a count.</summary>
public sealed class VdKeyRow : SPOBaseView<string>
{
    public int Invoices { get; init; }
}

/// <summary>A second row class: a view over this class and another over a third make a cycle.</summary>
public sealed class VdCycleA : SPOBaseView<int>
{
    public string Number { get; init; } = "";
}

/// <summary>The other end of the cycle.</summary>
public sealed class VdCycleB : SPOBaseView<int>
{
    public string Number { get; init; } = "";
}

/// <summary>The row of a grouped view of the mean of a decimal.</summary>
public sealed class VdMeanRow : SPOBaseView<string>
{
    public decimal Mean { get; init; }
}

/// <summary>The entities of the view tests: the invoices with their customers, and the hierarchy of documents.</summary>
public static class VdEntities
{
    public static IEnumerable<EntityMetadata> All =>
    [
        VdCountry.SpoMetadata, VdCustomer.SpoMetadata, VdInvoice.SpoMetadata,
        HqDocument.SpoMetadata, HqInvoice.SpoMetadata, HqCreditNote.SpoMetadata, HqPartialCredit.SpoMetadata, HqRefund.SpoMetadata, HqTransfer.SpoMetadata,
    ];
}

/// <summary>Every generated view of the tests; the outer view comes first on purpose.</summary>
public sealed class ViewDefinitionModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => VdEntities.All;

    public IEnumerable<ViewMetadata> Views =>
    [
        VdBigOpenView.SpoMetadata, VdOpenView.SpoMetadata, VdOpenAnyView.SpoMetadata, VdTextView.SpoMetadata, VdLikeView.SpoMetadata,
        VdDecimalView.SpoMetadata, VdEnumView.SpoMetadata, VdMoodView.SpoMetadata, VdPathView.SpoMetadata, VdAliasView.SpoMetadata,
        VdRegionTotals.SpoMetadata, VdPairView.SpoMetadata, VdDuplicateIdView.SpoMetadata, VdRefundView.SpoMetadata, VdNoteView.SpoMetadata,
    ];
}

/// <summary>A module whose views are set by the test that builds the model, for definitions the generator would refuse.</summary>
public sealed class VdHandModule : ISpoModule
{
    /// <summary>The views of the next model; thread-bound, so the provider suites that run side by side do not meet.</summary>
    [ThreadStatic]
    public static IReadOnlyList<ViewMetadata>? Next;

    public IEnumerable<EntityMetadata> Entities => VdEntities.All;

    public IEnumerable<ViewMetadata> Views => Next ?? [];
}

/// <summary>The module of the one test that reads a class with a global filter, which the other tests' models must not have (a raw read would be refused).</summary>
public sealed class VdRestrictedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [.. VdEntities.All, VdHidden.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => VdHandModule.Next ?? [];
}

/// <summary>
/// Card P1.F19.2: the definition of a view becomes one SELECT when the model is activated, with every constant a literal the dialect writes from its
/// typed value. Each view answers the rows the same LINQ query answers with parameters; a hostile text is data in the literal; a definition the
/// translator cannot render is an activation error naming the view and the operator, with no SQL in it.
/// </summary>
public abstract class ViewDefinitionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly SpoSqlOptions Accept = new() { AcceptNotEnforcedReadOnly = true };

    private const string Hostile = "o'brien /* c */ -- ; \\ \"q\" é中";
    private static readonly DateTime Moment = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234560);
    private static readonly DateTimeOffset Instant = new(Moment);
    private static readonly DateOnly DueDay = new(2026, 2, 3);

    // Scaled integers: a decimal stored as text does not compare in SQL on SQLite (SPO1013), so a view that compares one needs the other format there.
    private static SpoStorageFormats Scaled(SpoStorageFormats? formats = null)
    {
        var given = formats ?? new SpoStorageFormats();
        return new SpoStorageFormats { Guid = given.Guid, DateTimeOffset = given.DateTimeOffset, DateTime = given.DateTime, Enum = given.Enum, Decimal = SpoDecimalFormat.ScaledInteger };
    }

    private SpoModel Model(SpoStorageFormats? formats = null) =>
        new SpoModelBuilder().AddModule<ViewDefinitionModule>().UseStorageFormats(Scaled(formats)).Build(NewProvider());

    private static string NameOf<TView>(SpoModel model) =>
        model.Schema.Views.Single(v => v.ClrName == typeof(TView).FullName).Name;

    // Invoices 1 to 8: ids of the expected rows of each view are computed with LINQ over the same rows, never written down.
    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        var fr = space.CreateObject<VdCountry>(1);
        fr.Name = "fr";
        var de = space.CreateObject<VdCountry>(2);
        de.Name = "de";
        var ann = space.CreateObject<VdCustomer>(1);
        (ann.Name, ann.Country) = ("ann", fr);
        var bob = space.CreateObject<VdCustomer>(2);
        (bob.Name, bob.Country) = ("bob", de);
        var cid = space.CreateObject<VdCustomer>(3);
        cid.Name = "cid";
        (string Number, VdCustomer? Customer, decimal Total, VdState State, VdState Mood, string Region, int Year, int Qty)[] rows =
        [
            ("A-1", ann, 12.50m, VdState.Open, VdState.Paid, "north", 2026, 3),
            (Hostile, bob, 99.99m, VdState.Paid, VdState.Draft, "south", 2026, 5),
            ("x%_[ rest", cid, 5.00m, VdState.Open, VdState.Open, "north", 2027, 7),
            ("Xa", ann, 0.01m, VdState.Draft, VdState.Paid, "south", 2027, 11),
            ("B-2", null, 12.50m, VdState.Open, VdState.Draft, "north", 2026, 13),
            ("C-3", bob, 7.00m, VdState.Open, VdState.Open, "north", 2026, 100),
            ("c", null, 1.00m, VdState.Paid, VdState.Paid, "a|b", 1, 1),
            ("b|c", null, 1.00m, VdState.Paid, VdState.Paid, "a", 1, 1),
        ];
        for (var i = 0; i < rows.Length; i++)
        {
            var invoice = space.CreateObject<VdInvoice>(i + 1);
            (invoice.Number, invoice.Customer, invoice.Total, invoice.State, invoice.Mood, invoice.Region, invoice.Year, invoice.Qty) = rows[i];
            // The first invoice has the moment, the day and the instant the date views look for; the others are another second and another day.
            invoice.Issued = i == 0 ? Moment : Moment.AddSeconds(i);
            invoice.Instant = i == 0 ? Instant : Instant.AddSeconds(i);
            invoice.Due = i == 0 ? DueDay : DueDay.AddDays(i);
        }
        space.CommitChanges();
        space.Delete(space.GetObjectByKey<VdInvoice>(new SpoKeyValue(6))!);
        space.CommitChanges();
    }

    // An invoice with every required value set (a DateTime must be UTC), whatever else the test wants of it.
    private static VdInvoice Fresh(ISpoObjectSpace space, int id, string number)
    {
        var invoice = space.CreateObject<VdInvoice>(id);
        (invoice.Number, invoice.Issued, invoice.Instant, invoice.Due, invoice.Region) = (number, Moment, Instant, DueDay, "none");
        return invoice;
    }

    private static List<int> Ids(IQueryable<VdInvoice> query) => [.. query.OrderBy(i => i.Id).Select(i => i.Id).ToList()];

    // A view is read by its qualified name, the way the provider writes it (SQL Server puts it in the layer's schema): SpoSql.Identifier is a bare name.
    private List<T> Select<T>(ISpoObjectSpace space, string column, string view, string? orderBy)
    {
        var dialect = Dialect();
        // The template is the test's own constant text; only the provider's quoting of the names is put in.
        var text = (orderBy is null ? "SELECT {c} FROM {v}" : "SELECT {c} FROM {v} ORDER BY {o}")
            .Replace("{c}", dialect.QuoteIdentifier(column), StringComparison.Ordinal).Replace("{v}", dialect.QuoteTable(view), StringComparison.Ordinal)
            .Replace("{o}", orderBy is null ? "" : dialect.QuoteIdentifier(orderBy), StringComparison.Ordinal);
        return space.SqlQuery<T>(text, new SpoSqlParameters(), Accept).ToList();
    }

    private Frelis.SPO.Core.Sql.ISqlDialect Dialect()
    {
        using var connection = OpenConnection();
        return ((Frelis.SPO.Core.Sql.ISqlDialectProvider)connection).Dialect;
    }

    private List<int> ViewIds(ISpoObjectSpace space, string view) =>
        [.. Select<int>(space, "Id", view, "Id")];

    [ConformanceFact]
    public void ViewsAreCreatedAfterTheTablesAndAnOuterViewAfterItsInnerOne()
    {
        var model = Model();
        Assert.Equal(["VdOpenView", "VdBigOpenView"], model.Schema.Views.Select(v => v.ClrName[(v.ClrName.LastIndexOf('.') + 1)..]).Where(n => n is "VdOpenView" or "VdBigOpenView"));
        Seed(model);
        using var space = Open(model);
        Assert.Equal(Ids(space.Query<VdInvoice>().Where(i => i.State == VdState.Open)), ViewIds(space, NameOf<VdOpenView>(model)));
        // 1 and 5 are open and have a quantity of more than 5 only through 5 and 3; the deleted 6 has 100 and is hidden by soft delete.
        Assert.Equal(Ids(space.Query<VdInvoice>().Where(i => i.State == VdState.Open && i.Qty > 5)), ViewIds(space, NameOf<VdBigOpenView>(model)));
        Assert.Equal([3, 5], ViewIds(space, NameOf<VdBigOpenView>(model)));
    }

    [ConformanceFact]
    public void SoftDeleteOfTheMainSourceIsPartOfTheDefinitionUnlessItIsIncluded()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Assert.DoesNotContain(6, ViewIds(space, NameOf<VdOpenView>(model)));
        Assert.Contains(6, ViewIds(space, NameOf<VdOpenAnyView>(model)));
        Assert.Equal(Ids(space.Query<VdInvoice>().IncludeDeleted().Where(i => i.State == VdState.Open)), ViewIds(space, NameOf<VdOpenAnyView>(model)));
    }

    [ConformanceFact]
    public void ATextWithQuotesCommentMarksSemicolonsBackslashesAndUnicodeIsDataInTheLiteral()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Assert.Equal([2], ViewIds(space, NameOf<VdTextView>(model)));
        Assert.Equal(Ids(space.Query<VdInvoice>().Where(i => i.Number == Hostile)), ViewIds(space, NameOf<VdTextView>(model)));
        Assert.Equal(8, space.Query<VdInvoice>().IncludeDeleted().Count()); // every table and row is still there
    }

    [ConformanceFact]
    public void ALikeTextMatchesLiterallyInTheLiteral()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Assert.Equal([3], ViewIds(space, NameOf<VdLikeView>(model)));
    }

    [ConformanceTheory]
    [InlineData("x' OR '1'='1")]
    [InlineData("'; DROP TABLE \"VdInvoice\"; --")]
    [InlineData("x/* comment */")]
    [InlineData("a;b")]
    [InlineData("\\")]
    [InlineData("\\'")]
    [InlineData("''")]
    [InlineData("%")]
    [InlineData("_")]
    [InlineData("[a]")]
    [InlineData("é中\U0001F600")]
    [InlineData("line\nbreak")]
    public void HostileTextStaysDataWhateverTheDefinitionDoesWithIt(string hostile)
    {
        VdHandModule.Next =
        [
            Hand("20", "Equal", s => s.Query<VdInvoice>().Where(i => i.Number == hostile).Select(i => new VdRow { Id = i.Id, Number = i.Number })),
            Hand("21", "Starts", s => s.Query<VdInvoice>().Where(i => i.Number.StartsWith(hostile)).Select(i => new VdRow { Id = i.Id, Number = i.Number })),
            Hand("22", "Contains", s => s.Query<VdInvoice>().Where(i => i.Number.Contains(hostile)).Select(i => new VdRow { Id = i.Id, Number = i.Number })),
            Hand("23", "Ends", s => s.Query<VdInvoice>().Where(i => i.Number.EndsWith(hostile)).Select(i => new VdRow { Id = i.Id, Number = i.Number })),
        ];
        var model = new SpoModelBuilder().AddModule<VdHandModule>().Build(NewProvider());
        using (var write = Open(model))
        {
            Fresh(write, 1, hostile);
            Fresh(write, 2, "<" + hostile + ">");
            Fresh(write, 3, "other");
            write.CommitChanges();
        }

        using var space = Open(model);
        Assert.Equal([1], ViewIds(space, model.Schema.Views.Single(v => v.ClrName.EndsWith(".Equal", StringComparison.Ordinal)).Name));
        Assert.Equal(Ids(space.Query<VdInvoice>().Where(i => i.Number.StartsWith(hostile))), ViewIds(space, ViewNamed(model, "Starts")));
        Assert.Equal(Ids(space.Query<VdInvoice>().Where(i => i.Number.Contains(hostile))), ViewIds(space, ViewNamed(model, "Contains")));
        Assert.Equal(Ids(space.Query<VdInvoice>().Where(i => i.Number.EndsWith(hostile))), ViewIds(space, ViewNamed(model, "Ends")));
        Assert.Equal(3, space.Query<VdInvoice>().Count()); // the tables are all still there
    }

    [ConformanceTheory]
    [InlineData("nul", 0x0000)]
    [InlineData("high", 0xD800)]
    [InlineData("low", 0xDC00)]
    public void ATextThatHasNoExactFormIsRefusedAtActivationWithoutTheValue(string kind, int code)
    {
        // The bad character is made here: a test case that carries a lone surrogate would be changed on its way into the test runner.
        var text = "marker-" + kind + "-" + (char)code + "-end";
        VdHandModule.Next = [Hand("24", "Bad", s => s.Query<VdInvoice>().Where(i => i.Number == text).Select(i => new VdRow { Id = i.Id, Number = i.Number }))];
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<VdHandModule>().Build(NewProvider()));
        Assert.Equal(SpoModelException.ViewDefinitionNotSupported, error.Code);
        Assert.Contains("Bad", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("marker", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AScaledDecimalIsALiteralThatKeepsItsScale()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var expected = Ids(space.Query<VdInvoice>().Where(i => i.Total == 12.50m));
        Assert.Equal([1, 5], expected);
        Assert.Equal(expected, ViewIds(space, NameOf<VdDecimalView>(model)));
    }

    [ConformanceTheory]
    [InlineData(SpoDateTimeFormat.Ticks)]
    [InlineData(SpoDateTimeFormat.TextUtc)]
    public void UtcMomentsAndDatesAreLiteralsInEveryFormat(SpoDateTimeFormat dateTime)
    {
        VdHandModule.Next =
        [
            Hand("30", "Moment", s => s.Query<VdInvoice>().Where(i => i.Issued == Moment).Select(i => new VdRow { Id = i.Id, Number = i.Number })),
            Hand("31", "Later", s => s.Query<VdInvoice>().Where(i => i.Issued > Moment).Select(i => new VdRow { Id = i.Id, Number = i.Number })),
            Hand("32", "Instant", s => s.Query<VdInvoice>().Where(i => i.Instant == Instant).Select(i => new VdRow { Id = i.Id, Number = i.Number })),
            Hand("33", "Day", s => s.Query<VdInvoice>().Where(i => i.Due == DueDay).Select(i => new VdRow { Id = i.Id, Number = i.Number })),
        ];
        var model = new SpoModelBuilder().AddModule<VdHandModule>()
            .UseStorageFormats(Scaled(new SpoStorageFormats { DateTime = dateTime, DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc })).Build(NewProvider());
        Seed(model);
        using var space = Open(model);
        Assert.Equal([1], ViewIds(space, ViewNamed(model, "Moment")));
        Assert.Equal(Ids(space.Query<VdInvoice>().Where(i => i.Issued > Moment)), ViewIds(space, ViewNamed(model, "Later")));
        Assert.Equal([1], ViewIds(space, ViewNamed(model, "Instant")));
        Assert.Equal([1], ViewIds(space, ViewNamed(model, "Day")));
    }

    [ConformanceFact]
    public void AnEnumIsALiteralAsItsNumberAndAsItsCamelCaseName()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        Assert.Equal(Ids(space.Query<VdInvoice>().Where(i => i.State == VdState.Paid)), ViewIds(space, NameOf<VdEnumView>(model)));
        Assert.Equal(Ids(space.Query<VdInvoice>().Where(i => i.Mood == VdState.Paid)), ViewIds(space, NameOf<VdMoodView>(model)));
        Assert.Equal([2, 7, 8], ViewIds(space, NameOf<VdEnumView>(model)));
        Assert.Equal([1, 4, 7, 8], ViewIds(space, NameOf<VdMoodView>(model)));
    }

    [ConformanceTheory]
    [InlineData(SpoGuidFormat.BlobBigEndian)]
    [InlineData(SpoGuidFormat.TextLower)]
    public void TheTypeOfAPolymorphicSourceIsAGuidLiteralInEveryFormat(SpoGuidFormat format)
    {
        var model = Model(new SpoStorageFormats { Guid = format });
        using var space = Open(model);
        var refund = space.CreateObject<HqRefund>();
        (refund.Number, refund.Reason, refund.Bank) = ("D-1", "damaged", "North");
        var second = space.CreateObject<HqRefund>();
        (second.Number, second.Reason, second.Bank) = ("D-2", "wrong", "East");
        var partial = space.CreateObject<HqPartialCredit>();
        (partial.Number, partial.Reason, partial.Share) = ("C-1", "late", 40);
        var invoice = space.CreateObject<HqInvoice>();
        (invoice.Number, invoice.Total) = ("A-1", 120);
        space.CommitChanges();

        var refunds = Select<string>(space, "Bank", NameOf<VdRefundView>(model), "Bank");
        Assert.Equal(["East", "North"], refunds);
        // The credit notes are the refunds and the partial credit: the type literal names the class and every class below it.
        var notes = Select<string>(space, "Number", NameOf<VdNoteView>(model), "Number");
        Assert.Equal(["C-1", "D-1", "D-2"], notes);
    }

    [ConformanceFact]
    public void AViewReadsThroughTwoReferencesAndNamesItsColumnsAsItsPropertiesDo()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var customers = Select<string>(space, "Customer", NameOf<VdPathView>(model), "Id");
        var countries = Select<string>(space, "Country", NameOf<VdPathView>(model), "Id");
        Assert.Equal(space.Query<VdInvoice>().OrderBy(i => i.Id).Select(i => i.Customer!.Name).ToList().Select(n => (string?)n), customers.Select(n => (string?)n));
        Assert.Equal(space.Query<VdInvoice>().OrderBy(i => i.Id).Select(i => i.Customer!.Country!.Name).ToList().Select(n => (string?)n), countries.Select(n => (string?)n));
        Assert.Equal("fr", countries[0]);
        Assert.Null(countries[2]);

        var numbers = Select<string>(space, "InvoiceNumber", NameOf<VdAliasView>(model), "Id");
        Assert.Equal(space.Query<VdInvoice>().OrderBy(i => i.Id).Select(i => i.Number).ToList(), numbers);
    }

    [ConformanceFact]
    public void AGroupedViewSumsAndCountsPerGroupLikeTheSameQuery()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var name = NameOf<VdRegionTotals>(model);
        var expected = space.Query<VdInvoice>().GroupBy(i => i.Region).Select(g => new { g.Key, Qty = g.Sum(i => i.Qty), Count = g.Count() }).OrderBy(g => g.Key).ToList();
        var regions = Select<string>(space, "Id", name, "Id");
        var qty = Select<long>(space, "Qty", name, "Id");
        var count = Select<long>(space, "Invoices", name, "Id");
        Assert.Equal(expected.Select(g => g.Key).Order(StringComparer.Ordinal), regions.Order(StringComparer.Ordinal));
        for (var i = 0; i < regions.Count; i++)
        {
            var group = expected.Single(g => g.Key == regions[i]);
            Assert.Equal((long)group.Qty, qty[i]);
            Assert.Equal((long)group.Count, count[i]);
        }
    }

    [ConformanceFact]
    public void AGroupedViewIdParsesIntoTheOriginalColumnValues()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var row = space.GetObjectByKey<VdPairView>(SpoViewKey.Of("a|b", "c"))!;
        var parts = SpoViewKey.Parse(row.Id, [typeof(string), typeof(string)]);
        Assert.Equal(new object?[] { row.Region, row.Number }, parts);
        Assert.Equal(row.Id, SpoViewKey.Of((string)parts[0]!, (string)parts[1]!));
    }

    [ConformanceFact]
    public async Task ACombinedKeyGivesDistinctIdsForPartsThatContainTheSeparatorAndTheHelperFindsADuplicate()
    {
        Assert.NotEqual(SpoViewKey.Of("a|b", "c"), SpoViewKey.Of("a", "b|c"));
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var ids = Select<string>(space, "Id", NameOf<VdPairView>(model), null);
        Assert.Contains(SpoViewKey.Of("a|b", "c"), ids);
        Assert.Contains(SpoViewKey.Of("a", "b|c"), ids);
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        var combined = SpoViewKey.Of("a|b", "c");
        var pair = space.GetObjectByKey<VdPairView>(combined)!;
        var handle = space.GetObjectHandle(pair);
        Assert.Equal(combined, Assert.IsType<VdPairView>(await space.GetObjectByHandleAsync(handle)).Id);
        using (var read = Open(model))
        {
            var other = SpoViewKey.Of("a", "b|c");
            var missing = SpoViewKey.Of("missing", "key");
            var pairs = read.GetObjectsByKey<VdPairView>([other, missing, combined, other]);
            Assert.Equal([("a", "b|c"), ("a|b", "c"), ("a", "b|c")],
                pairs.Select(static p => (p.Region, p.Number)));
        }
        await space.AssertUniqueIdsAsync<VdPairView>();
        await space.AssertUniqueIdsAsync<VdOpenView>();

        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() => space.AssertUniqueIdsAsync<VdDuplicateIdView>());
        Assert.Contains(typeof(VdDuplicateIdView).FullName!, duplicate.Message, StringComparison.Ordinal);
    }

    [ConformanceTheory]
    [InlineData("OrderBy")]
    [InlineData("ThenBy")]
    [InlineData("Skip")]
    [InlineData("Take")]
    [InlineData("First")]
    [InlineData("Single")]
    [InlineData("Count")]
    [InlineData("Any")]
    [InlineData("Join")]
    [InlineData("Distinct")]
    [InlineData("Average")]
    public void AForbiddenOperatorIsAnActivationErrorThatNamesTheViewAndTheOperatorAndHasNoSql(string forbidden)
    {
        Func<ISpoViewSource, IQueryable> define = forbidden switch
        {
            "OrderBy" => s => s.Query<VdInvoice>().OrderBy(i => i.Number).Select(i => new VdRow { Id = i.Id, Number = i.Number }),
            "ThenBy" => s => s.Query<VdInvoice>().OrderBy(i => i.Id).ThenBy(i => i.Number).Select(i => new VdRow { Id = i.Id, Number = i.Number }),
            "Skip" => s => s.Query<VdInvoice>().Skip(1).Select(i => new VdRow { Id = i.Id, Number = i.Number }),
            "Take" => s => s.Query<VdInvoice>().Take(1).Select(i => new VdRow { Id = i.Id, Number = i.Number }),
            "First" => s => { _ = s.Query<VdInvoice>().First(); return null!; },
            "Single" => s => { _ = s.Query<VdInvoice>().Single(); return null!; },
            "Count" => s => { _ = s.Query<VdInvoice>().Count(); return null!; },
            "Any" => s => { _ = s.Query<VdInvoice>().Any(); return null!; },
            "Join" => s => s.Query<VdInvoice>().Join(s.Query<VdCustomer>(), i => i.Id, c => c.Id, (i, c) => new VdRow { Id = i.Id, Number = c.Name }),
            "Distinct" => s => s.Query<VdInvoice>().Select(i => new VdRow { Id = i.Id, Number = i.Number }).Distinct(),
            _ => s => s.Query<VdInvoice>().GroupBy(i => i.Region).Select(g => new VdMeanRow { Id = g.Key, Mean = g.Average(i => i.Total) }),
        };
        VdHandModule.Next = [new ViewMetadata(new EntityId(Guid.Parse("0199e3b0-19a2-7c00-8000-000000000040")), typeof(VdRow).FullName!,
            [("Id", typeof(int), false), ("Number", typeof(string), false)], define, _ => throw new NotSupportedException())];

        // Scaled decimals compare on every provider, so the mean of one is refused for what it is and not for its stored form.
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<VdHandModule>().UseStorageFormats(Scaled()).Build(NewProvider()));

        Assert.Equal(SpoModelException.ViewDefinitionNotSupported, error.Code);
        Assert.Contains(typeof(VdRow).FullName!, error.Message, StringComparison.Ordinal);
        Assert.True(error.Message.Contains(forbidden, StringComparison.OrdinalIgnoreCase), error.Message);
        Assert.DoesNotContain("SELECT", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("FROM", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    // A group condition over a computed key (here the lower-cased region) depends on the fields the key reads, as the key's column does.
    [ConformanceFact]
    public void AGroupConditionOverAComputedKeyActivates()
    {
        VdHandModule.Next = [new ViewMetadata(new EntityId(Guid.Parse("0199e3b0-19a2-7c00-8000-000000000049")), typeof(VdKeyRow).FullName!,
            [("Id", typeof(string), false), ("Invoices", typeof(int), false)],
            s => s.Query<VdInvoice>().GroupBy(i => i.Region.ToLower()).Where(g => g.Key == "north").Select(g => new VdKeyRow { Id = g.Key, Invoices = g.Count() }),
            _ => throw new NotSupportedException())];

        var error = Record.Exception(() => new SpoModelBuilder().AddModule<VdHandModule>().Build(NewProvider()));

        Assert.Null(error);
    }

    [ConformanceFact]
    public void ViewsThatReadEachOtherAreAnActivationError()
    {
        VdHandModule.Next =
        [
            new ViewMetadata(new EntityId(Guid.Parse("0199e3b0-19a2-7c00-8000-000000000041")), typeof(VdCycleA).FullName!,
                [("Id", typeof(int), false), ("Number", typeof(string), false)],
                s => s.Query<VdCycleB>().Select(b => new VdCycleA { Id = b.Id, Number = b.Number }), _ => throw new NotSupportedException()),
            new ViewMetadata(new EntityId(Guid.Parse("0199e3b0-19a2-7c00-8000-000000000042")), typeof(VdCycleB).FullName!,
                [("Id", typeof(int), false), ("Number", typeof(string), false)],
                s => s.Query<VdCycleA>().Select(a => new VdCycleB { Id = a.Id, Number = a.Number }), _ => throw new NotSupportedException()),
        ];

        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<VdHandModule>().Build(NewProvider()));

        Assert.Equal(SpoModelException.ViewCycle, error.Code);
        Assert.Contains(nameof(VdCycleA), error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AViewOfAClassThatIsNotInTheModelIsAnActivationError()
    {
        VdHandModule.Next = [Hand("43", "Unknown", s => s.Query<VdUnmapped>().Select(u => new VdRow { Id = u.Id, Number = "" }))];

        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<VdHandModule>().Build(NewProvider()));

        Assert.Equal(SpoModelException.ViewSourceUnknown, error.Code);
        Assert.Contains(nameof(VdUnmapped), error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AViewOfAClassWithAGlobalFilterIsRefusedUntilViewsHaveRules()
    {
        VdHandModule.Next = [Hand("44", "Restricted", s => s.Query<VdHidden>().Select(h => new VdRow { Id = h.Id, Number = h.Name }))];

        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<VdRestrictedModule>().Build(NewProvider()));

        Assert.Equal(SpoModelException.ViewSourceRestricted, error.Code);
        Assert.Contains(nameof(VdHidden), error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AViewKeyThatCanBeNullIsAnActivationError()
    {
        // The key of a customer through a reference is NULL for an invoice without one: a row without an Id would break paging.
        VdHandModule.Next = [Hand("45", "NullKey", s => s.Query<VdInvoice>().Select(i => new VdRow { Id = i.Customer!.Id, Number = i.Number }))];

        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<VdHandModule>().Build(NewProvider()));

        Assert.Equal(SpoModelException.ViewDefinitionNotSupported, error.Code);
        Assert.Contains("Id", error.Message, StringComparison.Ordinal);
    }

    public static ViewMetadata Hand(string number, string name, Func<ISpoViewSource, IQueryable<VdRow>> define) =>
        new(new EntityId(Guid.Parse("0199e3b0-19a2-7c00-8000-0000000000" + number)), typeof(VdRow).FullName + "." + name,
            [("Id", typeof(int), false), ("Number", typeof(string), false)], s => define(s), _ => throw new NotSupportedException());

    private static string ViewNamed(SpoModel model, string suffix) =>
        model.Schema.Views.Single(v => v.ClrName.EndsWith("." + suffix, StringComparison.Ordinal)).Name;
}
