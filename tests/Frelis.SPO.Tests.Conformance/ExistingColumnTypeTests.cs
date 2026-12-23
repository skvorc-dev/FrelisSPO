using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0195b071-cf69-7317-9eaa-0b0e37168afd")]
public sealed partial class ExistingColumnRecord : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    [SpoField(2)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
    [SpoField(3)] public long Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }
    [SpoField(4)] public bool Enabled { get => field; set => SetPropertyValue(nameof(Enabled), ref field, value); }
    [SpoField(5)] public DateTime Stamp { get => field; set => SetPropertyValue(nameof(Stamp), ref field, value); }
    [SpoField(6), SpoPrecision(12, 2)] public decimal Balance { get => field; set => SetPropertyValue(nameof(Balance), ref field, value); }
    [SpoField(7)] public Guid Token { get => field; set => SetPropertyValue(nameof(Token), ref field, value); }
}

public sealed class ExistingColumnModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ExistingColumnRecord.SpoMetadata];
}

[SpoEntity("0195b071-cf69-7317-9eaa-0b0e37168b01")]
public sealed partial class ExistingGuidKey : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
}

[SpoEntity("0195b071-cf69-7317-9eaa-0b0e37168b02")]
public sealed partial class ExistingIntKey : SPOLiteObject<int>
{
    [SpoField(1)] public int Count { get => field; set => SetPropertyValue(nameof(Count), ref field, value); }
}

public sealed class ExistingKeyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ExistingGuidKey.SpoMetadata, ExistingIntKey.SpoMetadata];
}

// A mapped column called like the element of a long key list on SQL Server: the list must never be compared with itself.
[SpoEntity("0195b071-cf69-7317-9eaa-0b0e37168b03")]
public sealed partial class ExistingListElementName : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(24)] public string spo_value { get => field; set => SetPropertyValue(nameof(spo_value), ref field, value); } = "";
}

public sealed class ExistingListElementModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ExistingListElementName.SpoMetadata];
}

