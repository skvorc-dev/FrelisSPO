using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The root of a hierarchy whose classes all share its table.</summary>
[SpoEntity("019a2f10-7c25-7e00-8a10-5f1e00000001")]
public partial class SfDoc : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

/// <summary>A credit with a nullable reason; a credit of 1000 points or more is hidden from every read by its global filter.</summary>
[SpoEntity("019a2f10-7c25-7e00-8a10-5f1e00000002"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class SfCredit : SfDoc
{
    [SpoField(2), SpoMaxLength(40)] public string? Reason { get => field; set => SetPropertyValue(nameof(Reason), ref field, value); }

    [SpoField(3)] public int Points { get => GetPropertyValue(nameof(Points), ref field); set => SetPropertyValue(nameof(Points), ref field, value); }

    [SpoGlobalFilter("small")]
    public static SpoFilter Small { get; } = SpoFilter.FromLambda<SfCredit>(x => x.Points < 1000);
}

[SpoEntity("019a2f10-7c25-7e00-8a10-5f1e00000003"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class SfPartial : SfCredit
{
    [SpoField(4)] public int Share { get => field; set => SetPropertyValue(nameof(Share), ref field, value); }
}

[SpoEntity("019a2f10-7c25-7e00-8a10-5f1e00000004"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class SfInvoice : SfDoc
{
    [SpoField(5)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
}

/// <summary>A class of the hierarchy that no module registers: no class of the model.</summary>
[SpoEntity("019a2f10-7c25-7e00-8a10-5f1e00000005"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class SfStray : SfDoc
{
    [SpoField(6)] public int Weight { get => field; set => SetPropertyValue(nameof(Weight), ref field, value); }
}

public sealed class SubtypeFilterModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SfDoc.SpoMetadata, SfCredit.SpoMetadata, SfPartial.SpoMetadata, SfInvoice.SpoMetadata];
}

/// <summary>The root of a hierarchy whose classes each have a table of their own.</summary>
[SpoEntity("019a2f10-7c25-7e00-8a10-5f1e00000011")]
public partial class OfDoc : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
}

[SpoEntity("019a2f10-7c25-7e00-8a10-5f1e00000012"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class OfCredit : OfDoc
{
    [SpoField(2), SpoMaxLength(40)] public string? Reason { get => field; set => SetPropertyValue(nameof(Reason), ref field, value); }

    [SpoField(3)] public int Points { get => field; set => SetPropertyValue(nameof(Points), ref field, value); }
}

[SpoEntity("019a2f10-7c25-7e00-8a10-5f1e00000013"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class OfPartial : OfCredit
{
    [SpoField(4)] public int Share { get => field; set => SetPropertyValue(nameof(Share), ref field, value); }
}

/// <summary>A sibling with a field of the same name as the credit's, in its own table.</summary>
[SpoEntity("019a2f10-7c25-7e00-8a10-5f1e00000014"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class OfInvoice : OfDoc
{
    [SpoField(5), SpoMaxLength(40)] public string? Reason { get => field; set => SetPropertyValue(nameof(Reason), ref field, value); }
}

public sealed class SubtypeOwnTableModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [OfDoc.SpoMetadata, OfCredit.SpoMetadata, OfPartial.SpoMetadata, OfInvoice.SpoMetadata];
}

/// <summary>
/// Card P1.F18.25: a subtype condition in a saved filter, <c>is(T)</c> and <c>is(T, condition)</c>: the row is a <c>T</c> and, optionally,
/// <c>T</c>'s condition holds. Two-valued, so <c>not</c> keeps every row that is no <c>T</c>, a NULL in <c>T</c>'s field included. The probe reads
/// <c>T</c>'s rows with <c>T</c>'s tenant, query filters, global filters and field grants.
/// </summary>
public abstract class SubtypeFilterTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly SpoFilterOptions Options = new()
    {
        Subtypes = [typeof(SfCredit), typeof(SfPartial), typeof(SfInvoice), typeof(SfStray), typeof(OfCredit), typeof(OfPartial), typeof(OfInvoice)],
    };

    private SpoModel Model() => new SpoModelBuilder().AddModule<SubtypeFilterModule>().Build(NewProvider());

    private SpoModel OwnTables() => new SpoModelBuilder().AddModule<SubtypeOwnTableModule>().Build(NewProvider());

    // d1 a plain document; c1 (reason a), c2 (no reason), c3 (5000 points: hidden by the global filter); p1 a partial credit (reason a); i1 an invoice.
    private static void Seed(ISpoObjectSpace space)
    {
        space.CreateObject<SfDoc>().Title = "d1";
        foreach (var (title, reason, points) in new[] { ("c1", "a", 5), ("c2", null, 10), ("c3", "b", 5000) })
        {
            var credit = space.CreateObject<SfCredit>();
            (credit.Title, credit.Reason, credit.Points) = (title, reason, points);
        }
        var partial = space.CreateObject<SfPartial>();
        (partial.Title, partial.Reason, partial.Points, partial.Share) = ("p1", "a", 1, 50);
        var invoice = space.CreateObject<SfInvoice>();
        (invoice.Title, invoice.Total) = ("i1", 100);
        space.CommitChanges();
    }

    private static List<string> Titles<T>(IEnumerable<T> rows, Func<T, string> title) => [.. rows.Select(title).Order(StringComparer.Ordinal)];

    private static List<string> Titles(IQueryable<SfDoc> query) => Titles(query.ToList(), d => d.Title);

    private static SpoFilter Text(string text) => SpoFilter.Parse(typeof(SfDoc), text, Options, null);

    [ConformanceFact]
    public void AnIsConditionSelectsTheClassAndItsDescendantsAndTheirFieldsWithParentTables()
    {
        var model = Model();
        using var space = Open(model);
        Seed(space);
        var docs = space.Query<SfDoc>();

        Assert.Equal(["c1", "c2", "d1", "i1", "p1"], Titles(docs));
        Assert.Equal(["c1", "c2", "p1"], Titles(docs.Where(Text("is(SfCredit)"))));
        Assert.Equal(["c1", "p1"], Titles(docs.Where(Text("is(SfCredit, Reason eq 'a')"))));
        Assert.Equal(["p1"], Titles(docs.Where(Text("is(SfPartial)"))));
        Assert.Equal(["p1"], Titles(docs.Where(Text("is(SfPartial, Share gt 10 and Reason eq 'a')"))));
        Assert.Equal(["i1"], Titles(docs.Where(Text("is(SfInvoice, Total gt 50)"))));
        Assert.Empty(Titles(docs.Where(Text("is(SfInvoice, Total gt 500)"))));
        Assert.Equal(["c1", "p1"], Titles(docs.Where(Text("Title ne 'c2' and is(SfCredit)"))));
        Assert.Equal(["c1", "d1", "p1"], Titles(docs.Where(Text("Title eq 'd1' or is(SfCredit, Points lt 10)"))));
    }

    [ConformanceFact]
    public void NotIsKeepsEveryRowThatIsNoMatchingSubtypeANullFieldIncluded()
    {
        var model = Model();
        using var space = Open(model);
        Seed(space);
        var docs = space.Query<SfDoc>();

        // c2's reason is NULL: inside the probe the condition is unknown, so c2 is no credit with reason a, and "not" keeps it.
        Assert.Equal(["c2", "d1", "i1"], Titles(docs.Where(Text("not is(SfCredit, Reason eq 'a')"))));
        Assert.Equal(["d1", "i1"], Titles(docs.Where(Text("not is(SfCredit)"))));
        Assert.Equal(["c1", "c2", "d1", "p1"], Titles(docs.Where(Text("not is(SfInvoice)"))));
        Assert.Equal(["c2"], Titles(docs.Where(Text("is(SfCredit) and not is(SfCredit, Reason eq 'a')"))));
        Assert.Equal(["c2", "d1", "i1"], Titles(docs.Where(Text("not is(SfCredit, Reason ne null)"))));
        Assert.Equal(["c1", "c2", "d1", "i1", "p1"], Titles(docs.Where(Text("is(SfCredit, Reason eq 'a') or not is(SfCredit, Reason eq 'a')"))));
    }

    [ConformanceFact]
    public void AnIsConditionReadsTheOwnTableOfTheClassAndNeverTheSiblingsFieldOfTheSameName()
    {
        var model = OwnTables();
        using var space = Open(model);
        space.CreateObject<OfDoc>().Title = "d1";
        foreach (var (title, reason) in new[] { ("c1", "a"), ("c2", (string?)null) })
        {
            var credit = space.CreateObject<OfCredit>();
            (credit.Title, credit.Reason, credit.Points) = (title, reason, 5);
        }
        var partial = space.CreateObject<OfPartial>();
        (partial.Title, partial.Reason, partial.Share) = ("p1", "a", 50);
        var invoice = space.CreateObject<OfInvoice>();
        (invoice.Title, invoice.Reason) = ("i1", "a");
        space.CommitChanges();
        using var reader = Open(model);
        var docs = reader.Query<OfDoc>();
        List<string> Of(string text) => Titles(docs.Where(SpoFilter.Parse(typeof(OfDoc), text, Options, null)).ToList(), d => d.Title);

        Assert.Equal(["c1", "c2", "p1"], Of("is(OfCredit)"));
        Assert.Equal(["c1", "p1"], Of("is(OfCredit, Reason eq 'a')"));
        Assert.Equal(["i1"], Of("is(OfInvoice, Reason eq 'a')"));
        Assert.Equal(["p1"], Of("is(OfPartial, Share eq 50)"));
        Assert.Equal(["c2", "d1", "i1"], Of("not is(OfCredit, Reason eq 'a')"));
        Assert.Equal(["c1", "c2", "d1", "p1"], Of("not is(OfInvoice, Reason eq 'a')"));
        Assert.Equal(["c1", "p1"], Titles(reader.Query<OfCredit>().Where(SpoFilter.Parse(typeof(OfCredit), "is(OfCredit, Reason eq 'a')", Options, null)).ToList(), d => d.Title));
        Assert.Equal(["p1"], Titles(reader.Query<OfCredit>().Where(SpoFilter.Parse(typeof(OfCredit), "is(OfPartial)", Options, null)).ToList(), d => d.Title));
    }

    [ConformanceFact]
    public void LambdaJsonAndTextGiveTheSameTreeTheSameRowsAndJsonThatReadsBack()
    {
        var model = Model();
        using var space = Open(model);
        Seed(space);
        var cases = new (SpoFilter Lambda, string Json, string Text, string[] Expected)[]
        {
            (SpoFilter.FromLambda<SfDoc>(x => x is SfCredit), """{"is":"SfCredit"}""", "is(SfCredit)", ["c1", "c2", "p1"]),
            (SpoFilter.FromLambda<SfDoc>(x => x is SfCredit && ((SfCredit)x).Reason == "a"),
                """{"is":"SfCredit","filter":{"field":"Reason","op":"eq","value":"a"}}""", "is(SfCredit, Reason eq 'a')", ["c1", "p1"]),
            (SpoFilter.FromLambda<SfDoc>(x => !(x is SfCredit && ((SfCredit)x).Reason == "a")),
                """{"logic":"not","filters":[{"is":"SfCredit","filter":{"field":"Reason","op":"eq","value":"a"}}]}""", "not is(SfCredit, Reason eq 'a')",
                ["c2", "d1", "i1"]),
            (SpoFilter.FromLambda<SfDoc>(x => ((SfInvoice)x).Total > 50 && x is SfInvoice),
                """{"is":"Frelis.SPO.Tests.Conformance.SfInvoice","filter":{"field":"Total","op":"gt","value":50}}""", "is(SfInvoice, Total gt 50)", ["i1"]),
        };
        foreach (var (lambda, json, text, expected) in cases)
        {
            var fromJson = SpoFilter.FromJson<SfDoc>(json, Options);
            var fromText = Text(text);
            Assert.Equal(lambda, fromJson);
            Assert.Equal(lambda, fromText);
            Assert.Equal(expected, Titles(space.Query<SfDoc>().Where(lambda)));
            Assert.Equal(expected, Titles(space.Query<SfDoc>().Where(fromJson)));
            Assert.Equal(expected, Titles(space.Query<SfDoc>().Where(fromText)));
            Assert.Equal(lambda, SpoFilter.FromJson<SfDoc>(lambda.ToJson(), Options));
            Assert.Contains("Frelis.SPO.Tests.Conformance.Sf", lambda.ToJson(), StringComparison.Ordinal);
        }
        // The guard and the field read through the cast group, whatever else the conjunction holds.
        Assert.Equal(Text("Title ne 'x' and is(SfCredit, Points lt 10)"),
            SpoFilter.FromLambda<SfDoc>(x => x.Title != "x" && x is SfCredit && ((SfCredit)x).Points < 10));
    }

    [ConformanceFact]
    public void ToPredicateAnswersAsTheSqlOfTheSameFilter()
    {
        var model = Model();
        using (var writer = Open(model))
            Seed(writer);
        using var space = Open(model);
        var loaded = space.Query<SfDoc>().ToList();
        foreach (var text in new[]
        {
            "is(SfCredit)", "is(SfCredit, Reason eq 'a')", "not is(SfCredit, Reason eq 'a')", "is(SfCredit, Reason ne 'a')", "not is(SfCredit, Reason ne 'a')",
            "is(SfCredit, Reason eq null)", "is(SfPartial, Share gt 10)", "not is(SfInvoice)", "is(SfInvoice, Total ge 100) or is(SfPartial)",
            "is(SfCredit, Reason startswith 'a' or Points gt 9)",
        })
        {
            var filter = Text(text);
            var matches = filter.ToPredicate<SfDoc>(model, space.Context);
            Assert.Equal(Titles(space.Query<SfDoc>().Where(filter)), Titles(loaded.Where(matches), d => d.Title));
        }
        var credits = SpoFilter.Parse(typeof(SfCredit), "is(SfPartial, Share eq 50)", Options, null).ToPredicate<SfCredit>(model, space.Context);
        Assert.Equal(["p1"], Titles(space.Query<SfCredit>().ToList().Where(credits), d => d.Title));
    }

    [ConformanceFact]
    public void ToPredicateOfAClassOutsideTheModelOrOfANestedConditionIsTheTypedError()
    {
        var model = Model();
        var stray = Text("is(SfStray)");

        Assert.Equal(SpoObjectSpaceException.TypeNotInHierarchy,
            Assert.Throws<SpoObjectSpaceException>(() => stray.ToPredicate<SfDoc>(model, SpoExecutionContext.Empty)).Code);
    }

    // ---- Security: the probe reads T's rows as a query of T would ----

    private static readonly Guid TenantA = new("019a2f10-7c25-7e00-8a10-5f1e000000a1");
    private static readonly Guid TenantB = new("019a2f10-7c25-7e00-8a10-5f1e000000b2");
    private static readonly Guid Shared = new("019a2f10-7c25-7e00-8a10-5f1e000000c3");

    private ISpoObjectSpace OpenAs(SpoModel model, Guid? tenant = null, string user = "alice") =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => (b.UserId, b.TenantId) = (user, tenant)));

    [ConformanceFact]
    public void ARowOfAnotherTenantWithTheSameIdNeverMakesTheRowASubtype()
    {
        var model = new SpoModelBuilder().AddModule<SubtypeFilterModule>().UseTenantMode().Build(NewProvider());
        using (var a = OpenAs(model, TenantA))
        {
            var credit = a.CreateObject<SfCredit>(Shared);
            (credit.Title, credit.Reason) = ("credit-a", "a");
            a.CommitChanges();
        }
        using (var b = OpenAs(model, TenantB))
        {
            var invoice = b.CreateObject<SfInvoice>(Shared);
            (invoice.Title, invoice.Total) = ("invoice-b", 1);
            b.CommitChanges();
        }
        using var inA = OpenAs(model, TenantA);
        using var inB = OpenAs(model, TenantB);

        Assert.Empty(Titles(inB.Query<SfDoc>().Where(Text("is(SfCredit)"))));
        Assert.Equal(["invoice-b"], Titles(inB.Query<SfDoc>().Where(Text("not is(SfCredit, Reason eq 'a')"))));
        Assert.Equal(["credit-a"], Titles(inA.Query<SfDoc>().Where(Text("is(SfCredit, Reason eq 'a')"))));
        Assert.Empty(Titles(inA.Query<SfDoc>().Where(Text("is(SfInvoice)"))));
    }

    [ConformanceFact]
    public void ARowHiddenByTheGlobalFilterOfTheSubtypeIsNeverSeenThroughTheCondition()
    {
        var model = Model();
        using var space = Open(model);
        Seed(space);
        var docs = space.Query<SfDoc>();

        // c3 has 5000 points: SfCredit's global filter hides it from every read, and from the condition too.
        Assert.DoesNotContain("c3", Titles(docs.Where(Text("is(SfCredit, Points gt 100)"))));
        Assert.DoesNotContain("c3", Titles(docs.Where(Text("not is(SfCredit, Points gt 100)"))));
        Assert.Empty(Titles(docs.Where(Text("is(SfCredit, Reason eq 'b')"))));
    }

    private sealed class OwnCreditsOnly : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == SfCredit.SpoMetadata.ClrName && operation == SpoOperation.Read
                ? SpoFilter.FromLambda<SfCredit>(x => x.Reason == SpoFilterContext.UserId)
                : null;
    }

    [ConformanceFact]
    public void TheQueryFilterOfTheSubtypeRestrictsTheCondition()
    {
        using (var writer = Open(Model()))
            Seed(writer);
        var model = new SpoModelBuilder().AddModule<SubtypeFilterModule>().UseQueryFilter(new OwnCreditsOnly()).Build(NewProvider());
        using var a = OpenAs(model, user: "a");
        using var nobody = OpenAs(model, user: "z");

        // User "a" sees the credits with reason a only; for user "z" no credit exists at all.
        Assert.Equal(["c1", "p1"], Titles(a.Query<SfDoc>().Where(Text("is(SfCredit)"))));
        Assert.Equal(["c1", "p1"], Titles(a.Query<SfDoc>().Where(Text("is(SfCredit, Points lt 100)"))));
        Assert.Empty(Titles(nobody.Query<SfDoc>().Where(Text("is(SfCredit)"))));
        Assert.Equal(["d1", "i1"], Titles(nobody.Query<SfDoc>().Where(Text("not is(SfCredit)"))));
    }

    private sealed class NoPoints : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(SfCredit.Points) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public void ADeniedFieldOfTheSubtypeInTheConditionIsTheFieldAccessErrorAndOtherFieldsStillWork()
    {
        using (var writer = Open(Model()))
            Seed(writer);
        var model = new SpoModelBuilder().AddModule<SubtypeFilterModule>().UseFieldAccess(new NoPoints()).Build(NewProvider());
        using var space = OpenAs(model);

        var refused = Assert.Throws<SpoFieldNotGrantedException>(() => Titles(space.Query<SfDoc>().Where(Text("is(SfCredit, Points gt 1)"))));
        Assert.Equal(nameof(SfCredit.Points), refused.Property);
        Assert.Throws<SpoFieldNotGrantedException>(() => Titles(space.Query<SfDoc>().Where(Text("not is(SfPartial, Points eq 1)"))));
        Assert.Equal(["c1", "p1"], Titles(space.Query<SfDoc>().Where(Text("is(SfCredit, Reason eq 'a')"))));
    }

    private sealed class NoCreditRead : ISpoSpaceQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) => null;

        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context, ISpoObjectSpace space) => null;

        public bool GrantsRead(EntityMetadata type, ISpoExecutionContext context, ISpoObjectSpace space) => type.ClrName != SfCredit.SpoMetadata.ClrName;
    }

    [ConformanceFact]
    public void AConditionOnAClassTheContextMayNotReadIsAccessDenied()
    {
        using (var writer = Open(Model()))
            Seed(writer);
        var model = new SpoModelBuilder().AddModule<SubtypeFilterModule>().UseQueryFilter(new NoCreditRead()).Build(NewProvider());
        using var space = OpenAs(model);

        Assert.Throws<SpoAccessDeniedException>(() => Titles(space.Query<SfDoc>().Where(Text("is(SfCredit)"))));
        Assert.Throws<SpoAccessDeniedException>(() => Titles(space.Query<SfDoc>().Where(Text("not is(SfCredit, Reason eq 'a')"))));
        Assert.Equal(["i1"], Titles(space.Query<SfDoc>().Where(Text("is(SfInvoice)"))));
    }

    [ConformanceFact]
    public void ABulkStatementWithAnIsConditionIsRefusedAndNothingChanges()
    {
        var model = Model();
        using var space = Open(model);
        Seed(space);

        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<SfDoc>().Where(Text("is(SfCredit)")).ExecuteDelete()).Code);
        Assert.Equal(5, space.Query<SfDoc>().Count());
    }

    // ---- The parser stays strict: a class name is a name of the model, never SQL, never a type lookup ----

    [ConformanceFact]
    public void HostileValuesInTheConditionStayData()
    {
        var model = Model();
        using var space = Open(model);
        Seed(space);
        foreach (var value in new[] { "a' OR '1'='1", "a\"; DROP TABLE SfDoc; --", "%", "a/*", "a' --" })
        {
            var text = "is(SfCredit, Reason eq '" + value.Replace("'", "''", StringComparison.Ordinal) + "' or Reason startswith '" + value.Replace("'", "''", StringComparison.Ordinal) + "')";
            Assert.Empty(Titles(space.Query<SfDoc>().Where(Text(text))));
        }
        Assert.Equal(5, space.Query<SfDoc>().Count());
    }

    [ConformanceFact]
    public void AHostileOrUnknownClassNameIsTheSyntaxErrorBeforeAnySql()
    {
        var model = Model();
        using var space = Open(model);
        Seed(space);
        var refused = new (string Text, SpoFilterOptions? Options)[]
        {
            ("is(SfCredit; DROP TABLE SfDoc)", Options),
            ("is('SfCredit')", Options),
            ("is(SfCredit /* x */)", Options),
            ("is(SfCredit -- x\n)", Options),
            ("is(SfCredit, is(SfPartial))", Options),
            ("is(SfCredit, is(SfPartial, Share eq 1))", Options),
            ("is(" + new string('A', 5000) + ")", Options),
            ("is(" + new string('A', 3000) + ")", Options),
            ("is(Unknown)", Options),
            ("is(System.String)", Options),
            ("is(CqOrder)", new SpoFilterOptions { Subtypes = [typeof(CqOrder)] }),
            ("is(SfCredit)", null),
            ("is(SfCredit)", SpoFilterOptions.Default),
            ("is()", Options),
            ("is(SfCredit,)", Options),
            ("is(SfCredit, Reason eq 'a'", Options),
            ("is SfCredit", Options),
        };
        foreach (var (text, options) in refused)
            Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse(typeof(SfDoc), text, options, null));
        // An ancestor is no subtype of the filtered class.
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse(typeof(SfCredit), "is(SfDoc)", new SpoFilterOptions { Subtypes = [typeof(SfDoc)] }, null));
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse(typeof(SfPartial), "is(SfInvoice)", Options, null));
        // A field of the subtype is reachable only inside its scope.
        Assert.Throws<SpoFilterSyntaxException>(() => Text("Reason eq 'a'"));
        Assert.Throws<SpoFilterSyntaxException>(() => Text("is(SfCredit) and Reason eq 'a'"));
        Assert.Throws<SpoFilterSyntaxException>(() => Text("is(SfCredit, Lines.any())"));
        Assert.Equal(5, space.Query<SfDoc>().Count());
    }

    [ConformanceFact]
    public void AHostileOrUnknownClassNameInJsonIsTheSyntaxErrorAndAStoredOneTheStoredFilterError()
    {
        foreach (var json in new[]
        {
            """{"is":"SfCredit' OR 1=1 --"}""",
            """{"is":"SfCredit","field":"Title","op":"eq","value":"x"}""",
            """{"is":"SfCredit","logic":"and","filters":[{"constant":true}]}""",
            """{"is":1}""",
            """{"is":null}""",
            """{"is":"SfCredit","filter":{"is":"SfPartial"}}""",
            """{"is":"SfCredit","filter":{"field":"Nope","op":"eq","value":1}}""",
            """{"field":"Reason","op":"eq","value":"a"}""",
            """{"is":"System.String"}""",
            """{"is":"SfCredit","is":"SfPartial"}""",
            "{\"is\":\"" + new string('A', 3000) + "\"}",
        })
            Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.FromJson<SfDoc>(json, Options));
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.FromJson<SfDoc>("""{"is":"SfCredit"}"""));

        var stored = Assert.Throws<SpoStoredFilterException>(() => SpoFilter.FromJson<SfDoc>("""{"version":1,"filter":{"is":"Gone"}}""", Options));
        Assert.Equal("SPO1238", stored.Code);
    }

    [ConformanceFact]
    public void ALambdaReadsAFieldThroughACastOnlyBehindItsGuard()
    {
        foreach (var lambda in new System.Linq.Expressions.Expression<Func<SfDoc, bool>>[]
        {
            x => ((SfCredit)x).Reason == "a",
            x => x is SfCredit || ((SfCredit)x).Reason == "a",
            x => x is SfInvoice && ((SfCredit)x).Reason == "a",
            x => x is SfCredit && ((SfCredit)x).Points == ((SfInvoice)x).Total,
        })
        {
            var refused = Assert.Throws<SpoQueryNotSupportedException>(() => SpoFilter.FromLambda(lambda));
            Assert.Equal("SPO1013", refused.Code);
        }
        Assert.Equal(SpoObjectSpaceException.TypeNotInHierarchy,
            Assert.Throws<SpoObjectSpaceException>(() => SpoFilter.FromLambda<SfCredit>(x => (object)x is CqOrder)).Code);
    }

    [ConformanceFact]
    public void AClassOutsideTheModelIsTheTypeError()
    {
        var model = Model();
        using var space = Open(model);
        Seed(space);

        var refused = Assert.Throws<SpoObjectSpaceException>(() => Titles(space.Query<SfDoc>().Where(Text("is(SfStray, Weight gt 1)"))));
        Assert.Equal(SpoObjectSpaceException.TypeNotInHierarchy, refused.Code);
    }
}
