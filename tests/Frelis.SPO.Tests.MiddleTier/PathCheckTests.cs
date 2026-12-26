using System.Text.Json;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Operations;
using Frelis.SPO.MiddleTier.Pipeline;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

[SpoEntity("5c3e9a10-7b21-4d6f-9e01-0a1b2c3d4e01")]
public partial class PcCountry : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("5c3e9a10-7b21-4d6f-9e01-0a1b2c3d4e02")]
public partial class PcCustomer : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("PcCustomer-Country")] public partial PcCountry? Country { get; set; }
    [SpoField(3), SpoAssociation("PcCustomer-Secret")] public partial PcSecret? Secret { get; set; }

    [SpoAssociation("PcOrder-Customer")] public partial SpoCollection<PcOrder> Orders { get; }
    [SpoAssociation("PcSecret-Customer")] public partial SpoCollection<PcSecret> Secrets { get; }
}

[SpoEntity("5c3e9a10-7b21-4d6f-9e01-0a1b2c3d4e03")]
public partial class PcOrder : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(3), SpoAssociation("PcOrder-Customer")] public partial PcCustomer? Customer { get; set; }
    [SpoField(4), SpoAssociation("PcOrder-Party")] public partial PcParty? Party { get; set; }
    [SpoField(5)] public DateTime Created { get => field; set => SetPropertyValue(nameof(Created), ref field, value); }
    [SpoField(6)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";

    [SpoAssociation("PcLine-Order")] public partial SpoCollection<PcLine> Lines { get; }
    [SpoAssociation("PcOrder-Tags")] public partial SpoCollection<PcTag> Tags { get; }
    [SpoAssociation("PcOrder-Secrets")] public partial SpoCollection<PcSecret> Secrets { get; }
}

[SpoEntity("5c3e9a10-7b21-4d6f-9e01-0a1b2c3d4e04")]
public partial class PcLine : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Product { get => field; set => SetPropertyValue(nameof(Product), ref field, value); } = "";
    [SpoField(2), SpoAssociation("PcLine-Order")] public partial PcOrder? Order { get; set; }
}

[SpoEntity("5c3e9a10-7b21-4d6f-9e01-0a1b2c3d4e05")]
public partial class PcTag : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("PcOrder-Tags")] public partial SpoCollection<PcOrder> Orders { get; }
}

/// <summary>In the model, never exposed.</summary>
[SpoEntity("5c3e9a10-7b21-4d6f-9e01-0a1b2c3d4e06")]
public partial class PcSecret : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2), SpoAssociation("PcSecret-Customer")] public partial PcCustomer? Customer { get; set; }

    [SpoAssociation("PcOrder-Secrets")] public partial SpoCollection<PcOrder> Orders { get; }
}

/// <summary>The root of a hierarchy: a query of it can return persons and firms.</summary>
[SpoEntity("5c3e9a10-7b21-4d6f-9e01-0a1b2c3d4e07")]
public abstract partial class PcParty : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("5c3e9a10-7b21-4d6f-9e01-0a1b2c3d4e08"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class PcPerson : PcParty
{
    [SpoField(2)] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
}

[SpoEntity("5c3e9a10-7b21-4d6f-9e01-0a1b2c3d4e09"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class PcFirm : PcParty
{
    [SpoField(3)] public string Vat { get => field; set => SetPropertyValue(nameof(Vat), ref field, value); } = "";
}

/// <summary>A complex value type (card P1.F26.21): its members travel as fields of their own, by packed number.</summary>
[SpoValueType]
public readonly record struct PcAddress([property: SpoField(1)] string Street, [property: SpoField(2)] string City);

[SpoEntity("5c3e9a10-7b21-4d6f-9e01-0a1b2c3d4e0a")]
public partial class PcShipment : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public PcAddress ShipTo { get => field; set => SetPropertyValue(nameof(ShipTo), ref field, value); }
}

public sealed class PathCheckModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        PcCountry.SpoMetadata, PcCustomer.SpoMetadata, PcOrder.SpoMetadata, PcLine.SpoMetadata, PcTag.SpoMetadata, PcSecret.SpoMetadata,
        PcParty.SpoMetadata, PcPerson.SpoMetadata, PcFirm.SpoMetadata, PcShipment.SpoMetadata,
    ];
}

/// <summary>
/// Card P1.F26.8: the model check of a read or change set before any ObjectSpace. The check takes a model definition that is never bound to a
/// provider, so every refusal here happens with no database at all.
/// </summary>
public sealed class PathCheckTests
{
    private const string Ok = "ok";
    private const string Malformed = "SPO1200";
    private const string Limit = "SPO1210";
    private const string NotExposed = "SPO1215";
    private const string Context = "SPO1219";
    private const string Wildcard = "SPO1220";
    private const string Path = "SPO1221";

    private static readonly SpoModelDefinition Definition = new SpoModelBuilder().AddModule<PathCheckModule>().Define();

    private static readonly Guid Country = PcCountry.SpoMetadata.Id.Value;
    private static readonly Guid Customer = PcCustomer.SpoMetadata.Id.Value;
    private static readonly Guid Order = PcOrder.SpoMetadata.Id.Value;
    private static readonly Guid Tag = PcTag.SpoMetadata.Id.Value;
    private static readonly Guid Secret = PcSecret.SpoMetadata.Id.Value;
    private static readonly Guid Party = PcParty.SpoMetadata.Id.Value;
    private static readonly Guid Person = PcPerson.SpoMetadata.Id.Value;

