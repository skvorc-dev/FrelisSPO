using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Diagnostics;

/// <summary>The numbers of the trace events are a contract: a log filter written against them keeps working (card P1.F5.9).</summary>
public sealed class SpoTraceEventTests
{
    [Theory]
    [InlineData(SpoTraceEvent.CommandStart, 1000)]
    [InlineData(SpoTraceEvent.FirstRow, 1001)]
    [InlineData(SpoTraceEvent.CommandFinish, 1002)]
    [InlineData(SpoTraceEvent.CommandFailed, 1003)]
    [InlineData(SpoTraceEvent.CommitFinished, 1100)]
    [InlineData(SpoTraceEvent.CommitFailed, 1101)]
    [InlineData(SpoTraceEvent.TraceFailed, 1900)]
    [InlineData(SpoTraceEvent.ChangesDiscarded, 2000)]
    [InlineData(SpoTraceEvent.RawUnfiltered, 2100)]
    [InlineData(SpoTraceEvent.SecurityRoleUnknown, 2200)]
    [InlineData(SpoTraceEvent.SecurityRuleBroken, 2201)]
    [InlineData(SpoTraceEvent.SecurityChangeSinkFailed, 2202)]
    [InlineData(SpoTraceEvent.TenantKeysUnprotected, 2300)]
    [InlineData(SpoTraceEvent.RepeatedStatement, 2400)]
    [InlineData(SpoTraceEvent.SlowStatement, 2401)]
    [InlineData(SpoTraceEvent.ParameterValuesLogged, 2402)]
    [InlineData(SpoTraceEvent.RetryAttempt, 2403)]
    [InlineData(SpoTraceEvent.ViewUnrestricted, 2500)]
    [InlineData(SpoTraceEvent.FileContentNotDeleted, 2600)]
    [InlineData(SpoTraceEvent.ColumnDefaultDiffers, 2700)]
    public void EveryEventKeepsItsNumber(SpoTraceEvent id, int number) => Assert.Equal(number, (int)id);

    [Fact]
    public void NoNumberIsUsedTwiceAndEveryEventIsPinned()
    {
        var values = Enum.GetValues<SpoTraceEvent>();

        Assert.Equal(values.Length, values.Select(v => (int)v).Distinct().Count());
        Assert.Equal(20, values.Length); // a new event adds a row to the theory above
    }

    [Theory]
    [InlineData(SpoTraceOperation.Get, 0)]
    [InlineData(SpoTraceOperation.Query, 1)]
    [InlineData(SpoTraceOperation.Load, 2)]
    [InlineData(SpoTraceOperation.Insert, 3)]
    [InlineData(SpoTraceOperation.Update, 4)]
    [InlineData(SpoTraceOperation.Delete, 5)]
    [InlineData(SpoTraceOperation.Schema, 6)]
    [InlineData(SpoTraceOperation.Raw, 7)]
    public void EveryOperationKeepsItsNumber(SpoTraceOperation operation, int number) => Assert.Equal(number, (int)operation);

    [Fact]
    public void UseTraceRefusesNull() =>
        Assert.Throws<ArgumentNullException>(() => new SpoModelBuilder().UseTrace(null!));
}
