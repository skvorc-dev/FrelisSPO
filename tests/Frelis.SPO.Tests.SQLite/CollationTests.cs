using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Text;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Schema;
using Frelis.SPO.Provider.SQLite.Sql;
using Frelis.SPO.Provider.SQLite.Text;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>A word in the Croatian alphabet, in the Unicode order, and a code unique whatever its case.</summary>
[SpoEntity("5b0c7e2d-91a4-4f3e-8c6d-2e7f1a9b4c31")]
[SpoIndex(nameof(Code), Unique = true)]
[SpoIndex(nameof(Word))]
public partial class CoWord : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)][SpoCollation("hr-HR")] public string Word { get => field; set => SetPropertyValue(nameof(Word), ref field, value); } = "";
    [SpoField(2)][SpoCollation(SpoCollationAttribute.Unicode)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(3), SpoMaxLength(50)][SpoCollation("hr-HR", IgnoreCase = true)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(4)][SpoCollation(SpoCollationAttribute.Unicode)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
}

public sealed class CoWordModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CoWord.SpoMetadata];
}

[SpoEntity("7c1d8f3e-a2b5-4a4f-9d7e-3f8a2b0c5d42")]
public partial class CoUnknown : SPOLiteObject<int>
{
    [SpoField(1)][SpoCollation("xx-NOPE")] public string Word { get => field; set => SetPropertyValue(nameof(Word), ref field, value); } = "";
}

public sealed class CoUnknownModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CoUnknown.SpoMetadata];
}

[SpoEntity("8d2e9a4f-b3c6-4b5a-8e8f-4a9b3c1d6e53")]
public partial class CoNumber : SPOLiteObject<int>
{
    [SpoField(1)][SpoCollation(SpoCollationAttribute.Unicode)] public int Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }
}

public sealed class CoNumberModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CoNumber.SpoMetadata];
}

/// <summary>Culture collations and Unicode case on SQLite (D-154, card P1.F18.12).</summary>
public sealed class CollationTests : IDisposable
{
    private readonly SqliteDatabase db = new();

    private SpoModel Model(SqliteProvider? provider = null, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) =>
        new SpoModelBuilder().AddModule<CoWordModule>().UseSchemaMode(mode).Build(provider ?? new SqliteProvider());

    private ISpoObjectSpace Open(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) => db.OpenObjectSpace(Model(mode: mode));

    public void Dispose() => db.Dispose();

