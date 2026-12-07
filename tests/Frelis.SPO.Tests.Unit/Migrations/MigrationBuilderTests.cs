using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Migrations;

public sealed class MigrationBuilderTests
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static IReadOnlyList<SpoMigrationOperation> Run(Action<SpoMigrationBuilder> up) => new Ops(up).GetOperations();

    [Fact]
    public void OperationsKeepTheirOrderAndKind()
    {
        var operations = Run(m => m
            .CreateTable("t", [new("id", SpoStorageType.Guid, false)], ["id"])
            .AddColumn("t", new SpoMigrationColumn("n", SpoStorageType.String, true))
            .CreateIndex("t", "ix", ["n"])
            .DropIndex("t", "ix")
            .RenameColumn("t", "n", "m")
            .DropColumn("t", "m")
            .RenameTable("t", "u")
            .DropTable("u")
            .Sql("SQLite", "select 1"));
        Assert.Equal(
            [SpoMigrationOperationKind.CreateTable, SpoMigrationOperationKind.AddColumn, SpoMigrationOperationKind.CreateIndex,
             SpoMigrationOperationKind.DropIndex, SpoMigrationOperationKind.RenameColumn, SpoMigrationOperationKind.DropColumn,
             SpoMigrationOperationKind.RenameTable, SpoMigrationOperationKind.DropTable, SpoMigrationOperationKind.Sql],
            operations.Select(o => o.Kind));
        Assert.Equal([false, false, false, false, false, true, false, true, false], operations.Select(o => o.LosesData));
    }

    [Fact]
    public void AnIndexOperationCarriesItsCondition()
    {
        var condition = SchemaIndexCondition.NotNull("n").And(SchemaIndexCondition.NotEqual("n", 0));
        var operations = Run(m => m
            .CreateIndex("t", "ix_t_n", ["n"], condition)
            .CreateUniqueIndex("t", "ux_t_n", ["n"], SchemaIndexCondition.Equal("gone", false))
            .CreateIndex("t", "ix_t_m", ["m"]));

        Assert.Equal([SpoMigrationOperationKind.CreateIndex, SpoMigrationOperationKind.CreateUniqueIndex, SpoMigrationOperationKind.CreateIndex], operations.Select(o => o.Kind));
        Assert.Equal(condition, operations[0].Condition);
        Assert.Equal(SchemaIndexCondition.Equal("gone", false), operations[1].Condition);
        Assert.Null(operations[2].Condition);
        // Card P1.F20.5: a bare null is now the schema argument, so a null condition is given with its type.
        Assert.Throws<ArgumentNullException>(() => Run(m => m.CreateIndex("t", "ix", ["n"], (SchemaIndexCondition)null!)));
        Assert.Throws<ArgumentNullException>(() => Run(m => m.CreateUniqueIndex("t", "ix", ["n"], (SchemaIndexCondition)null!)));
        // A table name cannot smuggle a schema in, and a schema name holds no dot.
        Assert.Throws<ArgumentException>(() => Run(m => m.DropTable("sales.t")));
        Assert.Throws<ArgumentException>(() => Run(m => m.DropTable("t", "a.b")));
        Assert.Equal(("sales.t", "sales"), Run(m => m.DropTable("t", "sales")) is [var step] ? (step.Table, step.Schema) : default);
    }

    private static SpoMigrationColumn Text(string name, int? length, bool nullable = false) => new(name, SpoStorageType.String, nullable) { MaxLength = length };

    [Fact]
    public void ALengthChangeLosesDataOnlyWhenItNarrows()
    {
        var operations = Run(m => m
            .ChangeMaxLength("t", Text("n", 50), previousMaxLength: 20)    // wider
            .ChangeMaxLength("t", Text("n", null), previousMaxLength: 20)  // no length any more
            .ChangeMaxLength("t", Text("n", 10), previousMaxLength: 20)    // shorter
            .ChangeMaxLength("t", Text("n", 10), previousMaxLength: null)); // a first length

        Assert.All(operations, o => Assert.Equal(SpoMigrationOperationKind.ChangeMaxLength, o.Kind));
        Assert.Equal([false, false, true, true], operations.Select(o => o.LosesData));
        Assert.Equal([50, null, 10, 10], operations.Select(o => o.Column!.MaxLength));
        Assert.Equal([20, 20, 20, null], operations.Select(o => o.PreviousMaxLength));
    }

    [Fact]
    public void ALengthBelongsToATextColumnAndAChangeMustChangeIt()
    {
        Assert.Throws<ArgumentException>(() => Run(m => m.ChangeMaxLength("t", new SpoMigrationColumn("n", SpoStorageType.Int32, false), 5)));
        Assert.Throws<ArgumentException>(() => Run(m => m.ChangeMaxLength("t", Text("n", 5), previousMaxLength: 5)));
        Assert.Throws<ArgumentException>(() => Run(m => m.ChangeMaxLength("t", Text("n", null), previousMaxLength: null)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(m => m.ChangeMaxLength("t", Text("n", 5), previousMaxLength: 0)));
        Assert.Throws<ArgumentException>(() => Run(m => m.ChangeMaxLength("t", Text("n", 5) with { DefaultValue = "x" }, previousMaxLength: 9)));
        Assert.Throws<ArgumentException>(() => Run(m => m.ChangeMaxLength("t", Text("n", 0), previousMaxLength: 9)));
        // A column of a created or added table: a length only on text, and in range.
        Assert.Throws<ArgumentException>(() => Run(m => m.AddColumn("t", new SpoMigrationColumn("n", SpoStorageType.Int32, true) { MaxLength = 5 })));
        Assert.Throws<ArgumentException>(() => Run(m => m.CreateTable("t", [Text("id", 1_073_741_824)], ["id"])));
        Assert.Equal(40, Run(m => m.AddColumn("t", Text("n", 40, nullable: true))).Single().Column!.MaxLength);
    }

    [Fact]
    public void ACollationBelongsToATextColumnAndIgnoringCaseToACollation()
    {
        Assert.Throws<ArgumentException>(() => Run(m => m.AddColumn("t", new SpoMigrationColumn("n", SpoStorageType.Int32, true) { Collation = "hr-HR" })));
        Assert.Throws<ArgumentException>(() => Run(m => m.AddColumn("t", new SpoMigrationColumn("n", SpoStorageType.String, true) { Collation = " " })));
        Assert.Throws<ArgumentException>(() => Run(m => m.AddColumn("t", new SpoMigrationColumn("n", SpoStorageType.String, true) { CollationIgnoresCase = true })));
        var column = Run(m => m.AddColumn("t", new SpoMigrationColumn("n", SpoStorageType.String, true) { Collation = "hr-HR", CollationIgnoresCase = true })).Single().Column!;
        Assert.Equal(("hr-HR", true), (column.Collation, column.CollationIgnoresCase));
    }

    [Fact]
    public void TheChecksumCoversACollationAndStaysAsItWasWithoutOne()
    {
        static string Checksum(SpoMigrationColumn column) =>
            Frelis.SPO.Core.Migrations.MigrationChecksum.Compute([Run(m => m.AddColumn("t", column)).Single()]);
        var plain = new SpoMigrationColumn("n", SpoStorageType.String, true);
        var croatian = plain with { Collation = "hr-HR" };

        Assert.NotEqual(Checksum(plain), Checksum(croatian));
        Assert.NotEqual(Checksum(croatian), Checksum(croatian with { CollationIgnoresCase = true }));
        Assert.NotEqual(Checksum(croatian), Checksum(plain with { Collation = "unicode" }));
        Assert.Equal(Checksum(plain), Checksum(new SpoMigrationColumn("n", SpoStorageType.String, true)));
    }

    [Fact]
    public void GetOperationsRunsUpEachTimeAndDoesNotAccumulate()
    {
        var migration = new Ops(m => m.DropIndex("t", "ix"));
        Assert.Single(migration.GetOperations());
        Assert.Single(migration.GetOperations());
    }

    [Fact]
    public void ACreatedTableCopiesItsInputs()
    {
        var columns = new List<SpoMigrationColumn> { new("id", SpoStorageType.Guid, false) };
        var operations = Run(m => m.CreateTable("t", columns, ["id"]));
        columns.Add(new("late", SpoStorageType.Guid, false));
        Assert.Single(operations[0].Columns);
    }

    [Fact]
    public void ARawSqlStepCopiesItsParameters()
    {
        var parameters = new Dictionary<string, object?> { ["a"] = 1 };
        var operations = Run(m => m.Sql("p", "x", parameters));
        parameters["b"] = 2;
        Assert.Single(operations[0].Parameters);
    }

    [Fact]
    public void AnUnsupportedParameterTypeIsRejected()
    {
        Assert.Throws<ArgumentException>(() => Run(m => m.Sql("p", "x", new Dictionary<string, object?> { ["a"] = new object() })));
        Assert.Throws<ArgumentException>(() => Run(m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Int32, true) { DefaultValue = new List<int>() })));
    }

    [Fact]
    public void ANotNullColumnNeedsADefault()
    {
        Assert.Throws<ArgumentException>(() => Run(m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Int32, false))));
        Run(m => m.AddColumn("t", new SpoMigrationColumn("c", SpoStorageType.Int32, false) { DefaultValue = 0 }));
    }

    [Fact]
    public void MalformedTablesAreRejected()
    {
        var id = new SpoMigrationColumn("id", SpoStorageType.Guid, false);
        Assert.Throws<ArgumentException>(() => Run(m => m.CreateTable("t", [], ["id"])));
        Assert.Throws<ArgumentException>(() => Run(m => m.CreateTable("t", [id], [])));
        Assert.Throws<ArgumentException>(() => Run(m => m.CreateTable("t", [id], ["other"])));
        Assert.Throws<ArgumentException>(() => Run(m => m.CreateTable("t", [id, id], ["id"])));
        Assert.Throws<ArgumentException>(() => Run(m => m.CreateTable("t", [id], ["id", "id"])));
        Assert.Throws<ArgumentException>(() => Run(m => m.CreateTable("t", [id], ["id"], [new(["nope"], "u", ["id"])])));
        Assert.Throws<ArgumentException>(() => Run(m => m.CreateTable("t", [id], ["id"], [new(["id"], "u", ["a", "b"])])));
        Assert.Throws<ArgumentException>(() => Run(m => m.CreateTable("t", [id], ["id"], uniqueKeys: [["nope"]])));
        Assert.Throws<ArgumentException>(() => Run(m => m.CreateTable(" ", [id], ["id"])));
    }

    [Fact]
    public void EmptyNamesAreRejected()
    {
        Assert.Throws<ArgumentException>(() => Run(m => m.DropTable("")));
        Assert.Throws<ArgumentException>(() => Run(m => m.DropColumn("t", " ")));
        Assert.Throws<ArgumentException>(() => Run(m => m.RenameTable("t", "")));
        Assert.Throws<ArgumentException>(() => Run(m => m.CreateIndex("t", "ix", [])));
        Assert.Throws<ArgumentException>(() => Run(m => m.Sql("", "x")));
        Assert.Throws<ArgumentException>(() => Run(m => m.Sql("p", "")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("crm")]
    [InlineData(":3")]
    [InlineData("crm:")]
    [InlineData("crm:0")]
    [InlineData("crm:-1")]
    [InlineData("crm:x")]
    public void ARegistrationRejectsAMalformedDependency(string? after)
    {
        if (after is null)
        {
            Assert.Null(new SpoMigrationRegistration("a", 1, "n", new Ops(_ => { })).After);
            return;
        }
        Assert.Throws<ArgumentException>(() => new SpoMigrationRegistration("a", 1, "n", new Ops(_ => { }), after));
    }

    [Fact]
    public void ARegistrationSplitsTheDependencyAtTheLastColon()
    {
        var registration = new SpoMigrationRegistration("a", 1, "n", new Ops(_ => { }), "Acme:Crm:2026110501");
        Assert.Equal("Acme:Crm", registration.AfterStream);
        Assert.Equal(2026110501, registration.AfterVersion);
    }

    [Fact]
    public void ARegistrationRejectsEmptyValues()
    {
        var migration = new Ops(_ => { });
        Assert.Throws<ArgumentException>(() => new SpoMigrationRegistration("", 1, "n", migration));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoMigrationRegistration("a", 0, "n", migration));
        Assert.Throws<ArgumentException>(() => new SpoMigrationRegistration("a", 1, " ", migration));
        Assert.Throws<ArgumentNullException>(() => new SpoMigrationRegistration("a", 1, "n", null!));
    }
}
