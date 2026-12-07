using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Row locks on a real SQL Server (D-86, card P1.F7.3, P1.F12.9): the table hints <c>UPDLOCK</c>, <c>REPEATABLEREAD</c>, <c>ROWLOCK</c>, <c>NOWAIT</c> and <c>SET LOCK_TIMEOUT</c>.</summary>
[Collection(LockTestCollection.Name)]
public sealed class SqlServerRowLockTests(SqlServerFixture fixture) : Conformance.RowLockTests(fixture), IClassFixture<SqlServerFixture>
{
    // 1222: "Lock request time out period exceeded", for a LOCK_TIMEOUT that ran out and for NOWAIT on a locked row.
    protected override bool IsProviderLockError(Exception exception) => exception is SqlException { Number: 1222 };

    // An update lock (UPDLOCK) and a shared lock are compatible on SQL Server: the request for the update lock is granted, and the
    // UPDATE behind it waits for the shared lock. The shared tests check the writer instead.
    protected override bool ExclusiveWaitsForShared => false;

    // Milliseconds; -1 is "wait for ever".
    protected override string LockWaitQuery => "SELECT @@LOCK_TIMEOUT";

    protected override string SetSessionLockWait(int milliseconds) =>
        "SET LOCK_TIMEOUT " + milliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture);

    protected override long LockWaitOf(ISpoObjectSpace space)
    {
        var connection = (SqlServerSpoConnection)((SpoObjectSpace)space).RowConnection!; // Safe: the SQL Server connection has the typed row path.
        using var command = new SqlCommand(LockWaitQuery, connection.Connection, connection.CurrentInner);
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [ConformanceFact]
    public async Task ALockedReadThatMeetsANewerRowUnderSnapshotIsTheTypedSerializationError()
    {
        var model = new SpoModelBuilder().AddModule<GetForUpdateModule>().Build(NewProvider());
        Guid id;
        await using (var seed = model.OpenObjectSpace(Db))
        {
            var created = seed.CreateObject<Person>();
            (created.Name, created.Balance, created.Level, created.Joined) = ("ann", 1m, Tier.Basic, DateTimeOffset.UnixEpoch);
            await seed.CommitChangesAsync();
            id = created.Id;
        }

        await using var space = model.OpenObjectSpace(Db);
        await using var other = model.OpenObjectSpace(Db);

        var error = await Record.ExceptionAsync(() => space.ExecuteInTransactionAsync(async _ =>
        {
            // The first read fixes the SNAPSHOT transaction's version point.
            Assert.NotNull(await space.GetObjectByKeyAsync<Person>(id));

            var theirs = (await other.GetObjectByKeyAsync<Person>(id))!;
            theirs.Name = "theirs";
            await other.CommitChangesAsync();

            // WITH (UPDLOCK, ROWLOCK) under SNAPSHOT detects the newer committed version and raises error 3960.
            await space.GetForUpdateAsync<Person>(id, SpoLockMode.Exclusive);
        }, new SpoTransactionOptions { Isolation = SpoIsolationLevel.RepeatableRead }));

        var serialization = Assert.IsType<SpoSerializationException>(error);
        Assert.Equal("SPO1115", serialization.Code);
        var sql = Assert.IsType<SqlException>(serialization.InnerException);
        Assert.Equal(3960, sql.Number);

        // With retries enabled, a snapshot conflict at GetForUpdate retries and reads the committed change on attempt 2.
        await using var retrySpace = model.OpenObjectSpace(Db);
        var attempts = new List<int>();
        var locked = await retrySpace.ExecuteInTransactionAsync(async scope =>
        {
            attempts.Add(scope.Attempt);
            // Force a DB read so SQL Server fixes the SNAPSHOT transaction's version point before `other` commits.
            Assert.Equal(1, await retrySpace.Query<Person>().CountAsync());
            if (scope.Attempt == 1)
            {
                var theirs = (await other.GetObjectByKeyAsync<Person>(id))!;
                theirs.Name = "retried";
                await other.CommitChangesAsync();
            }
            return await retrySpace.GetForUpdateAsync<Person>(id, SpoLockMode.Exclusive);
        }, new SpoTransactionOptions { Isolation = SpoIsolationLevel.RepeatableRead, Retries = 2 });
        Assert.Equal([1, 2], attempts);
        Assert.Equal("retried", locked!.Name);
    }

    [ConformanceFact]
    public void OnTheApplicationsConnectionOutsideATransactionTheLockWaitIsRestoredAfterCommitAndRollback()
    {
        var model = new SpoModelBuilder().AddModule<GetForUpdateModule>().Build(NewProvider());
        using (var seed = model.OpenObjectSpace(Db))
            seed.CommitChanges();

        using var app = Db.OpenApplicationConnection();
        app.Execute(SetSessionLockWait(4321));
        long Wait() => Convert.ToInt64(app.Scalar(LockWaitQuery), System.Globalization.CultureInfo.InvariantCulture);

        using var space = app.OpenObjectSpace(model, inTransaction: false);
        space.ExecuteInTransaction(_ => Assert.Equal(10_000, LockWaitOf(space)));
        Assert.Equal(4321, Wait());

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            Assert.Equal(10_000, LockWaitOf(space));
            throw new InvalidOperationException("stop");
        }));
        Assert.Equal(4321, Wait());
    }
}
