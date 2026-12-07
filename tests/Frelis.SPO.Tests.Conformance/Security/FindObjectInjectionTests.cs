using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.Security;

/// <summary>
/// Hostile values in a <c>FindObject</c> predicate stay data, on the first translation of a shape and on a cached plan alike
/// (card P1.F5.1b). The payloads are those of <see cref="ValueInjectionTests"/>.
/// </summary>
public abstract class FindObjectInjectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<ValueModule>().Build(NewProvider());

    private static ValueRecord? ByName(ISpoObjectSpace space, string name) => space.FindObject<ValueRecord>(r => r.Name == name);

    private static ValueRecord? ByNote(ISpoObjectSpace space, string? note) => space.FindObject<ValueRecord>(r => r.Note == note);

    private static ValueRecord? ByPrefix(ISpoObjectSpace space, string text) => space.FindObject<ValueRecord>(r => r.Name.StartsWith(text));

    private static ValueRecord? ByPart(ISpoObjectSpace space, string text) => space.FindObject<ValueRecord>(r => r.Name.Contains(text));

    private long Count() => Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"ValueRecord\""), System.Globalization.CultureInfo.InvariantCulture);

    private void Seed(SpoModel model, string payload)
    {
        using var space = Open(model);
        var hostile = space.CreateObject<ValueRecord>();
        hostile.Name = payload;
        hostile.Note = payload;
        hostile.Number = 1;
        var plain = space.CreateObject<ValueRecord>();
        plain.Name = "plain";
        plain.Number = 2;
        space.CommitChanges();
    }

    [ConformanceTheory]
    [MemberData(nameof(ValueInjectionTests.MatchingPayloads), MemberType = typeof(ValueInjectionTests))]
    public void AHostileValueInAComparisonFindsOnlyItsOwnRowColdAndOnACachedPlan(string payload)
    {
        var model = Model();
        Seed(model, payload);
        using var space = Open(model);

        // Cold: a harmless value translates the shape. Cached: the payload meets the plan.
        Assert.Equal(2, ByName(space, "plain")!.Number);
        Assert.Equal(1, ByName(space, payload)!.Number);
        Assert.Equal(1, ByNote(space, payload)!.Number);
        Assert.Null(ByName(space, payload + "x"));
        Assert.True(model.StatementCache!.Hits >= 2);

        // And the other way round in a fresh model: the payload is the value of the first translation.
        var fresh = Model();
        using var cold = Open(fresh);
        Assert.Equal(1, ByName(cold, payload)!.Number);
        Assert.Equal(2, ByName(cold, "plain")!.Number);

        Assert.Equal(2, Count()); // a tautology found no second row, and the table is still there
    }

    [ConformanceTheory]
    [MemberData(nameof(ValueInjectionTests.MatchingPayloads), MemberType = typeof(ValueInjectionTests))]
    public void AHostileValueInAStringMatchIsMatchedLiterally(string payload)
    {
        var model = Model();
        Seed(model, payload);
        using var space = Open(model);

        // SQL Server's LIKE pattern holds at most 8 000 bytes: a longer text is refused with SPO1231 before any SQL is sent (as ValueInjectionTests).
        if (NewProvider().Name == "SQL Server" && payload.Length > 1998)
        {
            Assert.Equal(Frelis.SPO.Core.Data.SpoValueException.MatchTextTooLongCode,
                Assert.Throws<Frelis.SPO.Core.Data.SpoValueException>(() => ByPrefix(space, payload)).Code);
            Assert.Equal(Frelis.SPO.Core.Data.SpoValueException.MatchTextTooLongCode,
                Assert.Throws<Frelis.SPO.Core.Data.SpoValueException>(() => ByPart(space, payload)).Code);
            Assert.Equal(2, Count());
            return;
        }

        Assert.Equal(2, ByPrefix(space, "pla")!.Number);
        Assert.Equal(1, ByPrefix(space, payload)!.Number);
        Assert.Equal(1, ByPart(space, payload)!.Number);
        // LIKE wildcards in the value are text: "%" matches only a name that contains a percent sign.
        Assert.Equal(payload.Contains('%') ? 1 : null, ByPart(space, "%")?.Number);
        Assert.Equal(payload.Contains('_') ? 1 : null, ByPart(space, "_")?.Number);
        Assert.Equal(2, Count());
    }

    [ConformanceFact]
    public void ATautologyACommentAndAStatementSeparatorFindNothing()
    {
        var model = Model();
        Seed(model, "victim");
        using var space = Open(model);

        foreach (var hostile in new[] { "' OR '1'='1", "x' OR 1=1 --", "victim' --", "victim'; DROP TABLE \"ValueRecord\"; --", "victim' /* */" })
        {
            Assert.Null(ByName(space, hostile));
            Assert.Null(ByNote(space, hostile));
            Assert.Null(ByPrefix(space, hostile));
        }

        Assert.Equal(1, ByName(space, "victim")!.Number);
        Assert.Equal(2, ByNote(space, null)!.Number); // the null check of the same lambda
        Assert.Equal(2, Count());
    }
}
