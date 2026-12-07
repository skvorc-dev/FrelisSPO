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

/// <summary>The legacy lock counter on SQLite (card P1.F20.3b): a hand-written database, hostile names, refusals and the golden SQL.</summary>
public sealed class LegacyLockCounterSqliteTests
{
    private const string Columns = "\"Id\" BLOB NOT NULL, \"CreatedAt\" INTEGER, \"ModifiedAt\" INTEGER, \"LockCount\" INTEGER, " +
        "\"CreatedBy\" TEXT, \"ModifiedBy\" TEXT";

    [Fact]
    public void CheckOnlyAcceptsADatabaseWithOnlyTheLegacyColumns()
    {
        using var database = new SqliteFixture().CreateDatabase();
        database.Execute($"CREATE TABLE \"LcDoc\" ({Columns}, \"IsDeleted\" INTEGER NOT NULL, \"DeletedAt\" INTEGER, \"DeletedBy\" TEXT, \"Code\" TEXT NOT NULL, \"Number\" INTEGER NOT NULL, PRIMARY KEY (\"Id\"))");
        database.Execute($"CREATE TABLE \"LcBoth\" ({Columns}, \"DeletedMark\" INTEGER, \"Code\" TEXT NOT NULL, PRIMARY KEY (\"Id\"))");
        var model = new SpoModelBuilder().AddModule<LcModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(database.CreateProvider());

        using var space = database.OpenObjectSpace(model);
        space.CreateObject<LcBoth>().Code = "a";
        space.CommitChanges();

        Assert.Equal(1L, Convert.ToInt64(database.Scalar("SELECT count(*) FROM \"LcBoth\" WHERE \"LockCount\" = 0 AND \"DeletedMark\" IS NULL"), CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("x\"; DROP TABLE y;--")]
    [InlineData("x' OR '1'='1")]
    [InlineData("a/*b")]
    [InlineData("two words")]
    [InlineData("1st")]
    public void AHostileCounterNameOfTheModelIsRefusedWhenItIsBuiltAndNoSqlRuns(string name)
    {
        var trace = new RecordingTrace();

        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<LcPlainModule>().UseTrace(trace).UseLegacyColumns(lockCounter: name).Build(new SqliteProvider()));

        Assert.Equal("SPO1003", error.Code);
        Assert.Empty(trace.Entries);
    }

    [Fact]
    public void ACallWithoutANameOrWithAnEmptyOneIsRefused()
    {
        Assert.Throws<ArgumentNullException>(() => new SpoModelBuilder().UseLegacyColumns());
        Assert.Throws<ArgumentException>(() => new SpoModelBuilder().UseLegacyColumns(lockCounter: ""));
    }

    [Theory]
    [InlineData("en", "legacy lock counter")]
    [InlineData("de", "alten Sperrzähler")]
    [InlineData("es", "contador de bloqueo heredado")]
    [InlineData("hr", "naslijeđeni brojač zaključavanja")]
    public void AProviderThatCannotReadACounterIsRefused(string culture, string text)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<LcPlainModule>().Build(new NoLegacyProvider(new SqliteProvider())));
            Assert.Equal("SPO1504", error.Code);
            Assert.Contains(text, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void TheStatementsOfACounterClassMatchTheGoldenFiles()
    {
        using var database = new SqliteFixture().CreateDatabase();
        var trace = new RecordingTrace();
        var model = new SpoModelBuilder().AddModule<LcModule>().UseTrace(trace).Build(database.CreateProvider());
        var dialect = Frelis.SPO.Provider.SQLite.Sql.SqliteDialect.Instance;
        GoldenSql.VerifyText("legacy-counter-schema", string.Join(";\n", model.Schema.Tables.SelectMany(t => new[] { dialect.RenderCreateTable(t) }.Concat(dialect.RenderCreateIndexes(t)))),
            testFile: GoldenFolder());
        using var space = database.OpenObjectSpace(model);
        var doc = space.CreateObject<LcDoc>();
        space.CommitChanges();
        trace.Clear();

        doc.Number = 1;
        space.CommitChanges();
        var listed = new long[] { 1, 2 };
        space.Query<LcDoc>().Where(d => d.Version == 1 && listed.Contains(d.Version)).OrderBy(d => d.Version).ToList();
        space.Query<LcDoc>().Max(d => d.Version);
        space.Delete(doc);
        space.CommitChanges();
        space.Purge(space.Query<LcDoc>().OnlyDeleted().Single());
        space.CommitChanges();

        GoldenSql.VerifyText("legacy-counter-statements",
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
