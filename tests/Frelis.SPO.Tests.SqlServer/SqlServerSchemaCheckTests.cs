using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The comparison of a model table with the catalog (card P1.F12.5); it talks to no database, so it runs without a server.</summary>
public sealed class SqlServerSchemaCheckTests
{
    private const string Bin2 = "Latin1_General_100_BIN2";

    internal static readonly SchemaTable Customer = new(
        "Customer",
        [
            new SchemaColumn("Id", SpoStorageType.Guid, IsNullable: false),
            new SchemaColumn("Name", SpoStorageType.String, IsNullable: false),
            new SchemaColumn("TaxNumber", SpoStorageType.String, IsNullable: true),
            new SchemaColumn("Balance", SpoStorageType.Decimal, IsNullable: false) { Precision = 18, Scale = 2 },
        ],
        ["Id"]) { UniqueKeys = [["TaxNumber"]] };

    private static Dictionary<string, SqlServerActualColumn> Matching() => new(StringComparer.Ordinal)
    {
        ["Id"] = new("Id", "uniqueidentifier", NotNull: true, HasDefault: false, KeyPosition: 1),
        ["Name"] = new("Name", $"nvarchar(max) COLLATE {Bin2}", true, false, 0),
        ["TaxNumber"] = new("TaxNumber", $"nvarchar(450) COLLATE {Bin2}", false, false, 0),
        ["Balance"] = new("Balance", "decimal(18,2)", true, false, 0),
    };

    private static readonly ActualIndex Filtered = new("ux_Customer_TaxNumber", ["TaxNumber"], true, "([TaxNumber] IS NOT NULL)");

    private static List<SpoSchemaDifference> Differences(Dictionary<string, SqlServerActualColumn> actual, SpoSchemaMode mode = SpoSchemaMode.CheckOnly,
        params ActualIndex[] indexes)
    {
        var differences = new List<SpoSchemaDifference>();
        SqlServerSchemaCheck.Collect(actual, indexes, Customer, mode, differences, new SqlServerDialect("dbo"));
        return differences;
    }

    [Fact]
    public void AnIdentityKeyUnderAnInsteadOfInsertTriggerIsRefused()
    {
        // SCOPE_IDENTITY() is NULL and OUTPUT INSERTED fails under such a trigger, so no generated key can be read back.
        var table = new SchemaTable("Note", [new SchemaColumn("Id", SpoStorageType.Int64, false) { IsGenerated = true }], ["Id"]);
        SqlServerActualColumn Id(bool trigger) => new("Id", "bigint", true, true, 1, IsIdentity: true, HasInsteadOfInsertTrigger: trigger);
        var dialect = new SqlServerDialect("dbo");

        var clean = new List<SpoSchemaDifference>();
        SqlServerSchemaCheck.Collect(new Dictionary<string, SqlServerActualColumn> { ["Id"] = Id(false) }, [], table, SpoSchemaMode.CreateOrCheck, clean, dialect);
        Assert.Empty(clean);

        var refused = new List<SpoSchemaDifference>();
        SqlServerSchemaCheck.Collect(new Dictionary<string, SqlServerActualColumn> { ["Id"] = Id(true) }, [], table, SpoSchemaMode.CreateOrCheck, refused, dialect);
        var difference = Assert.Single(refused);
        Assert.Equal(SpoSchemaMismatchKind.KeyDiffers, difference.Kind);
        Assert.Contains("is_instead_of_trigger", new SqlServerDialect("dbo").DescribeTablesWithIdentity("@tables", false), StringComparison.Ordinal);
    }

    [Fact]
    public void ATableThatMatchesHasNoDifference()
    {
        Assert.Empty(Differences(Matching(), SpoSchemaMode.CheckOnly, Filtered));
        Assert.Empty(Differences(Matching(), SpoSchemaMode.CreateOrCheck));
    }

