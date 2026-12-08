using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// The SQLite write lock of a transaction FrankenSPO opens (D-86, card P1.F7.1a): it is taken when the transaction begins, and the
/// wait for it is the lock wait in force, not the driver's default.
/// </summary>
/// <remarks>Every lock is held by a second real connection; no test guesses at timing beyond "about the configured wait".</remarks>
public sealed class SqliteWriteLockTests : IDisposable
{
    private const int Busy = 5; // SQLITE_BUSY

    private readonly SqliteDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private SpoModel Model(ISpoProvider? provider = null, TimeSpan? lockWait = null)
    {
        var builder = new SpoModelBuilder().AddModule<TransactionModule>();
        if (lockWait is { } wait)
            builder.UseLockWait(wait);
        var model = builder.Build(provider ?? new SqliteProvider());
        model.OpenObjectSpace(_db.ConnectionString).Dispose(); // creates the tables
        return model;
    }

    private static void NewPerson(ISpoObjectSpace space, string name)
    {
        var created = space.CreateObject<Person>();
        created.Name = name;
        created.Joined = DateTimeOffset.UnixEpoch;
    }

    // A second connection asks for the write lock and gives up after the driver's shortest wait (one second).
    private bool WriteLockIsHeld()
    {
        using var other = new SqliteConnection(_db.ConnectionString) { DefaultTimeout = 1 };
        other.Open();
        try
        {
            other.BeginTransaction().Dispose();
            return false;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == Busy)
        {
            return true;
        }
    }

    private long Rows() => Convert.ToInt64(_db.Scalar("SELECT count(*) FROM \"Person\""), System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void APlainCommitHoldsTheWriteLockBeforeItsFirstStatement()
    {
        bool? held = null;
        // The write log fires in front of the first INSERT: nothing but BEGIN has run in the transaction.
        var model = Model(CommitFaultProvider.Wrap(new SqliteProvider(), onWrite: _ => held ??= WriteLockIsHeld()));
        using var space = model.OpenObjectSpace(_db.ConnectionString);
        NewPerson(space, "ann");

        space.CommitChanges();

        Assert.True(held);
        Assert.False(WriteLockIsHeld()); // released with the commit
        Assert.Equal(1, Rows());
    }

    [Fact]
    public void ABlockHoldsTheWriteLockFromItsStart()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(_db.ConnectionString);

        space.ExecuteInTransaction(_ => Assert.True(WriteLockIsHeld())); // no statement has run in the block

        Assert.False(WriteLockIsHeld());
    }

