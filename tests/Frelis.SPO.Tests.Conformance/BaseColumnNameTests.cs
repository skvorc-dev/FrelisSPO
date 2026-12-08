using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7d2e4a10-5b3c-4f8e-9a61-2c0b8e7d4f01")]
[SpoBaseObject(ModifiedAtColumn = "updated_at")]
public partial class Invoice : SPOBaseObject
{
    [SpoField(1)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

[SpoEntity("7d2e4a10-5b3c-4f8e-9a61-2c0b8e7d4f02")]
public partial class Ledger : SPOBaseObject
{
    [SpoField(1)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
}

public sealed class BaseColumnModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Invoice.SpoMetadata, Ledger.SpoMetadata];
}

// Two entities of one model: Invoice names ModifiedAt itself, Ledger takes the model's name (D-52).
public abstract class BaseColumnNameTests(ProviderFixture fixture) : ConformanceTests(fixture)
{

    private ISpoObjectSpace Open(SpoNamingConvention convention = SpoNamingConvention.None, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<BaseColumnModule>().UseNamingConvention(convention).UseSchemaMode(mode)
            .UseBaseObject(o => o.Column(SpoBaseColumn.ModifiedAt, "modified_at"))
            .Build(NewProvider()).OpenObjectSpace(Db);

    private List<string> Columns(string table) => [.. Db.ColumnNames(table)];

    private object? Scalar(string sql)
    {
        return Db.Scalar(sql);
    }

    private void Execute(string sql)
    {
        Db.Execute(Db.Ddl(sql));
    }

    [ConformanceFact]
    public void EachEntityStoresModifiedAtUnderItsOwnName()
    {
        using var space = Open();

        Assert.Contains("updated_at", Columns("Invoice"));
        Assert.DoesNotContain("ModifiedAt", Columns("Invoice"));
        Assert.Contains("modified_at", Columns("Ledger"));
        Assert.DoesNotContain("updated_at", Columns("Ledger"));
    }

    [ConformanceFact]
    public void TheEntityNameWinsAndTheConventionNamesTheRestUnderSnakeCase()
    {
        using var space = Open(SpoNamingConvention.SnakeCase);

        Assert.Equal(["id", "created_at", "updated_at", "is_deleted", "deleted_at", "version", "created_by", "modified_by", "deleted_by", "number"], Columns("Invoice"));
        Assert.Equal(["id", "created_at", "modified_at", "is_deleted", "deleted_at", "version", "created_by", "modified_by", "deleted_by", "note"], Columns("Ledger"));
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsHandWrittenTablesWithTheRenamedColumns()
    {
        Execute("""
            CREATE TABLE "Invoice" ("Id" BLOB NOT NULL, "CreatedAt" TICKS NOT NULL, "updated_at" TICKS NOT NULL,
            "IsDeleted" BOOL NOT NULL, "DeletedAt" TICKS, "Version" INTEGER NOT NULL, "CreatedBy" TEXT250, "ModifiedBy" TEXT250, "DeletedBy" TEXT250, "Number" TEXT NOT NULL, PRIMARY KEY ("Id"))
            """);
        Execute("""
            CREATE TABLE "Ledger" ("Id" BLOB NOT NULL, "CreatedAt" TICKS NOT NULL, "modified_at" TICKS NOT NULL,
            "IsDeleted" BOOL NOT NULL, "DeletedAt" TICKS, "Version" INTEGER NOT NULL, "CreatedBy" TEXT250, "ModifiedBy" TEXT250, "DeletedBy" TEXT250, "Note" TEXT NOT NULL, PRIMARY KEY ("Id"))
            """);

        using var space = Open(mode: SpoSchemaMode.CheckOnly);
        Assert.Empty(space.Query<Invoice>().ToList());
    }

    [ConformanceFact]
    public void CheckOnlyRejectsTheDefaultNameWhereTheRenamedColumnIsSet()
    {
        Execute("""
            CREATE TABLE "Invoice" ("Id" BLOB NOT NULL, "CreatedAt" TICKS NOT NULL, "ModifiedAt" TICKS NOT NULL,
            "IsDeleted" BOOL NOT NULL, "DeletedAt" TICKS, "Version" INTEGER NOT NULL, "CreatedBy" TEXT250, "ModifiedBy" TEXT250, "DeletedBy" TEXT250, "Number" TEXT NOT NULL, PRIMARY KEY ("Id"))
            """);

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(mode: SpoSchemaMode.CheckOnly));
        Assert.Equal(SpoSchemaMismatchKind.MissingColumn, ex.Kind);
        Assert.Equal("updated_at", ex.Column);
    }

    [ConformanceFact]
    public void SoftDeleteAndVersionCheckWorkOnRenamedColumns()
    {
        Guid id;
        using (var first = Open())
        {
            var invoice = first.CreateObject<Invoice>();
            invoice.Number = "A-1";
            first.CommitChanges();
            id = invoice.Id;
            Assert.Equal(1L, Convert.ToInt64(Scalar($"SELECT \"Version\" FROM \"Invoice\" WHERE \"Id\" = {Db.GuidLiteral(id)}")));
            Assert.NotNull(Scalar("SELECT \"updated_at\" FROM \"Invoice\""));
        }

        using var second = Open();
        using var third = Open();
        var winner = second.GetObjectByKey<Invoice>(id)!;
        var loser = third.GetObjectByKey<Invoice>(id)!;
        winner.Number = "winner";
        second.CommitChanges();

        loser.Number = "loser";
        Assert.Throws<SpoConcurrencyException>(third.CommitChanges);

        second.Delete(winner);
        second.CommitChanges();
        Assert.Equal(1L, Convert.ToInt64(Scalar("SELECT \"IsDeleted\" FROM \"Invoice\"")));
        Assert.Empty(second.Query<Invoice>().ToList());
    }

    [ConformanceFact]
    public void RenamedIdColumnBecomesThePrimaryKey()
    {
        using var space = new SpoModelBuilder().AddModule<BaseColumnModule>()
            .UseBaseObject(o => o.Column(SpoBaseColumn.Id, "invoice_id").Column(SpoBaseColumn.ModifiedAt, "modified_at"))
            .Build(NewProvider()).OpenObjectSpace(Db);

        Assert.Contains("invoice_id", Columns("Invoice"));
        Assert.Contains("invoice_id", Columns("Ledger"));
    }

    [ConformanceFact]
    public void AnInvalidBaseColumnNameFailsActivation()
    {
        var builder = new SpoModelBuilder().AddModule<BaseColumnModule>()
            .UseBaseObject(o => o.Column(SpoBaseColumn.CreatedAt, "x\"; DROP TABLE \"Ledger\"; --"));

        var ex = Assert.Throws<SpoModelException>(() => builder.Build(NewProvider()));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [ConformanceFact]
    public void ABaseColumnNamedLikeAnOwnPropertyFailsActivation()
    {
        var builder = new SpoModelBuilder().AddModule<BaseColumnModule>()
            .UseBaseObject(o => o.Column(SpoBaseColumn.CreatedAt, "Note"));

        var ex = Assert.Throws<SpoModelException>(() => builder.Build(NewProvider()));
        Assert.Equal(SpoModelException.DuplicateColumnName, ex.Code);
    }

    [ConformanceFact]
    public void AnEmptyBaseColumnNameIsRejectedWhenSet()
    {
        Assert.Throws<ArgumentException>(() => new SpoBaseObjectOptions().Column(SpoBaseColumn.Id, " "));
    }
}