    // The exposed set: the firm, a class below the party, is left out unless a test exposes the whole hierarchy.
    private static PathCheck Check(bool wholeHierarchy = false, SpoRemoteAccess tagAccess = SpoRemoteAccess.Read)
    {
        var options = new SpoMiddleTierOptions()
            .Expose<PcOrder>().Expose<PcCustomer>().Expose<PcLine>()
            .Expose<PcCountry>(SpoRemoteAccess.Read).Expose<PcTag>(tagAccess)
            .Expose<PcParty>(SpoRemoteAccess.Read).Expose<PcPerson>(SpoRemoteAccess.Read).Expose<PcShipment>();
        if (wholeHierarchy)
            options.Expose<PcFirm>(SpoRemoteAccess.Read);
        var byName = Definition.Entities.ToDictionary(static e => e.ClrName, static e => e.Id.Value, StringComparer.Ordinal);
        var allowlist = new RemoteAllowlist(options.Exposed.ToDictionary(p => byName[p.Key.FullName!.Replace('+', '.')], p => p.Value));
        return new PathCheck(Definition, allowlist, options);
    }

    private static int N(EntityMetadata metadata, string name) => metadata.Properties.First(p => p.ClrName == name).Number;

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static JsonElement F(string tree) => Json("{\"version\":1,\"filter\":" + tree + "}");

    private static SpoRemoteQueryRead Read(Guid entity, JsonElement? filter = null) => new() { Query = new SpoRemoteQuery { Entity = entity, Filter = filter } };

    private static SpoRemoteQueryRead Read(SpoRemoteQuery query) => new() { Query = query };

    private static string Outcome(Action action)
    {
        try
        {
            action();
            return Ok;
        }
        catch (RemoteError error)
        {
            return error.Envelope.Code;
        }
        catch (SpoWireException error)
        {
            return error.Code;
        }
    }

    private static string Run(object body, bool wholeHierarchy = false, SpoRemoteAccess tagAccess = SpoRemoteAccess.Read) =>
        Outcome(() => Check(wholeHierarchy, tagAccess).Check(body));

    // ---- Hostile filter table ----