    [Fact]
    public void BeginWaitsTheLockWaitOfTheModelAndOfTheBlock()
    {
        var model = Model(lockWait: TimeSpan.FromSeconds(1));
        using var space = model.OpenObjectSpace(_db.ConnectionString);
        NewPerson(space, "ann");

        using (var holder = new SqliteConnection(_db.ConnectionString))
        {
            holder.Open();
            using var held = holder.BeginTransaction(); // BEGIN IMMEDIATE: the write lock

            // The lower bound checks the configured wait. The upper bound allows for CI scheduling
            // while still excluding the connection's 5-second busy timeout.
            var watch = Stopwatch.StartNew();
            var ex = Assert.Throws<SpoLockTimeoutException>(space.CommitChanges);
            watch.Stop();
            Assert.Equal("SPO1113", ex.Code);
            Assert.Equal(Busy, Assert.IsType<SqliteException>(ex.InnerException).SqliteErrorCode); // the driver's error is kept inside
            Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(4));

            // The block's own wait wins over the model's.
            watch.Restart();
            ex = Assert.Throws<SpoLockTimeoutException>(() => space.ExecuteInTransaction(_ => Assert.Fail("The block must not run."),
                new SpoTransactionOptions { LockWait = TimeSpan.FromSeconds(2.5) }));
            watch.Stop();
            Assert.Equal(Busy, Assert.IsType<SqliteException>(ex.InnerException).SqliteErrorCode);
            Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(2.4), TimeSpan.FromSeconds(7));
        }

        // Nothing was lost: the change is still pending and is saved once the lock is free.
        space.CommitChanges();
        Assert.Equal(1, Rows());
    }

    [Fact]
    public void AWaitBelowOneSecondIsOneSecond()
    {
        var model = Model(lockWait: TimeSpan.Zero);
        using var space = model.OpenObjectSpace(_db.ConnectionString);
        NewPerson(space, "ann");
        using var holder = new SqliteConnection(_db.ConnectionString);
        holder.Open();
        using var held = holder.BeginTransaction();

        var watch = Stopwatch.StartNew();
        Assert.Equal(Busy, Assert.IsType<SqliteException>(Assert.Throws<SpoLockTimeoutException>(space.CommitChanges).InnerException).SqliteErrorCode);
        watch.Stop();

        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void TheCommandTimeoutOfTheConnectionIsNotChangedByBegin()
    {
        using var connection = new SqliteProvider().Open(_db.ConnectionString);
        var before = connection.DefaultTimeout;
        using var wrapped = ((ISpoProvider)new SqliteProvider()).Open(_db.ConnectionString);

        using (wrapped.BeginTransaction(new SpoTransactionStart(TimeSpan.FromSeconds(3))))
        {
        }

        using var command = connection.CreateCommand();
        Assert.Equal(before, command.CommandTimeout);
    }

    [Fact]
    public void AnApplicationConnectionGetsItsBusyTimeoutBack()
    {
        var model = Model(lockWait: TimeSpan.FromSeconds(3));
        using var app = new SqliteProvider().Open(_db.ConnectionString);
        using (var set = app.CreateCommand())
        {
            set.CommandText = "PRAGMA busy_timeout = 1234";
            set.ExecuteNonQuery();
        }

        using (var space = model.OpenObjectSpace(app))
        {
            NewPerson(space, "ann");
            space.CommitChanges();
            space.ExecuteInTransaction(_ =>
            {
                NewPerson(space, "ben");
                space.CommitChanges();
            });
        }

        using var read = app.CreateCommand();
        read.CommandText = "PRAGMA busy_timeout";
        Assert.Equal(1234L, read.ExecuteScalar());
        Assert.Equal(2, Rows());
    }

    [Fact]
    public void ABlockOnTheApplicationsTransactionIsASavepointInIt()
    {
        var model = Model();
        using var app = new SqliteProvider().Open(_db.ConnectionString);
        using var transaction = app.BeginTransaction();

        using (var space = model.OpenObjectSpace(app, transaction))
        {
            space.ExecuteInTransaction(_ =>
            {
                NewPerson(space, "kept");
                space.CommitChanges();
            });
            Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
            {
                NewPerson(space, "undone");
                space.CommitChanges();
                throw new InvalidOperationException("stop");
            }));
        }

        Assert.Equal(0, Rows()); // the application has not committed yet
        transaction.Commit();
        Assert.Equal(1, Rows());
    }

    [Fact]
    public void ABlockWithRetriesRunsAgainWhenTheWriteLockIsHeldAndSucceedsOnceItIsFree()
    {
        var starts = 0;
        SqliteConnection? holder = null;
        SqliteTransaction? held = null;
        var model = Model(CommitFaultProvider.Wrap(new SqliteProvider(), onBegin: () =>
        {
            if (++starts == 2)
            {
                held?.Dispose();
                holder?.Dispose();
            }
        }, onRows: static (_, _) => { }), lockWait: TimeSpan.FromSeconds(1));
        using var space = model.OpenObjectSpace(_db.ConnectionString);
        holder = new SqliteConnection(_db.ConnectionString);
        holder.Open();
        held = holder.BeginTransaction(); // the write lock, released right before the second attempt's BEGIN
        var attempts = new List<int>();

        space.ExecuteInTransaction(scope =>
        {
            attempts.Add(scope.Attempt);
            NewPerson(space, "ann");
            space.CommitChanges();
        }, new SpoTransactionOptions { Retries = 3 });

        // The first attempt never ran its block: its transaction could not begin. The second attempt released the gate and succeeded.
        Assert.Equal(2, starts);
        Assert.Equal([2], attempts);
        Assert.Equal(1, Rows());
    }

    [Fact]
    public void WithoutRetriesTheHeldWriteLockIsTheTypedErrorAfterOneAttempt()
    {
        var starts = 0;
        var model = Model(CommitFaultProvider.Wrap(new SqliteProvider(), onBegin: () => starts++, onRows: static (_, _) => { }), lockWait: TimeSpan.FromSeconds(1));
        using var space = model.OpenObjectSpace(_db.ConnectionString);
        using var holder = new SqliteConnection(_db.ConnectionString);
        holder.Open();
        using var held = holder.BeginTransaction();
        var watch = Stopwatch.StartNew();

        Assert.Throws<SpoLockTimeoutException>(() => space.ExecuteInTransaction(_ => Assert.Fail("The block must not run.")));

        // One attempt, counted rather than timed: an upper time bound fails on a loaded machine. It waited the lock wait.
        Assert.Equal(1, starts);
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(0.9), $"Returned after {watch.Elapsed}, before the 1 s lock wait.");
    }
}