public abstract class ExistingColumnTypeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid RawId = Guid.Parse("010ceabb-abcd-4123-a88a-0123456789ab");
    private static readonly Guid Token = Guid.Parse("010ceabb-abcd-4123-a88a-abcdef012345");
    private static readonly DateTime Midnight = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private const decimal Maximum = 9_999_999_999.99m;

    private string Provider => NewProvider().Name;
    private bool Sqlite => Provider == "SQLite";

    private SpoModelBuilder Builder(SpoSchemaMode mode) => new SpoModelBuilder()
        .AddModule<ExistingColumnModule>().UseSchemaMode(mode);

    [ConformanceTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task ForeignTypesBindForReadsQueriesAndWrites(int variant)
    {
        var shape = Shape(variant);
        Create(shape);
        AddRaw(shape);
        var before = Db.SchemaFingerprint();
        var model = Builder(SpoSchemaMode.CheckOnly).Build(NewProvider());

        using (var read = Open(model))
        {
            var row = Assert.IsType<ExistingColumnRecord>(read.GetObjectByKey<ExistingColumnRecord>(RawId));
            Assert.Equal(("raw", 32767, 32767L, true, Midnight, Maximum, Token),
                (row.Label, row.Count, row.Total, row.Enabled, row.Stamp, row.Balance, row.Token));
            Assert.Equal(DateTimeKind.Utc, row.Stamp.Kind);
            Assert.Equal(Midnight, read.Query<ExistingColumnRecord>().Select(x => x.Stamp).Single());
            Assert.Equal(Midnight, read.Query<ExistingColumnRecord>().Select(x => x.Stamp.Date).Single());
            Assert.Equal(RawId, read.Query<ExistingColumnRecord>().Single(x => x.Stamp.Date == Midnight).Id);
            Assert.Equal(RawId, read.Query<ExistingColumnRecord>().Single(x =>
                x.Id == RawId && x.Count == 32767 && x.Total == 32767L && x.Enabled == true && x.Token == Token && x.Stamp == Midnight).Id);
        }

        // Reopening the same model exercises the schema cache and its physical key parameter type.
        Guid written;
        using (var write = Open(model))
        {
            var row = write.CreateObject<ExistingColumnRecord>();
            (row.Label, row.Count, row.Total, row.Enabled, row.Stamp, row.Balance, row.Token) = ("o'ne", 12, 34L, false, Midnight, 0.01m, Token);
            await write.CommitChangesAsync();
            written = row.Id;
        }
        using (var update = Open(model))
        {
            var row = Assert.IsType<ExistingColumnRecord>(update.GetObjectByKey<ExistingColumnRecord>(written));
            Assert.Equal(Midnight, row.Stamp);
            Assert.Equal(DateTimeKind.Utc, row.Stamp.Kind);
            row.Label = "done";
            row.Count = 23;
            await update.CommitChangesAsync();
            Assert.Equal(written, update.Query<ExistingColumnRecord>().Single(x => x.Id == written && x.Label == "done").Id);
        }

        // For timestamptz, have PostgreSQL return the UTC wall clock before the driver sees the value.
        var stampColumn = shape.Stamp == "timestamp with time zone" ? "\"Stamp\" AT TIME ZONE 'UTC'" : "\"Stamp\"";
        var raw = Assert.Single(Db.Rows($"""
            SELECT "Label", "Count", "Total", "Enabled", {stampColumn}, "Balance", "Token"
            FROM "ExistingColumnRecord" WHERE "Id" = {GuidSql(shape.Id, written)}
            """));
        Assert.Equal("done", Assert.IsType<string>(raw[0]).TrimEnd(' '));
        Assert.Equal(23, Convert.ToInt32(raw[1], CultureInfo.InvariantCulture));
        Assert.Equal(34L, Convert.ToInt64(raw[2], CultureInfo.InvariantCulture));
        Assert.False(Convert.ToBoolean(raw[3], CultureInfo.InvariantCulture));
        Assert.Equal(Midnight, raw[4] switch
        {
            string iso => DateTime.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
            DateTimeOffset offset => offset.UtcDateTime,
            _ => DateTime.SpecifyKind(Assert.IsType<DateTime>(raw[4]), DateTimeKind.Utc),
        });
        Assert.Equal(shape.Balance == "INTEGER" ? 1m : 0.01m, Convert.ToDecimal(raw[5], CultureInfo.InvariantCulture));
        Assert.Equal(Token, raw[6] is string text ? Guid.Parse(text.TrimEnd(' ')) : Db.ToGuid(raw[6]!));
        Assert.Equal(before, Db.SchemaFingerprint());
    }

    // Card P1.CR.15: an audited bulk call reads the keys the statement returns, through the types the columns really have: a Guid kept as text
    // and an int kept as a smallint.
    [ConformanceFact]
    public async Task AnAuditedBulkUpdateReadsTheReturnedKeysThroughTheTypesOfTheExistingColumns()
    {
        var (guidType, intType) = Provider switch
        {
            "PostgreSQL" => ("text", "smallint"),
            "SQL Server" => ("nvarchar(36)", "smallint"),
            _ => ("BLOB", "INTEGER"),
        };
        // The audit tables first (this module's own table is of no use here); then the application's tables, which the model only checks.
        using (var audit = Frelis.SPO.Core.Model.SpoDataLayers.Create(d => d.Default(
            new SpoModelBuilder().AddModule<ExistingColumnModule>().UseAudit(Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Changes, a => a.NoSeals()).Define(),
            NewProvider(), NewProvider().HasConnectionSource ? null : Db.ConnectionString)))
            await audit.ActivateAsync();
        Db.Execute($"""CREATE TABLE "ExistingGuidKey" ("Id" {guidType} NOT NULL PRIMARY KEY, "Count" integer NOT NULL)""");
        Db.Execute($"""CREATE TABLE "ExistingIntKey" ("Id" {intType} NOT NULL PRIMARY KEY, "Count" integer NOT NULL)""");
        Db.Execute($"""INSERT INTO "ExistingGuidKey" ("Id", "Count") VALUES ({GuidSql(guidType, RawId)}, 1)""");
        Db.Execute("""INSERT INTO "ExistingIntKey" ("Id", "Count") VALUES (7, 1)""");

        var definition = new SpoModelBuilder().AddModule<ExistingKeyModule>().UseSchemaMode(SpoSchemaMode.CheckOnly)
            .UseAudit(Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Changes, a => a.NoSeals()).Define();
        var provider = NewProvider();
        using var factory = Frelis.SPO.Core.Model.SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
        using (var space = factory.CreateObjectSpace())
        {
            Assert.Equal(1, await Frelis.SPO.Core.Query.SpoQueryableExtensions.ExecuteUpdateAsync(space.Query<ExistingGuidKey>(), s => s.Set(x => x.Count, 2)));
            Assert.Equal(1, await Frelis.SPO.Core.Query.SpoQueryableExtensions.ExecuteUpdateAsync(space.Query<ExistingIntKey>(), s => s.Set(x => x.Count, 2)));
        }

        using var reader = factory.CreateSystemObjectSpace("existing-key-bulk");
        var guidEntry = Assert.Single(reader.Audit.Query().ByEntity<ExistingGuidKey>().ByKind(Frelis.SPO.Abstractions.Audit.SpoAuditKind.BulkUpdate).ToList());
        Assert.Equal(RawId.ToString("D"), guidEntry.EntityKey);
        var intEntry = Assert.Single(reader.Audit.Query().ByEntity<ExistingIntKey>().ByKind(Frelis.SPO.Abstractions.Audit.SpoAuditKind.BulkUpdate).ToList());
        Assert.Equal("7", intEntry.EntityKey);
    }

    [ConformanceFact]
    [EnglishMessages]
    public void UnsupportedTypesNameTheColumnAndTheAcceptedFormsBeforeReadingRows()
    {
        var shape = Shape(0);
        var unsupported = Provider switch { "PostgreSQL" => "money", "SQL Server" => "smallmoney", _ => "REAL" };
        Create(shape with { Balance = unsupported });
        var before = Db.SchemaFingerprint();

        var refusal = Assert.Throws<SpoSchemaMismatchException>(() => Open(Builder(SpoSchemaMode.CheckOnly).Build(NewProvider())));
        var difference = Assert.Single(refusal.Differences);
        Assert.Equal(("ExistingColumnRecord", "Balance"), (difference.Table, difference.Column));
        Assert.Equal(unsupported, difference.ActualType, ignoreCase: true);
        Assert.NotEmpty(difference.AcceptedTypes!);
        Assert.Contains("unsupported", refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(unsupported, refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, Db.SchemaFingerprint());
    }

    [ConformanceFact]
    public void UnsupportedTextTypesAreRefusedInTheCatalog()
    {
        var shape = Shape(0);
        var unsupported = Provider switch { "PostgreSQL" => "xml", "SQL Server" => "varchar(30)", _ => "BLOB" };
        Create(shape with { Label = unsupported });

        var refusal = Assert.Throws<SpoSchemaMismatchException>(() => Open(Builder(SpoSchemaMode.CheckOnly).Build(NewProvider())));
        var difference = Assert.Single(refusal.Differences);
        Assert.Equal("Label", difference.Column);
        Assert.NotNull(difference.ActualType);
        Assert.Contains(unsupported, difference.ActualType, StringComparison.OrdinalIgnoreCase);
        if (Provider == "SQL Server")
            Assert.Contains("nvarchar", difference.AcceptedTypes, StringComparison.Ordinal);
    }

    [ConformanceTheory]
    [InlineData("Enabled", "2")]
    [InlineData("Count", "2147483648")]
    public void InvalidIntegerValuesAreRefusedWithoutTheValueInTheDiagnostic(string column, string value)
    {
        var shape = Shape(0) with { Count = Sqlite ? "INTEGER" : "bigint" };
        Create(shape);
        AddRaw(shape);
        // Both inputs are fixed theory data, not taken from an application or the database.
        Db.Execute($"""UPDATE "ExistingColumnRecord" SET "{column}" = {value}""");

        using var space = Open(Builder(SpoSchemaMode.CheckOnly).Build(NewProvider()));
        var refusal = Assert.Throws<SpoValueException>(() => space.GetObjectByKey<ExistingColumnRecord>(RawId));
        Assert.Equal((SpoValueException.StoredValueInvalidCode, "ExistingColumnRecord", column), (refusal.Code, refusal.Table, refusal.Column));
        Assert.DoesNotContain(value, refusal.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AWriteThatDoesNotFitTheCatalogColumnChangesNothing()
    {
        var shape = Shape(0);
        Create(shape);
        AddRaw(shape);
        using var space = Open(Builder(SpoSchemaMode.CheckOnly).Build(NewProvider()));
        var row = Assert.IsType<ExistingColumnRecord>(space.GetObjectByKey<ExistingColumnRecord>(RawId));

        if (Sqlite)
            row.Balance = Maximum + 1m;
        else
            row.Count = int.MaxValue;
        var refusal = ThrowsValueError(() => space.CommitChanges());
        Assert.Equal(Sqlite ? SpoValueException.DecimalNotRepresentableCode : SpoValueException.ValueOutsideColumnRangeCode, refusal.Code);
        Assert.Equal(32767, Convert.ToInt32(Db.Scalar("""SELECT "Count" FROM "ExistingColumnRecord" """), CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void AnAdoptedDatabaseKeepsTheSameBindingsOnReopen()
    {
        var shape = Shape(0);
        Create(shape);
        AddRaw(shape);
        var snapshot = Builder(SpoSchemaMode.CheckOnly).Build(NewProvider()).ExportSchemaSnapshot();
        var baseline = new SpoBaselineRegistration("app", 1, "ExistingTypes", snapshot);
        var model = Builder(SpoSchemaMode.Migrate).UseBaseline(baseline).Build(NewProvider());
        using (var space = Open(model))
            Assert.Equal(Maximum, space.GetObjectByKey<ExistingColumnRecord>(RawId)!.Balance);
        using (var space = Open(Builder(SpoSchemaMode.RequireCurrent).UseBaseline(baseline).Build(NewProvider())))
            Assert.Equal(Token, space.GetObjectByKey<ExistingColumnRecord>(RawId)!.Token);
    }

    protected void CheckSqliteDateText()
    {
        var shape = Shape(0);
        Create(shape);
        AddRaw(shape);
        Db.Execute("""UPDATE "ExistingColumnRecord" SET "Stamp" = '2026-01-01T00:00:00.1234567Z'""");
        using (var read = Open(Builder(SpoSchemaMode.CheckOnly).Build(NewProvider())))
        {
            var instant = Midnight.AddTicks(1_234_567);
            Assert.Equal(instant, read.GetObjectByKey<ExistingColumnRecord>(RawId)!.Stamp);
            Assert.Equal(RawId, read.Query<ExistingColumnRecord>().Single(row => row.Stamp == instant).Id);
        }

        Db.Execute("""UPDATE "ExistingColumnRecord" SET "Stamp" = 1767225600""");
        using var malformed = Open(Builder(SpoSchemaMode.CheckOnly).Build(NewProvider()));
        var refusal = Assert.Throws<SpoValueException>(() => malformed.GetObjectByKey<ExistingColumnRecord>(RawId));
        Assert.Equal((SpoValueException.StoredValueInvalidCode, "Stamp"), (refusal.Code, refusal.Column));
        Assert.DoesNotContain("1767225600", refusal.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task ConfiguredTextUtcKeepsItsSixDigitWriteFormatOnAnExistingTextColumn()
    {
        if (!Sqlite)
            return;
        var shape = Shape(1);
        Create(shape);
        AddRaw(shape);
        var formats = new SpoStorageFormats { DateTime = SpoDateTimeFormat.TextUtc };
        Guid written;
        using (var write = Open(Builder(SpoSchemaMode.CheckOnly).UseStorageFormats(formats).Build(NewProvider())))
        {
            var row = write.CreateObject<ExistingColumnRecord>();
            (row.Label, row.Count, row.Total, row.Enabled, row.Stamp, row.Balance, row.Token) = ("new", 1, 2L, true, Midnight, 1m, Token);
            await write.CommitChangesAsync();
            written = row.Id;
        }

        Assert.Equal("2026-01-01T00:00:00.000000Z", Db.Scalar($"""SELECT "Stamp" FROM "ExistingColumnRecord" WHERE "Id" = {Db.GuidLiteral(written)}"""));
        // A model that creates its own schema reads the column with the configured six-digit format.
        using var read = Open(Builder(SpoSchemaMode.CreateOrCheck).UseStorageFormats(formats).Build(NewProvider()));
        Assert.Equal(Midnight, read.GetObjectByKey<ExistingColumnRecord>(written)!.Stamp);
    }

    [ConformanceFact]
    public void ALongKeyListOnAnExistingIntegerColumnGoesAsOneJsonParameter()
    {
        if (!Sqlite)
            return;
        var shape = Shape(0);
        Create(shape);
        AddRaw(shape);
        using var read = Open(Builder(SpoSchemaMode.CheckOnly).Build(NewProvider()));
        var keys = Enumerable.Range(0, 40_000).Select(i => (long)i + 32_767L).ToList();
        Assert.Equal(RawId, read.Query<ExistingColumnRecord>().Single(row => keys.Contains(row.Total)).Id);
    }

    [ConformanceFact]
    public void AnInListOfValuesOutsideTheNarrowColumnRangeNeverMatchesAndNeverFails()
    {
        var shape = Shape(0);
        Create(shape);
        AddRaw(shape);
        using var space = Open(Builder(SpoSchemaMode.CheckOnly).Build(NewProvider()));

        // Count is smallint (SQLite: integer): 40000 and -40000 are no smallint, so they match no row, and 32767 still does.
        int[] mixed = [40000, 32767, -40000];
        Assert.Equal(RawId, space.Query<ExistingColumnRecord>().Single(row => mixed.Contains(row.Count)).Id);
        int[] outside = [40000, -40000, int.MaxValue];
        Assert.Empty(space.Query<ExistingColumnRecord>().Where(row => outside.Contains(row.Count)).ToList());
        Assert.Equal(RawId, space.Query<ExistingColumnRecord>().Single(row => !outside.Contains(row.Count)).Id);
        // A key list longer than any provider's parameter limit goes as one parameter on a mapped column too (P1.Q.LONGLIST).
        const int size = 40_000;
        var long40 = Enumerable.Range(40_000, size).Append(32_767).ToList();
        Assert.Equal(RawId, space.Query<ExistingColumnRecord>().Single(row => long40.Contains(row.Count)).Id);
        var longOutside = Enumerable.Range(40_000, size).ToList();
        Assert.Empty(space.Query<ExistingColumnRecord>().Where(row => longOutside.Contains(row.Count)).ToList());
        // Total is a 32-bit column on the foreign shapes: a 64-bit key beyond it matches nothing.
        long[] wide = [5_000_000_000L, 32_767L];
        Assert.Equal(RawId, space.Query<ExistingColumnRecord>().Single(row => wide.Contains(row.Total)).Id);
    }

    [ConformanceTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ALongListOverAMappedColumnOfAnAcceptedTypeIsOneParameterAndNeverFailsOnAValueOutsideTheColumn(int variant)
    {
        var shape = Shape(variant);
        Create(shape);
        AddRaw(shape);
        using var space = Open(Builder(SpoSchemaMode.CheckOnly).Build(NewProvider()));
        const int size = 40_000;
        IQueryable<ExistingColumnRecord> rows() => space.Query<ExistingColumnRecord>();

        // Integers of the column's width: the values outside it match nothing, the one inside matches the row, whatever the width (smallint, int, bigint).
        var counts = Enumerable.Range(40_000, size).Append(32_767).Append(-40_000).ToList();
        Assert.Equal(RawId, rows().Single(row => counts.Contains(row.Count)).Id);
        Assert.Empty(rows().Where(row => !counts.Contains(row.Count)).ToList());
        var outsideCounts = Enumerable.Range(40_000, size).ToList();
        Assert.Empty(rows().Where(row => outsideCounts.Contains(row.Count)).ToList());
        Assert.Equal(RawId, rows().Single(row => !outsideCounts.Contains(row.Count)).Id);
        var totals = Enumerable.Range(0, size).Select(i => 5_000_000_000L + i).Append(32_767L).ToList();
        Assert.Equal(RawId, rows().Single(row => totals.Contains(row.Total)).Id);
        Assert.Empty(rows().Where(row => !totals.Contains(row.Total)).ToList());

        // Text: quotes, comments, wildcards and a value longer than a bounded column are data; none of them matches, none fails or is cut.
        string[] hostile = ["x'; DROP TABLE \"ExistingColumnRecord\"; --", "raw' OR '1'='1", "\\", "%raw%", "/* raw */", "raw;", new string('r', 100)];
        var labels = Enumerable.Range(0, size).Select(i => "x" + i).Concat(hostile).ToList();
        Assert.Empty(rows().Where(row => labels.Contains(row.Label)).ToList());
        Assert.Equal(RawId, rows().Single(row => !labels.Contains(row.Label)).Id);
        labels.Add("raw");
        Assert.Equal(RawId, rows().Single(row => labels.Contains(row.Label)).Id);

        // Guids, kept as text, as bytes or natively, whatever the column's collation.
        var ids = Enumerable.Range(0, size).Select(_ => Guid.CreateVersion7()).Append(RawId).ToList();
        Assert.Equal(RawId, rows().Single(row => ids.Contains(row.Id)).Id);
        var tokens = Enumerable.Range(0, size).Select(_ => Guid.CreateVersion7()).ToList();
        Assert.Empty(rows().Where(row => tokens.Contains(row.Token)).ToList());
        Assert.Equal(RawId, rows().Single(row => !tokens.Contains(row.Token)).Id);
        tokens.Add(Token);
        Assert.Equal(RawId, rows().Single(row => tokens.Contains(row.Token)).Id);
        Assert.Empty(rows().Where(row => !tokens.Contains(row.Token)).ToList());

        // SQLite stores a decimal as an integer or text, which a query cannot compare.
        if (!Sqlite)
        {
            var balances = Enumerable.Range(1, size).Select(i => i / 100m).Append(Maximum).ToList();
            Assert.Equal(RawId, rows().Single(row => balances.Contains(row.Balance)).Id);
            Assert.Empty(rows().Where(row => !balances.Contains(row.Balance)).ToList());
        }

        // Times: datetime, datetimeoffset and datetime2 beyond microseconds keep one parameter per value on SQL Server, where the limit refuses a long list.
        var stamps = Enumerable.Range(1, size).Select(i => Midnight.AddSeconds(i)).Append(Midnight).ToList();
        if (Provider == "SQL Server" && variant != 3)
        {
            var refusal = Assert.Throws<SpoQueryNotSupportedException>(() => rows().Where(row => stamps.Contains(row.Stamp)).ToList());
            Assert.Contains("parameters", refusal.Message, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Equal(RawId, rows().Single(row => stamps.Contains(row.Stamp)).Id);
            Assert.Empty(rows().Where(row => !stamps.Contains(row.Stamp)).ToList());
        }

        // Nothing was executed from the values.
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("""SELECT COUNT(*) FROM "ExistingColumnRecord" """), CultureInfo.InvariantCulture));
    }

    [ConformanceTheory]
    [InlineData(0)]
    [InlineData(1)]
    public void ALongListOverAMappedColumnNamedLikeTheListElementMatchesOnlyItsRowsInASelectAndABulkDelete(int variant)
    {
        var textType = (Provider, variant) switch
        {
            ("PostgreSQL", 0) => "varchar(24)",
            ("PostgreSQL", _) => "varchar(24)", // the class maps a 24-character string, so text would not match it
            ("SQL Server", 0) => "nvarchar(24) COLLATE Latin1_General_100_BIN2",
            ("SQL Server", _) => "nvarchar(24)",
            _ => "TEXT",
        };
        Db.Execute($"""CREATE TABLE "ExistingListElementName" ("Id" integer NOT NULL PRIMARY KEY, "spo_value" {textType} NOT NULL)""");
        Db.Execute("""INSERT INTO "ExistingListElementName" ("Id", "spo_value") VALUES (1, 'alpha'), (2, 'beta'), (3, 'gamma')""");
        var model = new SpoModelBuilder().AddModule<ExistingListElementModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        using var space = Open(model);
        // Longer than any provider's parameter limit, so it goes as one parameter.
        var values = Enumerable.Range(0, 40_000).Select(i => "x" + i).Append("alpha").Append("gamma").ToList();

        var found = space.Query<ExistingListElementName>().Where(row => values.Contains(row.spo_value)).OrderBy(row => row.Id).Select(row => row.Id).ToList();

        Assert.Equal([1, 3], found);
        Assert.Equal(2, space.Query<ExistingListElementName>().Where(row => values.Contains(row.spo_value)).ExecuteDelete());
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("""SELECT COUNT(*) FROM "ExistingListElementName" """), CultureInfo.InvariantCulture));
        Assert.Equal(2, Convert.ToInt32(Db.Scalar("""SELECT "Id" FROM "ExistingListElementName" """), CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void ABulkFilterOnANarrowColumnComparesOutOfRangeValuesCorrectlyButASetOfOneIsRefused()
    {
        var shape = Shape(0);
        Create(shape);
        AddRaw(shape);
        using var space = Open(Builder(SpoSchemaMode.CheckOnly).Build(NewProvider()));
        int[] outside = [40000, -40000];

        Assert.Equal(0, space.Query<ExistingColumnRecord>().Where(row => outside.Contains(row.Count)).ExecuteUpdate(s => s.Set(x => x.Label, "x")));
        Assert.Equal(0, space.Query<ExistingColumnRecord>().Where(row => row.Count > 40000).ExecuteUpdate(s => s.Set(x => x.Label, "x")));
        Assert.Equal(0, space.Query<ExistingColumnRecord>().Where(row => row.Count + 1 > 40000 && row.Count == 40000).ExecuteDelete());
        Assert.Equal(1, space.Query<ExistingColumnRecord>().Where(row => row.Count < 40000 && row.Count > -40000).ExecuteUpdate(s => s.Set(x => x.Label, "y")));
        Assert.Equal("y", Assert.IsType<string>(Db.Scalar("""SELECT "Label" FROM "ExistingColumnRecord" """)).TrimEnd(' '));

        // A set is a write: an out-of-range value overflows the column and stays a typed error.
        if (!Sqlite)
        {
            var refusal = ThrowsValueError(() => space.Query<ExistingColumnRecord>().ExecuteUpdate(s => s.Set(x => x.Count, 40000)));
            Assert.Equal(SpoValueException.ValueOutsideColumnRangeCode, refusal.Code);
            Assert.Equal(32767, Convert.ToInt32(Db.Scalar("""SELECT "Count" FROM "ExistingColumnRecord" """), CultureInfo.InvariantCulture));
        }
    }

    protected async Task CheckSqliteSharedModel(ProviderDatabase other)
    {
        Create(Shape(0), Db);
        Create(Shape(1), other);
        AddRaw(Shape(0), Db);
        AddRaw(Shape(1), other);
        var model = Builder(SpoSchemaMode.CheckOnly).Build(NewProvider());

        async Task Follow(ProviderDatabase database)
        {
            await Task.Yield();
            for (var i = 0; i < 10; i++)
            {
                using var space = database.OpenObjectSpace(model);
                Assert.Equal(Maximum, space.GetObjectByKey<ExistingColumnRecord>(RawId)!.Balance);
            }
        }

        await Task.WhenAll(Follow(Db), Follow(other));
    }

    protected void CheckSqliteRealDecimal()
    {
        var shape = Shape(0);
        Create(shape);
        AddRaw(shape);
        Db.Execute("""UPDATE "ExistingColumnRecord" SET "Balance" = 12.5""");
        Assert.Equal("real", Db.Scalar("""SELECT typeof("Balance") FROM "ExistingColumnRecord" """));
        using var read = Open(Builder(SpoSchemaMode.CheckOnly).Build(NewProvider()));
        var refusal = Assert.Throws<SpoValueException>(() => read.GetObjectByKey<ExistingColumnRecord>(RawId));
        Assert.Equal((SpoValueException.StoredValueInvalidCode, "Balance"), (refusal.Code, refusal.Column));
    }

    private record ColumnShapes(string Id, string Label, string Count, string Total, string Enabled, string Stamp, string Balance, string Token);

    private ColumnShapes Shape(int variant) => Provider switch
    {
        "PostgreSQL" => variant switch
        {
            0 => new("char(36)", "char(24)", "smallint", "integer", "smallint", "timestamp without time zone", "numeric(20,4)", "text"),
            1 => new("text", "varchar(24)", "bigint", "smallint", "integer", "timestamp without time zone", "numeric(18,6)", "char(36)"),
            2 => new("uuid", "text", "integer", "bigint", "boolean", "timestamp with time zone", "numeric(12,2)", "uuid"),
            _ => new("char(36)", "text", "smallint", "smallint", "integer", "timestamp(6) without time zone", "numeric(13,2)", "text"),
        },
        "SQL Server" => variant switch
        {
            0 => new("nchar(36)", "nchar(24) COLLATE Latin1_General_100_BIN2", "smallint", "int", "tinyint", "datetimeoffset(7)", "decimal(20,4)", "nvarchar(36)"),
            1 => new("nvarchar(36)", "nvarchar(24) COLLATE Latin1_General_100_BIN2", "bigint", "smallint", "smallint", "datetime", "numeric(20,4)", "nchar(36)"),
            2 => new("uniqueidentifier", "nvarchar(max) COLLATE Latin1_General_100_BIN2", "int", "bigint", "int", "datetime2(7)", "numeric(12,2)", "uniqueidentifier"),
            _ => new("nvarchar(36)", "nvarchar(24) COLLATE Latin1_General_100_BIN2", "smallint", "smallint", "bit", "datetime2(6)", "decimal(12,2)", "nchar(36)"),
        },
        _ => new("BLOB", "TEXT", "INTEGER", "INTEGER", "INTEGER", "TEXT", variant % 2 == 0 ? "INTEGER" : "TEXT", "BLOB"),
    };

    private void Create(ColumnShapes shape, ProviderDatabase? destination = null) => (destination ?? Db).Execute($"""
        CREATE TABLE "ExistingColumnRecord" (
            "Id" {shape.Id} NOT NULL PRIMARY KEY, "Label" {shape.Label} NOT NULL,
            "Count" {shape.Count} NOT NULL, "Total" {shape.Total} NOT NULL, "Enabled" {shape.Enabled} NOT NULL,
            "Stamp" {shape.Stamp} NOT NULL, "Balance" {shape.Balance} NOT NULL, "Token" {shape.Token} NOT NULL
        )
        """);

    private void AddRaw(ColumnShapes shape, ProviderDatabase? destination = null)
    {
        var flag = shape.Enabled == "boolean" ? "TRUE" : "1";
        var date = shape.Stamp.StartsWith("datetimeoffset", StringComparison.Ordinal) ? "2025-12-31T19:30:00-04:30"
            : shape.Stamp == "timestamp with time zone" ? "2026-01-01T00:00:00Z" : "2026-01-01 00:00:00";
        var balance = shape.Balance == "INTEGER" ? "999999999999" : "'9999999999.99'";
        (destination ?? Db).Execute($"""
            INSERT INTO "ExistingColumnRecord" ("Id", "Label", "Count", "Total", "Enabled", "Stamp", "Balance", "Token")
            VALUES ({GuidSql(shape.Id, RawId)}, 'raw', 32767, 32767, {flag}, '{date}', {balance}, {GuidSql(shape.Token, Token)})
            """);
    }

    private string GuidSql(string columnType, Guid id) => columnType is "BLOB" or "uuid" or "uniqueidentifier"
        ? Db.GuidLiteral(id) : $"'{id:D}'";
}