    [Theory]
    [InlineData("uniqueidentifier", 16, 0, 0, null, "uniqueidentifier")]
    [InlineData("nvarchar", 900, 0, 0, Bin2, "nvarchar(450) COLLATE " + Bin2)]
    [InlineData("nvarchar", -1, 0, 0, Bin2, "nvarchar(max) COLLATE " + Bin2)]
    [InlineData("varbinary", -1, 0, 0, null, "varbinary(max)")]
    [InlineData("decimal", 9, 18, 2, null, "decimal(18,2)")]
    [InlineData("numeric", 9, 18, 2, null, "decimal(18,2)")]
    [InlineData("datetime2", 8, 26, 6, null, "datetime2(6)")]
    [InlineData("datetime2", 8, 27, 7, null, "datetime2(7)")]
    [InlineData("time", 5, 15, 6, null, "time(6)")]
    [InlineData("float", 8, 53, 0, null, "float(53)")]
    [InlineData("float", 4, 24, 0, null, "float(24)")]
    [InlineData("int", 4, 10, 0, null, "int")]
    [InlineData("bigint", 8, 19, 0, null, "bigint")]
    [InlineData("bit", 1, 1, 0, null, "bit")]
    [InlineData("date", 3, 10, 0, null, "date")]
    public void ACatalogColumnReadsAsTheTextTheDialectRenders(string type, int maxLength, int precision, int scale, string? collation, string expected) =>
        Assert.Equal(expected, SqlServerSchemaCheck.ActualType(type, maxLength, precision, scale, collation));

    [Fact]
    public void TheExpectedTypeOfEveryModelTypeIsWhatCreateTableRenders()
    {
        var table = new SchemaTable("T",
        [
            new SchemaColumn("Id", SpoStorageType.Guid, false), new SchemaColumn("Flag", SpoStorageType.Boolean, false),
            new SchemaColumn("A", SpoStorageType.Int32, false), new SchemaColumn("B", SpoStorageType.Int64, false),
            new SchemaColumn("C", SpoStorageType.Double, false), new SchemaColumn("D", SpoStorageType.DateTime, false),
            new SchemaColumn("E", SpoStorageType.DateTimeOffset, false), new SchemaColumn("F", SpoStorageType.Binary, true),
            new SchemaColumn("G", SpoStorageType.DateOnly, false), new SchemaColumn("H", SpoStorageType.TimeOnly, false),
            new SchemaColumn("State", SpoStorageType.Int32, false, EnumFormat: SpoEnumFormat.TextCamelCase, EnumMembers: [new SpoEnumMember("Open", 0), new SpoEnumMember("Closed", 1)]),
        ], ["Id"]);

        Assert.Equal(
            ["uniqueidentifier", "bit", "int", "bigint", "float(53)", "datetime2(6)", "datetime2(6)", "varbinary(max)", "date", "time(6)", $"nvarchar(128) COLLATE {Bin2}"],
            table.Columns.Select(c => SqlServerSchemaCheck.ExpectedType(table, c)));
    }

