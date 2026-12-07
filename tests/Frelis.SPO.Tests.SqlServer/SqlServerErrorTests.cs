using System.Globalization;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// Savepoint recovery, doomed transactions, truncation mapping and transient error retries against a real SQL Server
/// (D-86, D-120, card P1.F12.10).
/// </summary>
[Collection(LockTestCollection.Name)]
public sealed class SqlServerErrorTests(SqlServerFixture fixture) : ConformanceTests(fixture), IClassFixture<SqlServerFixture>
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(30);

    private static Person NewPerson(ISpoObjectSpace space, string name, Guid? id = null)
    {
        var created = space.CreateObject<Person>(id ?? Guid.Empty);
        (created.Name, created.Balance, created.Level, created.Joined) = (name, 1m, Tier.Basic, DateTimeOffset.UnixEpoch);
        return created;
    }

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), CultureInfo.InvariantCulture);

    private static short SessionIdOf(ISpoObjectSpace space)
    {
        var connection = (SqlServerSpoConnection)((SpoObjectSpace)space).RowConnection!;
        using var command = new SqlCommand("SELECT @@SPID", connection.Connection, connection.CurrentInner);
        return Convert.ToInt16(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private async Task WaitUntilSessionWaits(short spid)
    {
        using var watcher = new SqlConnection(Db.ConnectionString);
        await watcher.OpenAsync();
        var start = DateTime.UtcNow;
        while (true)
        {
            using var cmd = new SqlCommand($"SELECT count(*) FROM sys.dm_os_waiting_tasks WHERE session_id = {spid}", watcher);
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0)
                return;
            Assert.True(DateTime.UtcNow - start < WaitLimit, $"Session {spid} never entered a wait.");
            await Task.Delay(10);
        }
    }

    [ConformanceFact]
    public async Task ADeadlockVictimInsideABlockDoomsTheTransactionAndRetriesWhenOptedIn()
    {
        var model = new SpoModelBuilder().AddModule<GetForUpdateModule>().UseLockWait(TimeSpan.FromSeconds(30)).Build(NewProvider());
        Guid aId, bId;
        await using (var seed = model.OpenObjectSpace(Db))
        {
            var a = NewPerson(seed, "A");
            var b = NewPerson(seed, "B");
            await seed.CommitChangesAsync();
            aId = a.Id;
            bId = b.Id;
        }

        // Force a 2-session deadlock: session 1 locks A then asks for B; session 2 locks B then asks for A.
        await using var first = model.OpenObjectSpace(Db);
        await using var second = model.OpenObjectSpace(Db);
        using var firstLockedA = new ManualResetEventSlim();
        using var secondLockedB = new ManualResetEventSlim();
        short firstSpid = 0;

        var firstTask = Task.Run(() => first.ExecuteInTransaction(_ =>
        {
            firstSpid = SessionIdOf(first);
            first.GetForUpdate<Person>(aId, SpoLockMode.Exclusive)!.Name = "from-first";
            first.CommitChanges();
            firstLockedA.Set();
            Assert.True(secondLockedB.Wait(WaitLimit));
            first.GetForUpdate<Person>(bId, SpoLockMode.Exclusive);
        }));

        var secondTask = Task.Run(() => second.ExecuteInTransaction(_ =>
        {
            second.GetForUpdate<Person>(bId, SpoLockMode.Exclusive)!.Name = "from-second";
            second.CommitChanges();
            secondLockedB.Set();
            Assert.True(firstLockedA.Wait(WaitLimit));
            // Wait until session 1 is blocked on B before requesting A so SQL Server sees the cycle deterministically.
            WaitUntilSessionWaits(firstSpid).GetAwaiter().GetResult();
            second.GetForUpdate<Person>(aId, SpoLockMode.Exclusive);
        }));

        var errors = new List<Exception>();
        foreach (var task in new[] { firstTask, secondTask })
        {
            try
            {
                await task.WaitAsync(WaitLimit);
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        }

        // Exactly one session was chosen as deadlock victim and failed with SpoDeadlockException (1205).
        var victimError = Assert.Single(errors);
        var deadlock = Assert.IsType<SpoDeadlockException>(victimError);
        Assert.Equal(SpoDeadlockException.ErrorCode, deadlock.Code);
        var sql = Assert.IsType<SqlException>(deadlock.InnerException);
        Assert.Equal(1205, sql.Number);

        // Now provoke the same deadlock WITH Retries = 5: both blocks complete without error.
        await using var retryOne = model.OpenObjectSpace(Db);
        await using var retryTwo = model.OpenObjectSpace(Db);
        var gateA = 0;
        var gateB = 0;
        var r1 = Task.Run(() => retryOne.ExecuteInTransaction(scope =>
        {
            var p = retryOne.GetForUpdate<Person>(aId, SpoLockMode.Exclusive)!;
            if (scope.Attempt == 1 && Interlocked.Exchange(ref gateA, 1) == 0)
            {
                while (Volatile.Read(ref gateB) == 0)
                    Thread.Sleep(5);
            }
            p.Balance += 1m;
            retryOne.GetForUpdate<Person>(bId, SpoLockMode.Exclusive);
            retryOne.CommitChanges();
        }, new SpoTransactionOptions { Retries = 5 }));

        var r2 = Task.Run(() => retryTwo.ExecuteInTransaction(scope =>
        {
            var p = retryTwo.GetForUpdate<Person>(bId, SpoLockMode.Exclusive)!;
            if (scope.Attempt == 1 && Interlocked.Exchange(ref gateB, 1) == 0)
            {
                while (Volatile.Read(ref gateA) == 0)
                    Thread.Sleep(5);
            }
            p.Balance += 10m;
            retryTwo.GetForUpdate<Person>(aId, SpoLockMode.Exclusive);
            retryTwo.CommitChanges();
        }, new SpoTransactionOptions { Retries = 5 }));

        await Task.WhenAll(r1, r2).WaitAsync(WaitLimit);
        await using var check = model.OpenObjectSpace(Db);
        Assert.Equal(2m, (await check.GetObjectByKeyAsync<Person>(aId))!.Balance);
        Assert.Equal(11m, (await check.GetObjectByKeyAsync<Person>(bId))!.Balance);
    }

    [ConformanceFact]
    public void ADeadlockedInnerCommitCannotBeSwallowedAndFailsTheBlockWithTheSameDeadlockError()
    {
        var model = new SpoModelBuilder().AddModule<GetForUpdateModule>().UseLockWait(TimeSpan.FromSeconds(30)).Build(NewProvider());
        Guid aId, bId;
        using (var seed = model.OpenObjectSpace(Db))
        {
            aId = NewPerson(seed, "A").Id;
            bId = NewPerson(seed, "B").Id;
            seed.CommitChanges();
        }

        // Session 2 holds B and waits on A using an update inside CommitChanges while Session 1 holds A and asks for B in CommitChanges.
        using var blocker = model.OpenObjectSpace(Db);
        using var victim = model.OpenObjectSpace(Db);
        using var blockerLockedB = new ManualResetEventSlim();
        using var victimLockedA = new ManualResetEventSlim();
        short blockerSpid = 0;

        var blockerTask = Task.Run(() => blocker.ExecuteInTransaction(_ =>
        {
            blockerSpid = SessionIdOf(blocker);
            blocker.GetForUpdate<Person>(bId, SpoLockMode.Exclusive)!.Balance = 99m;
            blocker.CommitChanges();
            blockerLockedB.Set();
            Assert.True(victimLockedA.Wait(WaitLimit));
            // Give SQL Server time to see victim blocked on B, or cycle directly.
            try
            {
                blocker.GetForUpdate<Person>(aId, SpoLockMode.Exclusive);
            }
            catch (SpoDeadlockException)
            {
                // If blocker happened to be chosen as victim, test assertion below handles either victim cleanly.
                throw;
            }
        }));

        SpoDeadlockException? insideVictim = null;
        var victimReachedEnd = false;
        Exception? victimAtEnd = null;
        var victimTask = Task.Run(() =>
        {
            victimAtEnd = Record.Exception(() => victim.ExecuteInTransaction(_ =>
            {
                victim.GetForUpdate<Person>(aId, SpoLockMode.Exclusive)!.Balance = 2m;
                victim.CommitChanges();
                victimLockedA.Set();
                Assert.True(blockerLockedB.Wait(WaitLimit));
                WaitUntilSessionWaits(blockerSpid).GetAwaiter().GetResult();

                // Update B inside an inner CommitChanges: whichever transaction becomes deadlock victim invalidates its SqlTransaction.
                victim.GetObjectByKey<Person>(bId)!.Balance = 5m;
                try
                {
                    victim.CommitChanges();
                }
                catch (SpoDeadlockException ex)
                {
                    insideVictim = ex;
                    victimReachedEnd = true; // Swallow the deadlock error and let the block exit normally.
                }
            }));
        });

        Task.WaitAll([blockerTask.ContinueWith(_ => { }), victimTask], WaitLimit);

        // If victim met the deadlock inside CommitChanges and swallowed it, the block must still fail with the same error.
        if (insideVictim is not null)
        {
            Assert.True(victimReachedEnd);
            Assert.Same(insideVictim, victimAtEnd);
            Assert.Null(((SqlServerSpoConnection)((SpoObjectSpace)victim).RowConnection!).CurrentInner);
        }
        else
        {
            // Blocker was chosen as victim; assert it got SpoDeadlockException cleanly.
            Assert.True(blockerTask.IsFaulted);
            Assert.IsType<SpoDeadlockException>(blockerTask.Exception!.InnerException);
        }
    }

    [ConformanceFact]
    public void ATriggerThatThrowsDoomsTheTransactionAndPreventsTheBlockFromCommitting()
    {
        var model = new SpoModelBuilder().AddModule<InnerCommitModule>().Build(NewProvider());
        using (model.OpenObjectSpace(Db))
        {
        }
        var schema = ((SqlServerDatabase)Db).Schema;
        Db.Execute(
            $"CREATE TRIGGER [{schema}].[tr_person_boom] ON [{schema}].[Person] AFTER INSERT AS " +
            "BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted WHERE [Name] = N'boom') BEGIN THROW 51000, 'trigger aborted', 1; END END");

        using var space = model.OpenObjectSpace(Db);
        Person? early = null;
        Exception? inside = null;
        var reachedEnd = false;

        var atEnd = Record.Exception(() => space.ExecuteInTransaction(_ =>
        {
            early = NewPerson(space, "early");
            space.CommitChanges();

            NewPerson(space, "boom");
            inside = Assert.Throws<SqlException>(space.CommitChanges);
            Assert.Equal(51000, ((SqlException)inside).Number);
            // A trigger runs with XACT_ABORT ON, so the transaction is doomed (-1) or already rolled back by the
            // provider's recovery (0); either way it can no longer commit (never 1).
            var conn = (SqlServerSpoConnection)((SpoObjectSpace)space).RowConnection!;
            using var checkState = new SqlCommand("SELECT XACT_STATE()", conn.Connection, conn.CurrentInner);
            Assert.NotEqual(1, Convert.ToInt32(checkState.ExecuteScalar(), CultureInfo.InvariantCulture));
            reachedEnd = true; // Block swallows the trigger exception.
        }));

        Assert.True(reachedEnd);
        Assert.Same(inside, atEnd);
        Assert.Equal(0L, Count("Person")); // Early inner commit was rolled back because the doomed transaction cannot commit.
        Assert.True(space.IsNewObject(early!));
    }

    [ConformanceFact]
    public void TruncationInASingleWriteAndInABatchMapsToSpo1261WithoutLeakingTheValueAndRollsBackTheBatch()
    {
        const string secret = "secret-value-exceeding-ten";
        var definition = new SpoModelBuilder().AddModule<InnerCommitModule>().Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.BatchSize = 100));
        factory.Activate();
        var schema = ((SqlServerDatabase)Db).Schema;
        Db.Execute($"ALTER TABLE [{schema}].[Person] ALTER COLUMN [Name] nvarchar(10) NOT NULL");

        // Single-row write hitting server truncation (2628 / 8152): generic SpoValueException without driver text or truncated value.
        using (var single = factory.CreateObjectSpace())
        {
            NewPerson(single, secret);
            var error = Assert.Throws<SpoValueException>(single.CommitChanges);
            Assert.Equal(SpoValueException.ValueTooLongCode, error.Code);
            Assert.Equal("Person", error.Table);
            Assert.DoesNotContain(secret, error.Message, StringComparison.Ordinal);
            var sql = Assert.IsType<SqlException>(error.InnerException);
            Assert.True(sql.Number is 8152 or 2628, $"Expected 8152 or 2628, got {sql.Number}");
        }
        Assert.Equal(0L, Count("Person"));

        // Batch of updates inside a transaction block under statement-level abort: row 1..4 and 6..10 succeed unless the batch rolls back to its savepoint!
        using var space = factory.CreateObjectSpace();
        var people = new List<Person>();
        using (var seed = factory.CreateObjectSpace())
        {
            for (var i = 0; i < 10; i++)
                seed.CreateObject<Person>().Name = "ok-" + i;
            seed.CommitChanges();
        }

        space.ExecuteInTransaction(_ =>
        {
            var earlier = NewPerson(space, "kept");
            space.CommitChanges();

            people = space.Query<Person>().ToList().Where(p => p.Id != earlier.Id).ToList();
            for (var i = 0; i < people.Count; i++)
                people[i].Name = i == 4 ? secret : "u-" + i;

            // Update batch fails on row 5 -> rolls back the batch run savepoint (so rows 0..3 and 5..9 stay untouched), re-runs row-by-row -> SPO1261.
            var error = Assert.Throws<SpoValueException>(space.CommitChanges);
            Assert.Equal(SpoValueException.ValueTooLongCode, error.Code);
            Assert.DoesNotContain(secret, error.Message, StringComparison.Ordinal);

            // Transaction stays usable and earlier write is intact; fix row 5 and commit cleanly.
            people[4].Name = "fixed-4";
            space.CommitChanges();
        });

        Assert.Equal(11L, Count("Person"));
        Assert.Contains("fixed-4", Db.Rows("SELECT \"Name\" FROM \"Person\"").Select(r => Convert.ToString(r[0], CultureInfo.InvariantCulture)));
    }

    [ConformanceFact]
    public void AStatementLevelAbortBatchFailureRollsBackAllStatementsIncludingOnesAfterTheFailingRow()
    {
        var definition = new SpoModelBuilder().AddModule<BatchedInsertModule>().Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.BatchSize = 100));
        using (var seed = factory.CreateObjectSpace())
        {
            seed.CreateObject<BiNote>("keeper").Name = "taken";
            for (var i = 0; i < 20; i++)
                seed.CreateObject<BiNote>($"n-{i:D2}").Name = $"unique-{i:D2}";
            seed.CommitChanges();
        }
        var schema = ((SqlServerDatabase)Db).Schema;
        Db.Execute($"CREATE UNIQUE INDEX [ux_binote_name] ON [{schema}].[BiNote] ([Name])");

        using var space = factory.CreateObjectSpace();
        var notes = space.Query<BiNote>().ToList().Where(n => n.Id != "keeper").OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
        for (var i = 0; i < notes.Count; i++)
            notes[i].Name = i == 10 ? "taken" : "changed-" + i; // statement 10 clashes with untouched keeper while statements 0..9 and 11..19 would pass!

        var error = Assert.Throws<SpoUniqueViolationException>(space.CommitChanges);
        Assert.Equal(new SpoKeyValue("n-10"), error.Key);

        // Because the batch rolled back to its run savepoint under XACT_ABORT OFF, neither rows before nor after n-10 were changed.
        using var check = factory.CreateObjectSpace();
        var stored = check.Query<BiNote>().ToList().Where(n => n.Id != "keeper").ToList();
        Assert.Equal(20, stored.Count);
        Assert.All(stored, n => Assert.StartsWith("unique-", n.Name, StringComparison.Ordinal));
    }

    [ConformanceFact]
    public async Task ATransientErrorInABlockRetriesWithOptInAndFailsAsSpo1014DuringCommit()
    {
        var attempts = 0;
        var provider = CommitFaultProvider.Wrap(NewProvider(), onWrite: op =>
        {
            if (op == "insert Person" && Interlocked.Increment(ref attempts) == 1)
                throw new SpoTransientException(new InvalidOperationException("transient SQL Azure error 40197"));
        });
        var model = new SpoModelBuilder().AddModule<InnerCommitModule>().Build(provider);

        await using (var space = model.OpenObjectSpace(Db))
        {
            var runs = new List<int>();
            await space.ExecuteInTransactionAsync(async scope =>
            {
                runs.Add(scope.Attempt);
                NewPerson(space, "retried-" + scope.Attempt);
                await space.CommitChangesAsync();
            }, new SpoTransactionOptions { Retries = 2 });

            Assert.Equal([1, 2], runs);
            Assert.Equal(1L, Count("Person"));
        }

        // During COMMIT itself, a transient failure cannot be safely retried: result must be SPO1014 (uncertain commit).
        var commitRuns = 0;
        var commitFaultModel = new SpoModelBuilder().AddModule<InnerCommitModule>()
            .Build(CommitFaultProvider.Wrap(NewProvider(), beforeCommit: () => throw new SpoTransientException(new InvalidOperationException("connection dropped at commit"))));
        await using var uncertainSpace = commitFaultModel.OpenObjectSpace(Db);
        var uncertain = await Assert.ThrowsAsync<SpoCommitUncertainException>(() => uncertainSpace.ExecuteInTransactionAsync(async _ =>
        {
            commitRuns++;
            NewPerson(uncertainSpace, "maybe");
            await uncertainSpace.CommitChangesAsync();
        }, new SpoTransactionOptions { Retries = 2 }));
        Assert.Equal("SPO1014", uncertain.Code);
        Assert.Equal(1, commitRuns);
    }
}
