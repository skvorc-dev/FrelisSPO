using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

public enum RqState
{
    Open,
    Closed,
}

[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8d01")]
public partial class RqRegion : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8d02")]
public partial class RqCustomer : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => GetPropertyValue(nameof(Name), ref field); set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("RqCustomer-Region")] public partial RqRegion? Region { get; set; }
}

[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8d03")]
public partial class RqOrder : SPOBaseObject
{
    [SpoField(1)] public string Title { get => GetPropertyValue(nameof(Title), ref field); set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(3)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(4)] public RqState State { get => field; set => SetPropertyValue(nameof(State), ref field, value); }
    [SpoField(5), SpoAssociation("RqOrder-Customer")] public partial RqCustomer? Customer { get; set; }
    [SpoField(6)] public DateTime? Due { get => field; set => SetPropertyValue(nameof(Due), ref field, value); }

    [SpoAssociation("RqLine-Order")] public partial SpoCollection<RqLine> Lines { get; }

    public string Display => Title + "!";

    [SpoAlias] public bool IsOpenHigh => State == RqState.Open && Rank > 5;
    [SpoAlias] public decimal DoubleTotal => Total + Total;
}

[SpoEntity("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8d04")]
public partial class RqLine : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("RqLine-Order")] public partial RqOrder? Order { get; set; }
    [SpoField(2)] public int Quantity { get => field; set => SetPropertyValue(nameof(Quantity), ref field, value); }
}

public sealed class RqModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RqRegion.SpoMetadata, RqCustomer.SpoMetadata, RqOrder.SpoMetadata, RqLine.SpoMetadata];
}

public sealed record RqDto(string Title, int Rank);

internal sealed class Counter
{
    public int Reads { get; private set; }

    public int Next()
    {
        Reads++;
        return 7;
    }
}

/// <summary>The query encoder of a remote ObjectSpace (card P1.F26.3): what each LINQ shape becomes on the wire, and what is refused before a request.</summary>
public sealed class RemoteQueryEncoderTests
{
    private static readonly SpoModel Model = new SpoModelBuilder().AddModule<RqModule>().Define().BindRemote();

    private static SpoObjectSpace NewSpace() => RemoteTestKit.Open(Model).Space;

    private static IQueryable<RqOrder> Orders => NewSpace().Query<RqOrder>();

    private static RemoteQueryPlan Plan(IQueryable query) => RemoteQueryEncoder.Encode(query.Expression, Model.FindEntity);

    private static SpoRemoteQuery Encode(IQueryable query) => Plan(query).Query;

    private static int Number(EntityMetadata entity, string name) => entity.Properties.First(p => p.ClrName == name).Number;

    private static int OrderField(string name) => Number(RqOrder.SpoMetadata, name);

    private static string Json(SpoRemoteQuery query) => query.Filter!.Value.GetRawText();

    private static string Code(Action action)
    {
        try
        {
            action();
        }
        catch (SpoObjectSpaceException failure)
        {
            return failure.Code;
        }
        catch (SpoQueryNotSupportedException failure)
        {
            return failure.Code;
        }
        throw new Xunit.Sdk.XunitException("Nothing was thrown.");
    }

    // A Queryable call built by name, so each terminal and aggregate is written once.
    private static MethodCallExpression Q(string name, Type[] typeArguments, params Expression[] arguments) =>
        Expression.Call(typeof(Queryable), name, typeArguments, arguments);

    [Fact]
    public void AWhereBecomesTheSpoFilterOfTheSameLambda()
    {
        var query = Encode(Orders.Where(x => x.Rank > 3 && x.Title == "a"));
        Assert.Equal(RqOrder.SpoMetadata.Id.Value, query.Entity);
        Assert.Equal(SpoFilter.FromLambda<RqOrder>(x => x.Rank > 3 && x.Title == "a").ToJson(), Json(query));
        Assert.Equal(SpoRemoteTerminal.List, query.Terminal);
    }

    [Fact]
    public void SeveralWheresAndFiltersAreCombinedWithAnd()
    {
        var given = SpoFilter.FromLambda<RqOrder>(x => x.Rank < 9);
        var query = Encode(Orders.Where(x => x.Rank > 3).Where(given).Where(x => x.Total > 1m));
        var expected = SpoFilter.FromLambda<RqOrder>(x => x.Rank > 3).And(given).And(SpoFilter.FromLambda<RqOrder>(x => x.Total > 1m));
        Assert.Equal(expected.ToJson(), Json(query));
    }