    public static TheoryData<string, string, string> Filters()
    {
        var data = new TheoryData<string, string, string>
        {
            // accepted
            { "field", """{"field":"Title","op":"eq","value":"a"}""", Ok },
            { "reference path", """{"field":"Customer.Name","op":"eq","value":"a"}""", Ok },
            { "two references", """{"field":"Customer.Country.Name","op":"eq","value":"a"}""", Ok },
            { "reference key", """{"field":"Customer.Id","op":"eq","value":"0198c1d2-0000-7000-8000-000000000001"}""", Ok },
            { "key of an unexposed reference: a column of the exposed class", """{"field":"Customer.Secret.Id","op":"eq","value":null}""", Ok },
            { "prefix match", """{"field":"Title","op":"startswith","value":"a"}""", Ok },
            { "in", """{"field":"Title","op":"in","value":["a","b"]}""", Ok },
            { "empty in", """{"field":"Title","op":"in","value":[]}""", Ok },
            { "empty in inside children", """{"collection":"Lines","quantifier":"all","filter":{"field":"Product","op":"in","value":[]}}""", Ok },
            { "groups", """{"logic":"and","filters":[{"field":"Title","op":"eq","value":"a"},{"logic":"not","filters":[{"field":"Total","op":"gt","value":1}]}]}""", Ok },
            { "columns", """{"field":"Title","op":"eq","column":"Note"}""", Ok },
            { "constant", """{"constant":true}""", Ok },
            { "any over children", """{"collection":"Lines","quantifier":"any","filter":{"field":"Product","op":"eq","value":"p"}}""", Ok },
            { "count of children", """{"collection":"Lines","quantifier":"count","op":"ge","value":2}""", Ok },
            { "any over many-to-many", """{"collection":"Tags","quantifier":"any"}""", Ok },
            // context values
            { "context value", """{"field":"Title","op":"eq","context":"UserId"}""", Context },
            { "context only", """{"context":"Roles","op":"contains","value":"Admin"}""", Context },
            { "context key", """{"field":"Title","op":"eq","key":"k","value":"a"}""", Context },
            { "context inside children", """{"collection":"Lines","quantifier":"any","filter":{"field":"Product","op":"eq","context":"UserId"}}""", Context },
            // leading wildcards
            { "contains", """{"field":"Title","op":"contains","value":"a"}""", Wildcard },
            { "endswith", """{"field":"Title","op":"endswith","value":"a"}""", Wildcard },
            // unknown nodes, members and shapes
            { "unknown member", """{"field":"Title","op":"eq","value":"a","sql":"1=1"}""", Malformed },
            { "unknown operator", """{"field":"Title","op":"like","value":"%a"}""", Malformed },
            { "unknown logic", """{"logic":"xor","filters":[{"constant":true}]}""", Malformed },
            { "duplicate member", """{"field":"Title","field":"Total","op":"eq","value":"a"}""", Malformed },
            { "escaped duplicate member", """{"field":"Title","field":"Total","op":"eq","value":"a"}""", Malformed },
            { "not with two", """{"logic":"not","filters":[{"constant":true},{"constant":false}]}""", Malformed },
            { "empty group", """{"logic":"and","filters":[]}""", Malformed },
            { "null ordered", """{"field":"Total","op":"gt","value":null}""", Malformed },
            { "nested array value", """{"field":"Title","op":"in","value":[["a"]]}""", Malformed },
            { "object value", """{"field":"Title","op":"eq","value":{"a":1}}""", Malformed },
            { "null in place of a list", """{"field":"Title","op":"in","value":null}""", Malformed },
            { "object in place of a list", """{"field":"Title","op":"in","value":{}}""", Malformed },
            // #557: lists of the other types, with the same limits
            { "decimal in", """{"field":"Total","op":"in","value":["1.5","2",null]}""", Ok },
            { "time in", """{"field":"Created","op":"in","value":["2026-01-01T00:00:00Z"]}""", Ok },
            { "hostile decimal in a list", """{"field":"Total","op":"in","value":["1; DROP TABLE x; --"]}""", Malformed },
            { "hostile time in a list", """{"field":"Created","op":"in","value":["2026-01-01' OR '1'='1"]}""", Malformed },
            // card P1.F26.19: a literal past MaxFilterLiteralLength (1024 by default) is the limit error
            { "absurd literal", "{\"field\":\"Title\",\"op\":\"eq\",\"value\":\"" + new string('x', 2000) + "\"}", Limit },
            { "absurd number", "{\"field\":\"Total\",\"op\":\"eq\",\"value\":1" + new string('0', 2000) + "}", Limit },
            { "literal at the cap", "{\"field\":\"Title\",\"op\":\"eq\",\"value\":\"" + new string('x', 1024) + "\"}", Ok },
            { "literal in a list past the cap", "{\"field\":\"Title\",\"op\":\"in\",\"value\":[\"a\",\"" + new string('x', 1025) + "\"]}", Limit },
            // card P1.F26.19: collection conditions nest two deep at most, wherever they sit
            { "any in any", """{"collection":"Tags","quantifier":"any","filter":{"collection":"Orders","quantifier":"any"}}""", Ok },
            { "any in any in any", """{"collection":"Tags","quantifier":"any","filter":{"collection":"Orders","quantifier":"any","filter":{"collection":"Lines","quantifier":"any"}}}""", Limit },
            { "count in all in any under groups", """{"logic":"and","filters":[{"constant":true},{"collection":"Tags","quantifier":"any","filter":{"logic":"not","filters":[{"collection":"Orders","quantifier":"all","filter":{"collection":"Lines","quantifier":"count","op":"gt","value":1}}]}}]}""", Limit },
            { "all without filter", """{"collection":"Lines","quantifier":"all"}""", Malformed },
            { "unknown quantifier", """{"collection":"Lines","quantifier":"none"}""", Malformed },
            { "negative count", """{"collection":"Lines","quantifier":"count","op":"ge","value":-1}""", Malformed },
            { "field and logic", """{"logic":"and","field":"Title","filters":[{"constant":true}]}""", Malformed },
            // names and paths
            { "unknown field", """{"field":"Nope","op":"eq","value":"a"}""", Malformed },
            { "unknown field behind a reference", """{"field":"Customer.Nope","op":"eq","value":"a"}""", Malformed },
            { "empty segment", """{"field":"Customer..Name","op":"eq","value":"a"}""", Malformed },
            { "member of a value", """{"field":"Title.Length","op":"eq","value":1}""", Path },
            { "collection path", """{"field":"Lines.Product","op":"eq","value":"p"}""", Path },
            { "collection as field", """{"field":"Lines","op":"eq","value":null}""", Path },
            { "condition over a non-collection", """{"collection":"Title","quantifier":"any"}""", Path },
            { "unknown collection", """{"collection":"Nope","quantifier":"any"}""", Malformed },
            { "unexposed reference", """{"field":"Customer.Secret.Code","op":"eq","value":"a"}""", NotExposed },
                        { "unexposed many-to-many", """{"collection":"Secrets","quantifier":"any"}""", NotExposed },
            { "hierarchy reference, firm hidden", """{"field":"Party.Name","op":"eq","value":"a"}""", NotExposed },
        };
        return data;
    }

    [Theory]
    [MemberData(nameof(Filters))]
    public void FilterNodesAreCheckedAgainstTheModel(string name, string tree, string expected)
    {
        Assert.True(expected == Run(Read(Order, F(tree))), name);
    }

    [Fact]
    public void ChildConditionsOfAnUnexposedClassAreRefused()
    {
        Assert.Equal(NotExposed, Run(Read(Customer, F("""{"collection":"Secrets","quantifier":"any"}"""))));
        Assert.Equal(Ok, Run(Read(Customer, F("""{"collection":"Orders","quantifier":"any","filter":{"field":"Title","op":"eq","value":"a"}}"""))));
    }

    [Fact]
    public void AReferenceToAHierarchyIsRefusedEvenWhenEveryClassIsExposed()
    {
        Assert.Equal(Path, Run(Read(Order, F("""{"field":"Party.Name","op":"eq","value":"a"}""")), wholeHierarchy: true));
        Assert.Equal(Ok, Run(Read(Order, F("""{"field":"Party.Id","op":"eq","value":null}""")), wholeHierarchy: true));
    }

