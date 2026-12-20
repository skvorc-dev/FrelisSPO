using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class DatabaseKeyReferenceTests(SqlServerFixture fixture) : Conformance.DatabaseKeyReferenceTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class DatabaseKeyTests(SqlServerFixture fixture) : Conformance.DatabaseKeyTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class DatabaseKeySchemaTests(SqlServerFixture fixture) : Conformance.DatabaseKeySchemaTests(fixture), IClassFixture<SqlServerFixture>
{
    protected override IReadOnlyList<IReadOnlyList<string>> GeneratedForms =>
    [
        ["""CREATE TABLE "DkEntry" ("Id" bigint IDENTITY(1,1) NOT NULL PRIMARY KEY, "Name" nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL)"""],
    ];

    protected override IReadOnlyList<IReadOnlyList<string>> NotGeneratedForms =>
    [
        ["""CREATE TABLE "DkEntry" ("Id" bigint NOT NULL PRIMARY KEY, "Name" nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL)"""],
    ];

    protected override IReadOnlyList<string> DropEntry => ["""DROP TABLE "DkEntry" """];
}
