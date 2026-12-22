using Microsoft.CodeAnalysis;
using Frelis.SPO.Generators.Registry;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The id registry file (card P1.F2c-2.1a): the fixed shape, the round trip through the own reader and writer, and the modes.</summary>
public sealed class IdRegistryFormatTests
{
    // One plain class, so the compilation is realistic; the registry step does not read the sources.
    private const string Source = "public class Plain { }";

    private const string CustomerId = "0f8e2a6b-4c3d-4e7f-9a1b-2c3d4e5f6a71";

    // The canonical text of records, exactly as the one regenerate routine writes them: the header, one record per line with a
    // comma after each but the last, the closing line, one trailing newline.
    private static string Canonical(params string[] records) =>
        "{\"version\":1,\"records\":[\n" + (records.Length == 0 ? string.Empty : string.Join(",\n", records) + "\n") + "]}\n";

    private static readonly string Customer =
        $"{{\"kind\":\"entity\",\"id\":\"{CustomerId}\",\"class\":\"App.Customer\",\"assembly\":\"App\",\"status\":\"active\",\"created\":\"2026-11-26\"}}";
    private static readonly string SharedBase =
        "{\"kind\":\"entity\",\"id\":\"clr:App.SharedBase\",\"class\":\"App.SharedBase\",\"assembly\":\"App\",\"status\":\"retired\",\"created\":null}";
    private static readonly string RetiredName =
        "{\"kind\":\"field\",\"owner\":\"App.Customer\",\"root\":\"App.Customer\",\"number\":2,\"name\":\"Name\",\"status\":\"retired\",\"retired\":\"2026-11-25\"}";
    private static readonly string Rating =
        "{\"kind\":\"field\",\"owner\":\"App.Customer\",\"root\":\"App.Customer\",\"number\":3,\"name\":\"Rating\",\"status\":\"active\",\"retired\":null}";
    private static readonly string Late =
        "{\"kind\":\"entity\",\"id\":\"ffffffff-ffff-4fff-afff-ffffffffffff\",\"class\":\"App.Late\",\"assembly\":\"App\",\"status\":\"active\",\"created\":null}";

    private static string Written(params IdRecord[] records) => IdRegistryWriter.Write(records);

    [Fact]
    public void RoundTripReadsAndWritesByteIdenticalText()
    {
        var text = Canonical(Customer, SharedBase, RetiredName, Rating);

        var read = IdRegistryReader.Read(text);

        Assert.False(read.IsMalformed);
        var records = read.Registry!.Records.Items;
        Assert.Equal(4, records.Length);
        Assert.Equal(new EntityIdRecord(CustomerId, "App.Customer", "App", IdRecordStatus.Active, "2026-11-26"), records[0]);
        Assert.Equal(new EntityIdRecord("clr:App.SharedBase", "App.SharedBase", "App", IdRecordStatus.Retired, null), records[1]);
        Assert.Equal(new FieldIdRecord("App.Customer", "App.Customer", 2, "Name", IdRecordStatus.Retired, "2026-11-25"), records[2]);
        Assert.Equal(new FieldIdRecord("App.Customer", "App.Customer", 3, "Rating", IdRecordStatus.Active, null), records[3]);
        Assert.Equal(text, Written([.. records]));
    }

    [Fact]
    public void EntityRecordsRoundTripTheirOptionalPhysicalTableIdentity()
    {
        var mappedCustomer = Customer[..^1] + ",\"tableSchema\":\"business\",\"tableName\":\"customers\"}";
        var text = Canonical(mappedCustomer, SharedBase, Rating);
        var read = IdRegistryReader.Read(text);

        Assert.False(read.IsMalformed);
        Assert.Equal(text, Written([.. read.Registry!.Records.Items]));
    }

    [Theory]
    [InlineData(",\"tableSchema\":\"business\"")]
    [InlineData(",\"tableName\":\"customers\"")]
    [InlineData(",\"tableSchema\":\"business\",\"tableName\":\"\"")]
    public void APhysicalTableRecordRequiresBothPartsAndANonemptyTableName(string parts) =>
        Assert.True(IdRegistryReader.Read(Canonical(Customer[..^1] + parts + "}")).IsMalformed);

