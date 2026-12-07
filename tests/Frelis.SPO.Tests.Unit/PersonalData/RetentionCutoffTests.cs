using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.PersonalData;
using Xunit;

namespace Frelis.SPO.Tests.Unit.PersonalData;

/// <summary>Unit tests for calendar-clamped retention cut-off arithmetic (D-94, D-61, card P1.F17.5).</summary>
public sealed class RetentionCutoffTests
{
    [Fact]
    public void MonthEndClampingSubtractOneMonthFromMarch31()
    {
        // Non-leap year: 31 March 2026 - 1 month = 28 February 2026.
        Assert.Equal(new DateOnly(2026, 2, 28), RetentionCutoff.ComputeCutoffDate(new DateOnly(2026, 3, 31), SpoRetentionPeriod.Parse("P1M")));
        // Leap year: 31 March 2024 - 1 month = 29 February 2024.
        Assert.Equal(new DateOnly(2024, 2, 29), RetentionCutoff.ComputeCutoffDate(new DateOnly(2024, 3, 31), SpoRetentionPeriod.Parse("P1M")));
    }

    [Fact]
    public void LeapDayClampingSubtractOneYearFromFeb29()
    {
        Assert.Equal(new DateOnly(2023, 2, 28), RetentionCutoff.ComputeCutoffDate(new DateOnly(2024, 2, 29), SpoRetentionPeriod.Parse("P1Y")));
        Assert.Equal(new DateOnly(2020, 2, 29), RetentionCutoff.ComputeCutoffDate(new DateOnly(2024, 2, 29), SpoRetentionPeriod.Parse("P4Y")));
    }

    [Fact]
    public void WeeksAndCompoundPeriodsWork()
    {
        Assert.Equal(new DateOnly(2026, 4, 17), RetentionCutoff.ComputeCutoffDate(new DateOnly(2026, 5, 1), SpoRetentionPeriod.Parse("P2W")));
        Assert.Equal(new DateOnly(2025, 2, 18), RetentionCutoff.ComputeCutoffDate(new DateOnly(2026, 3, 31), SpoRetentionPeriod.Parse("P1Y1M10D")));
    }

    [Fact]
    public void ParameterValuesMatchEachStoredForm()
    {
        var cutoff = new DateOnly(2025, 6, 15);
        Assert.Equal(cutoff, RetentionCutoff.ToParameterValue(cutoff, SpoStorageType.DateOnly));

        var dt = Assert.IsType<DateTime>(RetentionCutoff.ToParameterValue(cutoff, SpoStorageType.DateTime));
        Assert.Equal(DateTimeKind.Utc, dt.Kind);
        Assert.Equal(new DateTime(2025, 6, 15, 0, 0, 0, DateTimeKind.Utc), dt);

        var dto = Assert.IsType<DateTimeOffset>(RetentionCutoff.ToParameterValue(cutoff, SpoStorageType.DateTimeOffset));
        Assert.Equal(TimeSpan.Zero, dto.Offset);
        Assert.Equal(new DateTimeOffset(2025, 6, 15, 0, 0, 0, TimeSpan.Zero), dto);
    }

    [Fact]
    public void ComputeExpiredSinceHandlesDateOnlyDateTimeAndDateTimeOffset()
    {
        var period = SpoRetentionPeriod.Parse("P2Y");
        Assert.Equal(new DateOnly(2026, 3, 10), RetentionCutoff.ComputeExpiredSince(new DateOnly(2024, 3, 10), period));
        Assert.Equal(new DateOnly(2026, 3, 10), RetentionCutoff.ComputeExpiredSince(new DateTime(2024, 3, 10, 14, 30, 0, DateTimeKind.Utc), period));
        Assert.Equal(new DateOnly(2026, 3, 10), RetentionCutoff.ComputeExpiredSince(new DateTimeOffset(2024, 3, 10, 23, 0, 0, TimeSpan.Zero), period));
    }
}
