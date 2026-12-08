using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001a01")]
public partial class AvOrder : SPOLiteObject<int>
{
    [SpoField(1), SpoPrecision(18, 2)] public decimal Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(2), SpoPrecision(18, 2)] public decimal Tax { get => GetPropertyValue(nameof(Tax), ref field); set => SetPropertyValue(nameof(Tax), ref field, value); }
    [SpoField(3), SpoPrecision(18, 2)] public decimal? Discount { get => field; set => SetPropertyValue(nameof(Discount), ref field, value); }
    [SpoField(4)] public int Units { get => field; set => SetPropertyValue(nameof(Units), ref field, value); }
    [SpoField(5)] public int Bonus { get => field; set => SetPropertyValue(nameof(Bonus), ref field, value); }
    [SpoField(6)] public int RawQty { get => field; set => SetPropertyValue(nameof(RawQty), ref field, value); }
    [SpoField(7)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = null!;
    [SpoField(8)] public string? Nickname { get => field; set => SetPropertyValue(nameof(Nickname), ref field, value); }
    [SpoField(9)] public bool Vip { get => field; set => SetPropertyValue(nameof(Vip), ref field, value); }

    [SpoAlias] public decimal Net => Total - Tax;
    [SpoAlias] public decimal EffectiveDiscount => Discount ?? 0m;
    [SpoAlias] public decimal FinalAmount => Net - EffectiveDiscount;
    [SpoAlias] public decimal LineTotal => Total * Units;
    [SpoAlias] public decimal NegatedTax => -Tax;
    [SpoAlias] public int BoundedTotalUnits => Units >= -10000 && Units <= 10000 && Bonus >= -10000 && Bonus <= 10000 ? Units + Bonus : 0;
    [SpoAlias] public int BoundedProduct => Units >= -1000 && Units <= 1000 && Bonus >= -1000 && Bonus <= 1000 ? Units * Bonus : 0;
    [SpoAlias] public int NarrowedScore => RawQty >= 0 && RawQty <= 1000 ? RawQty * 100 : 0;
    [SpoAlias] public string DisplayName => Nickname ?? Name;
    [SpoAlias] public string Tier => Vip ? "VIP" : "STD";
    [SpoAlias] public bool IsHighMargin => Net > 100m;
}

public sealed class AvModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AvOrder.SpoMetadata];
}