    [Fact]
    public void PhysicalTableIdentityIsOnlyForEntityRecords() =>
        Assert.True(IdRegistryReader.Read(Canonical(Rating[..^1] + ",\"tableSchema\":\"main\",\"tableName\":\"customers\"}")).IsMalformed);

    [Fact]
    public void UnsortedInputIsWrittenSortedWithTheFixedKeyOrder()
    {
        // A hand edit: the records in the wrong order, the keys of each record shuffled, whitespace between the tokens.
        var hand = Canonical(
            "{\"status\":\"active\",  \"kind\":\"field\", \"number\":3, \"name\":\"Rating\", \"owner\":\"App.Customer\", \"root\":\"App.Customer\", \"retired\":null}",
            "{\"created\":\"2026-11-26\",\"assembly\":\"App\",\"class\":\"App.Customer\",\"id\":\"0f8e2a6b-4c3d-4e7f-9a1b-2c3d4e5f6a71\",\"kind\":\"entity\",\"status\":\"active\"}");

        var read = IdRegistryReader.Read(hand);

        Assert.False(read.IsMalformed);
        var records = read.Registry!.Records.Items;
        Assert.Equal(2, records.Length);
        // Written sorted, with the fixed key order: the field behind the entity, each record's keys in the file's order.
        Assert.Equal(Canonical(Customer, Rating), Written([.. records]));
    }

    [Fact]
    public void AnEmptyRegistryWritesTheHeaderAndTheClosingLine()
    {
        var empty = Canonical();

        Assert.Equal(empty, Written());
        var read = IdRegistryReader.Read(empty);
        Assert.False(read.IsMalformed);
        Assert.Empty(read.Registry!.Records.Items);
    }

    [Fact]
    public void RecordsSortByKindThenIdOrClassThenNumber()
    {
        var written = Written(
            new FieldIdRecord("App.Zebra", "App.Zebra", 1, "A", IdRecordStatus.Active, null),
            new FieldIdRecord("App.Customer", "App.Customer", 9, "B", IdRecordStatus.Active, null),
            new FieldIdRecord("App.Customer", "App.Customer", 2, "C", IdRecordStatus.Active, null),
            new EntityIdRecord("ffffffff-ffff-4fff-afff-ffffffffffff", "App.Late", "App", IdRecordStatus.Active, null),
            new EntityIdRecord(CustomerId, "App.Customer", "App", IdRecordStatus.Active, "2026-11-26"));

        // Entities before fields, an entity by its id, a field by its owner and its number.
        Assert.Equal(Canonical(Customer, Late,
            "{\"kind\":\"field\",\"owner\":\"App.Customer\",\"root\":\"App.Customer\",\"number\":2,\"name\":\"C\",\"status\":\"active\",\"retired\":null}",
            "{\"kind\":\"field\",\"owner\":\"App.Customer\",\"root\":\"App.Customer\",\"number\":9,\"name\":\"B\",\"status\":\"active\",\"retired\":null}",
            "{\"kind\":\"field\",\"owner\":\"App.Zebra\",\"root\":\"App.Zebra\",\"number\":1,\"name\":\"A\",\"status\":\"active\",\"retired\":null}"), written);
    }

    [Fact]
    public void ARecordOfAnOlderFileHasNoRootAssemblyAndIsWrittenWithoutOne()
    {
        // Version 1 files written before the key existed still read; the record belongs to no assembly and is written back unchanged.
        var text = Canonical(Customer, Rating);

        var records = IdRegistryReader.Read(text).Registry!.Records.Items;

        Assert.Null(Assert.IsType<FieldIdRecord>(records[1]).RootAssembly);
        Assert.Equal(text, Written([.. records]));
    }

