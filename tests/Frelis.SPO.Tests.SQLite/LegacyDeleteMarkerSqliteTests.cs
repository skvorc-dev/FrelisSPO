using System.Globalization;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The legacy delete marker on SQLite (card P1.F20.3a): a hand-written database, hostile names, refusals and the golden SQL.</summary>
public sealed class LegacyDeleteMarkerSqliteTests
{
    private const string Columns = "\"Id\" BLOB NOT NULL, \"CreatedAt\" INTEGER, \"ModifiedAt\" INTEGER, \"Version\" INTEGER NOT NULL, " +
        "\"CreatedBy\" TEXT, \"ModifiedBy\" TEXT";

    [Fact]
    public void CheckOnlyAcceptsADatabaseWithOnlyTheMarkerColumn()
    {
        using var database = new SqliteFixture().CreateDatabase();
        database.Execute($"CREATE TABLE \"LmFolder\" ({Columns}, \"DeletedMark\" INTEGER, \"Code\" TEXT NOT NULL, PRIMARY KEY (\"Id\"))");
        database.Execute("CREATE UNIQUE INDEX \"ux_LmFolder_Code\" ON \"LmFolder\" (\"Code\") WHERE \"DeletedMark\" IS NULL");
        database.Execute($"CREATE TABLE \"LmPage\" ({Columns}, \"DeletedMark\" INTEGER, \"Folder\" BLOB, \"Number\" INTEGER NOT NULL, PRIMARY KEY (\"Id\"))");
        database.Execute("CREATE INDEX \"ix_LmPage_Folder\" ON \"LmPage\" (\"Folder\")");
        var model = new SpoModelBuilder().AddModule<LmModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(database.CreateProvider());

        using var space = database.OpenObjectSpace(model);
        space.CreateObject<LmFolder>().Code = "a";
        space.CommitChanges();

        Assert.Equal(1L, Convert.ToInt64(database.Scalar("SELECT count(*) FROM \"LmFolder\" WHERE \"DeletedMark\" IS NULL"), CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("x\"; DROP TABLE y;--")]
    [InlineData("x' OR '1'='1")]
    [InlineData("a/*b")]
    [InlineData("two words")]
    [InlineData("1st")]
    public void AHostileMarkerNameOfTheModelIsRefusedWhenItIsBuiltAndNoSqlRuns(string name)
    {
        var trace = new RecordingTrace();

        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<LmPlainModule>().UseTrace(trace).UseLegacyColumns(name).Build(new SqliteProvider()));

        Assert.Equal("SPO1003", error.Code);
        Assert.Empty(trace.Entries);
    }

    [Theory]
    [InlineData("en", "legacy delete marker")]
    [InlineData("de", "alte Löschmarke")]
    [InlineData("es", "marca de borrado heredada")]
    [InlineData("hr", "naslijeđenu oznaku brisanja")]
    public void AProviderThatCannotReadAMarkerIsRefused(string culture, string text)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<LmModule>().Build(new NoLegacyProvider(new SqliteProvider())));
            Assert.Equal("SPO1502", error.Code);
            Assert.Contains(text, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void TheStatementsOfAMarkerClassMatchTheGoldenFiles()
    {
        using var database = new SqliteFixture().CreateDatabase();
        var trace = new RecordingTrace();
        var model = new SpoModelBuilder().AddModule<LmModule>().UseTrace(trace).Build(database.CreateProvider());
        var dialect = Frelis.SPO.Provider.SQLite.Sql.SqliteDialect.Instance;
        GoldenSql.VerifyText("legacy-marker-schema", string.Join(";\n", model.Schema.Tables.SelectMany(t => new[] { dialect.RenderCreateTable(t) }.Concat(dialect.RenderCreateIndexes(t)))),
            testFile: GoldenFolder());
        using var space = database.OpenObjectSpace(model);
        var folder = space.CreateObject<LmFolder>();
        space.CommitChanges();
        trace.Clear();

        space.Query<LmFolder>().ToList();
        space.Query<LmFolder>().OnlyDeleted().ToList();
        space.Query<LmFolder>().IncludeDeleted().Where(f => f.IsDeleted == true).ToList();
        space.Delete(folder);
        space.CommitChanges();
        space.Restore(space.Query<LmFolder>().OnlyDeleted().Single());
        space.CommitChanges();
        var again = space.Query<LmFolder>().Single();
        space.Delete(again);
        space.Purge(again);
        space.CommitChanges();

        GoldenSql.VerifyText("legacy-marker-statements",
            string.Join("\n", trace.Entries.Where(static e => e.Id == SpoTraceEvent.CommandStart).Select(static e => e.Command!.Sql)), testFile: GoldenFolder());
    }

    private static string GoldenFolder([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "Golden", "x.cs");

    private sealed class NoLegacyProvider(ISpoProvider inner) : ISpoProvider
    {
        public string Name => inner.Name;

        public IReadOnlySet<SpoCapability> Capabilities => inner.Capabilities;

        public int MaxIdentifierLength => inner.MaxIdentifierLength;

        public int MaxParameters => inner.MaxParameters;

        public ISpoConnection Open(string connectionString) => inner.Open(connectionString);
    }
}
