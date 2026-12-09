using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Golden;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>Columns the database fills on SQLite (card P1.F20.6): the refusal elsewhere and the golden SQL.</summary>
public sealed class DatabaseValueSqliteTests
{
    [Theory]
    [InlineData("en", "the database fills")]
    [InlineData("de", "von der Datenbank gefüllte Spalte")]
    [InlineData("es", "rellena la base de datos")]
    [InlineData("hr", "puni baza podataka")]
    public void AProviderThatCannotLeaveAColumnOutIsRefused(string culture, string text)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<DvNoteModule>().Build(new NoValueProvider(new SqliteProvider())));
            Assert.Equal("SPO1507", error.Code);
            Assert.Contains(text, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private sealed class NoStamp : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(DvItem.Doubled) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    [Theory]
    [InlineData(false, "database-value-statements")]
    [InlineData(true, "database-value-denied-statements")]
    public void TheWritesAndReadsBackMatchTheGoldenFiles(bool denied, string name)
    {
        using var database = new SqliteFixture().CreateDatabase();
        var trace = new RecordingTrace();
        var builder = new SpoModelBuilder().AddModule<DvModule>().UseTrace(trace);
        if (denied)
            builder.UseFieldAccess(new NoStamp());
        var model = builder.Build(database.CreateProvider());
        // The created schema declares the columns plainly, so the NOT NULL one gets its default from the application's own table.
        database.Execute("CREATE TABLE \"DvItem\" (\"Id\" BLOB NOT NULL, \"Name\" TEXT NOT NULL, \"Number\" INTEGER NOT NULL, \"Stamp\" TEXT, \"Doubled\" INTEGER, " +
            "\"Touched\" INTEGER NOT NULL DEFAULT 1, PRIMARY KEY (\"Id\"))");
        using var space = database.OpenObjectSpace(model, SpoExecutionContext.Create(static b => b.UserId = "alice"));
        var item = space.CreateObject<DvItem>(Guid.CreateVersion7());
        item.Name = "a";
        trace.Clear();

        space.CommitChanges();
        item.Number = 2;
        space.CommitChanges();

        GoldenSql.VerifyText(name, string.Join("\n", trace.Entries.Where(static e => e.Id == SpoTraceEvent.CommandStart).Select(static e => e.Command!.Sql)),
            testFile: GoldenFolder());
    }

    [Fact]
    public void ReadBackUsesTheCheckedPhysicalTypeOfAnExistingColumn()
    {
        using var database = new SqliteFixture().CreateDatabase();
        database.Execute("""
            CREATE TABLE "DvUtc" (
                "Id" BLOB NOT NULL PRIMARY KEY,
                "ReceivedAt" TEXT DEFAULT '2026-12-08 17:00:00.1234567'
            )
            """);
        var model = new SpoModelBuilder().AddModule<DvUtcModule>()
            .UseSchemaMode(SpoSchemaMode.CheckOnly).Build(database.CreateProvider());
        using var space = database.OpenObjectSpace(model);
        var item = space.CreateObject<DvUtc>();
        space.CommitChanges();

        var expected = new DateTime(2026, 12, 8, 17, 0, 0, DateTimeKind.Utc).AddTicks(1234567);
        Assert.Equal(expected, item.ReceivedAt);
        Assert.Equal(DateTimeKind.Utc, item.ReceivedAt!.Value.Kind);
        Assert.Equal(item.Id, space.Query<DvUtc>().Single(x => x.ReceivedAt == expected).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadBackChecksRequiredValuesAfterTheWriteAndReadsTheOwnTable(bool fillsRequired)
    {
        using var database = new SqliteFixture().CreateDatabase();
        var model = new SpoModelBuilder().AddModule<DvHierarchyModule>().Build(database.CreateProvider());
        using var space = database.OpenObjectSpace(model);
        if (fillsRequired)
            database.Execute("""
                CREATE TRIGGER "dv_hierarchy_parent" AFTER INSERT ON "DvHierarchyRoot" BEGIN
                    UPDATE "DvHierarchyRoot" SET "Stamp" = 'parent' WHERE "Id" = new."Id";
                END
                """);
        database.Execute("""
            CREATE TRIGGER "dv_hierarchy_own" AFTER INSERT ON "DvHierarchyLeaf" BEGIN
                UPDATE "DvHierarchyLeaf" SET "Score" = 47 WHERE "Id" = new."Id";
            END
            """);

        var leaf = space.CreateObject<DvHierarchyLeaf>();
        if (fillsRequired)
        {
            space.CommitChanges();
            Assert.Equal("parent", leaf.Stamp);
            Assert.Equal(47, leaf.Score);
        }
        else
        {
            var refusal = Assert.Throws<SpoValueException>(() => space.CommitChanges());
            Assert.Equal(SpoValueException.RequiredValueNullCode, refusal.Code);
            Assert.Equal(nameof(DvHierarchyLeaf.Stamp), refusal.Column);
            Assert.Equal(0L, database.Scalar("SELECT COUNT(*) FROM \"DvHierarchyRoot\""));
        }
    }

    [Fact]
    public void ReadBackIsRestoredBeforeATransientRetry()
    {
        using var database = new SqliteFixture().CreateDatabase();
        var definition = new SpoModelBuilder().AddModule<DvNoteModule>().Define();
        var inner = database.CreateProvider();
        using (var setup = database.OpenObjectSpace(definition.Bind(inner)))
            database.Execute("""
                CREATE TRIGGER "dv_note_echo" AFTER INSERT ON "DvNote" BEGIN
                    UPDATE "DvNote" SET "Echo" = 'from trigger' WHERE "Id" = new."Id";
                END
                """);

        DvNote? first = null;
        var attempts = 0;
        var writes = 0;
        var provider = new FaultProvider(inner, () =>
        {
            if (first is not null)
            {
                attempts++;
                Assert.Null(first.Echo);
            }
        }, command =>
        {
            if (first is not null && command == "insert DvNote" && ++writes == 2)
            {
                Assert.Equal("from trigger", first.Echo);
                throw new SqliteException("test I/O failure", 10);
            }
        });
        using var layers = SpoDataLayers.Create(b => b.Default(definition, provider, database.ConnectionString,
            o => o.RetryOnTransientError(1, TimeSpan.FromMilliseconds(1))));
        using var space = layers.CreateObjectSpace();
        first = space.CreateObject<DvNote>();
        var second = space.CreateObject<DvNote>();

        space.CommitChanges();

        Assert.Equal(2, attempts);
        Assert.Equal(4, writes);
        Assert.Equal("from trigger", first.Echo);
        Assert.Equal("from trigger", second.Echo);
    }

    private sealed class FaultProvider(ISpoProvider inner, Action onBegin, Action<string> onWrite)
        : CommitFaultProvider(inner, onBegin: onBegin, onWrite: onWrite, onRows: static (_, _) => { }), IDatabaseValueProvider;

    private static string GoldenFolder([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "Golden", "x.cs");

    private sealed class NoValueProvider(ISpoProvider inner) : ISpoProvider
    {
        public string Name => inner.Name;

        public IReadOnlySet<SpoCapability> Capabilities => inner.Capabilities;

        public int MaxIdentifierLength => inner.MaxIdentifierLength;

        public int MaxParameters => inner.MaxParameters;

        public ISpoConnection Open(string connectionString) => inner.Open(connectionString);
    }
}

[SpoEntity("3f7b2e84-9c1d-4a56-b8e0-6d2a5c9f1e04")]
public partial class DvUtc : SPOLiteObject<Guid>
{
    private DateTime? receivedAt;

    [SpoField(1), SpoDatabaseValue(SpoDatabaseValueOn.Insert)]
    public DateTime? ReceivedAt => GetPropertyValue(nameof(ReceivedAt), ref receivedAt);
}

public sealed class DvUtcModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DvUtc.SpoMetadata];
}

[SpoEntity("3f7b2e84-9c1d-4a56-b8e0-6d2a5c9f1e05")]
public abstract partial class DvHierarchyRoot : SPOLiteObject<Guid>
{
}

[SpoEntity("3f7b2e84-9c1d-4a56-b8e0-6d2a5c9f1e06"), SpoMapInheritance(SpoInheritance.ParentTable)]
public abstract partial class DvHierarchyParent : DvHierarchyRoot
{
    private string stamp = null!;

    [SpoField(1), SpoDatabaseValue(SpoDatabaseValueOn.Insert)]
    public string Stamp => GetPropertyValue(nameof(Stamp), ref stamp);
}

[SpoEntity("3f7b2e84-9c1d-4a56-b8e0-6d2a5c9f1e07"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class DvHierarchyLeaf : DvHierarchyParent
{
    private int? score;

    [SpoField(2), SpoDatabaseValue(SpoDatabaseValueOn.Insert)]
    public int? Score => GetPropertyValue(nameof(Score), ref score);
}

public sealed class DvHierarchyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DvHierarchyRoot.SpoMetadata, DvHierarchyParent.SpoMetadata, DvHierarchyLeaf.SpoMetadata];
}