    [Fact]
    public void TheRootAssemblyOfAFieldRecordRoundTripsRightBehindTheRoot()
    {
        var attributed =
            "{\"kind\":\"field\",\"owner\":\"App.Customer\",\"root\":\"App.Customer\",\"rootAssembly\":\"App\",\"number\":3,\"name\":\"Rating\",\"status\":\"active\",\"retired\":null}";
        var text = Canonical(Customer, attributed);

        var records = IdRegistryReader.Read(text).Registry!.Records.Items;

        Assert.Equal(new FieldIdRecord("App.Customer", "App.Customer", 3, "Rating", IdRecordStatus.Active, null, "App"), records[1]);
        Assert.Equal(text, Written([.. records]));
    }

    [Fact]
    public void AnEmptyRootAssemblyIsMalformed()
    {
        var read = IdRegistryReader.Read(Canonical(
            "{\"kind\":\"field\",\"owner\":\"C\",\"root\":\"C\",\"rootAssembly\":\"\",\"number\":1,\"name\":\"N\",\"status\":\"active\"}"));

        Assert.True(read.IsMalformed);
        Assert.Equal("Value", read.Reason);
    }

    [Fact]
    public void EscapedQuotesAndBackslashesRoundTrip()
    {
        // A class name a hand edit could produce: a quote and a backslash inside a JSON string.
        var odd = "{\"kind\":\"entity\",\"id\":\"0f8e2a6b-4c3d-4e7f-9a1b-2c3d4e5f6a72\",\"class\":\"App.Cu\\\"st\\\\om\",\"assembly\":\"App\",\"status\":\"active\",\"created\":null}";
        var text = Canonical(odd);

        var read = IdRegistryReader.Read(text);

        Assert.False(read.IsMalformed);
        Assert.Equal(text, Written([.. read.Registry!.Records.Items]));
    }

    // A well-formed entity record, for the theory cases whose violation lies around it, not inside it.
    private const string ValidEntity =
        "{\"kind\":\"entity\",\"id\":\"0f8e2a6b-4c3d-4e7f-9a1b-2c3d4e5f6a71\",\"class\":\"C\",\"assembly\":\"A\",\"status\":\"active\"}";

    [Theory]
    [InlineData("{\"version\":2,\"records\":[]}", "Header")]
    [InlineData("{\"version\":1,\"records\":[]} x", "Trailing")]
    [InlineData("{\"version\":1,\"records\":[]", "Closed")]
    [InlineData("{\"version\":1,\"records\":[" + ValidEntity, "Closed")]
    [InlineData("{\"version\":1,\"records\":[" + ValidEntity + "]", "Closed")]
    [InlineData("{\"version\":1,\"records\":[not an object]}", "Record")]
    [InlineData("{\"version\":1,\"records\":[" + ValidEntity + ",{]}", "Record")]
    [InlineData("{\"version\":1,\"records\":[{\"kind\":\"banana\",\"id\":\"x\",\"class\":\"C\",\"assembly\":\"A\",\"status\":\"active\"}]}", "Kind")]
    [InlineData("{\"version\":1,\"records\":[{\"kind\":\"entity\",\"class\":\"C\",\"assembly\":\"A\",\"status\":\"active\"}]}", "Missing")]
    [InlineData("{\"version\":1,\"records\":[{\"kind\":\"entity\",\"id\":\"x\",\"class\":\"C\",\"assembly\":\"A\",\"status\":\"active\"}]}", "Id")]
    [InlineData("{\"version\":1,\"records\":[{\"kind\":\"entity\",\"id\":\"x\",\"id\":\"y\",\"class\":\"C\",\"assembly\":\"A\",\"status\":\"active\"}]}", "Key")]
    [InlineData("{\"version\":1,\"records\":[{\"kind\":\"entity\",\"id\":\"x\",\"class\":\"C\",\"assembly\":\"A\",\"status\":\"active\",\"colour\":\"red\"}]}", "Key")]
    [InlineData("{\"version\":1,\"records\":[{\"kind\":\"entity\",\"id\":tru,\"class\":\"C\",\"assembly\":\"A\",\"status\":\"active\"}]}", "Value")]
    [InlineData("{\"version\":1,\"records\":[{\"kind\":\"entity\",\"id\":\"x\\q\",\"class\":\"C\",\"assembly\":\"A\",\"status\":\"active\"}]}", "String")]
    [InlineData("{\"version\":1,\"records\":[{\"kind\":\"field\",\"owner\":\"C\",\"root\":\"C\",\"number\":0,\"name\":\"N\",\"status\":\"active\"}]}", "Number")]
    [InlineData("{\"version\":1,\"records\":[{\"kind\":\"field\",\"owner\":\"C\",\"root\":\"C\",\"number\":\"2\",\"name\":\"N\",\"status\":\"active\"}]}", "Number")]
    [InlineData("{\"version\":1,\"records\":[{\"kind\":\"entity\",\"id\":\"x\",\"class\":\"C\",\"assembly\":\"A\",\"status\":\"banana\"}]}", "Status")]
    [InlineData("{\"version\":1,\"records\":[{\"kind\":\"entity\",\"id\":\"x\",\"class\":\"C\",\"assembly\":\"A\",\"status\":\"active\",\"created\":\"26.11.2026\"}]}", "Date")]
    public void AMalformedFileNamesItsFirstViolation(string file, string reason)
    {
        var read = IdRegistryReader.Read(file);

        Assert.True(read.IsMalformed);
        Assert.Equal(reason, read.Reason);
        Assert.InRange(read.Offset, 1, file.Length);
    }

