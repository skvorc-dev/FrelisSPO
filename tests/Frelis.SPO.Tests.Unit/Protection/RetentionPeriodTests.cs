using Frelis.SPO.Abstractions.Metadata;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

/// <summary>The retention period and the purpose grammar (card P1.F17.1, D-94).</summary>
public sealed class RetentionPeriodTests
{
    [Theory]
    [InlineData("P10Y", 10, 0, 0, 0)]
    [InlineData("P1Y6M", 1, 6, 0, 0)]
    [InlineData("P1Y2M3D", 1, 2, 0, 3)]
    [InlineData("P12M", 0, 12, 0, 0)]
    [InlineData("P30D", 0, 0, 0, 30)]
    [InlineData("P2W", 0, 0, 2, 0)]
    [InlineData("P0Y1M", 0, 1, 0, 0)]
    [InlineData("P9999Y", 9999, 0, 0, 0)]
    [InlineData("P1M1D", 0, 1, 0, 1)]
    public void ARetentionOfTheGrammarIsAccepted(string text, int years, int months, int weeks, int days)
    {
        Assert.True(SpoRetentionPeriod.TryParse(text, out var period));

        Assert.Equal((years, months, weeks, days), (period.Years, period.Months, period.Weeks, period.Days));
        Assert.Equal(period, SpoRetentionPeriod.Parse(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("P")]
    [InlineData("P0D")]
    [InlineData("P0Y0M0D")]
    [InlineData("P0W")]
    [InlineData("p1y")]
    [InlineData("P1y")]
    [InlineData("P1Y1Y")]
    [InlineData("P1D1M")]
    [InlineData("P1M1Y")]
    [InlineData("P1W1D")]
    [InlineData("P1Y1W")]
    [InlineData("P1D1W")]
    [InlineData("P1W1W")]
    [InlineData("PT1H")]
    [InlineData("P1YT1H")]
    [InlineData("P1DT1H")]
    [InlineData("P-1Y")]
    [InlineData("P+1Y")]
    [InlineData("P 1Y")]
    [InlineData("P1Y ")]
    [InlineData(" P1Y")]
    [InlineData("P1.5Y")]
    [InlineData("P1,5Y")]
    [InlineData("P10000Y")]
    [InlineData("P00001Y")]
    [InlineData("P1")]
    [InlineData("PY")]
    [InlineData("P1X")]
    [InlineData("P١Y")] // an Arabic-Indic digit is not an ASCII digit
    [InlineData("P1Y\n")]
    public void ARetentionOutsideTheGrammarIsRefused(string? text)
    {
        Assert.False(SpoRetentionPeriod.TryParse(text, out var period));
        Assert.Null(period);
        Assert.Throws<FormatException>(() => SpoRetentionPeriod.Parse(text!));
    }

    [Fact]
    public void ThePartsAreKeptSoAYearIsNotTwelveMonths()
    {
        Assert.NotEqual(SpoRetentionPeriod.Parse("P1Y"), SpoRetentionPeriod.Parse("P12M"));
        Assert.NotEqual(SpoRetentionPeriod.Parse("P1W"), SpoRetentionPeriod.Parse("P7D"));
        Assert.Equal(SpoRetentionPeriod.Parse("P1Y2M"), new SpoRetentionPeriod(1, 2));
        Assert.Equal(SpoRetentionPeriod.Parse("P1Y2M").GetHashCode(), new SpoRetentionPeriod(1, 2).GetHashCode());
        Assert.False(SpoRetentionPeriod.Parse("P1Y").Equals((object?)null));
    }

    [Theory]
    [InlineData("P10Y")]
    [InlineData("P1Y6M")]
    [InlineData("P1Y2M3D")]
    [InlineData("P2W")]
    [InlineData("P12M")]
    public void ToStringWritesTheGrammarBack(string text) => Assert.Equal(text, SpoRetentionPeriod.Parse(text).ToString());

    [Fact]
    public void ZeroIsNotAPeriodNeitherDefaultNorByConstruction()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoRetentionPeriod());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoRetentionPeriod(0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoRetentionPeriod(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoRetentionPeriod(10000));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpoRetentionPeriod.FromWeeks(0));
        Assert.Equal("P3W", SpoRetentionPeriod.FromWeeks(3).ToString());
    }

