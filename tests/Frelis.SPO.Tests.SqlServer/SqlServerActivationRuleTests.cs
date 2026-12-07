using System.Globalization;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SqlServer;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The activation rules of the SQL Server provider that need no server (card P1.F12.1): the decision on the facts, the model, the connection string.</summary>
public sealed class SqlServerActivationRuleTests
{
    // What the driver's default session reports in @@OPTIONS: ANSI_WARNINGS, ANSI_PADDING, ANSI_NULLS, QUOTED_IDENTIFIER,
    // ANSI_NULL_DFLT_ON and CONCAT_NULL_YIELDS_NULL; ARITHABORT is off.
    private const int DriverDefaultOptions = 8 + 16 + 32 + 256 + 1024 + 4096;

    private static readonly SqlServerFacts Good = new(
        MajorVersion: 16, EngineEdition: 3, ReadCommittedSnapshot: true, SnapshotIsolationState: 1, CompatibilityLevel: 160,
        Collation: "Latin1_General_100_BIN2", SessionOptions: DriverDefaultOptions);

    private static SpoSqlServerActivationException Refused(SqlServerFacts facts) =>
        Assert.Throws<SpoSqlServerActivationException>(() => SqlServerActivationChecks.Check(facts));

    [Fact]
    public void ASupportedServerDatabaseAndSessionPass()
    {
        SqlServerActivationChecks.Check(Good);
        SqlServerActivationChecks.Check(Good with { MajorVersion = 17, CompatibilityLevel = 170 });
        // ARITHABORT on or off makes no difference: it counts as on with ANSI_WARNINGS from compatibility level 90.
        SqlServerActivationChecks.Check(Good with { SessionOptions = DriverDefaultOptions | 64 });
    }

    [Theory]
    [InlineData(5)] // Azure SQL Database
    [InlineData(8)] // Azure SQL Managed Instance
    public void TheAzureEnginesAreSupportedByTheirEditionWhateverVersionTheyReport(int engineEdition) =>
        SqlServerActivationChecks.Check(Good with { MajorVersion = 12, EngineEdition = engineEdition });