    private void Add(params string[] words)
    {
        using var space = Open();
        var i = 0;
        foreach (var word in words)
        {
            var item = space.CreateObject<CoWord>();
            item.Word = word;
            item.Title = word;
            item.Code = "code-" + i++.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        space.CommitChanges();
    }

    [Fact]
    public void CroatianOrderPutsTheLettersWithDiacriticsAndDzAfterTheirBaseLetters()
    {
        Add("ž", "z", "š", "s", "đ", "dž", "d", "ć", "č", "c");

        using var space = Open();
        var order = space.Query<CoWord>().OrderBy(x => x.Word).Select(x => x.Word).ToList();

        Assert.Equal(["c", "č", "ć", "d", "dž", "đ", "s", "š", "z", "ž"], order);
    }

    [Fact]
    public void TheUnicodeCollationSortsLettersWithDiacriticsAsVariantsOfTheirBaseLetters()
    {
        Add("Zorro", "Čarobnjak", "Dune", "cesta");

        using var space = Open();
        var order = space.Query<CoWord>().OrderBy(x => x.Title).Select(x => x.Title).ToList();

        Assert.Equal(["Čarobnjak", "cesta", "Dune", "Zorro"], order);
    }

    [Fact]
    public void TheUnicodeCollationIsATotalOrderThatTellsCaseApartAndGivesTheSameOrderEveryTime()
    {
        string[] words = ["b", "A", "a", "B", "á", "Á"];
        Add(words);

        using var space = Open();
        var first = space.Query<CoWord>().OrderBy(x => x.Title).Select(x => x.Title).ToList();
        var second = space.Query<CoWord>().OrderByDescending(x => x.Title).Select(x => x.Title).ToList();
        var inMemory = words.Order(Comparer<string>.Create(TextCollation.TryResolve("unicode", false, false)!.Comparison)).ToList();

        Assert.Equal(inMemory, first);
        Assert.Equal(Enumerable.Reverse(first), second);
        Assert.Equal(6, space.Query<CoWord>().Count(x => x.Title == "a" || x.Title == "A" || x.Title == "á" || x.Title == "Á" || x.Title == "b" || x.Title == "B"));
        Assert.Single(space.Query<CoWord>().Where(x => x.Title == "a"));
    }

    [Fact]
    public void AUniqueIndexThatIgnoresCaseRefusesTheSameWordInLowerCase()
    {
        using (var space = Open())
        {
            space.CreateObject<CoWord>().Code = "ČOKOLADA";
            space.CommitChanges();
        }

        using var again = Open();
        again.CreateObject<CoWord>().Code = "čokolada";
        Assert.Throws<SpoUniqueViolationException>(() => again.CommitChanges());
    }

    [Fact]
    public void EqualityOnAColumnThatIgnoresCaseFindsTheWordInAnyCase()
    {
        using (var space = Open())
        {
            space.CreateObject<CoWord>().Code = "ČOKOLADA";
            space.CommitChanges();
        }

        using var read = Open();
        Assert.Equal("ČOKOLADA", read.Query<CoWord>().Single(x => x.Code == "čokolada").Code);
        Assert.Equal(0, read.Query<CoWord>().Count(x => x.Code == "cokolada"));
    }

    [Fact]
    public void TheTableDeclaresEachCollationOnItsColumn()
    {
        Add("a");

        var sql = (string)db.Scalar("SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'CoWord'")!;

        Assert.Contains("\"Word\" TEXT NOT NULL COLLATE \"spo_hr_hr\"", sql, StringComparison.Ordinal);
        Assert.Contains("\"Title\" TEXT NOT NULL COLLATE \"spo_unicode\"", sql, StringComparison.Ordinal);
        Assert.Contains("\"Code\" TEXT NOT NULL COLLATE \"spo_hr_hr_ci\"", sql, StringComparison.Ordinal);
        Assert.Contains("\"Note\" TEXT COLLATE \"spo_unicode\"", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void CreatingTheSchemaRecordsTheVersionOfEachUsedCollation()
    {
        Add("a");

        Assert.Equal(TextCollation.TryResolve("hr-HR", false, false)!.Version,
            db.Scalar("SELECT version FROM spo_collations WHERE name = 'spo_hr_hr'"));
        Assert.Equal(3L, db.Scalar("SELECT count(*) FROM spo_collations"));
    }

    [Fact]
    public void CheckOnlyAcceptsTheDatabaseItCreated()
    {
        Add("a");

        using var space = Open(SpoSchemaMode.CheckOnly);
        Assert.Single(space.Query<CoWord>().ToList());
    }

    [Fact]
    public void CheckOnlyReportsAColumnWithoutItsDeclaredCollation()
    {
        var provider = new SqliteProvider();
        using var connection = provider.Open(db.ConnectionString);
        var table = new SchemaTable("T", [new("Id", SpoStorageType.Int64, false), new("Name", SpoStorageType.String, false) { Collation = "unicode" },
            new("Code", SpoStorageType.String, false) { Collation = "unicode", CollationIgnoresCase = true }], ["Id"]);
        Run(connection, "CREATE TABLE \"T\" (\"Id\" INTEGER NOT NULL, \"Name\" TEXT NOT NULL, \"Code\" TEXT NOT NULL COLLATE spo_unicode, PRIMARY KEY (\"Id\"))");

        var failure = Assert.Throws<SpoSchemaMismatchException>(() => SqliteSchemaInitializer.EnsureSchema(connection, new SchemaModel([table]), SpoSchemaMode.CheckOnly));

        Assert.Equal(["Name", "Code"], failure.Differences.Where(d => d.Kind == SpoSchemaMismatchKind.ColumnDiffers).Select(d => d.Column));
    }

    [Fact]
    public void AColumnWithAFrankenSpoCollationTheModelDoesNotDeclareIsADifference()
    {
        var provider = new SqliteProvider();
        using var connection = provider.Open(db.ConnectionString);
        var table = new SchemaTable("T", [new("Id", SpoStorageType.Int64, false), new("Name", SpoStorageType.String, false)], ["Id"]);
        Run(connection, "CREATE TABLE \"T\" (\"Id\" INTEGER NOT NULL, \"Name\" TEXT NOT NULL COLLATE spo_unicode, PRIMARY KEY (\"Id\"))");

        var failure = Assert.Throws<SpoSchemaMismatchException>(() => SqliteSchemaInitializer.EnsureSchema(connection, new SchemaModel([table]), SpoSchemaMode.CheckOnly));

        Assert.Equal(SpoSchemaMismatchKind.ColumnDiffers, failure.Kind);
        Assert.Equal("Name", failure.Column);
    }

    [Fact]
    public void AnotherCollationTheApplicationGaveAColumnOfItsOwnIsLeftAlone()
    {
        var provider = new SqliteProvider();
        using var connection = provider.Open(db.ConnectionString);
        var table = new SchemaTable("T", [new("Id", SpoStorageType.Int64, false), new("Name", SpoStorageType.String, false)], ["Id"]);
        Run(connection, "CREATE TABLE \"T\" (\"Id\" INTEGER NOT NULL, \"Name\" TEXT NOT NULL COLLATE NOCASE, PRIMARY KEY (\"Id\"))");

        SqliteSchemaInitializer.EnsureSchema(connection, new SchemaModel([table]), SpoSchemaMode.CheckOnly);
    }

    // An index built while "spo_unicode" meant byte order, as if the collation data had changed since the database was written.
    private (SqliteProvider Provider, SchemaModel Model) StaleIndex()
    {
        var table = new SchemaTable("Titles", [new("Id", SpoStorageType.Int64, false), new("Title", SpoStorageType.String, false) { Collation = "unicode" }], ["Id"])
        {
            Indexes = [new SchemaIndex("ix_titles_title", ["Title"]), new SchemaIndex("ux_titles_title", ["Title", "Id"], isUnique: true)],
        };
        using (var stale = new SqliteConnection(db.ConnectionString))
        {
            stale.Open();
            stale.CreateCollation("spo_unicode", string.CompareOrdinal);
            Run(stale, SqliteDialect.Instance.RenderCreateTable(table));
            foreach (var index in SqliteDialect.Instance.RenderCreateIndexes(table))
                Run(stale, index);
            Run(stale, "INSERT INTO \"Titles\" VALUES (1, 'Zorro'), (2, 'Čarobnjak'), (3, 'Dune')");
            Run(stale, "CREATE TABLE spo_collations (name TEXT NOT NULL PRIMARY KEY, version TEXT NOT NULL); INSERT INTO spo_collations VALUES ('spo_unicode', 'older')");
        }
        SqliteConnection.ClearAllPools();
        return (new SqliteProvider(), new SchemaModel([table]));
    }

    [Fact]
    public void CheckOnlyReportsEachIndexOfACollationWhoseVersionChangedAndChangesNothing()
    {
        var (provider, model) = StaleIndex();
        using var connection = provider.Open(db.ConnectionString);

        var failure = Assert.Throws<SpoSchemaMismatchException>(() => SqliteSchemaInitializer.EnsureSchema(connection, model, SpoSchemaMode.CheckOnly));

        Assert.All(failure.Differences, d => Assert.Equal(SpoSchemaMismatchKind.CollationVersionChanged, d.Kind));
        Assert.Equal(["ix_titles_title", "ux_titles_title"], failure.Differences.Select(d => d.Column));
        Assert.Equal("older", db.Scalar("SELECT version FROM spo_collations"));
    }

    [Fact]
    public void ASchemaCheckThatMayWriteRebuildsTheIndexesOfACollationWhoseVersionChanged()
    {
        var (provider, model) = StaleIndex();
        using var connection = provider.Open(db.ConnectionString);

        SqliteSchemaInitializer.EnsureSchema(connection, model, SpoSchemaMode.CreateOrCheck);

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT \"Title\" FROM \"Titles\" INDEXED BY \"ix_titles_title\" ORDER BY \"Title\"";
        var titles = new List<string>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                titles.Add(reader.GetString(0));
        Assert.Equal(["Čarobnjak", "Dune", "Zorro"], titles);
        Assert.Equal(TextCollation.TryResolve("unicode", false, false)!.Version, db.Scalar("SELECT version FROM spo_collations"));
        Run(connection, "PRAGMA integrity_check");
        SqliteSchemaInitializer.EnsureSchema(connection, model, SpoSchemaMode.CheckOnly);
    }

    [Fact]
    public void AMissingVersionRecordCountsAsAChangedVersion()
    {
        var (provider, model) = StaleIndex();
        db.Execute("DROP TABLE spo_collations");
        using var connection = provider.Open(db.ConnectionString);

        var failure = Assert.Throws<SpoSchemaMismatchException>(() => SqliteSchemaInitializer.EnsureSchema(connection, model, SpoSchemaMode.CheckOnly));
        Assert.Equal(SpoSchemaMismatchKind.CollationVersionChanged, failure.Kind);

        SqliteSchemaInitializer.EnsureSchema(connection, model, SpoSchemaMode.CreateOrCheck);
        SqliteSchemaInitializer.EnsureSchema(connection, model, SpoSchemaMode.CheckOnly);
    }

    [Fact]
    public void InvariantGlobalizationWithACollationIsRefusedAtActivation()
    {
        var provider = new SqliteProvider { InvariantGlobalizationForTest = true };

        var error = Assert.Throws<SpoModelException>(() => Model(provider));

        Assert.Equal(SpoModelException.CollationUnavailable, error.Code);
        Assert.Contains("CoWord", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownCultureIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<CoUnknownModule>().Build(new SqliteProvider()));

        Assert.Equal(SpoModelException.CollationUnavailable, error.Code);
        Assert.Contains("xx-NOPE", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACollationOnAPropertyThatIsNotTextIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<CoNumberModule>().Build(new SqliteProvider()));

        Assert.Equal(SpoModelException.UnsupportedStorageType, error.Code);
    }

    [Fact]
    public void AProviderWithoutFrankenSpoCollationsRefusesTheModel()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<CoWordModule>().Build(new NoCollationProvider()));

        Assert.Equal(SpoModelException.CollationNotSupported, error.Code);
        Assert.Contains("Other", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCaseFunctionLowerCasesEveryLetterOnEveryConnection()
    {
        using var connection = new SqliteProvider().Open(db.ConnectionString);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT spo_lower('ČOKOLADA ĐURĐICA'), lower('ČOKOLADA'), spo_lower(NULL) IS NULL";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());

        Assert.Equal("čokolada đurđica", reader.GetString(0));
        Assert.Equal("Čokolada", reader.GetString(1)); // SQLite's own lower() folds ASCII letters only
        Assert.Equal(1L, reader.GetInt64(2));
    }

    [Fact]
    public void AnApplicationConnectionGetsTheCollationsBeforeItsFirstUse()
    {
        Add("č", "c", "ć");
        var model = Model(mode: SpoSchemaMode.CheckOnly);
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();

        using var space = model.OpenObjectSpace(connection);

        Assert.Equal(["c", "č", "ć"], space.Query<CoWord>().OrderBy(x => x.Word).Select(x => x.Word).ToList());
    }

    private static void Run(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class NoCollationProvider : ISpoProvider
    {
        public string Name => "Other";

        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>(Enum.GetValues<SpoCapability>());

        public int MaxIdentifierLength => 63;

        public int MaxParameters => 1000;

        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
    }
}
