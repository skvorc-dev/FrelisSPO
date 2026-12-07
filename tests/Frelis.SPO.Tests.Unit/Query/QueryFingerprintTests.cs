using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

public sealed class QueryFingerprintTests
{
    private static readonly SchemaTable Table = new("Item",
        [new SchemaColumn("Id", SpoStorageType.Guid, false), new SchemaColumn("Name", SpoStorageType.String, false), new SchemaColumn("Score", SpoStorageType.Int32, true)], ["Id"]);

    private static readonly Guid Entity = Guid.Parse("0199e3a0-5f10-7c2e-9d41-6b8a2f3c4d01");

    private static readonly IReadOnlyList<KeysetKey> Keys =
    [
        new("Score", Table.Columns[2], false, null, true, true),
        new("Id", Table.Columns[0], false, null, false, true),
    ];

    private static SpoQuery Query(SpoPredicate? where) => new(Table, where, [new SpoOrdering("Score", false), new SpoOrdering("Id", false)], null, null);

    private static byte[] Of(SpoPredicate? where, IReadOnlyList<KeysetKey>? keys = null, Guid? entity = null) =>
        QueryFingerprint.Canonical(entity ?? Entity, Query(where), keys ?? Keys);

    private static SpoPredicate Compare(object value, SpoComparisonOperator op = SpoComparisonOperator.GreaterThan, string column = "Score") => new SpoComparisonPredicate(column, op, value);

    [Fact]
    public void TheSameQueryHasTheSameBytes()
    {
        Assert.Equal(Of(Compare(1)), Of(Compare(1)));
        Assert.Equal(Of(null), Of(null));
    }

    [Fact]
    public void AnotherValueOperatorColumnOrEntityIsAnotherQuery()
    {
        var baseline = Of(Compare(1));
        Assert.NotEqual(baseline, Of(Compare(2)));
        Assert.NotEqual(baseline, Of(Compare(1, SpoComparisonOperator.LessThan)));
        Assert.NotEqual(baseline, Of(Compare(1, column: "Name")));
        Assert.NotEqual(baseline, Of(Compare(1), entity: Guid.Parse("0199e3a0-5f10-7c2e-9d41-6b8a2f3c4d02")));
        Assert.NotEqual(baseline, Of(null));
        Assert.NotEqual(Of(Compare(1L)), baseline); // the value's type counts
    }

    [Fact]
    public void AnotherDirectionCollationOrKeyListIsAnotherQuery()
    {
        var baseline = Of(null);
        Assert.NotEqual(baseline, Of(null, [Keys[0] with { Descending = true }, Keys[1]]));
        Assert.NotEqual(baseline, Of(null, [Keys[0] with { Collation = "spo_hr_hr" }, Keys[1]]));
        Assert.NotEqual(baseline, Of(null, [Keys[1]]));
        Assert.NotEqual(baseline, Of(null, [Keys[0] with { Nullable = false }, Keys[1]]));
    }

    [Fact]
    public void TheTenantAndTheCompaniesAndTheirOrderCount()
    {
        var one = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var two = Guid.Parse("22222222-2222-2222-2222-222222222222");
        Assert.NotEqual(Of(new SpoScopePredicate("TenantId", one)), Of(new SpoScopePredicate("TenantId", two)));
        Assert.NotEqual(Of(new SpoScopePredicate("TenantId", one)), Of(new SpoScopePredicate("TenantId", one) { AllTenants = true }));
        Assert.NotEqual(Of(new SpoCompanyScopePredicate("CompanyId", [one])), Of(new SpoCompanyScopePredicate("CompanyId", [one, two])));
        Assert.NotEqual(Of(new SpoCompanyScopePredicate("CompanyId", [one, two])), Of(new SpoCompanyScopePredicate("CompanyId", [two, one]))); // the scope sorts them first
        Assert.NotEqual(Of(new SpoCompanyScopePredicate("CompanyId", [one])), Of(new SpoCompanyScopePredicate("CompanyId", [one]) { AllCompanies = true }));
    }

