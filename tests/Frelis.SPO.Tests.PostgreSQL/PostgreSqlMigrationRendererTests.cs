using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.PostgreSQL.Migrations;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>The SQL a migration operation becomes on PostgreSQL, where the text alone is the point; rendering needs no server.</summary>
public sealed class PostgreSqlMigrationRendererTests
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationColumn Col(string name, SpoStorageType type, bool nullable = false) => new(name, type, nullable);

    private static IReadOnlyList<string> Render(Action<SpoMigrationBuilder> up, string? prefix = null)
    {
        var renderer = new PostgreSqlMigrationRenderer(prefix);
        return [.. new Ops(up).GetOperations().SelectMany(renderer.Render)];
    }

    private static IReadOnlyList<string> ForeignKeys(Action<SpoMigrationBuilder> up)
    {
        var renderer = new PostgreSqlMigrationRenderer(null);
        return [.. new Ops(up).GetOperations().SelectMany(renderer.RenderForeignKeys)];
    }

    [Fact]
    public void ACollatedColumnGetsItsNativeCollation()
    {
        // D-154, card P1.F18.20: the column of a declared collation gets the provider's native collation, created first.
        var collated = Col("name", SpoStorageType.String, true) with { Collation = "hr-HR" };
        var added = string.Join("\n", Render(m => m.AddColumn("t", collated)));
        var created = string.Join("\n", Render(m => m.CreateTable("t", [Col("Id", SpoStorageType.Int32), collated with { CollationIgnoresCase = true }], ["Id"])));

        Assert.Contains("CREATE COLLATION IF NOT EXISTS \"spo_hr_hr\" (provider = icu, locale = 'hr-HR', deterministic = true)", added, StringComparison.Ordinal);
        Assert.Contains("ADD COLUMN \"name\" text COLLATE \"spo_hr_hr\"", added, StringComparison.Ordinal);
        Assert.True(added.IndexOf("CREATE COLLATION", StringComparison.Ordinal) < added.IndexOf("ALTER TABLE", StringComparison.Ordinal));
        Assert.Contains("CREATE COLLATION IF NOT EXISTS \"spo_hr_hr_ci\" (provider = icu, locale = 'hr-HR-u-ks-level2', deterministic = false)", created, StringComparison.Ordinal);
        Assert.Contains("\"name\" text COLLATE \"spo_hr_hr_ci\"", created, StringComparison.Ordinal);
    }

    [Fact]
    public void ACollationTheProviderCannotProvideIsRefused()
    {
        var collated = Col("name", SpoStorageType.String, true) with { Collation = "xx-NOPE" };
        foreach (var up in new Action<SpoMigrationBuilder>[] { m => m.AddColumn("t", collated), m => m.CreateTable("t", [Col("Id", SpoStorageType.Int32), collated], ["Id"]) })
        {
            var error = Assert.Throws<SpoMigrationOperationException>(() => Render(up));
            Assert.Equal((SpoMigrationOperationFailureKind.Refused, "name"), (error.Kind, error.Column));
        }
    }

    [Fact]
    public void AnAddedReferenceColumnCarriesItsForeignKey()
    {
        // P1.F5c.1b: the column of a reference added by a migration. The referenced table exists, so the key is part of the statement;
        // it is deferrable, as every foreign key a migration adds.
        Assert.Equal(["ALTER TABLE \"t\" ADD COLUMN \"owner\" uuid CONSTRAINT \"fk_t_owner\" REFERENCES \"o\" (\"Id\") DEFERRABLE INITIALLY IMMEDIATE"],
            Render(m => m.AddColumn("t", Col("owner", SpoStorageType.Guid, true), "o", "Id")));
        // An added text column takes the database's collation, as any column a migration adds: queries collate explicitly (D-61).
        Assert.Equal(["ALTER TABLE \"app_t\" ADD COLUMN \"region\" text CONSTRAINT \"fk_app_t_region\" REFERENCES \"app_region\" (\"Id\") DEFERRABLE INITIALLY IMMEDIATE"],
            Render(m => m.AddColumn("t", Col("region", SpoStorageType.String, true), "region", "Id"), "app_"));
        Assert.Equal(["ALTER TABLE \"t\" ADD COLUMN \"rank\" integer NOT NULL DEFAULT 7 CONSTRAINT \"fk_t_rank\" REFERENCES \"r\" (\"Id\") DEFERRABLE INITIALLY IMMEDIATE"],
            Render(m => m.AddColumn("t", new SpoMigrationColumn("rank", SpoStorageType.Int32, false) { DefaultValue = 7 }, "r", "Id")));
    }

    [Fact]
    public void TheKeyOfAnAddedColumnIsNotAddedASecondTime() =>
        // Only a created table's foreign keys are left for the pass that runs after the operations.
        Assert.Empty(ForeignKeys(m => m.AddColumn("t", Col("owner", SpoStorageType.Guid, true), "o", "Id")));

    [Fact]
    public void AHostileReferencedTableNameIsRefusedBeforeAnyStatement() =>
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.AddColumn("t", Col("owner", SpoStorageType.Guid, true), "o\"; DROP TABLE \"t", "Id")));

    [Fact]
    public void AnIndexWithAConditionRendersItFromItsTermsAndAConventionNameFollowsThePrefixedTable()
    {
        // P1.F8.2a: the condition is a structured value; the text below is all of it.
        Assert.Equal(["CREATE INDEX \"ix_t_n\" ON \"t\" (\"n\") WHERE \"n\" IS NOT NULL AND \"n\" <> 0"],
            Render(m => m.CreateIndex("t", "ix_t_n", ["n"], SchemaIndexCondition.NotNull("n").And(SchemaIndexCondition.NotEqual("n", 0)))));
        Assert.Equal(["CREATE UNIQUE INDEX \"ux_t_a_b\" ON \"t\" (\"a\", \"b\") WHERE \"gone\" = false"],
            Render(m => m.CreateUniqueIndex("t", "ux_t_a_b", ["a", "b"], SchemaIndexCondition.Equal("gone", false))));
        // Under an application prefix an index named by the convention is named after the prefixed table, as in a created schema;
        // a name of its own is used as written.
        Assert.Equal(["CREATE INDEX \"ix_app_t_a\" ON \"app_t\" (\"a\")", "DROP INDEX \"ux_app_t_a\"", "CREATE INDEX \"by_a\" ON \"app_t\" (\"a\")"],
            Render(m => m.CreateIndex("t", "ix_t_a", ["a"]).DropIndex("t", "ux_t_a").CreateIndex("t", "by_a", ["a"]), "app_"));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.CreateIndex("t", "ix_t_a", ["a"], SchemaIndexCondition.Equal("gone\" = 0 OR 1 = 1 --", false))));
    }

    [Fact]
    public void ADeclaredLengthIsVarcharAndALengthChangeAltersTheType()
    {
        // P1.F8.8: PostgreSQL refuses a shorter type itself when a stored text is longer, so a narrowing needs no check of its own.
        static SpoMigrationColumn Text(int? length, bool nullable = false) => new("n", SpoStorageType.String, nullable) { MaxLength = length };
        Assert.Equal(["CREATE TABLE \"t\" (\"n\" character varying(10) COLLATE \"C\" NOT NULL, PRIMARY KEY (\"n\"))"], Render(m => m.CreateTable("t", [Text(10)], ["n"])));
        Assert.Equal(["ALTER TABLE \"t\" ADD COLUMN \"n\" character varying(40)"], Render(m => m.AddColumn("t", Text(40, nullable: true))));
        Assert.Equal(["ALTER TABLE \"app_t\" ALTER COLUMN \"n\" TYPE character varying(50) COLLATE \"C\""], Render(m => m.ChangeMaxLength("t", Text(50), 20), "app_"));
        Assert.Equal(["ALTER TABLE \"t\" ALTER COLUMN \"n\" TYPE character varying(10) COLLATE \"C\""], Render(m => m.ChangeMaxLength("t", Text(10), 20)));
        Assert.Equal(["ALTER TABLE \"t\" ALTER COLUMN \"n\" TYPE text COLLATE \"C\""], Render(m => m.ChangeMaxLength("t", Text(null), 20)));
        // Above what varchar(n) takes the column stays text; the value check alone bounds it.
        Assert.Equal(["ALTER TABLE \"t\" ALTER COLUMN \"n\" TYPE text COLLATE \"C\""], Render(m => m.ChangeMaxLength("t", Text(20_000_000), 20)));
        Assert.ThrowsAny<ArgumentException>(() => Render(m => m.ChangeMaxLength("t", new SpoMigrationColumn("n\"; DROP TABLE t; --", SpoStorageType.String, false) { MaxLength = 5 }, 9)));
    }
}