    [Fact]
    public void AMissingColumnADifferentTypeCollationOrNullabilityIsReportedByName()
    {
        var actual = Matching();
        actual.Remove("Balance");
        actual["Name"] = actual["Name"] with { Type = "nvarchar(max) COLLATE Latin1_General_100_CI_AS" };
        actual["TaxNumber"] = actual["TaxNumber"] with { NotNull = true };
        actual["Id"] = actual["Id"] with { Type = "int" };

        Assert.Equal(
            [
                new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, "Customer", "Id"),
                new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, "Customer", "Name"),
                new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, "Customer", "TaxNumber"),
                new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "Customer", "Balance"),
            ],
            Differences(actual, SpoSchemaMode.CreateOrCheck).OrderBy(d => d.Kind == SpoSchemaMismatchKind.MissingColumn).ThenBy(d => d.Column, StringComparer.Ordinal));
    }

    [Fact]
    public void ADifferentLengthOfABoundedTextIsADifference()
    {
        var actual = Matching();
        actual["TaxNumber"] = actual["TaxNumber"] with { Type = $"nvarchar(200) COLLATE {Bin2}" };

        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.ColumnDiffers, "Customer", "TaxNumber")], Differences(actual, SpoSchemaMode.CheckOnly, Filtered));
    }

    [Fact]
    public void CheckOnlyComparesThePrimaryKey()
    {
        var actual = Matching();
        actual["Id"] = actual["Id"] with { KeyPosition = 0 };
        actual["Balance"] = actual["Balance"] with { KeyPosition = 1 };

        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, "Customer", "Id")], Differences(actual, SpoSchemaMode.CheckOnly, Filtered));
        Assert.Empty(Differences(actual, SpoSchemaMode.CreateOrCheck));
    }

    [Fact]
    public void AKeyDifferenceNamesAllTheKeysColumnsInOrder()
    {
        // A link table: its key is both of its columns (P1.F9.1c: a key difference always names the key's columns).
        var link = new SchemaTable("CustomerTag",
            [new SchemaColumn("Customer", SpoStorageType.Guid, false), new SchemaColumn("Tag", SpoStorageType.Guid, false)],
            ["Customer", "Tag"]);
        var actual = new Dictionary<string, SqlServerActualColumn>(StringComparer.Ordinal)
        {
            ["Customer"] = new("Customer", "uniqueidentifier", true, false, 1),
            ["Tag"] = new("Tag", "uniqueidentifier", true, false, 0),
        };
        var differences = new List<SpoSchemaDifference>();

        SqlServerSchemaCheck.Collect(actual, [], link, SpoSchemaMode.CheckOnly, differences, new SqlServerDialect("dbo"));

        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, "CustomerTag", "Customer, Tag")], differences);
    }

    [Fact]
    public void StorageFormatsDoNotChangeTheNativeColumnTypes()
    {
        // D-153: a format applies only where a provider has no native type; uniqueidentifier and datetime2 stay whatever it says.
        var formatted = new SchemaColumn("Id", SpoStorageType.Guid, false, GuidFormat: SpoGuidFormat.TextLower);
        var utcText = new SchemaColumn("At", SpoStorageType.DateTime, false, DateTimeFormat: SpoDateTimeFormat.TextUtc);
        var offset = new SchemaColumn("Seen", SpoStorageType.DateTimeOffset, false, DateTimeOffsetFormat: SpoDateTimeOffsetFormat.TextUtc);

        Assert.Equal("uniqueidentifier", SqlServerDialect.ColumnType(formatted, null));
        Assert.Equal("datetime2(6)", SqlServerDialect.ColumnType(utcText, null));
        Assert.Equal("datetime2(6)", SqlServerDialect.ColumnType(offset, null));
    }

    [Theory]
    [InlineData(null)] // a unique index without a filter would allow only one NULL
    [InlineData("([TaxNumber] IS NOT NULL AND [Name]<>N'')")]
    [InlineData("([Name] IS NOT NULL)")]
    public void CheckOnlyReportsAUniqueIndexWhoseFilterIsNotTheOneANullableKeyNeeds(string? filter)
    {
        var index = Filtered with { Condition = filter };

        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.KeyDiffers, "Customer", "TaxNumber")], Differences(Matching(), SpoSchemaMode.CheckOnly, index));
        // The other modes do not look at indexes, like the other providers.
        Assert.Empty(Differences(Matching(), SpoSchemaMode.CreateOrCheck, index));
    }

    [Fact]
    public void AMissingUniqueIndexOrAnIndexOnOtherColumnsIsNotADifference()
    {
        Assert.Empty(Differences(Matching(), SpoSchemaMode.CheckOnly));
        Assert.Empty(Differences(Matching(), SpoSchemaMode.CheckOnly, new ActualIndex("ux_other", ["Name"], true, null)));
    }

    [Fact]
    public void TheFilterIsComparedWithoutSpacesBracketsAndParentheses()
    {
        Assert.Equal("TaxNumberISNOTNULL", SqlServerSchemaCheck.NormalizedFilter("([TaxNumber] IS NOT NULL)"));
        Assert.Equal("AISNOTNULLANDBISNOTNULL", SqlServerSchemaCheck.NormalizedFilter("([A] IS NOT NULL AND [B] IS NOT NULL)"));
        Assert.Equal("", SqlServerSchemaCheck.NormalizedFilter(null));
        Assert.Equal("TaxNumberISNOTNULL", SqlServerSchemaCheck.ExpectedFilter(Customer, ["TaxNumber"]));
        // Only the nullable columns of a key are filtered; a key without one needs no filter.
        Assert.Equal("TaxNumberISNOTNULL", SqlServerSchemaCheck.ExpectedFilter(Customer, ["Name", "TaxNumber"]));
        Assert.Equal("", SqlServerSchemaCheck.ExpectedFilter(Customer, ["Name"]));
    }

    [Fact]
    public void AnExtraColumnIsReportedByModeAsOnTheOtherProviders()
    {
        var actual = Matching();
        actual["Legacy"] = new("Legacy", "int", NotNull: true, HasDefault: false, KeyPosition: 0);
        actual["Optional"] = new("Optional", "int", NotNull: false, HasDefault: false, KeyPosition: 0);
        actual["Defaulted"] = new("Defaulted", "int", NotNull: true, HasDefault: true, KeyPosition: 0);

        // CheckOnly accepts an extra column an insert can leave out; CreateOrCheck accepts none.
        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.ExtraColumn, "Customer", "Legacy")], Differences(actual, SpoSchemaMode.CheckOnly, Filtered));
        Assert.Equal(["Defaulted", "Legacy", "Optional"], Differences(actual, SpoSchemaMode.CreateOrCheck).Select(d => d.Column));
    }

    // ---- indexes of the model (P1.F8.2a) ----

    private static readonly SchemaTable Profile = new("Profile",
        [
            new SchemaColumn("Id", SpoStorageType.Guid, false), new SchemaColumn("IsDeleted", SpoStorageType.Boolean, false),
            new SchemaColumn("Customer", SpoStorageType.Guid, true), new SchemaColumn("Number", SpoStorageType.Int64, true),
        ], ["Id"])
    {
        Indexes =
        [
            new SchemaIndex("ux_Profile_Customer", ["Customer"], isUnique: true, SchemaIndexCondition.Equal("IsDeleted", false)),
            new SchemaIndex("ux_Profile_Number", ["Number"], isUnique: true, SchemaIndexCondition.NotNull("Number").And(SchemaIndexCondition.NotEqual("Number", 0))),
            new SchemaIndex("ix_Profile_Customer_Number", ["Customer", "Number"]),
        ],
    };

    private static Dictionary<string, SqlServerActualColumn> ProfileColumns() => new(StringComparer.Ordinal)
    {
        ["Id"] = new("Id", "uniqueidentifier", true, false, 1),
        ["IsDeleted"] = new("IsDeleted", "bit", true, false, 0),
        ["Customer"] = new("Customer", "uniqueidentifier", false, false, 0),
        ["Number"] = new("Number", "bigint", false, false, 0),
    };

    // The filters as sys.indexes.filter_definition stores them.
    private static readonly ActualIndex[] ProfileIndexes =
    [
        new("ux_Profile_Customer", ["Customer"], true, "([Customer] IS NOT NULL AND [IsDeleted]=(0))"),
        new("ux_Profile_Number", ["Number"], true, "([Number] IS NOT NULL AND [Number]<>(0))"),
        new("ix_Profile_Customer_Number", ["Customer", "Number"], false, null),
    ];

    private static List<SpoSchemaDifference> ProfileDifferences(SpoSchemaMode mode, params ActualIndex[] indexes)
    {
        var differences = new List<SpoSchemaDifference>();
        SqlServerSchemaCheck.Collect(ProfileColumns(), indexes, Profile, mode, differences, new SqlServerDialect("dbo"));
        return differences;
    }

    [Fact]
    public void TheIndexesOfTheModelAreComparedByNameWithTheFilterTheDialectCreates()
    {
        Assert.Empty(ProfileDifferences(SpoSchemaMode.CheckOnly, ProfileIndexes));
        // The other modes do not look at indexes.
        Assert.Empty(ProfileDifferences(SpoSchemaMode.CreateOrCheck));

        Assert.Equal(
            [
                new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "Profile") { Index = "ux_Profile_Customer" },
                new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "Profile") { Index = "ux_Profile_Number" },
                new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "Profile") { Index = "ix_Profile_Customer_Number" },
            ],
            ProfileDifferences(SpoSchemaMode.CheckOnly));
        // Without the IS NOT NULL of the nullable column, without the condition, or with other columns: the index differs.
        Assert.Equal(
            [
                new SpoSchemaDifference(SpoSchemaMismatchKind.IndexDiffers, "Profile") { Index = "ux_Profile_Customer" },
                new SpoSchemaDifference(SpoSchemaMismatchKind.IndexDiffers, "Profile") { Index = "ux_Profile_Number" },
                new SpoSchemaDifference(SpoSchemaMismatchKind.IndexDiffers, "Profile") { Index = "ix_Profile_Customer_Number" },
            ],
            ProfileDifferences(SpoSchemaMode.CheckOnly,
                ProfileIndexes[0] with { Condition = "([IsDeleted]=(0))" },
                ProfileIndexes[1] with { Condition = "([Number] IS NOT NULL)" },
                ProfileIndexes[2] with { Columns = ["Number", "Customer"] }));
    }

    [Fact]
    public void AnIndexOnATextColumnWithoutALengthIsRefusedAndOneOnAKeyLikeColumnCountsForTheSize()
    {
        // An index does not bound its text columns (a migration that creates it later could not know the length), so SQL Server,
        // which cannot index nvarchar(max), refuses the model with its own code.
        var table = new SchemaTable("T", [new SchemaColumn("Id", SpoStorageType.Guid, false), new SchemaColumn("A", SpoStorageType.String, false),
            new SchemaColumn("B", SpoStorageType.String, false)], ["Id"]) { Indexes = [new SchemaIndex("ix_T_A", ["A"])] };
        Assert.Null(SqlServerIndexSizes.StringLength(table, table.Columns[1]));
        var error = Assert.Throws<SpoSqlServerActivationException>(() => SqlServerIndexSizes.Check(new SchemaModel([table])));
        Assert.Equal((SpoSqlServerActivationKind.IndexColumnUnbounded, "SPO1122"), (error.Kind, error.Code));
        Assert.Contains("'ix_T_A'", error.Message, StringComparison.Ordinal);
        Assert.Contains("'A'", error.Message, StringComparison.Ordinal);

        // A text column that is bounded as a unique key or a reference can be indexed, and the index must fit 1 700 bytes.
        var bounded = new SchemaTable("T", table.Columns, ["Id"]) { UniqueKeys = [["A"]], Indexes = [new SchemaIndex("ix_T_A", ["A"])] };
        SqlServerIndexSizes.Check(new SchemaModel([bounded]));
        var wide = new SchemaTable("T", table.Columns, ["Id"]) { UniqueKeys = [["A"], ["B"]], Indexes = [new SchemaIndex("ix_T_A_B", ["A", "B"])] };
        Assert.Equal(SpoSqlServerActivationKind.IndexKeyTooLarge, Assert.Throws<SpoSqlServerActivationException>(() => SqlServerIndexSizes.Check(new SchemaModel([wide]))).Kind);
    }

    [Theory]
    [InlineData("en", "has no length")]
    [InlineData("de", "die keine Länge hat")]
    [InlineData("es", "que no tiene longitud")]
    [InlineData("hr", "koji nema duljinu")]
    public void TheMessageOfAnUnboundedIndexColumnIsTranslated(string culture, string expected)
    {
        var table = new SchemaTable("T", [new SchemaColumn("Id", SpoStorageType.Guid, false), new SchemaColumn("A", SpoStorageType.String, false)], ["Id"])
        {
            Indexes = [new SchemaIndex("ix_T_A", ["A"])],
        };
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
            Assert.Contains(expected, Assert.Throws<SpoSqlServerActivationException>(() => SqlServerIndexSizes.Check(new SchemaModel([table]))).Message, StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public async Task CatalogReadDeadlockIsRetriedBoundedTimesAndThenReportedAsSpoDeadlockException()
    {
        var attempts = 0;
        var paused = new List<int>();
        const int consecutiveVictims = 9; // Startup could exhaust the previous budget before the DDL settled.
        var value = await SqlServerSchemaInitializer.RetryCatalogReadAsync(
            async: true,
            canRetry: true,
            attempt =>
            {
                attempts = attempt;
                if (attempt <= consecutiveVictims)
                    throw new SqlServerSchemaInitializer.SimulatedCatalogReadException();
                return Task.FromResult(42);
            },
            CancellationToken.None,
            (attempt, _) => { paused.Add(attempt); return Task.CompletedTask; });

        Assert.Equal(42, value);
        Assert.Equal(consecutiveVictims + 1, attempts);
        Assert.Equal(Enumerable.Range(1, consecutiveVictims), paused);

        // Exceeding the retry budget throws SpoDeadlockException (SPO1114) with the deadlock exception inside.
        attempts = 0;
        paused.Clear();
        var deadlock = await Assert.ThrowsAsync<Frelis.SPO.Abstractions.Exceptions.SpoDeadlockException>(() =>
            SqlServerSchemaInitializer.RetryCatalogReadAsync<int>(
                async: true,
                canRetry: true,
                attempt =>
                {
                    attempts = attempt;
                    throw new SqlServerSchemaInitializer.SimulatedCatalogReadException();
                },
                CancellationToken.None,
                (attempt, _) => { paused.Add(attempt); return Task.CompletedTask; }));

        Assert.Equal("SPO1114", deadlock.Code);
        Assert.IsType<SqlServerSchemaInitializer.SimulatedCatalogReadException>(deadlock.InnerException);
        Assert.Equal(SqlServerSchemaInitializer.CatalogReadRetries + 1, attempts);
        Assert.Equal(SqlServerSchemaInitializer.CatalogReadRetries, paused.Count);

        // When not retryable (e.g., inside an application-owned transaction), a deadlock victim fails immediately as SpoDeadlockException.
        attempts = 0;
        paused.Clear();
        Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoDeadlockException>(() =>
            SqlServerSchemaInitializer.RetryCatalogReadAsync<int>(
                async: false,
                canRetry: false,
                attempt =>
                {
                    attempts = attempt;
                    throw new SqlServerSchemaInitializer.SimulatedCatalogReadException();
                },
                CancellationToken.None,
                (attempt, _) => { paused.Add(attempt); return Task.CompletedTask; }).GetAwaiter().GetResult());
        Assert.Equal(1, attempts);
        Assert.Empty(paused);
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 1)]
    public async Task ActivationCatalogLockTimeoutIsRetriedOnlyForAnOwnedTransaction(bool canRetry, int expectedAttempts)
    {
        var attempts = 0;
        var pauses = new List<int>();
        var wait = new SqlServerSchemaInitializer.SimulatedCatalogReadException(number: 1222);
        var error = await Assert.ThrowsAsync<Frelis.SPO.Abstractions.Exceptions.SpoLockTimeoutException>(() =>
            SqlServerSchemaInitializer.RetryCatalogReadAsync<int>(
                async: true, canRetry,
                attempt =>
                {
                    attempts = attempt;
                    throw wait;
                },
                CancellationToken.None,
                (attempt, _) => { pauses.Add(attempt); return Task.CompletedTask; },
                retryActivationLockWait: true));

        Assert.Equal("SPO1113", error.Code);
        Assert.Same(wait, error.InnerException);
        Assert.Equal(Frelis.SPO.Provider.SqlServer.Resources.SqlServerMessages.SchemaActivationLockTimeout, error.Message);
        Assert.Equal(expectedAttempts, attempts);
        Assert.Equal(Enumerable.Range(1, expectedAttempts - 1), pauses);
    }

    [Fact]
    public async Task ActivationCatalogReadRestartsAfterAShortLockWait()
    {
        var attempts = 0;
        var value = await SqlServerSchemaInitializer.RetryCatalogReadAsync(
            async: false, canRetry: true,
            attempt =>
            {
                attempts = attempt;
                if (attempt == 1)
                    throw new SqlServerSchemaInitializer.SimulatedCatalogReadException(number: 1222);
                return Task.FromResult(42);
            },
            CancellationToken.None, (_, _) => Task.CompletedTask, retryActivationLockWait: true);

        Assert.Equal(42, value);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task CatalogReadRetryDoesNotRetryNonDeadlockErrorsAndHonoursCancellation()
    {
        var attempts = 0;
        var other = await Assert.ThrowsAsync<SqlServerSchemaInitializer.SimulatedCatalogReadException>(() =>
            SqlServerSchemaInitializer.RetryCatalogReadAsync<int>(
                async: true,
                canRetry: true,
                attempt =>
                {
                    attempts = attempt;
                    throw new SqlServerSchemaInitializer.SimulatedCatalogReadException(number: 547);
                },
                CancellationToken.None,
                (_, _) => Task.CompletedTask));
        Assert.Equal(547, other.Number);
        Assert.Equal(1, attempts);

        using var cts = new CancellationTokenSource();
        attempts = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            SqlServerSchemaInitializer.RetryCatalogReadAsync<int>(
                async: true,
                canRetry: true,
                attempt =>
                {
                    attempts = attempt;
                    throw new SqlServerSchemaInitializer.SimulatedCatalogReadException();
                },
                cts.Token,
                (_, ct) =>
                {
                    cts.Cancel();
                    ct.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }));
        Assert.Equal(1, attempts);

        // Back-off grows monotonically with attempt and stays within the [0.75x, 1.25x] jitter band.
        var previous = TimeSpan.Zero;
        for (var attempt = 1; attempt <= SqlServerSchemaInitializer.CatalogReadRetries; attempt++)
        {
            var low = SqlServerSchemaInitializer.CatalogRetryDelay(attempt, 0.0);
            var mid = SqlServerSchemaInitializer.CatalogRetryDelay(attempt, 0.5);
            var high = SqlServerSchemaInitializer.CatalogRetryDelay(attempt, 1.0);
            Assert.True(low < mid && mid < high);
            Assert.True(mid >= previous);
            previous = mid;
        }
        Assert.True(Enumerable.Range(1, SqlServerSchemaInitializer.CatalogReadRetries)
            .Sum(attempt => SqlServerSchemaInitializer.CatalogRetryDelay(attempt, 1.0).TotalSeconds) < 13);
    }

    [Fact]
    public void MigrationRunRetriesWholeTransactionOnDeadlockOnlyWhenOwned()
    {
        // Deadlock (1205) on attempt 1 retries the whole migration run and succeeds on attempt 2.
        var attempts = 0;
        var paused = new List<int>();
        Frelis.SPO.Provider.SqlServer.Migrations.SqlServerMigrationRunner.RunWithDeadlockRetry(
            canRetry: true,
            attempt =>
            {
                attempts = attempt;
                if (attempt == 1)
                    throw new SqlServerSchemaInitializer.SimulatedCatalogReadException();
            },
            paused.Add);
        Assert.Equal(2, attempts);
        Assert.Equal([1], paused);

        // Deadlock (1205) twice retries twice and succeeds on attempt 3.
        attempts = 0;
        paused.Clear();
        Frelis.SPO.Provider.SqlServer.Migrations.SqlServerMigrationRunner.RunWithDeadlockRetry(
            canRetry: true,
            attempt =>
            {
                attempts = attempt;
                if (attempt <= 2)
                    throw new SqlServerSchemaInitializer.SimulatedCatalogReadException();
            },
            paused.Add);
        Assert.Equal(3, attempts);
        Assert.Equal([1, 2], paused);

        // SpoDeadlockException thrown from Verify -> CheckTables inside the migration transaction also triggers a whole-run retry.
        attempts = 0;
        paused.Clear();
        Frelis.SPO.Provider.SqlServer.Migrations.SqlServerMigrationRunner.RunWithDeadlockRetry(
            canRetry: true,
            attempt =>
            {
                attempts = attempt;
                if (attempt == 1)
                    throw new Frelis.SPO.Abstractions.Exceptions.SpoDeadlockException(new SqlServerSchemaInitializer.SimulatedCatalogReadException());
            },
            paused.Add);
        Assert.Equal(2, attempts);
        Assert.Equal([1], paused);

        // Wrapped deadlock inside SpoMigrationRunException also triggers a whole-run retry.
        attempts = 0;
        paused.Clear();
        Frelis.SPO.Provider.SqlServer.Migrations.SqlServerMigrationRunner.RunWithDeadlockRetry(
            canRetry: true,
            attempt =>
            {
                attempts = attempt;
                if (attempt == 1)
                    throw new Frelis.SPO.Abstractions.Migrations.SpoMigrationRunException(
                        Frelis.SPO.Abstractions.Migrations.SpoMigrationRunKind.MigrationFailed, "app", 1, "M1",
                        new SqlServerSchemaInitializer.SimulatedCatalogReadException());
            },
            paused.Add);
        Assert.Equal(2, attempts);
        Assert.Equal([1], paused);

        // When the application owns the transaction (canRetry: false), a deadlock never retries.
        attempts = 0;
        paused.Clear();
        Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoDeadlockException>(() =>
            Frelis.SPO.Provider.SqlServer.Migrations.SqlServerMigrationRunner.RunWithDeadlockRetry(
                canRetry: false,
                attempt =>
                {
                    attempts = attempt;
                    throw new SqlServerSchemaInitializer.SimulatedCatalogReadException();
                },
                paused.Add));
        Assert.Equal(1, attempts);
        Assert.Empty(paused);

        // Exhausting the retry budget throws SpoDeadlockException.
        attempts = 0;
        paused.Clear();
        Assert.Throws<Frelis.SPO.Abstractions.Exceptions.SpoDeadlockException>(() =>
            Frelis.SPO.Provider.SqlServer.Migrations.SqlServerMigrationRunner.RunWithDeadlockRetry(
                canRetry: true,
                attempt =>
                {
                    attempts = attempt;
                    throw new SqlServerSchemaInitializer.SimulatedCatalogReadException();
                },
                paused.Add));
        Assert.Equal(SqlServerSchemaInitializer.CatalogReadRetries + 1, attempts);
        Assert.Equal(SqlServerSchemaInitializer.CatalogReadRetries, paused.Count);
    }
}