    [Fact]
    public void AMalformedFileIsOneWarningWithLineAndColumn()
    {
        // The version is not 1: the first violation sits at offset 11, on the first line, in the registry file itself.
        var run = GeneratorHarness.RunWithRegistry("{\"version\":2,\"records\":[]}", sources: Source);

        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "SPO0097");
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("spo-ids.json", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Null(diagnostic.Location.SourceTree);
        var span = diagnostic.Location.GetLineSpan();
        Assert.Equal("spo-ids.json", span.Path);
        Assert.Equal(0, span.StartLinePosition.Line);
        Assert.Equal(11, span.StartLinePosition.Character);
    }

    [Fact]
    public void AFileWithNoModePropertyDefaultsToWarn()
    {
        // No SpoIdRegistry property: a file that exists is read in Warn mode, because a silently ignored registry is a trap.
        var run = GeneratorHarness.RunWithRegistry("{\"version\":2,\"records\":[]}", sources: Source);

        Assert.Equal(DiagnosticSeverity.Warning, Assert.Single(run.GeneratorDiagnostics, d => d.Id == "SPO0097").Severity);
    }

    [Fact]
    public void AnUnknownModeValueDefaultsToWarn()
    {
        var run = GeneratorHarness.RunWithRegistry("{\"version\":2,\"records\":[]}", "Banana", Source);

        Assert.Equal(DiagnosticSeverity.Warning, Assert.Single(run.GeneratorDiagnostics, d => d.Id == "SPO0097").Severity);
    }

    [Fact]
    public void EnforceMakesAMalformedFileAnError()
    {
        var run = GeneratorHarness.RunWithRegistry("{\"version\":2,\"records\":[]}", "Enforce", Source);

        Assert.Equal(DiagnosticSeverity.Error, Assert.Single(run.GeneratorDiagnostics, d => d.Id == "SPO0097").Severity);
    }

    [Fact]
    public void OffIsNotReadAtAll()
    {
        var run = GeneratorHarness.RunWithRegistry("{\"version\":2,\"records\":[]}", "Off", Source);

        Assert.DoesNotContain("SPO0097", run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void WithoutAFileNothingIsReported()
    {
        var run = GeneratorHarness.Run(Source);

        Assert.DoesNotContain("SPO0097", run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void AWellFormedFileIsReadSilently()
    {
        // The registry is there and read, but this card adds no checks (P1.F2c-2.1b does): no diagnostic, whatever the mode.
        foreach (var mode in new string?[] { null, "Warn", "Enforce" })
        {
            var run = GeneratorHarness.RunWithRegistry(Canonical(Customer, Rating), mode, Source);

            Assert.DoesNotContain("SPO0097", run.GeneratorDiagnosticIds);
        }
    }
}