    [Theory]
    [InlineData("""{"filter":{"constant":true}}""")]
    [InlineData("""{"version":2,"filter":{"constant":true}}""")]
    [InlineData("""{"version":"1","filter":{"constant":true}}""")]
    [InlineData("""{"version":1.0,"filter":{"constant":true}}""")]
    [InlineData("""{"filter":{"constant":true},"version":1}""")]
    [InlineData("""{"version":1,"filter":{"constant":true},"extra":1}""")]
    [InlineData("""{"version":1,"version":1,"filter":{"constant":true}}""")]
    [InlineData("""{"constant":true}""")]
    [InlineData("""[{"constant":true}]""")]
    public void OnlyTheVersionOneEnvelopeIsTaken(string json)
    {
        Assert.Equal(Malformed, Run(Read(Order, Json(json))));
    }

    [Fact]
    public void FilterLimitsAreEnforcedByTheWalk()
    {
        var list = "[" + string.Join(',', Enumerable.Range(0, 1001).Select(i => "\"v" + i + "\"")) + "]";
        Assert.Equal(Limit, Run(Read(Order, F("{\"field\":\"Title\",\"op\":\"in\",\"value\":" + list + "}"))));
        var edge = "[" + string.Join(',', Enumerable.Range(0, 1000).Select(i => "\"v" + i + "\"")) + "]";
        Assert.Equal(Ok, Run(Read(Order, F("{\"field\":\"Title\",\"op\":\"in\",\"value\":" + edge + "}"))));

        var times = "[" + string.Join(',', Enumerable.Range(0, 1001).Select(i => "\"" + new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) + "\"")) + "]";
        Assert.Equal(Limit, Run(Read(Order, F("{\"field\":\"Created\",\"op\":\"in\",\"value\":" + times + "}"))));

        static string Nest(int levels) => levels == 1 ? """{"constant":true}""" : "{\"logic\":\"not\",\"filters\":[" + Nest(levels - 1) + "]}";
        Assert.Equal(Ok, Run(Read(Order, F(Nest(16)))));
        Assert.Equal(Limit, Run(Read(Order, F(Nest(17)))));

