using System.Globalization;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The opt-in retry of a transaction block (D-86, card P1.F7.5): what makes a block run again, what never does, and what the
/// ObjectSpace looks like between two runs. The lock errors here are raised by the block itself, so the rules are tested on every
/// provider; the errors a real database raises are in <see cref="RowLockTests"/> and in the SQLite project.
/// </summary>
public abstract class LockErrorTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel? _model;
    private int _commits;

    private SpoModel Model(Action? beforeCommit = null) => _model ??= new SpoModelBuilder().AddModule<TransactionModule>()
        .Build(CommitFaultProvider.Wrap(NewProvider(), beforeCommit: () =>
        {
            _commits++;
            beforeCommit?.Invoke();
        }));

    private ISpoObjectSpace Open(Action? beforeCommit = null) => Model(beforeCommit).OpenObjectSpace(Db);

    private static Person NewPerson(ISpoObjectSpace space, string name)
    {
        var created = space.CreateObject<Person>();
        (created.Name, created.Balance, created.Level, created.Joined) = (name, 1m, Tier.Basic, DateTimeOffset.UnixEpoch);
        return created;
    }

    private long Committed() => Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"Person\""), CultureInfo.InvariantCulture);

    private static readonly SpoTransactionOptions Twice = new() { Retries = 2 };

    public static TheoryData<string> TransientErrors => ["timeout", "deadlock", "serialization"];

    private static SpoTransientLockException Transient(string kind) => kind switch
    {
        "timeout" => new SpoLockTimeoutException(new InvalidOperationException("provider error")),
        "deadlock" => new SpoDeadlockException(new InvalidOperationException("provider error")),
        _ => new SpoSerializationException(new InvalidOperationException("provider error")),
    };

    [ConformanceTheory]
    [MemberData(nameof(TransientErrors))]
    public async Task ABlockThatMeetsALockErrorRunsAgainAndSucceeds(string kind)
    {
        await using var space = Open();
        var attempts = new List<int>();
        var objectsAtStart = new List<int>();

        var result = await space.ExecuteInTransactionAsync(async scope =>
        {
            attempts.Add(scope.Attempt);
            objectsAtStart.Add(space.ModifiedObjects.Count);
            NewPerson(space, "attempt " + scope.Attempt);
            await space.CommitChangesAsync();
            if (scope.Attempt == 1)
                throw Transient(kind);
            return scope.Attempt;
        }, Twice);

        Assert.Equal(2, result);
        Assert.Equal([1, 2], attempts);
        // What the first run created is gone before the second starts, in memory and in the database.
        Assert.Equal([0, 0], objectsAtStart);
        Assert.Equal(1, Committed());
        Assert.Equal("attempt 2", space.Query<Person>().Single().Name);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void ABlockThatAlwaysFailsThrowsTheLastErrorAfterItsLastRun()
    {
        using var space = Open();
        var thrown = new List<Exception>();

        var last = Assert.Throws<SpoDeadlockException>(() => space.ExecuteInTransaction(scope =>
        {
            NewPerson(space, "never");
            space.CommitChanges();
            var error = new SpoDeadlockException();
            thrown.Add(error);
            throw error;
        }, Twice));

        Assert.Equal(3, thrown.Count); // the first run and two more
        Assert.Same(thrown[2], last);
        Assert.Equal(0, Committed());
        Assert.Equal(0, _commits); // no run reached its COMMIT
    }

    [ConformanceFact]
    public void WithoutRetriesALockErrorEndsTheBlockAtOnce()
    {
        using var space = Open();
        var runs = 0;

        Assert.Throws<SpoLockTimeoutException>(() => space.ExecuteInTransaction(_ =>
        {
            runs++;
            throw new SpoLockTimeoutException();
        }));

        Assert.Equal(1, runs);
    }

    [ConformanceFact]
    public async Task OnlyALockErrorThatGoesAwayByItselfIsRetried()
    {
        await using var space = Open();
        var runs = 0;

        // Any other error.
        await Assert.ThrowsAsync<InvalidOperationException>(() => space.ExecuteInTransactionAsync(_ =>
        {
            runs++;
            throw new InvalidOperationException("a rule of the application");
        }, Twice));
        Assert.Equal(1, runs);

        // A conflict with a lock of the same connection: waiting does not help.
        runs = 0;
        await Assert.ThrowsAsync<SpoLockConflictException>(() => space.ExecuteInTransactionAsync(_ =>
        {
            runs++;
            throw new SpoLockConflictException();
        }, Twice));
        Assert.Equal(1, runs);

        // A cancellation, also when a lock error is what the cancelled call threw last.
        runs = 0;
        using var caller = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            runs++;
            await caller.CancelAsync();
            caller.Token.ThrowIfCancellationRequested();
        }, Twice, caller.Token));
        Assert.Equal(1, runs);
    }

    [ConformanceFact]
    public void ACommitWithAnUnknownOutcomeIsNeverRetried()
    {
        var runs = 0;
        var space = Open(beforeCommit: () => throw new SpoDeadlockException(new IOException("at the commit")));

        // A failure of the COMMIT itself is SPO1014 whatever the database said: the block may have been stored.
        Assert.Throws<SpoCommitUncertainException>(() => space.ExecuteInTransaction(_ =>
        {
            runs++;
            NewPerson(space, "maybe");
            space.CommitChanges();
        }, Twice));

        Assert.Equal(1, runs);
        space.Dispose();
    }

    [ConformanceTheory]
    [InlineData("en", "needs an ObjectSpace without unsaved changes")]
    [InlineData("de", "braucht einen ObjectSpace ohne ungespeicherte Änderungen")]
    [InlineData("es", "necesita un ObjectSpace sin cambios sin guardar")]
    [InlineData("hr", "treba ObjectSpace bez nespremljenih promjena")]
    public void RetriesAreRefusedWhileTheObjectSpaceHasUnsavedChanges(string culture, string expected)
    {
        using var space = Open();
        var pending = NewPerson(space, "pending");
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try
        {
            var error = Assert.Throws<SpoObjectSpaceException>(() => space.ExecuteInTransaction(_ => Assert.Fail("The block must not run."), Twice));
            Assert.Equal("SPO1117", error.Code);
            Assert.Equal(SpoObjectSpaceException.RetriesNeedCleanObjectSpace, error.Code);
            Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        // Nothing was discarded and no transaction opened; without retries the same block is fine.
        Assert.True(space.IsNewObject(pending));
        space.ExecuteInTransaction(_ => space.CommitChanges());
        Assert.Equal(1, Committed());
        // Now the ObjectSpace has no unsaved changes: retries are accepted.
        space.ExecuteInTransaction(_ => { }, Twice);
    }

    [ConformanceFact]
    public void RetriesOnABlockInsideABlockAreRefused()
    {
        using var space = Open();
        var ran = false;

        space.ExecuteInTransaction(_ =>
        {
            var error = Assert.Throws<SpoObjectSpaceException>(() => space.ExecuteInTransaction(_ => ran = true, Twice));
            Assert.Equal(SpoObjectSpaceException.TransactionOptionRefused, error.Code);
            Assert.Contains("'Retries'", error.Message, StringComparison.Ordinal);
            // Zero retries is no option at all.
            space.ExecuteInTransaction(_ => { }, new SpoTransactionOptions { Retries = 0 });
        });

        Assert.False(ran);
    }

    [ConformanceFact]
    public void ALockErrorOfABlockInsideABlockRunsTheOuterBlockAgain()
    {
        using var space = Open();
        var outerRuns = 0;

        space.ExecuteInTransaction(scope =>
        {
            outerRuns++;
            NewPerson(space, "outer " + scope.Attempt);
            space.CommitChanges();
            space.ExecuteInTransaction(inner =>
            {
                Assert.Equal(scope.Attempt, inner.Attempt); // the inner block is part of the same run
                if (scope.Attempt == 1)
                    throw new SpoSerializationException();
            });
        }, Twice);

        Assert.Equal(2, outerRuns);
        Assert.Equal("outer 2", space.Query<Person>().Single().Name);
    }

    [ConformanceFact]
    public void TheOptionsAndTheErrorsAreWhatTheySay()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoTransactionOptions { Retries = -1 });
        Assert.Equal(0, new SpoTransactionOptions().Retries);
        var inner = new InvalidOperationException("provider text with a value 4711");
        SpoTransientLockException[] errors = [new SpoLockTimeoutException(inner), new SpoDeadlockException(inner), new SpoSerializationException(inner)];
        Assert.Equal(["SPO1113", "SPO1114", "SPO1115"], errors.Select(e => e.Code));
        Assert.All(errors, error =>
        {
            Assert.Same(inner, error.InnerException);
            Assert.DoesNotContain("4711", error.Message, StringComparison.Ordinal); // nothing of the provider's text is copied
        });
        Assert.Equal("SPO1116", new SpoLockConflictException(inner).Code);
        Assert.IsNotAssignableFrom<SpoTransientLockException>(new SpoLockConflictException());
        var transient = new SpoTransientException(inner);
        Assert.Equal("SPO1260", transient.Code);
        Assert.Same(inner, transient.InnerException);
        Assert.DoesNotContain("4711", transient.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task ABlockThatMeetsATransientErrorBeforeCommitRunsAgainAndSucceeds()
    {
        await using var space = Open();
        var attempts = new List<int>();
        var objectsAtStart = new List<int>();

        var result = await space.ExecuteInTransactionAsync(async scope =>
        {
            attempts.Add(scope.Attempt);
            objectsAtStart.Add(space.ModifiedObjects.Count);
            NewPerson(space, "attempt " + scope.Attempt);
            await space.CommitChangesAsync();
            if (scope.Attempt == 1)
                throw new SpoTransientException(new InvalidOperationException("dropped connection"));
            return scope.Attempt;
        }, Twice);

        Assert.Equal(2, result);
        Assert.Equal([1, 2], attempts);
        Assert.Equal([0, 0], objectsAtStart);
        Assert.Equal(1, Committed());
        Assert.Equal("attempt 2", space.Query<Person>().Single().Name);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void WithoutRetriesATransientErrorEndsTheBlockAtOnce()
    {
        using var space = Open();
        var runs = 0;

        var thrown = Assert.Throws<SpoTransientException>(() => space.ExecuteInTransaction(_ =>
        {
            runs++;
            throw new SpoTransientException(new InvalidOperationException("dropped"));
        }));

        Assert.Equal("SPO1260", thrown.Code);
        Assert.Equal(1, runs);
    }

    [ConformanceFact]
    public void ACommitWithATransientErrorIsUncertainAndNeverRetried()
    {
        var commitRuns = 0;
        var commitSpace = Open(beforeCommit: () => throw new SpoTransientException(new InvalidOperationException("dropped at commit")));

        var uncertain = Assert.Throws<SpoCommitUncertainException>(() => commitSpace.ExecuteInTransaction(_ =>
        {
            commitRuns++;
            NewPerson(commitSpace, "maybe");
            commitSpace.CommitChanges();
        }, Twice));

        Assert.Equal("SPO1014", uncertain.Code);
        Assert.Equal(1, commitRuns);
        commitSpace.Dispose();
    }

    [ConformanceTheory]
    [InlineData("en", "The database could not be reached or dropped the connection (SPO1260)")]
    [InlineData("de", "Die Datenbank konnte nicht erreicht werden oder hat die Verbindung getrennt (SPO1260)")]
    [InlineData("es", "No se pudo alcanzar la base de datos o se perdió la conexión (SPO1260)")]
    [InlineData("hr", "Baza podataka nije bila dostupna ili je veza prekinuta (SPO1260)")]
    public void TransientErrorMessageIsTranslated(string culture, string expectedPrefix)
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try
        {
            var ex = new SpoTransientException(new InvalidOperationException("secret-driver-detail"));
            Assert.StartsWith(expectedPrefix, ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-driver-detail", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
