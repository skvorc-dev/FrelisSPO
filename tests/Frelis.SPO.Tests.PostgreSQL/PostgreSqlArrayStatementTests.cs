using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class PostgreSqlArrayStatementTests
{
    private static readonly SchemaColumn Id = new("Id", SpoStorageType.Guid, false);
    private static readonly SchemaColumn Tenant = new("TenantId", SpoStorageType.Guid, false);
    private static readonly SchemaColumn Title = new("Title", SpoStorageType.String, true);
    private static readonly SchemaColumn Stamp = new("ModifiedAt", SpoStorageType.DateTimeOffset, true);
    private static readonly SchemaColumn Version = new("Version", SpoStorageType.Int64, false);
    private static readonly SchemaTable Invoice = new("Invoice", [Id, Title, Stamp, Version], ["Id"]);

    [Fact]
    public void InsertIsOneStatementOverTypedArraysForSimpleAndCompositeKeys()
    {
        Assert.Equal(
            "INSERT INTO \"Invoice\" (\"Id\", \"Title\", \"ModifiedAt\", \"Version\") "
            + "SELECT * FROM unnest(@p0::uuid[], @p1::text[], @p2::timestamptz[], @p3::bigint[]) AS v(c0, c1, c2, c3)",
            PostgreSqlArrayStatements.Insert(Invoice));

        var composite = new SchemaTable("Note", [Tenant, Id, Title], ["TenantId", "Id"]);
        Assert.Equal(
            "INSERT INTO \"Note\" (\"TenantId\", \"Id\", \"Title\") "
            + "SELECT * FROM unnest(@p0::uuid[], @p1::uuid[], @p2::text[]) AS v(c0, c1, c2)",
            PostgreSqlArrayStatements.Insert(composite));
    }

    [Fact]
    public void InsertCastsEveryStorageTypeToItsUnsizedBaseArrayType()
    {
        var all = new SchemaTable("Wide",
        [
            new("Id", SpoStorageType.Guid, false),
            new("Flag", SpoStorageType.Boolean, true),
            new("Count", SpoStorageType.Int32, true),
            new("Big", SpoStorageType.Int64, true),
            new("Amount", SpoStorageType.Decimal, true) { Precision = 18, Scale = 2 },
            new("Ratio", SpoStorageType.Double, true),
            new("Name", SpoStorageType.String, true) { MaxLength = 50 },
            new("CreatedAt", SpoStorageType.DateTime, true),
            new("ModifiedAt", SpoStorageType.DateTimeOffset, true),
            new("Data", SpoStorageType.Binary, true),
            new("Day", SpoStorageType.DateOnly, true),
            new("Time", SpoStorageType.TimeOnly, true),
            new("TextEnum", SpoStorageType.Int32, true, EnumFormat: SpoEnumFormat.TextCamelCase),
        ], ["Id"]);

        Assert.Equal(
            "INSERT INTO \"Wide\" (\"Id\", \"Flag\", \"Count\", \"Big\", \"Amount\", \"Ratio\", \"Name\", \"CreatedAt\", \"ModifiedAt\", \"Data\", \"Day\", \"Time\", \"TextEnum\") "
            + "SELECT * FROM unnest(@p0::uuid[], @p1::boolean[], @p2::integer[], @p3::bigint[], @p4::numeric[], @p5::double precision[], @p6::text[], "
            + "@p7::timestamptz[], @p8::timestamptz[], @p9::bytea[], @p10::date[], @p11::time[], @p12::text[]) "
            + "AS v(c0, c1, c2, c3, c4, c5, c6, c7, c8, c9, c10, c11, c12)",
            PostgreSqlArrayStatements.Insert(all));
    }

    [Fact]
    public void UpdateIsOneStatementOverTypedArraysWithTheVersionCheck()
    {
        var text = PostgreSqlArrayStatements.Update(Invoice, [Title, Stamp, Version], [Id], Version);
        Assert.Equal(
            "UPDATE \"Invoice\" AS t SET \"Title\" = v.c0, \"ModifiedAt\" = v.c1, \"Version\" = v.c2 "
            + "FROM unnest(@p0::text[], @p1::timestamptz[], @p2::bigint[], @p3::uuid[], @p4::bigint[]) WITH ORDINALITY AS v(c0, c1, c2, k0, x, ord) "
            + "WHERE t.\"Id\" = v.k0 AND t.\"Version\" = v.x RETURNING v.ord", text);
    }

    [Fact]
    public void CompositeKeyUpdateWithoutVersionMatchesEveryKeyColumn()
    {
        var table = new SchemaTable("Note", [Tenant, Id, Title], ["TenantId", "Id"]);
        var text = PostgreSqlArrayStatements.Update(table, [Title], [Tenant, Id], null);
        Assert.Equal(
            "UPDATE \"Note\" AS t SET \"Title\" = v.c0 FROM unnest(@p0::text[], @p1::uuid[], @p2::uuid[]) WITH ORDINALITY AS v(c0, k0, k1, ord) "
            + "WHERE t.\"TenantId\" = v.k0 AND t.\"Id\" = v.k1 RETURNING v.ord", text);
    }

    [Fact]
    public void DeleteIsOneStatementOverTypedArrays()
    {
        var text = PostgreSqlArrayStatements.Delete(Invoice, [Id], Version);
        Assert.Equal(
            "DELETE FROM \"Invoice\" AS t USING unnest(@p0::uuid[], @p1::bigint[]) WITH ORDINALITY AS v(k0, x, ord) "
            + "WHERE t.\"Id\" = v.k0 AND t.\"Version\" = v.x RETURNING v.ord", text);
    }

    [Fact]
    public void ArrayCastsCarryNoSizeSoTheColumnStillRejectsTooLongValues()
    {
        var text = new SchemaColumn("Amount", SpoStorageType.Decimal, false) { Precision = 18 };
        Assert.Equal("numeric[]", PostgreSqlArrayBuffer.ArrayType(text));
        Assert.Equal("text[]", PostgreSqlArrayBuffer.ArrayType(new SchemaColumn("Name", SpoStorageType.String, false) { MaxLength = 20 }));
    }

    [Fact]
    public void ATableWithACompanyOrRowFilterScopeIsRefused()
    {
        var byColumn = new SchemaTable("Ledger", [Id, Title], ["Id"]) { CompanyColumn = "CompanyId" };
        Assert.Throws<InvalidOperationException>(() => PostgreSqlArrayStatements.Insert(byColumn));
        Assert.Throws<InvalidOperationException>(() => PostgreSqlArrayStatements.Update(byColumn, [Title], [Id], null));
        Assert.Throws<InvalidOperationException>(() => PostgreSqlArrayStatements.Delete(byColumn, [Id], null));

        var byCompanyScope = new SchemaTable("Ledger", [Id, Title], ["Id"]) { CompanyScope = [Guid.Empty] };
        Assert.Throws<InvalidOperationException>(() => PostgreSqlArrayStatements.Insert(byCompanyScope));

        var byFilter = new SchemaTable("Ledger", [Id, Title], ["Id"]) { RowFilter = new Frelis.SPO.Abstractions.Query.SpoNullCheckPredicate("Title", false) };
        Assert.Throws<InvalidOperationException>(() => PostgreSqlArrayStatements.Insert(byFilter));
    }

    [Fact]
    public void TheInsertOfACompanyOwnedTableWritesItsCompanyColumnLikeAnyOther()
    {
        // Card P1.F6.3: the stored table, with its company column, is inserted in one statement; its updates and deletes stay refused.
        var company = new SchemaColumn("CompanyId", SpoStorageType.Guid, false);
        var stored = new SchemaTable("Ledger", [company, Id, Title], ["Id"]) { CompanyColumn = "CompanyId" };
        Assert.Equal(
            "INSERT INTO \"Ledger\" (\"CompanyId\", \"Id\", \"Title\") SELECT * FROM unnest(@p0::uuid[], @p1::uuid[], @p2::text[]) AS v(c0, c1, c2)",
            PostgreSqlArrayStatements.Insert(stored));
        Assert.Throws<InvalidOperationException>(() => PostgreSqlArrayStatements.Update(stored, [Title], [Id], null));
        Assert.Throws<InvalidOperationException>(() => PostgreSqlArrayStatements.Delete(stored, [Id], null));
    }
}