/// <summary>
/// Value aliases (card P1.F5e.2b, D-83, D-46): arithmetic, <c>?:</c>, <c>??</c>, alias-over-alias, SQLite decimal check,
/// field access, <c>PropertyChanged</c>, and injection resistance on all three providers.
/// </summary>
public abstract class AliasValueTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel BuildModel(ISpoFieldAccess? fieldAccess = null, SpoDecimalFormat decimalFormat = SpoDecimalFormat.ScaledInteger)
    {
        var builder = new SpoModelBuilder()
            .AddModule<AvModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = decimalFormat });
        if (fieldAccess is not null)
            builder.UseFieldAccess(fieldAccess);
        return builder.Build(NewProvider());
    }

    private List<AvOrder> Seed(SpoModel model)
    {
        var rows = new List<AvOrder>();
        using (var space = Open(model))
        {
            AvOrder Add(int id, decimal total, decimal tax, decimal? discount, int units, int bonus, int rawQty, string name, string? nick, bool vip)
            {
                var o = space.CreateObject<AvOrder>(id);
                o.Total = total;
                o.Tax = tax;
                o.Discount = discount;
                o.Units = units;
                o.Bonus = bonus;
                o.RawQty = rawQty;
                o.Name = name;
                o.Nickname = nick;
                o.Vip = vip;
                rows.Add(o);
                return o;
            }

            Add(1, 200.50m, 40.25m, 10.00m, 3, 2, 250, "Alpha", "Al", true);
            Add(2, 80.00m, 15.00m, null, 1, 0, -5, "Beta", null, false);
            Add(3, 150.00m, 20.00m, 5.50m, 10, 5, 1000, "Gamma", "Gam", true);
            Add(4, 0.00m, 0.00m, null, 0, 1, 5000, "Delta", null, false);
            Add(5, 310.75m, 10.75m, 25.00m, -2, 4, 0, "Epsilon", "Ep", true);
            space.CommitChanges();
        }
        return rows;
    }

    [ConformanceFact]
    public void ValueAliasesInWhereOrderBySelectGroupByAndAggregatesMatchInMemory()
    {
        var model = BuildModel();
        var mem = Seed(model);
        using var space = Open(model);

        // Where over decimal arithmetic, alias-over-alias, coalesce, conditional, bounded int, and bool-over-value-alias
        Assert.Equal(mem.Where(o => o.Net > 100m).OrderBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().Where(o => o.Net > 100m).OrderBy(o => o.Id).Select(o => o.Id).ToList());

        Assert.Equal(mem.Where(o => o.FinalAmount >= 120m).OrderBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().Where(o => o.FinalAmount >= 120m).OrderBy(o => o.Id).Select(o => o.Id).ToList());

        Assert.Equal(mem.Where(o => o.EffectiveDiscount == 0m).OrderBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().Where(o => o.EffectiveDiscount == 0m).OrderBy(o => o.Id).Select(o => o.Id).ToList());

        Assert.Equal(mem.Where(o => o.IsHighMargin).OrderBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().Where(o => o.IsHighMargin).OrderBy(o => o.Id).Select(o => o.Id).ToList());

        Assert.Equal(mem.Where(o => o.BoundedTotalUnits > 3).OrderBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().Where(o => o.BoundedTotalUnits > 3).OrderBy(o => o.Id).Select(o => o.Id).ToList());

        Assert.Equal(mem.Where(o => o.NarrowedScore > 0).OrderBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().Where(o => o.NarrowedScore > 0).OrderBy(o => o.Id).Select(o => o.Id).ToList());

        Assert.Equal(mem.Where(o => o.DisplayName == "Beta").Select(o => o.Id).ToList(),
            space.Query<AvOrder>().Where(o => o.DisplayName == "Beta").Select(o => o.Id).ToList());

        Assert.Equal(mem.Where(o => o.Tier == "VIP").OrderBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().Where(o => o.Tier == "VIP").OrderBy(o => o.Id).Select(o => o.Id).ToList());

        // OrderBy & OrderByDescending
        Assert.Equal(mem.OrderBy(o => o.Net).ThenBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().OrderBy(o => o.Net).ThenBy(o => o.Id).Select(o => o.Id).ToList());

        Assert.Equal(mem.OrderByDescending(o => o.FinalAmount).ThenBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().OrderByDescending(o => o.FinalAmount).ThenBy(o => o.Id).Select(o => o.Id).ToList());

        Assert.Equal(mem.OrderBy(o => o.DisplayName, StringComparer.Ordinal).ThenBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().OrderBy(o => o.DisplayName).ThenBy(o => o.Id).Select(o => o.Id).ToList());

        // Select scalar & DTO
        Assert.Equal(mem.OrderBy(o => o.Id).Select(o => o.Net).ToList(),
            space.Query<AvOrder>().OrderBy(o => o.Id).Select(o => o.Net).ToList());

        Assert.Equal(mem.OrderBy(o => o.Id).Select(o => o.LineTotal).ToList(),
            space.Query<AvOrder>().OrderBy(o => o.Id).Select(o => o.LineTotal).ToList());

        Assert.Equal(mem.OrderBy(o => o.Id).Select(o => o.NegatedTax).ToList(),
            space.Query<AvOrder>().OrderBy(o => o.Id).Select(o => o.NegatedTax).ToList());

        Assert.Equal(mem.OrderBy(o => o.Id).Select(o => o.BoundedProduct).ToList(),
            space.Query<AvOrder>().OrderBy(o => o.Id).Select(o => o.BoundedProduct).ToList());

        Assert.Equal(mem.OrderBy(o => o.Id).Select(o => o.NarrowedScore).ToList(),
            space.Query<AvOrder>().OrderBy(o => o.Id).Select(o => o.NarrowedScore).ToList());

        var dtoMem = mem.OrderBy(o => o.Id).Select(o => new { o.Id, o.DisplayName, o.Tier, o.FinalAmount }).ToList();
        var dtoSql = space.Query<AvOrder>().OrderBy(o => o.Id).Select(o => new { o.Id, o.DisplayName, o.Tier, o.FinalAmount }).ToList();
        Assert.Equal(dtoMem, dtoSql);

        // Scalar aggregates
        Assert.Equal(mem.Sum(o => o.Net), space.Query<AvOrder>().Sum(o => o.Net));
        Assert.Equal(mem.Min(o => o.FinalAmount), space.Query<AvOrder>().Min(o => o.FinalAmount));
        Assert.Equal(mem.Max(o => o.BoundedTotalUnits), space.Query<AvOrder>().Max(o => o.BoundedTotalUnits));
        Assert.Equal(mem.Average(o => o.Net), space.Query<AvOrder>().Average(o => o.Net));

        // GroupBy value alias key + Sum over value alias
        var grpMem = mem.GroupBy(o => o.Tier)
            .Select(g => new { Tier = g.Key, NetSum = g.Sum(x => x.Net), Count = g.Count() })
            .OrderBy(x => x.Tier, StringComparer.Ordinal).ToList();
        var grpSql = space.Query<AvOrder>().GroupBy(o => o.Tier)
            .Select(g => new { Tier = g.Key, NetSum = g.Sum(x => x.Net), Count = g.Count() })
            .OrderBy(x => x.Tier).ToList();
        Assert.Equal(grpMem, grpSql);
    }

    [ConformanceFact]
    public void GroupedValueAliasesWithHavingOrderAndPagingMatchInMemory()
    {
        var model = BuildModel();
        var mem = Seed(model);
        using var space = Open(model);

        // The key expression and the aggregate inputs are computed once, so HAVING, ORDER BY and paging name them and never render them again.
        var havingMem = mem.GroupBy(o => o.Tier).Where(g => g.Count() > 2)
            .Select(g => new { Tier = g.Key, Final = g.Sum(x => x.FinalAmount), Top = g.Max(x => x.Net) })
            .OrderBy(x => x.Tier, StringComparer.Ordinal).ToList();
        var havingSql = space.Query<AvOrder>().GroupBy(o => o.Tier).Where(g => g.Count() > 2)
            .Select(g => new { Tier = g.Key, Final = g.Sum(x => x.FinalAmount), Top = g.Max(x => x.Net) })
            .OrderBy(x => x.Tier).ToList();
        Assert.Single(havingSql);
        Assert.Equal(havingMem, havingSql);

        var pagedMem = mem.GroupBy(o => o.Tier)
            .Select(g => new { Tier = g.Key, Count = g.Count(), Low = g.Min(x => x.FinalAmount) })
            .OrderByDescending(x => x.Tier, StringComparer.Ordinal).Skip(1).Take(1).ToList();
        var pagedSql = space.Query<AvOrder>().GroupBy(o => o.Tier)
            .Select(g => new { Tier = g.Key, Count = g.Count(), Low = g.Min(x => x.FinalAmount) })
            .OrderByDescending(x => x.Tier).Skip(1).Take(1).ToList();
        Assert.Single(pagedSql);
        Assert.Equal(pagedMem, pagedSql);
    }

    [ConformanceFact]
    public void TextFilterAndTextSortOnValueAliasesMatchLinqAndResistInjection()
    {
        var model = BuildModel();
        var mem = Seed(model);
        using var space = Open(model);

        Assert.Equal(mem.Where(o => o.Net > 100m).OrderBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().Where(SpoFilter.Parse<AvOrder>("Net gt 100")).OrderBy(o => o.Id).Select(o => o.Id).ToList());

        Assert.Equal(mem.Where(o => o.FinalAmount >= 50m && o.Tier == "VIP").OrderBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().Where(SpoFilter.Parse<AvOrder>("FinalAmount ge 50 and Tier eq 'VIP'")).OrderBy(o => o.Id).Select(o => o.Id).ToList());

        Assert.Equal(mem.OrderByDescending(o => o.Net).ThenBy(o => o.Id).Select(o => o.Id).ToList(),
            space.Query<AvOrder>().OrderBy("Net desc, Id asc").Select(o => o.Id).ToList());

        // Security: hostile alias names in filters and sorts are rejected before any SQL
        Assert.Throws<SpoFilterSyntaxException>(() => SpoFilter.Parse<AvOrder>("Net; DROP TABLE AvOrder; -- gt 0"));
        Assert.Throws<SpoFilterSyntaxException>(() => space.Query<AvOrder>().OrderBy("Net; DROP TABLE AvOrder; --").ToList());

        // Security: hostile values stay parameters and never break or inject SQL
        const string hostile = "VIP'; DROP TABLE \"AvOrder\"; --";
        Assert.Empty(space.Query<AvOrder>().Where(o => o.Tier == hostile).ToList());
        Assert.Empty(space.Query<AvOrder>().Where(SpoFilter.Parse<AvOrder>("Tier eq ?", [hostile])).ToList());
        Assert.Equal(5, space.Query<AvOrder>().Count());
    }

    [ConformanceFact]
    public void PropertyChangedFiresForValueAliasesAndTransitiveAliases()
    {
        var model = BuildModel();
        using var space = Open(model);
        var order = space.CreateObject<AvOrder>(1);
        var raised = new List<string?>();
        order.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        order.Total = 250m;
        Assert.Contains("Total", raised);
        Assert.Contains("Net", raised);
        Assert.Contains("FinalAmount", raised);
        Assert.Contains("LineTotal", raised);
        Assert.Contains("IsHighMargin", raised);
        Assert.DoesNotContain("DisplayName", raised);

        raised.Clear();
        order.Nickname = "Buddy";
        Assert.Equal(["Nickname", "DisplayName"], raised);
    }

    private sealed class DenyTaxFieldAccess : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == typeof(AvOrder).FullName && field.ClrName == nameof(AvOrder.Tax)
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public void FieldAccessDeniesValueAliasReadingAWithheldInput()
    {
        var model = BuildModel(new DenyTaxFieldAccess());
        Seed(BuildModel());
        using var space = Open(model);

        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<AvOrder>().Where(o => o.Net > 0m).ToList());
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<AvOrder>().OrderBy(o => o.Net).ToList());
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<AvOrder>().Select(o => o.Net).ToList());
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<AvOrder>().Sum(o => o.Net));
        // Alias not reading Tax still works
        Assert.Equal(5, space.Query<AvOrder>().Where(o => o.BoundedTotalUnits >= 0).Count());
    }

    [ConformanceFact]
    public void DecimalAliasFailsActivationWhenProviderDecimalStorageIsNotExact()
    {
        var provider = NewProvider();
        if (!string.Equals(provider.Name, "SQLite", StringComparison.OrdinalIgnoreCase))
            return; // PostgreSQL and SQL Server always store exact native decimals.

        var ex = Assert.Throws<SpoModelException>(() => BuildModel(decimalFormat: SpoDecimalFormat.Text));
        Assert.Equal(SpoModelException.AliasDecimalNotExact, ex.Code);
        Assert.Contains("SQLite", ex.Message, StringComparison.Ordinal);
    }
}
