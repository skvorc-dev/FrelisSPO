using System.Globalization;
using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Tests.Unit.Entities;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

[SpoEntity("8ef41ad5-4c65-441a-a111-e5d7c7122019")]
public partial class FingerprintOrder : SPOBaseObject
{
    [SpoField(7)] public TrackedShip? Destination { get => field; set => SetPropertyValue(ref field, value); }
}

public sealed class WireContractTests
{
    private static readonly Guid InvoiceId = Guid.Parse("0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001");
    private static readonly Guid CustomerId = Guid.Parse("0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0002");
    private static readonly Guid TenantId = Guid.Parse("0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0003");
    private static readonly Guid CompanyA = Guid.Parse("0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0004");
    private static readonly Guid CompanyB = Guid.Parse("0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0005");
    private static readonly Guid RequestId = Guid.Parse("019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d10");

    private enum Color { Red = 1, Blue = 7 }

    private enum Wide : long { Big = long.MaxValue }

    private enum Unsigned : ulong { Top = ulong.MaxValue }

    public static TheoryData<Type, object> SlotValues() => new()
    {
        { typeof(bool), true },
        { typeof(byte), byte.MaxValue },
        { typeof(sbyte), sbyte.MinValue },
        { typeof(short), short.MinValue },
        { typeof(ushort), ushort.MaxValue },
        { typeof(int), int.MinValue },
        { typeof(uint), uint.MaxValue },
        { typeof(long), long.MinValue },
        { typeof(ulong), ulong.MaxValue },
        { typeof(float), 3.4028235E+38f },
        { typeof(float), float.NaN },
        { typeof(double), 0.1 + 0.2 },
        { typeof(double), double.NegativeInfinity },
        { typeof(decimal), 7922816251426433759354395033.5m },
        { typeof(decimal), -0.0000000000000000000000000001m },
        { typeof(decimal), 1.50m },
        { typeof(char), 'ž' },
        { typeof(string), "O'Brien\"; DROP TABLE x; -- ž\u0001" },
        { typeof(Guid), Guid.Parse("019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d11") },
        { typeof(DateTime), new DateTime(2026, 11, 21, 9, 3, 4, DateTimeKind.Utc).AddTicks(1234567) },
        { typeof(DateTime), new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Unspecified) },
        { typeof(DateTimeOffset), new DateTimeOffset(2026, 11, 21, 9, 3, 4, TimeSpan.FromMinutes(330)).AddTicks(7) },
        { typeof(DateTimeOffset), new DateTimeOffset(2026, 11, 21, 9, 3, 4, TimeSpan.FromHours(-8)) },
        { typeof(DateTimeOffset), DateTimeOffset.MinValue },
        { typeof(DateOnly), new DateOnly(9999, 12, 31) },
        { typeof(TimeOnly), new TimeOnly(23, 59, 59).Add(TimeSpan.FromTicks(9999999)) },
        { typeof(TimeOnly), TimeOnly.MinValue },
        { typeof(TimeSpan), TimeSpan.FromTicks(-1234567890123) },
        { typeof(byte[]), new byte[] { 0, 1, 254, 255 } },
        { typeof(Color), Color.Blue },
        { typeof(Wide), Wide.Big },
        { typeof(Unsigned), Unsigned.Top },
    };

    [Theory]
    [MemberData(nameof(SlotValues))]
    public void EverySlotTypeRoundTripsInARow(Type type, object value)
    {
        var property = Property(3, type, isNullable: false);
        var row = new SpoRemoteRow { Key = SpoWireValue.From(42), Fields = [new SpoWireField(3, SpoWireValue.From(value))] };

        var back = RoundTrip(row, SpoWireJsonContext.Default.SpoRemoteRow);

        var field = Assert.Single(back.Fields);
        Assert.Equal(3, field.Number);
        var decoded = field.Value.ToClr(property);
        Assert.IsType(type, decoded);
        Assert.Equal(value, decoded);
    }

    // A server answers with what the database holds; another program may have stored a lone surrogate (SQL Server keeps one).
    [Theory]
    [InlineData("a\ud800b")]
    [InlineData("\udc00\"\\\n\u0001\ud83d\ude00")]
    public void AStoredTextThatIsNotUnicodeArrivesUnchanged(string value)
    {
        var row = new SpoRemoteRow { Key = SpoWireValue.From(42), Fields = [new SpoWireField(3, SpoWireValue.From(value))] };

        var back = RoundTrip(row, SpoWireJsonContext.Default.SpoRemoteRow);

        Assert.Equal(value, Assert.Single(back.Fields).Value.ToClr(Property(3, typeof(string), isNullable: false)));
    }

    [Fact]
    public void AbsentFieldIsDistinctFromNull()
    {
        var row = new SpoRemoteRow { Key = SpoWireValue.From(1), Fields = [new SpoWireField(4, SpoWireValue.Null)] };

        var json = Encoding.UTF8.GetString(SpoWireJson.Write(row, SpoWireJsonContext.Default.SpoRemoteRow));
        var back = SpoWireJson.Read(Encoding.UTF8.GetBytes(json), SpoWireJsonContext.Default.SpoRemoteRow);

        Assert.Contains("[4,null]", json, StringComparison.Ordinal);
        var present = Assert.Single(back.Fields);
        Assert.Equal(4, present.Number);
        Assert.True(present.Value.IsNull);
        Assert.Null(present.Value.ToClr(Property(4, typeof(int), isNullable: true)));
        Assert.DoesNotContain(back.Fields, f => f.Number == 5);
    }

    [Fact]
    public void NullForANonNullableFieldIsRefusedWithTheFieldNumber()
    {
        var back = RoundTrip(new SpoRemoteRow { Key = SpoWireValue.From(1), Fields = [new SpoWireField(9, SpoWireValue.Null)] },
            SpoWireJsonContext.Default.SpoRemoteRow);

        var error = Assert.Throws<SpoWireException>(() => back.Fields[0].Value.ToClr(Property(9, typeof(int), isNullable: false)));
        Assert.Equal("SPO1200", error.Code);
        Assert.Contains("9", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(long), "\"9223372036854775807\"")]
    [InlineData(typeof(ulong), "\"18446744073709551615\"")]
    [InlineData(typeof(decimal), "\"7922816251426433759354395033.5\"")]
    [InlineData(typeof(Wide), "\"9223372036854775807\"")]
    [InlineData(typeof(Color), "7")]
    [InlineData(typeof(Guid), "\"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d11\"")]
    [InlineData(typeof(DateOnly), "\"2026-11-21\"")]
    public void ValuesHaveTheFormsOfTheValuesTable(Type type, string expected)
    {
        object value = type == typeof(long) ? long.MaxValue
            : type == typeof(ulong) ? ulong.MaxValue
            : type == typeof(decimal) ? 7922816251426433759354395033.5m
            : type == typeof(Wide) ? Wide.Big
            : type == typeof(Color) ? Color.Blue
            : type == typeof(Guid) ? Guid.Parse("019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d11")
            : new DateOnly(2026, 11, 21);

        Assert.Equal(expected, Text(SpoWireValue.From(value)));
    }

    [Fact]
    public void DateTimeKeepsItsKind()
    {
        var utc = new DateTime(2026, 11, 21, 8, 0, 0, DateTimeKind.Utc).AddTicks(1);
        var unspecified = new DateTime(2026, 11, 21, 8, 0, 0, DateTimeKind.Unspecified);
        var local = new DateTime(2026, 11, 21, 8, 0, 0, DateTimeKind.Local);
        var type = new SpoWireType(SpoWireKind.DateTime, null, false);

        Assert.EndsWith("Z\"", Text(SpoWireValue.From(utc)), StringComparison.Ordinal);
        var utcBack = (DateTime)Decode(utc, type)!;
        var unspecifiedBack = (DateTime)Decode(unspecified, type)!;
        var localBack = (DateTime)Decode(local, type)!;

        Assert.Equal((utc.Ticks, DateTimeKind.Utc), (utcBack.Ticks, utcBack.Kind));
        Assert.Equal((unspecified.Ticks, DateTimeKind.Unspecified), (unspecifiedBack.Ticks, unspecifiedBack.Kind));
        Assert.Equal(DateTimeKind.Local, localBack.Kind);
        Assert.Equal(local.ToUniversalTime(), localBack.ToUniversalTime());
    }

    [Fact]
    public void DateTimeOffsetKeepsItsOffset()
    {
        var value = new DateTimeOffset(2026, 11, 21, 8, 0, 0, TimeSpan.FromMinutes(-150)).AddTicks(3);

        var back = (DateTimeOffset)Decode(value, new SpoWireType(SpoWireKind.DateTimeOffset, null, false))!;

        Assert.Equal((value.Ticks, value.Offset), (back.Ticks, back.Offset));
    }

    [Theory]
    [InlineData(typeof(decimal), "1.5")]
    [InlineData(typeof(decimal), "\"1e3\"")]
    [InlineData(typeof(decimal), "\"1,000\"")]
    [InlineData(typeof(long), "9007199254740993")]
    [InlineData(typeof(long), "\"1.0\"")]
    [InlineData(typeof(ulong), "\"-1\"")]
    [InlineData(typeof(int), "1.5")]
    [InlineData(typeof(int), "\"1\"")]
    [InlineData(typeof(int), "2147483648")]
    [InlineData(typeof(byte), "256")]
    [InlineData(typeof(bool), "1")]
    [InlineData(typeof(Guid), "\"not-a-guid\"")]
    [InlineData(typeof(Guid), "\"{019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d11}\"")]
    [InlineData(typeof(DateTimeOffset), "\"2026-11-21T08:00:00\"")]
    [InlineData(typeof(DateTime), "\"21.11.2026\"")]
    [InlineData(typeof(DateOnly), "\"2026-11-21T00:00:00\"")]
    [InlineData(typeof(TimeOnly), "\"25:00:00\"")]
    [InlineData(typeof(char), "\"ab\"")]
    [InlineData(typeof(string), "5")]
    [InlineData(typeof(byte[]), "\"***\"")]
    [InlineData(typeof(double), "\"Inf\"")]
    [InlineData(typeof(Color), "\"Blue\"")]
    public void AnotherFormIsRefusedWithTheFieldNumber(Type type, string json)
    {
        var value = SpoWireJson.Read(Encoding.UTF8.GetBytes($"{{\"key\":1,\"fields\":[[17,{json}]]}}"), SpoWireJsonContext.Default.SpoRemoteRow)
            .Fields[0].Value;

        var error = Assert.Throws<SpoWireException>(() => value.ToClr(Property(17, type, isNullable: true)));
        Assert.Equal("SPO1200", error.Code);
        Assert.Contains("17", error.Message, StringComparison.Ordinal);
    }

    // Card P1.F26.19: no slot type has an object or array form, so the message itself is refused, before any value is kept raw.
    [Theory]
    [InlineData("{\"key\":1,\"fields\":[[17,{\"a\":1}]]}")]
    [InlineData("{\"key\":1,\"fields\":[[17,[1,2]]]}")]
    [InlineData("{\"key\":{\"a\":1},\"fields\":[]}")]
    [InlineData("{\"key\":[[[[1]]]],\"fields\":[]}")]
    public void AnObjectOrArrayAsAValueRefusesTheMessage(string json)
    {
        var error = Assert.Throws<SpoWireException>(() => SpoWireJson.Read(Encoding.UTF8.GetBytes(json), SpoWireJsonContext.Default.SpoRemoteRow));
        Assert.Equal("SPO1200", error.Code);
    }

    [Fact]
    public void ALocalValueOfAnotherTypeIsRefused()
    {
        Assert.Throws<SpoWireException>(() => SpoWireValue.From(5L).ToClr(Property(1, typeof(int), isNullable: false)));
        Assert.Throws<SpoWireException>(() => SpoWireValue.From(7).ToClr(Property(1, typeof(Color), isNullable: false)));
        Assert.Equal(Color.Red, SpoWireValue.From(Color.Red).ToClr(Property(1, typeof(Color), isNullable: false)));
    }

    [Fact]
    public void ATypeWithoutAWireFormIsRefusedOnWrite()
    {
        var row = new SpoRemoteRow { Key = SpoWireValue.From(1), Fields = [new SpoWireField(2, SpoWireValue.From(new Uri("https://example.com")))] };

        var error = Assert.Throws<SpoWireException>(() => SpoWireJson.Write(row, SpoWireJsonContext.Default.SpoRemoteRow));
        Assert.Equal("SPO1200", error.Code);
        Assert.Throws<SpoWireException>(() => SpoWireType.Of(typeof(Uri)));
    }

    [Fact]
    public void WireTypeUnwrapsNullable()
    {
        Assert.Equal(new SpoWireType(SpoWireKind.Int32, null, true), SpoWireType.Of(typeof(int?)));
        Assert.Equal(new SpoWireType(SpoWireKind.Int32, typeof(Color), false), SpoWireType.Of(typeof(Color)));
        Assert.Equal(new SpoWireType(SpoWireKind.String, null, true), SpoWireType.Of(typeof(string)));
        Assert.Equal(new SpoWireType(SpoWireKind.Int64, typeof(Wide), true), SpoWireType.Of(typeof(Wide?)));
    }

    [Fact]
    public void SessionRoundTrips() =>
        AssertRoundTrip(new SpoRemoteSession
        {
            UserId = "user-1",
            Roles = ["Accounting", "Sales"],
            TenantId = TenantId,
            AllowedCompanyIds = [CompanyA, CompanyB],
            CompanyIds = [CompanyB],
            Limits = new SpoRemoteLimits
            {
                MaxBodyBytes = 4L * 1024 * 1024 * 1024,
                MaxChangeSetEntries = 1000,
                MaxFilterDepth = 16,
                MaxFilterNodes = 100,
                MaxInItems = 1000,
                MaxChangeSetFields = 512,
                MaxFilterLiteralLength = 1024,
                MaxPageSize = 1000,
                MaxIncludeDepth = 3,
                TimeoutSeconds = 30,
            },
        }, SpoWireJsonContext.Default.SpoRemoteSession);

    [Fact]
    public void SessionRequestRoundTrips() => AssertRoundTrip(new SpoRemoteSessionRequest(), SpoWireJsonContext.Default.SpoRemoteSessionRequest);

    [Fact]
    public void EveryReadKindRoundTrips()
    {
        using var filter = JsonDocument.Parse("""{"v":1,"op":"eq","field":[7],"value":"x"}""");
        SpoRemoteRead[] reads =
        [
            new SpoRemoteGet { Entity = InvoiceId, Key = SpoWireValue.From(Guid.Parse("019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d12")), IncludeDeleted = true },
            new SpoRemoteQueryRead { Query = FullQuery(filter.RootElement.Clone()) },
            new SpoRemoteLoad { Entity = CustomerId, Association = "Invoices", OwnerKeys = [SpoWireValue.From(1L), SpoWireValue.From(2L)] },
            new SpoRemoteRefresh { Entity = InvoiceId, Keys = [SpoWireValue.From("A-1")] },
        ];

        foreach (var read in reads)
        {
            var back = AssertRoundTrip(read, SpoWireJsonContext.Default.SpoRemoteRead);
            Assert.IsType(read.GetType(), back);
        }
        var json = Encoding.UTF8.GetString(SpoWireJson.Write(reads[0], SpoWireJsonContext.Default.SpoRemoteRead));
        Assert.StartsWith("{\"kind\":\"get\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ScalarRoundTrips()
    {
        AssertRoundTrip(new SpoRemoteScalar { Query = new SpoRemoteQuery { Entity = InvoiceId, Terminal = SpoRemoteTerminal.Sum, TerminalPath = [5, 12] } },
            SpoWireJsonContext.Default.SpoRemoteScalar);
        var answer = AssertRoundTrip(new SpoRemoteScalarAnswer { Value = SpoWireValue.From(12.25m) }, SpoWireJsonContext.Default.SpoRemoteScalarAnswer);
        Assert.Equal(12.25m, answer.Value.ToClr(new SpoWireType(SpoWireKind.Decimal, null, true)));
    }

    [Fact]
    public void RowsRoundTrip()
    {
        var row = new SpoRemoteRow
        {
            Entity = InvoiceId,
            Key = SpoWireValue.From(Guid.Parse("019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d13")),
            Version = long.MaxValue,
            Company = CompanyA,
            Fields = [new SpoWireField(1, SpoWireValue.From("x")), new SpoWireField(2, SpoWireValue.Null), new SpoWireField(1000006, SpoWireValue.From(3L))],
        };
        var back = AssertRoundTrip(new SpoRemoteRows
        {
            Rows = [row],
            Included = [new SpoRemoteIncluded { Path = ["Customer"], Rows = [row], Links = [[SpoWireValue.From(1), SpoWireValue.From(2)]] }],
            Links = [[SpoWireValue.From(1), SpoWireValue.From(3)]],
            Gone = [SpoWireValue.From(9)],
            Values = [[SpoWireValue.From("A-1"), SpoWireValue.Null]],
            Continuation = "signed.cursor",
        }, SpoWireJsonContext.Default.SpoRemoteRows);

        Assert.Equal(long.MaxValue, back.Rows[0].Version);
        Assert.Contains("\"version\":\"9223372036854775807\"",
            Encoding.UTF8.GetString(SpoWireJson.Write(row, SpoWireJsonContext.Default.SpoRemoteRow)), StringComparison.Ordinal);
    }

    [Fact]
    public void ChangeSetWithEveryOperationRoundTrips()
    {
        var key = SpoWireValue.From(Guid.Parse("019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d14"));
        var set = new SpoChangeSet
        {
            RequestId = RequestId,
            Entries =
            [
                new SpoChangeInsert { Entity = InvoiceId, Key = key, Company = CompanyA, Fields = [new SpoWireField(3, SpoWireValue.From(10.00m))] },
                new SpoChangeUpdate { Entity = InvoiceId, Key = key, Version = 4, Fields = [new SpoWireField(3, SpoWireValue.Null)] },
                new SpoChangeDelete { Entity = InvoiceId, Key = key, Version = 5 },
                new SpoChangeRestore { Entity = InvoiceId, Key = key, Version = 6 },
                new SpoChangeLink { Entity = InvoiceId, Key = key, Association = "Tags", Target = SpoWireValue.From(8) },
                new SpoChangeUnlink { Entity = InvoiceId, Key = key, Association = "Tags", Target = SpoWireValue.From(9) },
            ],
        };

        var back = AssertRoundTrip(set, SpoWireJsonContext.Default.SpoChangeSet);

        Assert.Equal(set.Entries.Select(e => e.GetType()), back.Entries.Select(e => e.GetType()));
        var json = Encoding.UTF8.GetString(SpoWireJson.Write(set, SpoWireJsonContext.Default.SpoChangeSet));
        foreach (var op in new[] { "insert", "update", "delete", "restore", "link", "unlink" })
            Assert.Contains($"{{\"op\":\"{op}\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void CommitAnswerAndOutcomeRoundTrip()
    {
        var row = new SpoRemoteRow { Key = SpoWireValue.From(1), Version = 2, Fields = [new SpoWireField(4, SpoWireValue.From(2026001))] };
        AssertRoundTrip(new SpoRemoteCommitAnswer
        {
            Entries =
            [
                new SpoRemoteEntryAnswer { Index = 0, Status = SpoRemoteEntryStatus.Saved, Row = row },
                new SpoRemoteEntryAnswer { Index = 1, Status = SpoRemoteEntryStatus.SavedHidden },
                new SpoRemoteEntryAnswer { Index = 2, Status = SpoRemoteEntryStatus.Unchanged },
            ],
            Created = [row with { Entity = CustomerId }],
        }, SpoWireJsonContext.Default.SpoRemoteCommitAnswer);
        AssertRoundTrip(new SpoRemoteOutcomeRequest { RequestId = RequestId }, SpoWireJsonContext.Default.SpoRemoteOutcomeRequest);
        foreach (var status in Enum.GetValues<SpoRemoteOutcomeStatus>())
            AssertRoundTrip(new SpoRemoteOutcome
            {
                Status = status,
                Entries = status == SpoRemoteOutcomeStatus.Committed ? [new SpoRemoteEntryAnswer { Index = 0, Status = SpoRemoteEntryStatus.Saved, Row = row }] : null,
                Created = status == SpoRemoteOutcomeStatus.Committed ? [row with { Entity = CustomerId }] : null,
            }, SpoWireJsonContext.Default.SpoRemoteOutcome);
        Assert.Contains("\"status\":\"savedHidden\"", Encoding.UTF8.GetString(SpoWireJson.Write(
            new SpoRemoteEntryAnswer { Index = 1, Status = SpoRemoteEntryStatus.SavedHidden }, SpoWireJsonContext.Default.SpoRemoteEntryAnswer)),
            StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorEnvelopeRoundTripsAndOmitsWhatIsNotSet()
    {
        AssertRoundTrip(new SpoWireError
        {
            Code = "SPO1017",
            Entity = InvoiceId,
            Field = 3,
            Fields = [3, 4],
            Key = SpoWireValue.From(5),
            Association = "Tags",
            Limit = "MaxPageSize",
            Index = 2,
            SubjectEntity = CustomerId,
            RequestId = RequestId,
        }, SpoWireJsonContext.Default.SpoWireError);

        Assert.Equal("{\"code\":\"SPO1200\"}",
            Encoding.UTF8.GetString(SpoWireJson.Write(new SpoWireError { Code = "SPO1200" }, SpoWireJsonContext.Default.SpoWireError)));
    }

    [Theory]
    [InlineData("""{"tenantId":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0003"}""")]
    [InlineData("""{"companyIds":[]}""")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{")]
    public void SessionRequestWithAnyMemberOrAnotherShapeIsRefused(string json) =>
        AssertRefused(json, SpoWireJsonContext.Default.SpoRemoteSessionRequest);

    [Theory]
    [InlineData("""{"requestId":"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d10","entries":[{"op":"purge","entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","key":1}]}""")]
    [InlineData("""{"requestId":"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d10","entries":[{"entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","key":1}]}""")]
    [InlineData("""{"requestId":"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d10","entries":[{"op":"delete","entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001"}]}""")]
    [InlineData("""{"requestId":"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d10","entries":[{"op":"delete","entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","key":1,"tenantId":"x"}]}""")]
    [InlineData("""{"requestId":"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d10","entries":[{"op":"insert","entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","key":1,"fields":[[0,1]]}]}""")]
    [InlineData("""{"requestId":"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d10","entries":[{"op":"insert","entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","key":1,"fields":[[1]]}]}""")]
    [InlineData("""{"requestId":"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d10","entries":[{"op":"insert","entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","key":1,"fields":[[1,2,3]]}]}""")]
    [InlineData("""{"requestId":"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d10","entries":[{"op":"insert","entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","key":1,"fields":[{"1":2}]}]}""")]
    [InlineData("""{"requestId":"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d10","entries":[{"op":"insert","entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","key":1,"fields":null}]}""")]
    [InlineData("""{"requestId":"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d10","requestId":"019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d11","entries":[]}""")]
    [InlineData("""{"entries":[]}""")]
    public void MalformedChangeSetIsRefused(string json) => AssertRefused(json, SpoWireJsonContext.Default.SpoChangeSet);

    [Theory]
    [InlineData("""{"kind":"sql","entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001"}""")]
    [InlineData("""{"kind":"query","query":{"entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","terminal":3}}""")]
    [InlineData("""{"kind":"query","query":{"entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","terminal":"drop"}}""")]
    [InlineData("""{"kind":"query","query":{"entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","ignoreFilters":true}}""")]
    [InlineData("""{"kind":"query","query":{"entity":"0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001","sql":"select 1"}}""")]
    [InlineData("""{"kind":"get","entity":"not-a-guid","key":1}""")]
    public void MalformedReadIsRefused(string json) => AssertRefused(json, SpoWireJsonContext.Default.SpoRemoteRead);

    [Fact]
    public void CompanySelectionIsParsedStrictly()
    {
        var header = SpoWireProtocol.FormatCompanies([CompanyB, CompanyA]);

        Assert.Equal([CompanyB, CompanyA], SpoWireProtocol.ParseCompanies(header, 10));
        Assert.Empty(SpoWireProtocol.ParseCompanies(null, 10));
        Assert.Empty(SpoWireProtocol.ParseCompanies("", 10));
        foreach (var bad in new[] { $"{CompanyA},{CompanyA}", Guid.Empty.ToString(), $"{CompanyA},", $"{CompanyA}; {CompanyB}", "x", $"{CompanyA},{CompanyB}" })
        {
            var error = Assert.Throws<SpoWireException>(() => SpoWireProtocol.ParseCompanies(bad, bad.Contains(';', StringComparison.Ordinal) ? 10 : 1));
            Assert.Equal("SPO1200", error.Code);
        }
    }

    [Fact]
    public void RequestIdMustBeAVersion7Guid()
    {
        Assert.True(SpoWireProtocol.TryParseRequestId(RequestId.ToString(), out var parsed));
        Assert.Equal(RequestId, parsed);
        Assert.False(SpoWireProtocol.TryParseRequestId(Guid.Parse("8c5a2b1e-0b4f-4d0a-9c38-6a3c0f1e2d4b").ToString(), out _));
        Assert.False(SpoWireProtocol.TryParseRequestId(null, out _));
        Assert.False(SpoWireProtocol.TryParseRequestId("{" + RequestId + "}", out _));
    }

    // The same text and hash in every process, machine and runtime (the hash was checked with an independent SHA-256 tool):
    // a change here is a protocol change and needs a new client build.
    [Fact]
    public void FingerprintIsStableAcrossProcesses()
    {
        const string expected = """
            spo-model-fingerprint/2
            M tenant=0 company=0
            E 0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0001 soft=1 version=1 softx=0 versionx=0 company=0 type=- key=1000001
            P 1 String notnull
            P 2 Decimal notnull
            P 3 Guid null
            P 4 Int32 notnull
            P 5 enum:Int32 notnull
            P 1000001 Guid notnull
            A 8:Customer 13:Customer_Link Reference 0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0002 fk=3
            E 0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0002 soft=- version=- softx=0 versionx=0 company=0 type=- key=1000001
            P 1 String notnull
            P 2 DateTimeOffset null
            P 1000001 Guid notnull

            """;

        Assert.Equal(expected.ReplaceLineEndings("\n"), SpoModelFingerprint.CanonicalText(Model()));
        Assert.Equal("93fcd3b92a42dbafbd46930be7ecebbc29c3f936f3d7d377a4ad685a692464eb", SpoModelFingerprint.Compute(Model()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FingerprintPinsGeneratedBaseFieldsAndComplexValueMembers(bool actorIds)
    {
        const string model = """
            E 8ef41ad5-4c65-441a-a111-e5d7c7122019 soft=- version=- softx=1 versionx=1 company=0 type=- key=1000001
            P 7 value null
            V 1073748993 String notnull
            V 1073748994 String notnull
            P 1000001 Guid notnull
            P 1000002 DateTime notnull
            P 1000003 DateTime notnull
            P 1000004 Boolean notnull
            P 1000005 DateTime null
            P 1000006 Int64 notnull
            P 1000007 String null
            P 1000008 String null
            P 1000009 String null

            """;
        const string actors = """
            P 1000013 Guid null
            P 1000014 Guid null
            P 1000015 Guid null

            """;
        var expected = "spo-model-fingerprint/2\nM tenant=0 company=0" + (actorIds ? " actors=1\n" : "\n")
            + model.ReplaceLineEndings("\n") + (actorIds ? actors.ReplaceLineEndings("\n") : "");
        var settings = SpoModelFingerprint.ModelSettings.Default with { ActorIds = actorIds };

        Assert.Equal(expected, SpoModelFingerprint.CanonicalText([FingerprintOrder.SpoMetadata], settings));
    }

    [Fact]
    public void FingerprintIgnoresDeclarationOrder()
    {
        var model = Model();
        var reordered = model.Reverse().Select(e => new EntityMetadata(e.Id, e.ClrName, e.Properties.Reverse(), baseObject: e.BaseObject)
        {
            Associations = [.. e.Associations.Reverse()],
            CompanyOwned = e.CompanyOwned,
        }).ToArray();

        Assert.Equal(SpoModelFingerprint.Compute(model), SpoModelFingerprint.Compute(reordered));
    }

    [Fact]
    public void FingerprintChangesWithEveryWireRelevantPart()
    {
        var baseline = SpoModelFingerprint.Compute(Model());
        var variants = new Dictionary<string, EntityMetadata[]>
        {
            ["new field"] = Model(extraField: true),
            ["slot type"] = Model(amountType: typeof(double)),
            ["nullability"] = Model(amountNullable: true),
            ["new entity"] = [.. Model(), Entity(Guid.Parse("0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0009"), [Property(1000001, typeof(int), false)])],
            ["key type"] = Model(keyType: typeof(long)),
            ["no key"] = Model(noKey: true),
            ["association target"] = Model(customerTarget: InvoiceId),
            ["soft delete"] = Model(softDelete: false),
            ["company owned"] = Model(companyOwned: true),
            ["sequential"] = Model(sequential: true),
        };

        foreach (var (name, model) in variants)
            Assert.True(baseline != SpoModelFingerprint.Compute(model), name);
        Assert.Equal(variants.Count + 1, variants.Values.Select(SpoModelFingerprint.Compute).Append(baseline).Distinct().Count());
    }

    // Card P1.F26.21: a value type's members travel as fields of their own, by packed number.
    [Fact]
    public void FingerprintCoversValueTypeMembers()
    {
        static EntityMetadata[] WithShip(int memberNumber = 2, Type? memberType = null, bool memberNullable = false) =>
        [
            .. Model(),
            Entity(Guid.Parse("0f5d2c36-8b1e-4c62-9a57-6c1d1f3a0009"),
            [
                Property(1000001, typeof(Guid), false),
                new PropertyMetadata(7, "Ship", typeof(object), false)
                {
                    ValueType = new ValueTypeMetadata(typeof(object), [Property(1, typeof(string), false), Property(memberNumber, memberType ?? typeof(int), memberNullable)]),
                },
            ]),
        ];

        var baseline = SpoModelFingerprint.Compute(WithShip());
        Assert.Contains("V " + Frelis.SPO.Core.Schema.ValueMemberNumbers.Of(7, 2).ToString(CultureInfo.InvariantCulture) + " Int32 notnull", SpoModelFingerprint.CanonicalText(WithShip()), StringComparison.Ordinal);
        var variants = new Dictionary<string, EntityMetadata[]>
        {
            ["member number"] = WithShip(memberNumber: 3),
            ["member slot type"] = WithShip(memberType: typeof(long)),
            ["member nullability"] = WithShip(memberNullable: true),
        };
        foreach (var (name, model) in variants)
            Assert.True(baseline != SpoModelFingerprint.Compute(model), name);
        Assert.Equal(variants.Count + 1, variants.Values.Select(SpoModelFingerprint.Compute).Append(baseline).Distinct().Count());
    }

    // Card P1.F26.21: the soft delete and versioning each entity has in effect (the model's switches included), and the model's tenant and company mode.
    [Fact]
    public void FingerprintCoversTheEffectiveSwitchesAndTheContextModes()
    {
        static string Of(Func<SpoModelBuilder, SpoModelBuilder> configure) => SpoModelFingerprint.Of(configure(new SpoModelBuilder().AddModule<RqModule>()).Define());

        var baseline = Of(static b => b);
        var variants = new Dictionary<string, string>
        {
            ["soft delete off for the model"] = Of(static b => b.UseSoftDelete(false)),
            ["versioning off for the model"] = Of(static b => b.UseVersioning(false)),
            ["tenant mode"] = Of(static b => b.UseTenantMode()),
            ["company mode"] = Of(static b => b.UseCompanyMode()),
        };
        foreach (var (name, fingerprint) in variants)
            Assert.True(baseline != fingerprint, name);
        Assert.Equal(variants.Count + 1, variants.Values.Append(baseline).Distinct().Count());
        // The same settings give the same fingerprint, from the definition and from the client model bound to it.
        Assert.Equal(baseline, Of(static b => b.UseSoftDelete(true)));
        var definition = new SpoModelBuilder().AddModule<RqModule>().UseVersioning(false).Define();
        Assert.Equal(SpoModelFingerprint.Of(definition), SpoModelFingerprint.Of(definition.BindRemote()));
        // An entity's own switch wins over the model's: a class that keeps soft delete on its own is not changed by the model's switch; one that
        // inherits the model's is.
        static EntityMetadata[] Deletable(bool? own) =>
            [new EntityMetadata(new EntityId(InvoiceId), "Invoice", [Property(1000001, typeof(Guid), false), Property(1000004, typeof(bool), false)],
                baseObject: new SpoBaseObjectSettings(own, null))];
        var off = SpoModelFingerprint.ModelSettings.Default with { SoftDelete = false };
        Assert.Equal(SpoModelFingerprint.Compute(Deletable(true)), SpoModelFingerprint.Compute(Deletable(true), off));
        Assert.NotEqual(SpoModelFingerprint.Compute(Deletable(null)), SpoModelFingerprint.Compute(Deletable(null), off));
    }

    [Fact]
    public void FingerprintIgnoresNamesThatNeverTravel()
    {
        var model = Model();
        var renamed = model.Select(e => new EntityMetadata(e.Id, e.ClrName + "Renamed",
            e.Properties.Select(p => new PropertyMetadata(p.Number, p.ClrName + "X", p.ClrType, p.IsNullable, p.EnumUnderlyingType, columnName: "c" + p.Number)),
            tableName: "t_" + e.ClrName, baseObject: e.BaseObject)
        {
            Associations = e.Associations,
            CompanyOwned = e.CompanyOwned,
        }).ToArray();

        Assert.Equal(SpoModelFingerprint.Compute(model), SpoModelFingerprint.Compute(renamed));
    }

    [Fact]
    public void WireMessagesAreLocalized()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            var messages = new Dictionary<string, string>();
            foreach (var culture in new[] { "en", "de", "hr", "es", "ja-JP" })
            {
                CultureInfo.CurrentUICulture = new CultureInfo(culture);
                var error = Assert.Throws<SpoWireException>(() => SpoWireValue.From("x").ToClr(Property(12, typeof(int), isNullable: false)));
                Assert.Equal("SPO1200", error.Code);
                Assert.Contains("12", error.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("\"x\"", error.Message, StringComparison.Ordinal);
                messages[culture] = error.Message;
                Assert.Throws<SpoWireException>(() => SpoWireJson.Read("{\"x\":1}"u8, SpoWireJsonContext.Default.SpoRemoteSessionRequest));
            }
            Assert.Equal(4, messages.Values.Distinct().Count());
            Assert.Equal(messages["en"], messages["ja-JP"]);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static SpoRemoteQuery FullQuery(JsonElement filter) => new()
    {
        Entity = InvoiceId,
        Filter = filter,
        Sort = [new SpoRemoteSort { Path = [5, 2], Descending = true }, new SpoRemoteSort { Path = [1] }],
        Skip = 20,
        Take = 10,
        After = "cursor",
        Keyset = true,
        Include = [["Customer"], ["Lines", "Product"]],
        Select = [[1], [5, 2]],
        IncludeDeleted = true,
        OnlyDeleted = false,
        ReadOnly = true,
        Terminal = SpoRemoteTerminal.FirstOrDefault,
    };

    // Two entities: an invoice with a Guid key, an amount, a sequential number in a series and a reference to a customer.
    private static EntityMetadata[] Model(bool extraField = false, Type? amountType = null, bool amountNullable = false, Type? keyType = null,
        bool noKey = false, Guid? customerTarget = null, bool softDelete = true, bool companyOwned = false, bool sequential = false)
    {
        var invoiceProperties = new List<PropertyMetadata>
        {
            Property(1, typeof(string), false),
            Property(2, amountType ?? typeof(decimal), amountNullable),
            Property(3, typeof(Guid), true),
            new(4, "Number", typeof(int), false) { Sequential = sequential ? new SequentialMetadata([1]) : null },
            Property(5, typeof(Color), false),
        };
        if (!noKey)
            invoiceProperties.Add(Property(1000001, keyType ?? typeof(Guid), false));
        if (extraField)
            invoiceProperties.Add(Property(6, typeof(string), true));
        var invoice = new EntityMetadata(new EntityId(InvoiceId), "Invoice", invoiceProperties, baseObject: new SpoBaseObjectSettings(softDelete, true))
        {
            Associations = [Reference("Customer", customerTarget ?? CustomerId, 3)],
            CompanyOwned = companyOwned,
        };
        var customer = new EntityMetadata(new EntityId(CustomerId), "Customer",
            [Property(1000001, typeof(Guid), false), Property(1, typeof(string), false), Property(2, typeof(DateTimeOffset), true)],
            baseObject: new SpoBaseObjectSettings(null, null));
        return [invoice, customer];
    }

    private static EntityMetadata Entity(Guid id, IEnumerable<PropertyMetadata> properties) =>
        new(new EntityId(id), "E" + id.ToString("N")[..4], properties, baseObject: new SpoBaseObjectSettings(true, true));

    private static PropertyMetadata Property(int number, Type type, bool isNullable) =>
        new(number, "P" + number.ToString(CultureInfo.InvariantCulture), type, isNullable, type.IsEnum ? Enum.GetUnderlyingType(type) : null);

    private static AssociationMetadata Reference(string name, Guid target, int field) =>
        new(name, name + "_Link", AssociationKind.Reference, new EntityId(target), typeof(object), [field],
            getValue: static _ => null, setValue: static (_, _) => { }, getIsLoaded: static _ => false, setIsLoaded: static (_, _) => { });

    private static string Text(SpoWireValue value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            value.WriteTo(writer);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static object? Decode(object value, SpoWireType type)
    {
        var json = Encoding.UTF8.GetBytes(Text(SpoWireValue.From(value)));
        var reader = new Utf8JsonReader(json);
        reader.Read();
        return SpoWireValue.FromJson(JsonElement.ParseValue(ref reader)).ToClr(type);
    }

    private static T RoundTrip<T>(T message, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class =>
        SpoWireJson.Read(SpoWireJson.Write(message, info), info);

    // Write, read and write again: the two texts are equal, so nothing was lost or added on the way.
    private static T AssertRoundTrip<T>(T message, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class
    {
        var first = SpoWireJson.Write(message, info);
        var back = SpoWireJson.Read(first, info);
        Assert.Equal(Encoding.UTF8.GetString(first), Encoding.UTF8.GetString(SpoWireJson.Write(back, info)));
        return back;
    }

    private static void AssertRefused<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class
    {
        var error = Assert.Throws<SpoWireException>(() => SpoWireJson.Read(Encoding.UTF8.GetBytes(json), info));
        Assert.Equal("SPO1200", error.Code);
    }
}