    [Theory]
    [InlineData("2026-03-31", "P1M", "2026-04-30")]
    [InlineData("2026-01-31", "P1M", "2026-02-28")]
    [InlineData("2024-01-31", "P1M", "2024-02-29")]
    [InlineData("2024-02-29", "P1Y", "2025-02-28")]
    [InlineData("2024-02-29", "P4Y", "2028-02-29")]
    [InlineData("2024-02-29", "P12M", "2025-02-28")]
    [InlineData("2026-12-31", "P1Y1M", "2028-01-31")]
    [InlineData("2026-11-28", "P2W", "2026-12-12")]
    [InlineData("2026-11-28", "P1M3D", "2026-12-31")]
    public void AddingClampsToTheEndOfAShorterMonth(string from, string period, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), SpoRetentionPeriod.Parse(period).AddTo(DateOnly.Parse(from)));

    [Theory]
    [InlineData("2026-03-31", "P1M", "2026-02-28")]
    [InlineData("2024-03-31", "P1M", "2024-02-29")]
    [InlineData("2024-02-29", "P1Y", "2023-02-28")]
    [InlineData("2026-11-28", "P1W", "2026-11-21")]
    [InlineData("2026-11-28", "P10Y", "2016-11-28")]
    public void SubtractingClampsTheSameWay(string from, string period, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), SpoRetentionPeriod.Parse(period).SubtractFrom(DateOnly.Parse(from)));

    [Fact]
    public void ADateTimeKeepsItsKindAndTimeOfDay()
    {
        var utc = new DateTime(2024, 2, 29, 13, 45, 6, DateTimeKind.Utc);
        var local = new DateTime(2024, 2, 29, 13, 45, 6, DateTimeKind.Local);
        var period = SpoRetentionPeriod.Parse("P1Y");

        Assert.Equal(new DateTime(2025, 2, 28, 13, 45, 6, DateTimeKind.Utc), period.AddTo(utc));
        Assert.Equal(DateTimeKind.Utc, period.AddTo(utc).Kind);
        Assert.Equal(DateTimeKind.Local, period.SubtractFrom(local).Kind);
        Assert.Equal(new DateTime(2023, 2, 28, 13, 45, 6, DateTimeKind.Local), period.SubtractFrom(local));
    }

    [Fact]
    public void ADateTimeOffsetKeepsItsOffsetAndCalendar()
    {
        var time = new DateTimeOffset(2026, 3, 31, 23, 30, 0, TimeSpan.FromHours(2));
        var period = SpoRetentionPeriod.Parse("P1M");

        var after = period.AddTo(time);
        var before = period.SubtractFrom(time);

        Assert.Equal(new DateTimeOffset(2026, 4, 30, 23, 30, 0, TimeSpan.FromHours(2)), after);
        Assert.Equal(TimeSpan.FromHours(2), after.Offset);
        Assert.Equal(new DateTimeOffset(2026, 2, 28, 23, 30, 0, TimeSpan.FromHours(2)), before);
    }

    [Fact]
    public void ARangeOverflowIsAnArgumentOutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SpoRetentionPeriod.Parse("P9999Y").AddTo(DateOnly.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpoRetentionPeriod.Parse("P9999Y").SubtractFrom(DateTime.MinValue));
    }

    [Theory]
    [InlineData("Billing", true)]
    [InlineData("a", true)]
    [InlineData("Billing.Invoices", true)]
    [InlineData("a.b.c1", true)]
    [InlineData("1.2", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData(".Billing", false)]
    [InlineData("Billing.", false)]
    [InlineData("Billing..Invoices", false)]
    [InlineData("Billing Invoices", false)]
    [InlineData("Billing-Invoices", false)]
    [InlineData("Billing_Invoices", false)]
    [InlineData("Rechnungswürde", false)]
    [InlineData("Billing\n", false)]
    [InlineData("'; DROP TABLE x; --", false)]
    public void ThePurposeGrammarIsLettersDigitsAndSingleDots(string? purpose, bool valid) => Assert.Equal(valid, SpoPurposeRules.IsValid(purpose));

    [Fact]
    public void ThePurposeIsAtMostSixtyFourCharacters()
    {
        Assert.True(SpoPurposeRules.IsValid(new string('a', 64)));
        Assert.False(SpoPurposeRules.IsValid(new string('a', 65)));
    }

    [Fact]
    public void ProtectionMetadataTakesTheDescriptionsAndKeepsTheRules()
    {
        var personal = new ProtectionMetadata(true, purpose: "Billing", retention: "P10Y", retentionFrom: "InvoiceDate", retentionFromField: 4,
            legalBasis: SpoLegalBasis.LegalObligation, exportExclude: true);

        Assert.Equal("Billing", personal.Purpose);
        Assert.Equal(SpoRetentionPeriod.Parse("P10Y"), personal.Retention);
        Assert.Equal("InvoiceDate", personal.RetentionFrom);
        Assert.Equal(4, personal.RetentionFromField);
        Assert.Equal(SpoLegalBasis.LegalObligation, personal.LegalBasis);
        Assert.True(personal.ExportExclude);
        // Confidential data may carry a purpose and a retention, nothing else of the description.
        var confidential = new ProtectionMetadata(false, purpose: "Payroll", retention: "P5Y");
        Assert.Equal("Payroll", confidential.Purpose);
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(false, legalBasis: SpoLegalBasis.Consent));
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(false, exportExclude: true));
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(false, purpose: "Payroll", retentionFrom: "Hired"));
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(false, retain: true));
    }

    [Theory]
    [InlineData(null, "P1Y", null)]
    [InlineData(null, null, "Hired")]
    [InlineData("Bad purpose", null, null)]
    [InlineData("Billing", "P0D", null)]
    [InlineData("Billing", "P1Y", " ")]
    public void ProtectionMetadataRefusesARetentionWithoutAPurposeAndInvalidText(string? purpose, string? retention, string? from) =>
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(true, purpose: purpose, retention: retention, retentionFrom: from));

    [Fact]
    public void ProtectionMetadataRefusesAnUndefinedLegalBasisAndASourceNumberWithoutItsName()
    {
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(true, legalBasis: (SpoLegalBasis)99));
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(true, purpose: "Billing", retentionFromField: 3));
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(true, purpose: "Billing", retentionFrom: "InvoiceDate", retentionFromField: 0));
    }
}