    [Fact]
    public void EveryNodeKindIsInTheBytesAndTheTreeShapeCounts()
    {
        var a = Compare(1);
        var b = Compare(2, column: "Name");
        Assert.NotEqual(Of(new SpoAndPredicate(a, b)), Of(new SpoOrPredicate(a, b)));
        Assert.NotEqual(Of(new SpoAndPredicate(a, b)), Of(new SpoAndPredicate(b, a))); // an And is not reordered
        Assert.NotEqual(Of(a), Of(new SpoNotPredicate(a)));
        Assert.NotEqual(Of(new SpoConstantPredicate(true)), Of(new SpoConstantPredicate(false)));
        Assert.NotEqual(Of(new SpoNullCheckPredicate("Score", true)), Of(new SpoNullCheckPredicate("Score", false)));
        Assert.NotEqual(Of(new SpoColumnComparisonPredicate("Score", SpoComparisonOperator.Equal, "Name")), Of(new SpoColumnComparisonPredicate("Name", SpoComparisonOperator.Equal, "Score")));
        Assert.NotEqual(Of(new SpoStringMatchPredicate("Name", SpoStringMatchKind.StartsWith, "a")), Of(new SpoStringMatchPredicate("Name", SpoStringMatchKind.EndsWith, "a")));
        Assert.NotEqual(Of(new SpoStringMatchPredicate("Name", SpoStringMatchKind.StartsWith, "a")), Of(new SpoStringMatchPredicate("Name", SpoStringMatchKind.StartsWith, "b")));
        Assert.NotEqual(Of(new SpoKeyInPredicate(["Score"], [[1], [2]])), Of(new SpoKeyInPredicate(["Score"], [[1], [3]])));
        Assert.NotEqual(Of(new SpoTypePredicate("Type", [Entity])), Of(new SpoTypePredicate("Type", [Guid.Empty])));
        Assert.NotEqual(Of(new SpoSubqueryPredicate("Id", Table, "Id", a)), Of(new SpoSubqueryPredicate("Id", Table, "Id", b)));
    }

    [Fact]
    public void AStringIsNotConfusedWithAnotherSplitOfTheSameCharacters()
    {
        Assert.NotEqual(Of(new SpoStringMatchPredicate("Name", SpoStringMatchKind.StartsWith, "ab")), Of(new SpoStringMatchPredicate("Nam", SpoStringMatchKind.StartsWith, "eab")));
        Assert.NotEqual(Of(new SpoStringMatchPredicate("a", SpoStringMatchKind.StartsWith, "bc")), Of(new SpoStringMatchPredicate("ab", SpoStringMatchKind.StartsWith, "c")));
    }

    [Fact]
    public void ValuesThatAreEqualAsValuesAreEqualBytes()
    {
        Assert.Equal(Of(Compare(1.5m)), Of(Compare(1.50m)));
        Assert.Equal(Of(Compare(0.0)), Of(Compare(-0.0)));
    }

    [Fact]
    public void ANodeOrValueItDoesNotKnowIsRefusedNeverGuessed()
    {
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => Of(Compare(new object()))).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => Of(new SpoRowComparisonPredicate(["Id", "Score"], SpoComparisonOperator.GreaterThan, [1, 2]))).Code);
    }

    [Fact]
    public void ThePageSizeAndTheColumnsReadAreNotInTheBytes()
    {
        var withColumns = Query(null) with { Take = 51, Columns = ["Id"] };
        Assert.Equal(QueryFingerprint.Canonical(Entity, Query(null), Keys), QueryFingerprint.Canonical(Entity, withColumns, Keys));
    }

    [Fact]
    public void ASecurityVersionAndAJoinedClassRestrictionAreInTheBytes()
    {
        Assert.Equal(QueryFingerprint.Canonical(Entity, Query(null), Keys, 7), QueryFingerprint.Canonical(Entity, Query(null), Keys, 7));
        Assert.NotEqual(QueryFingerprint.Canonical(Entity, Query(null), Keys, 7), QueryFingerprint.Canonical(Entity, Query(null), Keys, 8));
        Assert.Equal(QueryFingerprint.Canonical(Entity, Query(null), Keys), QueryFingerprint.Canonical(Entity, Query(null), Keys, 0));
        var join = new SpoReferenceJoin("Customer", null, "Customer", Table, "Id");
        var open = Query(null) with { References = [join] };
        var restricted = Query(null) with { References = [join with { On = Compare(1) }] };
        var other = Query(null) with { References = [join with { On = Compare(2) }] };
        Assert.NotEqual(QueryFingerprint.Canonical(Entity, open, Keys), QueryFingerprint.Canonical(Entity, restricted, Keys));
        Assert.NotEqual(QueryFingerprint.Canonical(Entity, restricted, Keys), QueryFingerprint.Canonical(Entity, other, Keys));
    }
}
