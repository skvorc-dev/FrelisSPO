using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Unit.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Schema;

/// <summary>The names of foreign keys: one convention for every provider and migration (P1.F10.2); no database.</summary>
public sealed class ForeignKeyNameTests
{
    [Fact]
    public void AForeignKeyNameIsThePrefixTheTableAndTheColumns()
    {
        Assert.Equal("fk_Order_Customer", SchemaNames.ForeignKey("Order", ["Customer"], 63));
        Assert.Equal("fk_app_Order_Company_Customer", SchemaNames.ForeignKey("app_Order", ["Company", "Customer"], 63));
    }

    [Fact]
    public void ASeventyCharacterNameIsShortenedTheSameWayTwice()
    {
        var table = new string('t', 40);
        var column = new string('c', 26);
        Assert.Equal(70, $"fk_{table}_{column}".Length);

        var first = SchemaNames.ForeignKey(table, [column], 63);
        var second = SchemaNames.ForeignKey(table, [column], 63);

        Assert.Equal(first, second);
        Assert.Equal(63, first.Length);
        Assert.Matches("^fk_t+_c+_[0-9a-f]{8}$", first);
        Assert.Equal(first, new SqlIdentifier(first, 63).Value);
        Assert.NotEqual(first, SchemaNames.ForeignKey(table, [new string('c', 25) + "d"], 63));
        // An index on the same columns never shares the name.
        Assert.NotEqual(first, SchemaNames.Index(table, [column], 63));
    }

    [Fact]
    public void TheSchemaBuilderNamesEveryForeignKeyOfTheModel()
    {
        var definition = new SpoModelBuilder().AddModule<DfCustomerModule>().AddModule<DfOrderModule>().Define();
        var model = definition.Bind(new StubProvider());

        var keys = model.Schema.Tables.SelectMany(t => t.ForeignKeys.Select(k => (Table: t.Name, Key: k))).ToArray();

        Assert.NotEmpty(keys);
        Assert.All(keys, k => Assert.Equal(SchemaNames.ForeignKey(k.Table, k.Key.Columns, 63), k.Key.Name));
    }

    private sealed class StubProvider : Frelis.SPO.Abstractions.Providers.ISpoProvider
    {
        public string Name => "Stub";
        public IReadOnlySet<Frelis.SPO.Abstractions.Providers.SpoCapability> Capabilities { get; } =
            new HashSet<Frelis.SPO.Abstractions.Providers.SpoCapability> { Frelis.SPO.Abstractions.Providers.SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
        public Frelis.SPO.Abstractions.Providers.ISpoConnection Open() => throw new InvalidOperationException("opened");
        public Frelis.SPO.Abstractions.Providers.ISpoConnection Open(string connectionString) => throw new InvalidOperationException("opened");
    }
}
