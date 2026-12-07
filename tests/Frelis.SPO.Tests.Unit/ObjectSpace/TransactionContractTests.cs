using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.ObjectSpace;

/// <summary>The values of the transaction contract (D-86, card P1.F7.1a): savepoint names, the lock wait, and what a provider without savepoints does.</summary>
public sealed class TransactionContractTests
{
    [Theory]
    [InlineData(1, 1, "spo_1_1")]
    [InlineData(0, 7, "spo_0_7")]
    [InlineData(12, 345, "spo_12_345")]
    [InlineData(int.MaxValue, int.MaxValue, "spo_2147483647_2147483647")]
    public void ASavepointNameIsBuiltFromItsTwoNumbersOnly(int depth, int sequence, string expected)
    {
        var savepoint = new SpoSavepoint(depth, sequence);

        Assert.Equal(expected, savepoint.Name);
        Assert.Matches("^spo_[0-9]+_[0-9]+$", savepoint.Name);
        Assert.True(savepoint.Name.Length <= 25); // SQL Server allows 32
    }

    [Theory]
    [InlineData("ar-SA")]
    [InlineData("fa-IR")]
    [InlineData("hr-HR")]
    public void ASavepointNameUsesInvariantDigitsInEveryCulture(string culture)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
        try
        {
            Assert.Equal("spo_3_1200", new SpoSavepoint(3, 1200).Name);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ASavepointRefusesNumbersThatAreNotAPlace()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoSavepoint(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoSavepoint(1, 0));
        Assert.Throws<InvalidOperationException>(() => default(SpoSavepoint).Name);
    }

    public static TheoryData<TimeSpan> UnboundedWaits =>
        [Timeout.InfiniteTimeSpan, TimeSpan.FromSeconds(-5), TimeSpan.FromMilliseconds(int.MaxValue + 1d), TimeSpan.MaxValue];

    [Theory]
    [MemberData(nameof(UnboundedWaits))]
    public void ALockWaitIsAlwaysBounded(TimeSpan wait)
    {
        Assert.Throws<ArgumentException>(() => new SpoTransactionOptions { LockWait = wait });
        Assert.Throws<ArgumentException>(() => new SpoModelBuilder().UseLockWait(wait));
        Assert.ThrowsAny<ArgumentException>(() => new SpoTransactionStart(wait));
    }

    [Fact]
    public void ABoundedLockWaitIsKept()
    {
        Assert.Null(new SpoTransactionOptions().LockWait);
        Assert.Equal(TimeSpan.Zero, new SpoTransactionOptions { LockWait = TimeSpan.Zero }.LockWait);
        Assert.Equal(TimeSpan.FromMilliseconds(int.MaxValue), new SpoTransactionOptions { LockWait = TimeSpan.FromMilliseconds(int.MaxValue) }.LockWait);
        Assert.Equal(TimeSpan.FromSeconds(3), new SpoTransactionStart(TimeSpan.FromSeconds(3)).LockWait);
        Assert.Equal(TimeSpan.FromSeconds(10), SpoModel.DefaultLockWait);
    }

    [Theory]
    [InlineData("en", "A lock wait is a bounded time")]
    [InlineData("de", "Eine Sperrwartezeit ist eine begrenzte Zeit")]
    [InlineData("es", "Una espera de bloqueo es un tiempo limitado")]
    [InlineData("hr", "Čekanje na zaključavanje je ograničeno vrijeme")]
    public void TheLockWaitMessageIsTranslated(string culture, string expected)
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
        try
        {
            var ex = Assert.Throws<ArgumentException>(() => new SpoTransactionOptions { LockWait = Timeout.InfiniteTimeSpan });
            Assert.StartsWith(expected, ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    // A provider written before savepoints existed still compiles (D-64); each savepoint member then names the missing capability.
    private sealed class OldTransaction : ISpoTransaction
    {
        public void Commit() { }
        public Task CommitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public void Rollback() { }
        public Task RollbackAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void ATransactionWithoutSavepointsNamesTheMissingCapability()
    {
        ISpoTransaction transaction = new OldTransaction();
        var savepoint = new SpoSavepoint(1, 1);

        Action[] calls =
        [
            () => transaction.CreateSavepoint(savepoint),
            () => transaction.ReleaseSavepoint(savepoint),
            () => transaction.RollbackToSavepoint(savepoint),
            () => _ = transaction.CreateSavepointAsync(savepoint, default),
            () => _ = transaction.ReleaseSavepointAsync(savepoint, default),
            () => _ = transaction.RollbackToSavepointAsync(savepoint, default),
        ];
        foreach (var call in calls)
        {
            var ex = Assert.Throws<SpoCapabilityMissingException>(call);
            Assert.Equal(SpoCapability.Savepoints, ex.Capability);
            Assert.Equal("SPO1001", ex.Code);
        }
    }
}