        var terms = string.Join(',', Enumerable.Range(0, 101).Select(_ => """{"field":"Title","op":"eq","value":"a"}"""));
        Assert.Equal(Limit, Run(Read(Order, F("{\"logic\":\"or\",\"filters\":[" + terms + "]}"))));
    }

    // ---- ParseFilter ----

    [Fact]
    public void ParseFilterBuildsTheFilterOverTheEntityClass()
    {
        var json = F("""{"logic":"and","filters":[{"field":"Customer.Name","op":"eq","value":"a"},{"field":"Total","op":"gt","value":10}]}""");
        var filter = Assert.IsType<SpoFilter>(Check().Check(Read(Order, json)));
        Assert.Equal(typeof(PcOrder), filter.EntityType);
        Assert.Equal(SpoFilter.FromJson<PcOrder>(json.GetRawText()), filter);
    }

    [Theory]
    [InlineData("""{"field":"Title","op":"gt","value":"a"}""")] // an order comparison on text: the reader's rule
    [InlineData("""{"field":"Total","op":"eq","value":"not-a-number"}""")]
    [InlineData("""{"field":"Title","op":"eq","column":"Total"}""")] // columns of different types
    public void ReaderRefusalsAreMalformedWithoutTheFilterText(string tree)
    {
        var error = Assert.Throws<SpoWireException>(() => Check().ParseFilter(Order, F(tree)));
        Assert.Equal(Malformed, error.Code);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("Title", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not-a-number", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseFilterRunsTheWalkFirst()
    {
        var check = Check();
        Assert.Equal(Context, Outcome(() => check.ParseFilter(Order, F("""{"field":"Title","op":"eq","context":"UserId"}"""))));
        Assert.Equal(Wildcard, Outcome(() => check.ParseFilter(Order, F("""{"field":"Title","op":"endswith","value":"a"}"""))));
        Assert.Equal(NotExposed, Outcome(() => check.ParseFilter(Secret, F("""{"constant":true}"""))));
    }

    // ---- Named entity, hierarchy ----

    [Fact]
    public void TheNamedEntityMustBeExposedWithEveryClassBelowIt()
    {
        var key = SpoWireValue.From(Guid.NewGuid());
        Assert.Equal(Ok, Run(new SpoRemoteGet { Entity = Country, Key = key }));
        Assert.Equal(NotExposed, Run(new SpoRemoteGet { Entity = Secret, Key = key }));
        Assert.Equal(NotExposed, Run(new SpoRemoteGet { Entity = Guid.NewGuid(), Key = key }));

        // The firm is a class below the party: a read of the party could return firms.
        Assert.Equal(Ok, Run(new SpoRemoteGet { Entity = Person, Key = key }));
        Assert.Equal(NotExposed, Run(new SpoRemoteGet { Entity = Party, Key = key }));
        Assert.Equal(NotExposed, Run(new SpoRemoteRefresh { Entity = Party, Keys = [key] }));
        Assert.Equal(NotExposed, Run(Read(Party)));
        Assert.Equal(NotExposed, Run(new SpoRemoteScalar { Query = new SpoRemoteQuery { Entity = Party, Terminal = SpoRemoteTerminal.Count } }));
        Assert.Equal(Ok, Run(new SpoRemoteRefresh { Entity = Party, Keys = [key] }, wholeHierarchy: true));
        Assert.Equal(Ok, Run(Read(Party), wholeHierarchy: true));
    }

    [Fact]
    public void AnUnexposedEntityAnswersTheSameWhateverElseIsWrong()
    {
        Assert.Equal(NotExposed, Run(Read(Secret, F("""{"field":"Nope","op":"eq","context":"UserId"}"""))));
        Assert.Equal(NotExposed, Run(new SpoRemoteLoad { Entity = Secret, Association = "Nope", OwnerKeys = [] }));
        Assert.Equal(NotExposed, Run(Read(new SpoRemoteQuery { Entity = Secret, Sort = [new SpoRemoteSort { Path = [99] }] })));
    }

    // ---- Includes ----

    public static TheoryData<string, string[][], string> Includes() => new()
    {
        { "collection", [["Lines"]], Ok },
        { "reference then reference", [["Customer", "Country"]], Ok },
        { "many-to-many", [["Tags"]], Ok },
        { "reference to an unexposed class", [["Customer", "Secret"]], NotExposed },
        { "collection of an unexposed class", [["Customer", "Secrets"]], NotExposed },
        { "many-to-many of an unexposed class", [["Secrets"]], NotExposed },
        { "hierarchy with a hidden class", [["Party"]], NotExposed },
        { "unknown association", [["Nope"]], Malformed },
        { "field name is no association", [["Title"]], Malformed },
        { "empty path", [[]], Malformed },
        { "empty name", [[""]], Malformed },
        { "too deep", [["Lines", "Order", "Lines", "Order"]], Limit },
    };

    [Theory]
    [MemberData(nameof(Includes))]
    public void IncludePathsTouchOnlyExposedClasses(string name, string[][] paths, string expected)
    {
        var query = new SpoRemoteQuery { Entity = Order, Include = [.. paths.Select(p => (IReadOnlyList<string>)p)] };
        Assert.True(expected == Run(Read(query)), name);
    }

    [Fact]
    public void IncludeCountIsBounded()
    {
        IReadOnlyList<string>[] lines = [["Lines"]];
        Assert.Equal(Ok, Run(Read(new SpoRemoteQuery { Entity = Order, Include = [.. Enumerable.Repeat(lines[0], PathCheck.MaxIncludePaths)] })));
        Assert.Equal(Ok, Run(Read(new SpoRemoteQuery { Entity = Party, Include = null }), wholeHierarchy: true));
    }

    // ---- Member paths: sort, select, terminal ----

    private static int[] P(params (EntityMetadata Entity, string Name)[] hops) => [.. hops.Select(h => N(h.Entity, h.Name))];

    public static TheoryData<string, int[], string> MemberPaths()
    {
        var order = PcOrder.SpoMetadata;
        var customer = PcCustomer.SpoMetadata;
        return new()
        {
            { "field", P((order, "Title")), Ok },
            { "reference key", P((order, "Customer")), Ok },
            { "through a reference", P((order, "Customer"), (customer, "Name")), Ok },
            { "two references", P((order, "Customer"), (customer, "Country"), (PcCountry.SpoMetadata, "Name")), Ok },
            { "through an unexposed class", P((order, "Customer"), (customer, "Secret"), (PcSecret.SpoMetadata, "Code")), NotExposed },
            { "through a hierarchy with a hidden class", P((order, "Party"), (PcParty.SpoMetadata, "Name")), NotExposed },
            { "through a non-reference", P((order, "Title"), (customer, "Name")), Path },
            { "unknown number", [99], Malformed },
            { "unknown number behind a reference", [N(order, "Customer"), 99], Malformed },
            { "empty", [], Malformed },
            { "too long", [N(order, "Customer"), N(customer, "Country"), 1, 1, 1], Path },
        };
    }

    [Theory]
    [MemberData(nameof(MemberPaths))]
    public void SortAndSelectPathsAreMemberPathsOfExposedClasses(string name, int[] path, string expected)
    {
        Assert.True(expected == Run(Read(new SpoRemoteQuery { Entity = Order, Sort = [new SpoRemoteSort { Path = path }] })), "sort: " + name);
        Assert.True(expected == Run(Read(new SpoRemoteQuery { Entity = Order, Select = [path] })), "select: " + name);
    }

    [Fact]
    public void APathThroughAHierarchyIsRefusedEvenWhenEveryClassIsExposed()
    {
        int[] path = [N(PcOrder.SpoMetadata, "Party"), N(PcParty.SpoMetadata, "Name")];
        Assert.Equal(Path, Run(Read(new SpoRemoteQuery { Entity = Order, Sort = [new SpoRemoteSort { Path = path }] }), wholeHierarchy: true));
    }

    [Fact]
    public void SortAndSelectCountsAreBounded()
    {
        var title = new SpoRemoteSort { Path = [N(PcOrder.SpoMetadata, "Title")] };
        Assert.Equal(Ok, Run(Read(new SpoRemoteQuery { Entity = Order, Sort = [.. Enumerable.Repeat(title, PathCheck.MaxSortKeys)] })));
        IReadOnlyList<int> field = [N(PcOrder.SpoMetadata, "Title")];
        Assert.Equal(Ok, Run(Read(new SpoRemoteQuery { Entity = Order, Select = [.. Enumerable.Repeat(field, PathCheck.MaxSelectPaths)] })));
        Assert.Equal(Malformed, Run(Read(new SpoRemoteQuery { Entity = Order, Select = [] })));
    }

    public static TheoryData<string, int, string?, bool, string> Terminals() => new()
    {
        { "count", (int)SpoRemoteTerminal.Count, null, true, Ok },
        { "sum of a decimal", (int)SpoRemoteTerminal.Sum, "Total", true, Ok },
        { "min of a time", (int)SpoRemoteTerminal.Min, "Created", true, Ok },
        { "sum of a time", (int)SpoRemoteTerminal.Sum, "Created", true, Path },
        { "sum of text", (int)SpoRemoteTerminal.Sum, "Title", true, Path },
        { "max of a reference", (int)SpoRemoteTerminal.Max, "Customer", true, Path },
        { "sum without a path", (int)SpoRemoteTerminal.Sum, null, true, Malformed },
        { "count with a path", (int)SpoRemoteTerminal.Count, "Total", true, Malformed },
        { "list on the scalar route", (int)SpoRemoteTerminal.List, null, true, Malformed },
        { "count on the read route", (int)SpoRemoteTerminal.Count, null, false, Malformed },
        { "first on the read route", (int)SpoRemoteTerminal.First, null, false, Ok },
        { "undefined terminal", 99, null, false, Malformed },
    };

    [Theory]
    [MemberData(nameof(Terminals))]
    public void TerminalsAndTheirPathsMatchTheRoute(string name, int terminal, string? field, bool scalar, string expected)
    {
        var query = new SpoRemoteQuery { Entity = Order, Terminal = (SpoRemoteTerminal)terminal, TerminalPath = field is null ? null : [N(PcOrder.SpoMetadata, field)] };
        object body = scalar ? new SpoRemoteScalar { Query = query } : Read(query);
        Assert.True(expected == Run(body), name);
    }

    [Fact]
    public void AnAggregateThroughAReferenceIsRefused()
    {
        var query = new SpoRemoteQuery { Entity = Order, Terminal = SpoRemoteTerminal.Sum, TerminalPath = [N(PcOrder.SpoMetadata, "Customer"), N(PcCustomer.SpoMetadata, "Name")] };
        Assert.Equal(Path, Run(new SpoRemoteScalar { Query = query }));
    }

    // ---- Paging ----

    private static readonly Dictionary<string, SpoRemoteQuery> PageQueries = new()
    {
        ["first keyset page"] = new SpoRemoteQuery { Entity = Order, Keyset = true, Take = 10 },
        ["next keyset page"] = new SpoRemoteQuery { Entity = Order, Keyset = true, Take = 10, After = "AbC-_09" },
        ["cursor at its limit"] = new SpoRemoteQuery { Entity = Order, Keyset = true, Take = 10, After = new string('A', PathCheck.MaxCursorChars) },
        ["cursor past its limit"] = new SpoRemoteQuery { Entity = Order, Keyset = true, Take = 10, After = new string('A', PathCheck.MaxCursorChars + 1) },
        ["cursor outside base64url"] = new SpoRemoteQuery { Entity = Order, Keyset = true, Take = 10, After = "ab+/=" },
        ["empty cursor"] = new SpoRemoteQuery { Entity = Order, Keyset = true, Take = 10, After = "" },
        ["cursor without keyset"] = new SpoRemoteQuery { Entity = Order, Take = 10, After = "abc" },
        ["keyset with skip"] = new SpoRemoteQuery { Entity = Order, Keyset = true, Take = 10, Skip = 5 },
        ["keyset without a page size"] = new SpoRemoteQuery { Entity = Order, Keyset = true },
        ["keyset with a projection"] = new SpoRemoteQuery { Entity = Order, Keyset = true, Take = 10, Select = [[1]] },
        ["keyset with first"] = new SpoRemoteQuery { Entity = Order, Keyset = true, Take = 10, Terminal = SpoRemoteTerminal.First },
        ["negative skip"] = new SpoRemoteQuery { Entity = Order, Skip = -1 },
        ["negative take"] = new SpoRemoteQuery { Entity = Order, Take = -1 },
        ["deleted and only deleted"] = new SpoRemoteQuery { Entity = Order, IncludeDeleted = true, OnlyDeleted = true },
    };

    public static TheoryData<string, string> Pages() => new()
    {
        { "first keyset page", Ok },
        { "next keyset page", Ok },
        { "cursor at its limit", Ok },
        { "cursor past its limit", Limit },
        { "cursor outside base64url", Malformed },
        { "empty cursor", Malformed },
        { "cursor without keyset", Malformed },
        { "keyset with skip", Malformed },
        { "keyset without a page size", Malformed },
        { "keyset with a projection", Malformed },
        { "keyset with first", Malformed },
        { "negative skip", Malformed },
        { "negative take", Malformed },
        { "deleted and only deleted", Malformed },
    };

    [Theory]
    [MemberData(nameof(Pages))]
    public void PagingShapesAreChecked(string name, string expected)
    {
        Assert.True(expected == Run(Read(PageQueries[name])), name);
    }

    // ---- Loads ----

    [Theory]
    [InlineData("Lines", Ok)]
    [InlineData("Tags", Ok)]
    [InlineData("Customer", Ok)]
    [InlineData("Secrets", NotExposed)]
    [InlineData("Party", NotExposed)]
    [InlineData("Nope", Malformed)]
    [InlineData("Title", Malformed)]
    public void ALoadTargetMustBeExposed(string association, string expected)
    {
        Assert.Equal(expected, Run(new SpoRemoteLoad { Entity = Order, Association = association, OwnerKeys = [SpoWireValue.From(Guid.NewGuid())] }));
    }

    [Fact]
    public void ALoadOfAReferenceToAnUnexposedClassIsRefused()
    {
        Assert.Equal(NotExposed, Run(new SpoRemoteLoad { Entity = Customer, Association = "Secret", OwnerKeys = [] }));
        Assert.Equal(Ok, Run(new SpoRemoteLoad { Entity = Order, Association = "Party", OwnerKeys = [] }, wholeHierarchy: true));
    }

    // ---- Change sets ----

    private static SpoChangeSet Set(params SpoRemoteChange[] entries) => new() { RequestId = Guid.NewGuid(), Entries = entries };

    private static SpoWireValue NewKey() => SpoWireValue.From(Guid.NewGuid());

    [Fact]
    public void LinkEndsNeedUpdateOnBothEndsInEitherNameOrder()
    {
        var full = SpoRemoteAccess.All;
        // A link names its association by the association name, as the client sends it (card P1.F26.12a), not by the property.
        Assert.Equal(Ok, Run(Set(new SpoChangeLink { Entity = Order, Key = NewKey(), Association = "PcOrder-Tags", Target = NewKey() }), tagAccess: full));
        Assert.Equal(Ok, Run(Set(new SpoChangeUnlink { Entity = Order, Key = NewKey(), Association = "PcOrder-Tags", Target = NewKey() }), tagAccess: full));
        Assert.Equal(Ok, Run(Set(new SpoChangeLink { Entity = Tag, Key = NewKey(), Association = "PcOrder-Tags", Target = NewKey() }), tagAccess: full));
        Assert.Equal(Ok, Run(Set(new SpoChangeUnlink { Entity = Tag, Key = NewKey(), Association = "PcOrder-Tags", Target = NewKey() }), tagAccess: full));
        // The tag is exposed for Read only: a link changes the links of its row too, so it is refused from either end (card P1.F26.25).
        foreach (var entity in new[] { Order, Tag })
        {
            Assert.Equal(NotExposed, Run(Set(new SpoChangeLink { Entity = entity, Key = NewKey(), Association = "PcOrder-Tags", Target = NewKey() })));
            Assert.Equal(NotExposed, Run(Set(new SpoChangeUnlink { Entity = entity, Key = NewKey(), Association = "PcOrder-Tags", Target = NewKey() })));
        }
        Assert.Equal(Malformed, Run(Set(new SpoChangeLink { Entity = Order, Key = NewKey(), Association = "Tags", Target = NewKey() }), tagAccess: full));
        Assert.Equal(NotExposed, Run(Set(new SpoChangeLink { Entity = Order, Key = NewKey(), Association = "PcOrder-Secrets", Target = NewKey() }), tagAccess: full));
        Assert.Equal(Malformed, Run(Set(new SpoChangeLink { Entity = Order, Key = NewKey(), Association = "PcLine-Order", Target = NewKey() }), tagAccess: full));
        Assert.Equal(Malformed, Run(Set(new SpoChangeUnlink { Entity = Order, Key = NewKey(), Association = "PcOrder-Customer", Target = NewKey() }), tagAccess: full));
        Assert.Equal(Malformed, Run(Set(new SpoChangeLink { Entity = Order, Key = NewKey(), Association = "Nope", Target = NewKey() }), tagAccess: full));
    }

    [Fact]
    public void ChangedFieldsAreModelFieldsAndReferencesNameExposedClasses()
    {
        var customer = PcCustomer.SpoMetadata;
        SpoChangeInsert Insert(params SpoWireField[] fields) => new() { Entity = Customer, Key = NewKey(), Fields = fields };

        Assert.Equal(Ok, Run(Set(Insert(new SpoWireField(N(customer, "Name"), SpoWireValue.From("a")), new SpoWireField(N(customer, "Country"), NewKey())))));
        Assert.Equal(NotExposed, Run(Set(Insert(new SpoWireField(N(customer, "Secret"), NewKey())))));
        Assert.Equal(Ok, Run(Set(Insert(new SpoWireField(N(customer, "Secret"), SpoWireValue.Null)))));
        Assert.Equal(Malformed, Run(Set(Insert(new SpoWireField(99, SpoWireValue.From("a"))))));
        Assert.Equal(Malformed, Run(Set(Insert(new SpoWireField(1, SpoWireValue.From("a")), new SpoWireField(1, SpoWireValue.From("b"))))));
        Assert.Equal(NotExposed, Run(Set(new SpoChangeUpdate { Entity = Customer, Key = NewKey(), Version = 1, Fields = [new SpoWireField(N(customer, "Secret"), NewKey())] })));
        // The operation per entity stays: the country is exposed for Read only.
        Assert.Equal(NotExposed, Run(Set(new SpoChangeInsert { Entity = Country, Key = NewKey(), Fields = [] })));
        Assert.Equal(NotExposed, Run(Set(new SpoChangeDelete { Entity = Secret, Key = NewKey(), Version = 1 })));
    }

    // Card P1.F26.28: the fields of a soft delete are an update of the row, so they need Update and the same field rules.
    [Fact]
    public void TheFieldsOfASoftDeleteNeedUpdateAndFollowTheFieldRules()
    {
        var customer = PcCustomer.SpoMetadata;
        static SpoWireField[] Name(Guid entity) => [new SpoWireField(1, SpoWireValue.From("x"))];

        // Delete without Update: refused when the entry carries fields, allowed without.
        var deleteOnly = SpoRemoteAccess.Read | SpoRemoteAccess.Delete;
        Assert.Equal(Ok, Run(Set(new SpoChangeDelete { Entity = Tag, Key = NewKey(), Version = 1 }), tagAccess: deleteOnly));
        Assert.Equal(NotExposed, Run(Set(new SpoChangeDelete { Entity = Tag, Key = NewKey(), Version = 1, Fields = Name(Tag) }), tagAccess: deleteOnly));
        Assert.Equal(Ok, Run(Set(new SpoChangeDelete { Entity = Tag, Key = NewKey(), Version = 1, Fields = Name(Tag) }), tagAccess: deleteOnly | SpoRemoteAccess.Update));
        // A reference to an unexposed class is refused in the fields of a delete as in an update.
        Assert.Equal(NotExposed, Run(Set(new SpoChangeDelete { Entity = Customer, Key = NewKey(), Version = 1, Fields = [new SpoWireField(N(customer, "Secret"), NewKey())] })));
        Assert.Equal(Malformed, Run(Set(new SpoChangeDelete { Entity = Customer, Key = NewKey(), Version = 1, Fields = [new SpoWireField(99, SpoWireValue.From("a"))] })));
    }

    // Card P1.F26.21: a value type member is a field of a change set by its packed number; the value type property itself is not.
    [Fact]
    public void AValueTypeMemberIsAChangeSetFieldByItsPackedNumber()
    {
        var shipment = PcShipment.SpoMetadata.Id.Value;
        SpoChangeInsert Insert(params int[] numbers) => new() { Entity = shipment, Key = NewKey(), Fields = [.. numbers.Select(n => new SpoWireField(n, SpoWireValue.From("x")))] };

        Assert.Equal(Ok, Run(Set(Insert(1, ValueMemberNumbers.Of(2, 1), ValueMemberNumbers.Of(2, 2)))));
        Assert.Equal(Ok, Run(Set(new SpoChangeUpdate { Entity = shipment, Key = NewKey(), Version = null, Fields = [new SpoWireField(ValueMemberNumbers.Of(2, 2), SpoWireValue.From("y"))] })));
        Assert.Equal(Malformed, Run(Set(Insert(2))));                              // the value type property has no column of its own
        Assert.Equal(Malformed, Run(Set(Insert(ValueMemberNumbers.Of(2, 9)))));    // a member the value type does not have
        Assert.Equal(Malformed, Run(Set(Insert(ValueMemberNumbers.Of(1, 1)))));    // a field that holds no value type
        Assert.Equal(Malformed, Run(Set(Insert(ValueMemberNumbers.Of(2, 1), ValueMemberNumbers.Of(2, 1)))));
        // Sort and projection paths do not take members, as the client never sends them.
        Assert.Equal(Path, Run(new SpoRemoteQueryRead { Query = new SpoRemoteQuery { Entity = shipment, Sort = [new SpoRemoteSort { Path = [2] }] } }));
    }

    [Fact]
    public void ErrorFieldNumbersNameValueTypeMembersByTheirPackedNumber()
    {
        var shipment = PcShipment.SpoMetadata;

        Assert.Equal(1, ReadErrors.FieldNumber(shipment, "Name"));
        Assert.Equal(2, ReadErrors.FieldNumber(shipment, "ShipTo"));
        Assert.Equal(ValueMemberNumbers.Of(2, 2), ReadErrors.FieldNumber(shipment, "ShipTo.City"));
        Assert.Null(ReadErrors.FieldNumber(shipment, "ShipTo.Nope"));
        Assert.Null(ReadErrors.FieldNumber(shipment, "Name.Length"));
        Assert.Null(ReadErrors.FieldNumber(shipment, "Nope"));
        Assert.Null(ReadErrors.FieldNumber(null, "Name"));
    }

    // ---- No database ----

    [Fact]
    public void EveryRefusalHappensWithoutAProviderOrConnection()
    {
        // The definition was never bound to a provider: there is no model with a connection anywhere in this test class, yet every rule refuses.
        var check = Check();
        Assert.Equal(Context, Outcome(() => check.Check(Read(Order, F("""{"field":"Title","op":"eq","context":"TenantId"}""")))));
        Assert.Equal(Wildcard, Outcome(() => check.Check(Read(Order, F("""{"field":"Title","op":"contains","value":"%"}""")))));
        Assert.Equal(NotExposed, Outcome(() => check.Check(Read(new SpoRemoteQuery { Entity = Order, Include = [["Secrets"]] }))));
        Assert.Equal(Path, Outcome(() => check.Check(Read(new SpoRemoteQuery { Entity = Order, Sort = [new SpoRemoteSort { Path = [1, 1] }] }))));
        Assert.Equal(Malformed, Outcome(() => check.Check(Read(Order, Json("""{"version":9,"filter":{}}""")))));
        Assert.Equal(Limit, Outcome(() => check.Check(Read(new SpoRemoteQuery { Entity = Order, Keyset = true, Take = 1, After = new string('A', 2000) }))));
    }

    [Fact]
    public void BodiesOtherThanReadsAndChangeSetsPass()
    {
        Assert.Equal(Ok, Run(new object()));
        Assert.Throws<ArgumentNullException>(() => Check().Check(null!)); // null on purpose: the guard is what is tested
    }
}