    [Theory]
    [InlineData(15, 3)] // SQL Server 2019
    [InlineData(13, 2)]
    [InlineData(12, 6)] // an Azure engine that is not supported
    [InlineData(15, 9)]
    public void AnOlderOrUnsupportedServerIsSpo1095(int version, int engineEdition)
    {
        var ex = Refused(Good with { MajorVersion = version, EngineEdition = engineEdition });

        Assert.Equal(SpoSqlServerActivationKind.ServerNotSupported, ex.Kind);
        Assert.Equal("SPO1095", ex.Code);
        Assert.Contains(version.ToString(CultureInfo.InvariantCulture), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadCommittedSnapshotOffIsSpo1096()
    {
        var ex = Refused(Good with { ReadCommittedSnapshot = false });

        Assert.Equal((SpoSqlServerActivationKind.ReadCommittedSnapshotOff, "SPO1096"), (ex.Kind, ex.Code));
        Assert.Contains("READ_COMMITTED_SNAPSHOT", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)] // off
    [InlineData(2)] // being switched on
    [InlineData(3)] // being switched off
    public void SnapshotIsolationNotOnIsSpo1097(int state)
    {
        var ex = Refused(Good with { SnapshotIsolationState = state });

        Assert.Equal((SpoSqlServerActivationKind.SnapshotIsolationOff, "SPO1097"), (ex.Kind, ex.Code));
        Assert.Contains("ALLOW_SNAPSHOT_ISOLATION", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACompatibilityLevelBelow160IsSpo1098()
    {
        var ex = Refused(Good with { CompatibilityLevel = 150 });

        Assert.Equal((SpoSqlServerActivationKind.CompatibilityLevelTooLow, "SPO1098"), (ex.Kind, ex.Code));
        Assert.Contains("150", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(8, "ANSI_WARNINGS")]
    [InlineData(16, "ANSI_PADDING")]
    [InlineData(32, "ANSI_NULLS")]
    [InlineData(256, "QUOTED_IDENTIFIER")]
    [InlineData(4096, "CONCAT_NULL_YIELDS_NULL")]
    public void ASessionOptionThatIsOffIsSpo1099AndNamed(int bit, string option)
    {
        var ex = Refused(Good with { SessionOptions = DriverDefaultOptions & ~bit });

        Assert.Equal((SpoSqlServerActivationKind.SessionOption, "SPO1099"), (ex.Kind, ex.Code));
        Assert.Contains(option, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NumericRoundAbortOnIsSpo1099AndNamed()
    {
        var ex = Refused(Good with { SessionOptions = DriverDefaultOptions | 8192 });

        Assert.Equal((SpoSqlServerActivationKind.SessionOption, "SPO1099"), (ex.Kind, ex.Code));
        Assert.Contains("NUMERIC_ROUNDABORT", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SQL_Latin1_General_CP1_CI_AS")]
    [InlineData("Latin1_General_100_CI_AS")]
    [InlineData("Latin1_General_100_BIN2_UTF8")]
    [InlineData("latin1_general_100_bin2")]
    [InlineData(null)]
    public void AnotherDatabaseCollationIsSpo1101(string? collation)
    {
        var ex = Refused(Good with { Collation = collation });

        Assert.Equal((SpoSqlServerActivationKind.DatabaseCollation, "SPO1101"), (ex.Kind, ex.Code));
        Assert.Contains("Latin1_General_100_BIN2", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Server=.;Database=app;MultipleActiveResultSets=True")]
    [InlineData("Data Source=.;Initial Catalog=app;Multiple Active Result Sets=true")]
    public void MultipleActiveResultSetsInTheConnectionStringIsSpo1100(string connectionString)
    {
        var ex = Assert.Throws<SpoSqlServerActivationException>(() => new SqlServerProvider(connectionString));

        Assert.Equal((SpoSqlServerActivationKind.MultipleActiveResultSets, "SPO1100"), (ex.Kind, ex.Code));
        Assert.Throws<SpoSqlServerActivationException>(() => new SqlServerProvider(connectionString, _ => { }));
    }

    private static SchemaModel ModelWith(SchemaColumn column) =>
        new([new SchemaTable("Invoice", [new SchemaColumn("Id", SpoStorageType.Guid, IsNullable: false), column], ["Id"])]);

    [Fact]
    public void ADecimalWithoutADeclaredPrecisionIsSpo1103AndNamesTheColumn()
    {
        var ex = Assert.Throws<SpoSqlServerActivationException>(() =>
            SqlServerActivationChecks.CheckModel(ModelWith(new SchemaColumn("Total", SpoStorageType.Decimal, IsNullable: false))));

        Assert.Equal((SpoSqlServerActivationKind.DecimalPrecision, "SPO1103"), (ex.Kind, ex.Code));
        Assert.Contains("'Invoice'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("'Total'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("SpoPrecision", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADecimalPrecisionAbove28IsSpo1103AndUpTo28Passes()
    {
        SqlServerActivationChecks.CheckModel(ModelWith(new SchemaColumn("Total", SpoStorageType.Decimal, IsNullable: false) { Precision = 28, Scale = 6 }));
        SqlServerActivationChecks.CheckModel(ModelWith(new SchemaColumn("Name", SpoStorageType.String, IsNullable: false)));

        var ex = Assert.Throws<SpoSqlServerActivationException>(() =>
            SqlServerActivationChecks.CheckModel(ModelWith(new SchemaColumn("Total", SpoStorageType.Decimal, IsNullable: true) { Precision = 29, Scale = 2 })));

        Assert.Equal("SPO1103", ex.Code);
        Assert.Contains("29", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheProviderDeclaresItsNameAndLimits()
    {
        ISpoProvider provider = new SqlServerProvider("Server=.;Database=app");

        Assert.Equal("SQL Server", provider.Name);
        Assert.Equal(128, provider.MaxIdentifierLength);
        Assert.Equal(2098, provider.MaxParameters);
        Assert.True(provider.HasConnectionSource);
        Assert.Contains(SpoCapability.AtomicSaveChanges, provider.Capabilities);
        // The connection source was given at construction; a second connection string is refused.
        Assert.Throws<InvalidOperationException>(() => provider.Open("Server=.;Database=other"));
    }

    [Fact]
    public void TheSchemaOptionTakesAPlainIdentifierOnly()
    {
        Assert.Equal("dbo", new SqlServerProvider("Server=.;Database=app").Schema);
        Assert.Equal("sales", new SqlServerProvider("Server=.;Database=app", o => o.UseSchema("sales")).Schema);

        foreach (var hostile in new[] { "", " ", "a]b", "a b", "a;DROP", "a'b", "a--b", new string('s', 129) })
            Assert.ThrowsAny<ArgumentException>(() => new SqlServerProvider("Server=.;Database=app", o => o.UseSchema(hostile)));
    }

    [Fact]
    public void ADatabaseNameIsQuotedAsOneIdentifier()
    {
        Assert.Equal("[app]", SqlServerDatabaseCreator.Quote("app"));
        Assert.Equal("[a]]; DROP DATABASE x; --]", SqlServerDatabaseCreator.Quote("a]; DROP DATABASE x; --"));
    }

    [Fact]
    public void AConnectionStringWithoutADatabaseNameCannotCreateOne()
    {
        var ex = Assert.Throws<SpoSqlServerActivationException>(() => SqlServerDatabaseCreator.CreateIfMissing("Server=.;Integrated Security=true"));

        Assert.Equal("SPO1102", ex.Code);
    }

    [Fact]
    public void EveryKindHasItsOwnCode()
    {
        var kinds = Enum.GetValues<SpoSqlServerActivationKind>();
        var codes = kinds.Select(kind => new SpoSqlServerActivationException(kind, "m").Code).ToList();

        Assert.Equal(kinds.Length, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("SPO1023", codes[0]);
        Assert.Equal(
            ["SPO1095", "SPO1096", "SPO1097", "SPO1098", "SPO1099", "SPO1100", "SPO1101", "SPO1102", "SPO1103", "SPO1104", "SPO1106", "SPO1122"], codes.Skip(1));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("hr")]
    public void TheMessagesAreTranslated(string culture)
    {
        var english = Message(CultureInfo.InvariantCulture);
        var translated = Message(CultureInfo.GetCultureInfo(culture));

        Assert.NotEqual(english, translated);
        Assert.Contains("READ_COMMITTED_SNAPSHOT", translated, StringComparison.Ordinal);

        static string Message(CultureInfo culture)
        {
            var before = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = culture;
            try
            {
                return Assert.Throws<SpoSqlServerActivationException>(
                    () => SqlServerActivationChecks.Check(Good with { ReadCommittedSnapshot = false })).Message;
            }
            finally
            {
                CultureInfo.CurrentUICulture = before;
            }
        }
    }
}
