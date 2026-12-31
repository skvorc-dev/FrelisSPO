using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The index on <c>Tag</c> is on a text column with a declared length, which every provider can index (SQL Server needs the length, SPO1122).</summary>
[SpoIndex(nameof(Tag))]
[SpoEntity("7d2f3a41-2b3c-4d5e-9f60-6a7b8c9d0e01")]
public partial class MlNote : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(5)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(3)] public string? Tag { get => field; set => SetPropertyValue(nameof(Tag), ref field, value); }
    [SpoField(3)] public string Free { get => field; set => SetPropertyValue(nameof(Free), ref field, value); } = "";
}

/// <summary>A class with a string key of a declared length.</summary>
[SpoMaxLength(8)]
[SpoEntity("7d2f3a41-2b3c-4d5e-9f60-6a7b8c9d0e02")]
public partial class MlShelf : SPOLiteObject<string>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("7d2f3a41-2b3c-4d5e-9f60-6a7b8c9d0e03")]
public partial class MlBook : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("MlBook-Shelf")] public partial MlShelf? Shelf { get; set; }
}

public sealed class MaxLengthModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MlNote.SpoMetadata, MlShelf.SpoMetadata, MlBook.SpoMetadata];
}

/// <summary>
/// Declared string length (<c>[SpoMaxLength]</c>, card P1.F8.8, D-130): the value check before a commit writes, the bounded column
/// where the database has one, the key and its references, queries, the schema check and the length-change migration.
/// </summary>
public abstract class MaxLengthTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace _trace = new();

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private SpoModelBuilder Builder() => new SpoModelBuilder().AddModule<MaxLengthModule>().UseTrace(_trace);

    private SpoModel Model(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) => Builder().UseSchemaMode(mode).Build(NewProvider());

    // Whether the database has a bounded text type; SQLite keeps TEXT and relies on the value check.
    private bool Bounded => NewProvider().Name != "SQLite";

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), System.Globalization.CultureInfo.InvariantCulture);

    private void AssertNoStatement() => Assert.DoesNotContain(_trace.Entries, e => e.Command is not null);

    private static void AssertTooLong(SpoValueException error, string table, string column, int limit, string value)
    {
        Assert.Equal(("SPO1077", SpoValueException.TextTooLongCode, table, column), (error.Code, error.Code, error.Table, error.Column));
        Assert.Contains(limit.ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void TheSchemaModelCarriesTheLengthOfPropertiesKeysReferencesAndNothingElse()
    {
        var schema = Model().Schema;
        int? Length(string table, string column) => schema.Tables.Single(t => t.Name == table).Columns.Single(c => c.Name == column).MaxLength;

        Assert.Equal((5, 3, null), (Length("MlNote", "Code"), Length("MlNote", "Tag"), Length("MlNote", "Free")));
        // The audit "by" columns declare their fixed 250 characters through the same field.
        Assert.Equal((250, 250, 250), (Length("MlNote", "CreatedBy"), Length("MlNote", "ModifiedBy"), Length("MlNote", "DeletedBy")));
        Assert.Equal((8, null), (Length("MlShelf", "Id"), Length("MlShelf", "Name")));
        Assert.Equal(8, Length("MlBook", "Shelf"));
    }

    [ConformanceFact]
    public void TheDatabaseColumnIsBoundedWhereTheDatabaseHasABoundedTextType()
    {
        Open(Model()).Dispose();

        Assert.Equal(Bounded ? 5 : null, Db.ColumnLength("MlNote", "Code"));
        Assert.Equal(Bounded ? 3 : null, Db.ColumnLength("MlNote", "Tag"));
        Assert.Equal(Bounded ? 8 : null, Db.ColumnLength("MlShelf", "Id"));
        Assert.Equal(Bounded ? 8 : null, Db.ColumnLength("MlBook", "Shelf"));
        Assert.Equal(Bounded ? 250 : null, Db.ColumnLength("MlNote", "CreatedBy"));
        Assert.Null(Db.ColumnLength("MlNote", "Free"));
        Assert.Equal("TEXT", Db.ColumnType("MlNote", "Code"));
        // The text column with a length is indexed on every provider.
        Assert.Contains("ix_MlNote_Tag", Db.QueryPlan("SELECT \"Id\" FROM \"MlNote\" WHERE \"Tag\" = 'abc'"), StringComparison.Ordinal);
        // Reopening checks the created schema against the model, in both modes.
        Open(Model()).Dispose();
        Open(Model(SpoSchemaMode.CheckOnly)).Dispose();
    }

    [ConformanceFact]
    public void AValueOfExactlyTheLengthSavesAndOneMoreFailsBeforeAnyStatementOnInsert()
    {
        var model = Model();
        using var space = Open(model);
        var exact = space.CreateObject<MlNote>();
        (exact.Code, exact.Tag) = ("abcde", "xyz");
        space.CommitChanges();
        Assert.Equal(1L, Count("MlNote"));

        var longer = space.CreateObject<MlNote>();
        longer.Code = "abcdef";
        _trace.Clear();
        var error = Assert.Throws<SpoValueException>(() => space.CommitChanges());

        AssertTooLong(error, "MlNote", "Code", 5, "abcdef");
        AssertNoStatement();
        Assert.Equal(1L, Count("MlNote"));
        // The object is as it was: still new, with its value.
        Assert.True(space.IsNewObject(longer));
        Assert.Equal("abcdef", longer.Code);

        longer.Code = "abcd";
        space.CommitChanges();
        Assert.Equal(2L, Count("MlNote"));
    }

    [ConformanceFact]
    public void OneMoreThanTheLengthFailsBeforeAnyStatementOnUpdateAndTheObjectKeepsItsValueAndChange()
    {
        var model = Model();
        Guid id;
        using (var seed = Open(model))
        {
            var note = seed.CreateObject<MlNote>();
            (note.Code, note.Tag, note.Free) = ("abc", null, new string('f', 600));
            seed.CommitChanges();
            id = note.Id;
        }

        using var space = Open(model);
        var loaded = space.GetObjectByKey<MlNote>(id)!;
        loaded.Tag = "wxyz";
        _trace.Clear();
        var error = Assert.Throws<SpoValueException>(() => space.CommitChanges());

        AssertTooLong(error, "MlNote", "Tag", 3, "wxyz");
        AssertNoStatement();
        Assert.True(space.IsModifiedObject(loaded));
        Assert.Equal("wxyz", loaded.Tag);

        // A property without a declared length takes any length, and the corrected value saves.
        (loaded.Tag, loaded.Free) = ("wxy", new string('g', 5000));
        space.CommitChanges();
        using var check = Open(model);
        var saved = check.GetObjectByKey<MlNote>(id)!;
        Assert.Equal(("abc", "wxy", 5000), (saved.Code, saved.Tag, saved.Free.Length));
    }

    [ConformanceFact]
    public void TheLengthIsCountedInUtf16UnitsAndSuchAValueStillFitsTheColumn()
    {
        var model = Model();
        using var space = Open(model);
        // U+1F600 is two UTF-16 units and one character: "😀a" counts 3, "😀😀" counts 4.
        var fits = space.CreateObject<MlNote>();
        (fits.Code, fits.Tag) = ("\U0001F600\U0001F600x", "\U0001F600a");
        space.CommitChanges();

        var tooLong = space.CreateObject<MlNote>();
        (tooLong.Code, tooLong.Tag) = ("ok", "\U0001F600\U0001F600");
        AssertTooLong(Assert.Throws<SpoValueException>(() => space.CommitChanges()), "MlNote", "Tag", 3, "\U0001F600");

        using var check = Open(model);
        var saved = check.Query<MlNote>().Single();
        Assert.Equal(("\U0001F600\U0001F600x", "\U0001F600a"), (saved.Code, saved.Tag));
    }

    [ConformanceFact]
    public void AStringKeyHasItsDeclaredLengthAndALongerKeyIsRefusedAtCreateObject()
    {
        var model = Model();
        using var space = Open(model);
        var shelf = space.CreateObject<MlShelf>("12345678");
        shelf.Name = "top";
        space.CreateObject<MlBook>().Shelf = shelf;
        space.CommitChanges();

        _trace.Clear();
        var error = Assert.Throws<SpoValueException>(() => space.CreateObject<MlShelf>("123456789"));
        AssertTooLong(error, "MlShelf", "Id", 8, "123456789");
        AssertNoStatement();
        Assert.Empty(space.ModifiedObjects);

        using var check = Open(model);
        Assert.Equal("12345678", check.Query<MlBook>().Include(b => b.Shelf).Single().Shelf!.Id);
    }

    [ConformanceFact]
    public void ALongerConstantInAQueryOrALongerKeyInALookupFindsNothing()
    {
        var model = Model();
        using (var seed = Open(model))
        {
            seed.CreateObject<MlNote>().Code = "abcde";
            seed.CreateObject<MlShelf>("12345678").Name = "top";
            seed.CommitChanges();
        }

        using var space = Open(model);
        // A search box must not throw: a longer constant is compared as it is and matches no row, also not the row it starts with.
        Assert.Empty(space.Query<MlNote>().Where(n => n.Code == "abcdefgh").ToList());
        Assert.Single(space.Query<MlNote>().Where(n => n.Code != "abcdefgh").ToList());
        Assert.Single(space.Query<MlNote>().Where(n => n.Code.StartsWith("abc")).ToList());
        Assert.Single(space.Query<MlNote>().Where(n => n.Code.Contains("bcd")).ToList());
        Assert.Null(space.GetObjectByKey<MlShelf>("123456789"));
        Assert.Null(space.FindObject<MlShelf>(s => s.Id == "12345678 and more"));
        Assert.NotNull(space.GetObjectByKey<MlShelf>("12345678"));
    }

    // ---- the schema check and the length-change migration ----

    private static SpoMigrationColumn Code(int? length) => new("Code", SpoStorageType.String, false) { MaxLength = length };

    [ConformanceFact]
    public void CheckOnlyReportsAColumnWhoseLengthDiffersWhereTheDatabaseHasOne()
    {
        Open(Model()).Dispose();
        // Widening runs as it is.
        Db.ApplyOperations(new Ops(m => m.ChangeMaxLength("MlNote", Code(9), previousMaxLength: 5)).GetOperations());
        Assert.Equal(Bounded ? 9 : null, Db.ColumnLength("MlNote", "Code"));

        if (!Bounded)
        {
            // SQLite stores text without a length: the schema is unchanged and still matches.
            Open(Model(SpoSchemaMode.CheckOnly)).Dispose();
            return;
        }
        var error = Assert.Throws<SpoSchemaMismatchException>(() => Open(Model(SpoSchemaMode.CheckOnly)).Dispose());
        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, "MlNote", "Code")], error.Differences);
    }

    [ConformanceFact]
    public void CheckOnlyReportsModelDriftAndLeavesTheEditedSchemaAndRowsIntact()
    {
        using (var seed = Open(Model()))
        {
            var note = seed.CreateObject<MlNote>();
            (note.Code, note.Tag) = ("abcde", "xyz");
            seed.CommitChanges();
        }

        Db.ApplyOperations(new Ops(m => m.DropIndex("MlNote", "ix_MlNote_Tag")
            .ChangeMaxLength("MlNote", Code(9), previousMaxLength: 5)).GetOperations());
        Db.Execute(Db.Ddl("CREATE TABLE \"Unrelated\" (\"Marker\" TEXT NOT NULL)"));
        Db.Execute("INSERT INTO \"Unrelated\" (\"Marker\") VALUES ('keep')");
        var schema = Db.SchemaFingerprint();

        var error = Assert.Throws<SpoSchemaMismatchException>(() => Open(Model(SpoSchemaMode.CheckOnly)).Dispose());
        Assert.Equal("SPO1004", error.Code);
        (SpoSchemaMismatchKind Kind, string Table, string? Column, string? Index)[] expected = Bounded
            ? [(SpoSchemaMismatchKind.ColumnDiffers, "MlNote", "Code", null), (SpoSchemaMismatchKind.MissingIndex, "MlNote", null, "ix_MlNote_Tag")]
            : [(SpoSchemaMismatchKind.MissingIndex, "MlNote", null, "ix_MlNote_Tag")];
        Assert.Equal(expected, error.Differences.Select(d => (d.Kind, d.Table, d.Column, d.Index)));

        Assert.Equal(schema, Db.SchemaFingerprint());
        Assert.Equal(Bounded ? 9 : null, Db.ColumnLength("MlNote", "Code"));
        Assert.Equal(1L, Count("MlNote"));
        Assert.Equal(1L, Count("Unrelated"));
        Assert.Equal("abcde", Db.Scalar("SELECT \"Code\" FROM \"MlNote\""));
        Assert.Equal("keep", Db.Scalar("SELECT \"Marker\" FROM \"Unrelated\""));
    }

    [ConformanceFact]
    public void NarrowingNeedsAllowDataLossAndThenFailsClosedOnALongerStoredValue()
    {
        var model = Model();
        using (var seed = Open(model))
        {
            seed.CreateObject<MlNote>().Code = "abcde";
            seed.CommitChanges();
        }

        // Without AllowDataLoss the migration is refused when the model is built.
        SpoMigrationRegistration Narrow(bool allow) => new("app", 1, "M1", new Ops(m => m.ChangeMaxLength("MlNote", Code(3), previousMaxLength: 5)), null, allow);
        Assert.Equal(SpoModelException.MigrationDataLossNotAllowed,
            Assert.Throws<SpoModelException>(() => Builder().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Narrow(false)]).Build(NewProvider())).Code);
        Builder().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Narrow(true)]).Build(NewProvider());

        // With it, a stored text that is longer stops the change: nothing is altered, no row is cut, and no value is in the error.
        var error = Assert.ThrowsAny<Exception>(() => Db.ApplyOperations(new Ops(m => m.ChangeMaxLength("MlNote", Code(3), previousMaxLength: 5)).GetOperations()));
        Assert.DoesNotContain("abcde", error.Message, StringComparison.Ordinal);
        Assert.Equal(Bounded ? 5 : null, Db.ColumnLength("MlNote", "Code"));
        Assert.Equal("abcde", Db.Scalar("SELECT \"Code\" FROM \"MlNote\""));

        // Once the data fits, the same change runs.
        Db.Execute("UPDATE \"MlNote\" SET \"Code\" = 'abc'");
        Db.ApplyOperations(new Ops(m => m.ChangeMaxLength("MlNote", Code(3), previousMaxLength: 5)).GetOperations());
        Assert.Equal(Bounded ? 3 : null, Db.ColumnLength("MlNote", "Code"));
        // Taking the length away is a widening too.
        Db.ApplyOperations(new Ops(m => m.ChangeMaxLength("MlNote", Code(null), previousMaxLength: 3)).GetOperations());
        Assert.Null(Db.ColumnLength("MlNote", "Code"));
    }

    private static Action<SpoMigrationBuilder> CreateTable(SpoModel model, string name) => m =>
    {
        var table = model.Schema.Tables.Single(t => t.Name == name);
        m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
        {
            MaxLength = c.MaxLength,
            Format = c.StorageType switch
            {
                SpoStorageType.Guid => c.GuidFormat.ToString(),
                SpoStorageType.DateTime => c.DateTimeFormat.ToString(),
                _ => null,
            },
        }), table.PrimaryKey,
            table.ForeignKeys.Select(k => new SpoMigrationForeignKey(k.Columns, k.ReferencedTable, k.ReferencedColumns)));
        foreach (var index in table.Indexes)
            m.CreateIndex(table.Name, index.Name, index.Columns);
    };

    private string? Source => NewProvider().HasConnectionSource ? null : Db.ConnectionString;

    [ConformanceFact]
    public void AMigrationThatCreatesBoundedColumnsReplaysToTheModelAndOneWithoutTheLengthDoesNot()
    {
        var plain = Model();
        SpoModel Migrated(Func<SpoMigrationBuilder, SpoMigrationBuilder> last) => Builder().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(
        [
            new SpoMigrationRegistration("app", 1, "M1", new Ops(m =>
            {
                CreateTable(plain, "MlShelf")(m);
                CreateTable(plain, "MlBook")(m);
                // The note is created with a shorter code and gets its length in the next step.
                var note = plain.Schema.Tables.Single(t => t.Name == "MlNote");
                m.CreateTable("MlNote", note.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
                {
                    MaxLength = c.Name == "Code" ? 2 : c.MaxLength,
                    Format = c.StorageType switch { SpoStorageType.Guid => c.GuidFormat.ToString(), SpoStorageType.DateTime => c.DateTimeFormat.ToString(), _ => null },
                }), note.PrimaryKey);
                foreach (var index in note.Indexes)
                    m.CreateIndex("MlNote", index.Name, index.Columns);
                last(m);
            }), null, false),
        ]).Build(NewProvider());

        // First the replay that stops at the shorter length: it names the column and leaves nothing behind, so the database is
        // still empty for the replay that matches (a replay needs an empty database). SQLite has no length to compare.
        if (Bounded)
        {
            var error = Assert.Throws<SpoSchemaMismatchException>(() => SpoMigrationVerifier.ReplayMatchesModel(Migrated(m => m), Source));
            Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, "MlNote", "Code")], error.Differences);
            Assert.Empty(Db.TableNames());
        }

        SpoMigrationVerifier.ReplayMatchesModel(Migrated(m => m.ChangeMaxLength("MlNote", Code(5), previousMaxLength: 2)), Source);
    }
}