    [Fact]
    public void ACapturedValueIsReadOnceAndNeverSentAsAnExpression()
    {
        var reads = new Counter();
        var query = Encode(Orders.Where(x => x.Rank == reads.Next()));
        Assert.Equal(1, reads.Reads);
        Assert.Contains("7", Json(query));
        Assert.DoesNotContain("Next", Json(query));
    }

    [Fact]
    public void AReferencePathAndACollectionConditionEncodeThroughTheFilter()
    {
        var query = Encode(Orders.Where(x => x.Customer!.Region!.Name == "n" && x.Lines.Any(l => l.Quantity > 1)));
        Assert.Equal(SpoFilter.FromLambda<RqOrder>(x => x.Customer!.Region!.Name == "n" && x.Lines.Any(l => l.Quantity > 1)).ToJson(), Json(query));
    }

    [Fact]
    public void AFilterThatReadsAContextValueIsRefusedBeforeARequest()
    {
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.Where(x => x.Title == SpoFilterContext.UserId))));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.Where(x => SpoFilterContext.Roles.Contains("a")))));
        var viaFilter = SpoFilter.FromLambda<RqOrder>(x => x.Title == SpoFilterContext.UserId);
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.Where(viaFilter))));
        var nested = SpoFilter.FromLambda<RqOrder>(x => x.Lines.Any(l => l.Quantity == 1) && !(x.Title == SpoFilterContext.UserId));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.Where(nested))));
        var inside = SpoFilter.FromLambda<RqOrder>(x => x.Lines.Any(l => l.Quantity > 1) || x.Title == SpoFilterContext.UserId);
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.Where(inside))));
    }

    [Fact]
    public void SortKeysAreFieldNumberPathsAndOrderByStartsOver()
    {
        var query = Encode(Orders.OrderBy(x => x.Title).ThenByDescending(x => x.Customer!.Name).ThenBy(x => x.Customer!.Id).ThenBy(x => x.Title));
        Assert.Equal(3, query.Sort!.Count);
        Assert.Equal([OrderField("Title")], query.Sort[0].Path);
        Assert.False(query.Sort[0].Descending);
        Assert.Equal([OrderField("Customer"), Number(RqCustomer.SpoMetadata, "Name")], query.Sort[1].Path);
        Assert.True(query.Sort[1].Descending);
        Assert.Equal([OrderField("Customer")], query.Sort[2].Path);
        var restarted = Encode(Orders.OrderBy(x => x.Title).OrderByDescending(x => x.Rank));
        Assert.Equal([OrderField("Rank")], Assert.Single(restarted.Sort!).Path);
    }

    [Fact]
    public void ATextSortEncodesLikeTheLambdaForm()
    {
        var text = Encode(Orders.OrderBy("Rank desc, Customer.Name"));
        var lambda = Encode(Orders.OrderByDescending(x => x.Rank).ThenBy(x => x.Customer!.Name));
        Assert.Equal(lambda.Sort!.Select(s => (string.Join(',', s.Path), s.Descending)), text.Sort!.Select(s => (string.Join(',', s.Path), s.Descending)));
    }

    [Fact]
    public void ASortByAComputedMemberOrAComparerIsRefused()
    {
        Assert.Equal("SPO1013", Code(() => Encode(Orders.OrderBy(x => x.Display))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.OrderBy(x => x.Title.Substring(1)))));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.OrderBy(x => x.Title, StringComparer.Ordinal))));
    }

    [Fact]
    public void SkipAndTakeAccumulateAsLinqDoes()
    {
        var query = Encode(Orders.Skip(2).Skip(3).Take(10).Take(4));
        Assert.Equal(5, query.Skip);
        Assert.Equal(4, query.Take);
        Assert.Null(Encode(Orders.Skip(0).Take(1)).Skip);
        Assert.Equal(int.MaxValue, Encode(Orders.Skip(int.MaxValue).Skip(5)).Skip);
        Assert.Equal(0, Encode(Orders.Take(-3)).Take);
    }

    [Fact]
    public void ShapeRulesOfTheLocalTranslatorHoldBeforeARequest()
    {
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Take(5).Where(x => x.Rank > 1))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Skip(5).OrderBy(x => x.Rank))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Take(5).Skip(1))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Select(x => x.Rank).Skip(1))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Select(x => x.Title).Where(t => t != ""))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Select(x => x.Title).OrderBy(t => t))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Take(5).Where(SpoFilter.FromLambda<RqOrder>(x => x.Rank > 1)))));
    }

    [Fact]
    public void IncludesBecomeAssociationPathsWithoutTheirPrefixes()
    {
        var query = Encode(Orders.Include(x => x.Customer).ThenInclude(c => c!.Region).Include(x => x.Lines).Include(x => x.Customer));
        Assert.Equal(2, query.Include!.Count);
        Assert.Contains(query.Include, p => p.SequenceEqual(["Customer", "Region"]));
        Assert.Contains(query.Include, p => p.SequenceEqual(["Lines"]));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Include(x => x.Title))));
    }

    [Fact]
    public void DeletedRowsAndReadOnlyAreFlags()
    {
        Assert.True(Encode(Orders.IncludeDeleted()).IncludeDeleted);
        var only = Encode(Orders.IncludeDeleted().OnlyDeleted());
        Assert.True(only.OnlyDeleted);
        Assert.False(only.IncludeDeleted);
        Assert.True(Encode(Orders.ReadOnly()).ReadOnly);
        Assert.False(Encode(Orders).ReadOnly);
        // A class without soft delete has nothing hidden to include.
        var customers = NewSpace().Query<RqCustomer>();
        Assert.Equal("SPO1013", Code(() => Encode(customers.IncludeDeleted())));
        Assert.Equal("SPO1013", Code(() => Encode(customers.OnlyDeleted())));
    }

    [Fact]
    public void AProjectionSendsMemberPathsAndBuildsTheResultFromTheValues()
    {
        var plan = Plan(Orders.Select(x => new RqDto(x.Title, x.Rank)));
        Assert.Equal([[OrderField("Title")], [OrderField("Rank")]], plan.Query.Select!);
        Assert.Equal(new RqDto("t", 5), plan.Projection!.Build(["t", 5]));

        var anonymous = Plan(Orders.Select(x => new { x.Rank, Name = x.Customer!.Name, x.Due, Again = x.Rank }));
        Assert.Equal(3, anonymous.Query.Select!.Count);
        Assert.Equal([OrderField("Customer"), Number(RqCustomer.SpoMetadata, "Name")], anonymous.Query.Select[1]);
        var property = anonymous.Projection!.Columns[1].Property;
        Assert.NotNull(property);
        Assert.Equal(typeof(string), property.ClrType);
        var row = anonymous.Projection.Build([3, null, null]);
        Assert.Equal(3, row!.GetType().GetProperty("Rank")!.GetValue(row));
        Assert.Equal(3, row.GetType().GetProperty("Again")!.GetValue(row));

        var single = Plan(Orders.Select(x => x.State));
        Assert.Equal(RqState.Closed, single.Projection!.Build([RqState.Closed]));
        // The key of a reference reads from the reference's own field, with nothing joined.
        Assert.Equal([[OrderField("Customer")]], Plan(Orders.Select(x => x.Customer!.Id)).Query.Select!);
    }

    [Fact]
    public void UnsupportedProjectionExpressionsAreRefused()
    {
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Select(x => checked(x.Rank + 1)))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Select(x => x.Display))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Select(x => x.Customer))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Select(x => new { x.Lines }))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Select(x => string.Concat(x.Title, "a")))));
        // A field behind a reference reads as null when the reference is missing, so it must be read as a type that takes null.
        var lines = NewSpace().Query<RqLine>();
        Assert.Equal("SPO1013", Code(() => Encode(lines.Select(l => l.Order!.Rank))));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.Select(x => SpoFilterContext.RowTenant))));
    }

    [Fact]
    public void TerminalsAreEncodedWithTheirPredicates()
    {
        Expression<Func<RqOrder, bool>> predicate = x => x.Rank == 2;
        foreach (var name in new[] { "First", "FirstOrDefault", "Single", "SingleOrDefault", "Count", "LongCount", "Any" })
        {
            var terminal = Enum.Parse<SpoRemoteTerminal>(name);
            var plain = RemoteQueryEncoder.Encode(Q(name, [typeof(RqOrder)], Orders.Expression), Model.FindEntity).Query;
            Assert.Equal(terminal, plain.Terminal);
            Assert.Null(plain.Filter);
            var with = RemoteQueryEncoder.Encode(Q(name, [typeof(RqOrder)], Orders.Expression, Expression.Quote(predicate)), Model.FindEntity).Query;
            Assert.Equal(terminal, with.Terminal);
            Assert.Equal(SpoFilter.FromLambda(predicate).ToJson(), Json(with));
        }
        // A terminal after Take keeps the page; a predicate after it would filter after the cut.
        var paged = RemoteQueryEncoder.Encode(Q("First", [typeof(RqOrder)], Orders.OrderBy(x => x.Rank).Take(3).Expression), Model.FindEntity).Query;
        Assert.Equal(3, paged.Take);
        Assert.Equal("SPO1013", Code(() => RemoteQueryEncoder.Encode(Q("Count", [typeof(RqOrder)], Orders.Take(3).Expression, Expression.Quote(predicate)), Model.FindEntity)));
    }

    [Fact]
    public void AggregatesNameOneFieldPath()
    {
        var source = Orders.Expression;
        var sum = RemoteQueryEncoder.Encode(Q("Sum", [typeof(RqOrder)], source, Expression.Quote((Expression<Func<RqOrder, decimal>>)(x => x.Total))), Model.FindEntity).Query;
        Assert.Equal(SpoRemoteTerminal.Sum, sum.Terminal);
        Assert.Equal([OrderField("Total")], sum.TerminalPath!);
        var average = RemoteQueryEncoder.Encode(Q("Average", [typeof(RqOrder)], source, Expression.Quote((Expression<Func<RqOrder, int>>)(x => x.Rank))), Model.FindEntity).Query;
        Assert.Equal(SpoRemoteTerminal.Average, average.Terminal);
        var min = RemoteQueryEncoder.Encode(Q("Min", [typeof(RqOrder), typeof(DateTime?)], source, Expression.Quote((Expression<Func<RqOrder, DateTime?>>)(x => x.Due))), Model.FindEntity).Query;
        Assert.Equal([OrderField("Due")], min.TerminalPath!);
        var max = RemoteQueryEncoder.Encode(Q("Max", [typeof(RqOrder), typeof(int)], source, Expression.Quote((Expression<Func<RqOrder, int>>)(x => x.Rank))), Model.FindEntity).Query;
        Assert.Equal(SpoRemoteTerminal.Max, max.Terminal);

        // Text, enum and reference paths do not aggregate; Sum of a date is not a number.
        Assert.Equal("SPO1013", Code(() => RemoteQueryEncoder.Encode(Q("Max", [typeof(RqOrder), typeof(string)], source, Expression.Quote((Expression<Func<RqOrder, string>>)(x => x.Title))), Model.FindEntity)));
        Assert.Equal("SPO1013", Code(() => RemoteQueryEncoder.Encode(Q("Max", [typeof(RqOrder), typeof(RqState)], source, Expression.Quote((Expression<Func<RqOrder, RqState>>)(x => x.State))), Model.FindEntity)));
        Assert.Equal("SPO1013", Code(() => RemoteQueryEncoder.Encode(Q("Max", [typeof(RqOrder), typeof(int)], source, Expression.Quote((Expression<Func<RqOrder, int>>)(x => x.Rank + 1))), Model.FindEntity)));
        Assert.Equal("SPO1013", Code(() => RemoteQueryEncoder.Encode(Q("Min", [typeof(RqOrder), typeof(string)], source, Expression.Quote((Expression<Func<RqOrder, string?>>)(x => x.Customer!.Name))), Model.FindEntity)));
    }

    [Fact]
    public void ToPageAfterSetsTheCursorAndTheSize()
    {
        var plan = RemoteQueryEncoder.EncodePageAfter(Orders.OrderBy(x => x.Rank).Expression, "cursor", 20, Model.FindEntity);
        Assert.True(plan.Keyset);
        Assert.Equal("cursor", plan.Query.After);
        Assert.Equal(20, plan.Query.Take);
        Assert.True(plan.Query.Keyset);
        // The first page has no cursor and is still a keyset page; Take(n) is not.
        var first = RemoteQueryEncoder.EncodePageAfter(Orders.OrderBy(x => x.Rank).Expression, null, 5, Model.FindEntity).Query;
        Assert.Null(first.After);
        Assert.True(first.Keyset);
        Assert.False(Encode(Orders.OrderBy(x => x.Rank).Take(5)).Keyset);
        Assert.Equal("SPO1013", Code(() => RemoteQueryEncoder.EncodePageAfter(Orders.Take(3).Expression, null, 5, Model.FindEntity)));
        Assert.Equal("SPO1013", Code(() => RemoteQueryEncoder.EncodePageAfter(Orders.Select(x => x.Rank).Expression, null, 5, Model.FindEntity)));
    }

    [Fact]
    public void ACursorThatIsNoCursorTextIsRefusedOnTheClientAsLocally()
    {
        // Card P1.F26.24: as a local ObjectSpace, SPO1282 before any request; the server keeps its own check for a raw request.
        foreach (var bad in new[] { "", " ", "ab+/=", new string('a', SpoWireProtocol.MaxCursorChars + 1) })
        {
            var failure = Assert.Throws<SpoCursorException>(() => RemoteQueryEncoder.EncodePageAfter(Orders.OrderBy(x => x.Rank).Expression, bad, 5, Model.FindEntity));
            Assert.Equal("SPO1282", failure.Code);
        }
        Assert.Equal("AbC-_09", RemoteQueryEncoder.EncodePageAfter(Orders.OrderBy(x => x.Rank).Expression, "AbC-_09", 5, Model.FindEntity).Query.After);
    }

    [Fact]
    public void AProjectionBeforeACountIsNotSent()
    {
        // Card P1.F26.24: a count of projected rows counts the rows; the projection would only make the server refuse a legal request.
        var titles = Orders.Select(x => x.Title).Expression;
        foreach (var name in new[] { "Count", "LongCount", "Any" })
            Assert.Null(RemoteQueryEncoder.Encode(Q(name, [typeof(string)], titles), Model.FindEntity).Query.Select);
        Assert.NotNull(RemoteQueryEncoder.Encode(Q("First", [typeof(string)], titles), Model.FindEntity).Query.Select);
    }

    [Fact]
    public void AToPageQueryIsSkipAndTake()
    {
        // ToPage runs Skip and Take over the query and asks the count as a second query.
        var page = Encode(Orders.OrderBy(x => x.Rank).Skip(40).Take(21));
        Assert.Equal(40, page.Skip);
        Assert.Equal(21, page.Take);
    }

    [Fact]
    public void WhatARemoteClientNeverRunsIsRefusedWithTheRefusalCode()
    {
        var customers = NewSpace().Query<RqCustomer>();
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.Join(customers, o => o.Title, c => c.Name, (o, c) => o.Rank))));
        // Card P1.F18.29: a left join, the query syntax's GroupJoin + SelectMany and a second join are refused as typed errors, never dropped.
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.LeftJoin(customers, o => o.Title, c => c.Name, (o, c) => o.Rank))));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.RightJoin(customers, o => o.Title, c => c.Name, (o, c) => o!.Rank))));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.GroupJoin(customers, o => o.Title, c => c.Name, (o, g) => new { o, g })
            .SelectMany(x => x.g.DefaultIfEmpty(), (x, c) => x.o.Rank))));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.Join(customers, o => o.Title, c => c.Name, (o, c) => new { o, c })
            .Join(customers, x => x.c.Name, c => c.Name, (x, c) => x.o.Rank))));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.GroupBy(x => x.Rank))));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.SelectMany(x => x.Lines))));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.Distinct())));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.Select(x => x.Rank).Distinct())));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.WithoutHooks())));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.IgnoreFilter("a"))));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, Code(() => Encode(Orders.Select(x => x.Rank).ToPageTotals())));
    }

    [Fact]
    public void AnOperatorWithoutAnArmFailsInsteadOfBeingDropped()
    {
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Reverse())));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.OfType<RqOrder>().Concat(Orders))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.DefaultIfEmpty())));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.TakeWhile(x => x.Rank > 1))));
        Assert.Equal("SPO1013", Code(() => Plan(Orders.Where((x, i) => i > 1))));
    }

    [Fact]
    public void BooleanAliasEncodesInRemoteWhereAndValueAliasOrderingFailsClosed()
    {
        var query = Encode(Orders.Where(x => x.IsOpenHigh));
        Assert.NotNull(query.Filter);
        Assert.Contains("IsOpenHigh", Json(query));
        Assert.Equal(SpoFilter.FromLambda<RqOrder>(x => x.IsOpenHigh).ToJson(), Json(query));

        // Value alias in OrderBy / Select / Sum has no wire column number and fails closed before a request.
        Assert.Equal("SPO1013", Code(() => Encode(Orders.OrderBy(x => x.DoubleTotal))));
        Assert.Equal("SPO1013", Code(() => Encode(Orders.Select(x => x.DoubleTotal))));
        Assert.Equal("SPO1013", Code(() => Plan(Orders.Where(x => x.DoubleTotal > 10m))));
    }
}

internal static class RemoteQueryEncoderTestExtensions
{
    // The totals form of ToPage, which asks a second query over the whole filtered set: an expression the translator reads, never run.
    public static IQueryable<TotalsResult> ToPageTotals<T>(this IQueryable<T> source) =>
        source.Provider.CreateQuery<TotalsResult>(Expression.Call(null,
            ((Func<IQueryable<T>, Expression<Func<IQueryable<T>, int>>, IQueryable<TotalsResult>>)Paging.TotalsOf).Method,
            source.Expression, Expression.Quote((Expression<Func<IQueryable<T>, int>>)(q => 0))));
}
