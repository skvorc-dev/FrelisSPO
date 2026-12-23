using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The typed transient error (card P1.F23.5, D-120 (2)): a provider's connection error becomes one <see cref="SpoTransientException"/> with a stable code, the
/// driver's exception inside, no driver text in the message, and the phase it arrived in. Lock, deadlock and serialization errors stay their own types. The failure
/// is injected where a connection would throw it, with the real error type of the provider, so the mapping of the real ObjectSpace paths is what runs.
/// </summary>
public abstract class TransientErrorTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>The text no message may carry: the marker is in the provider exception's own message.</summary>
    protected const string Marker = "secret-driver-text-5c0e";

    /// <summary>The provider's error for a connection that dropped in the middle of a statement.</summary>
    protected abstract Exception LostConnection();

    /// <summary>The provider's error for a server that refused the connection before anything was sent; null when the provider has no such error to map.</summary>
    protected virtual Exception? RefusedConnection() => null;

    /// <summary>The provider's own lock timeout error.</summary>
    protected abstract Exception LockTimeout();

    // beforeCommit fires where COMMIT is sent, onRows in front of the typed insert of the commit, OnRead in front of a typed read.
    private SpoModel Model(Exception? writeFailure = null, Exception? readFailure = null, Exception? commitFailure = null)
    {
        var provider = CommitFaultProvider.Wrap(NewProvider(),
            beforeCommit: commitFailure is null ? null : () => throw commitFailure,
            onRows: (_, _) =>
            {
                if (writeFailure is not null)
                    throw writeFailure; // also what makes the connection the typed row connection, the one that maps provider errors
            });
        provider.OnRead = readFailure is null ? null : () => throw readFailure;
        return new SpoModelBuilder().AddModule<TransactionModule>().Build(provider);
    }

    private long Rows(ISpoObjectSpace space) => space.Query<Person>().Count();

    private static void NewPerson(ISpoObjectSpace space)
    {
        var created = space.CreateObject<Person>();
        created.Name = "ann";
        created.Joined = DateTimeOffset.UnixEpoch;
    }

    [ConformanceFact]
    public void AConnectionLostInAStatementOfACommitIsTheTypedTransientErrorWithPhaseAfterSendAndNothingIsSaved()
    {
        var failure = LostConnection();
        var model = Model(writeFailure: failure);
        using (var space = Open(model))
        {
            NewPerson(space);
            var error = Assert.Throws<SpoTransientException>(space.CommitChanges);
            Assert.Equal("SPO1260", error.Code);
            Assert.Equal(SpoTransientPhase.AfterSend, error.Phase);
            Assert.Same(failure, error.InnerException);
            Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
        }

        using var read = Open(Model());
        Assert.Equal(0, Rows(read));
    }

    [ConformanceFact]
    public void AConnectionLostInAReadIsTheTypedTransientErrorToo()
    {
        var model = Model(readFailure: LostConnection());
        using var space = Open(model);

        var error = Assert.Throws<SpoTransientException>(() => space.Query<Person>().ToList());

        Assert.Equal("SPO1260", error.Code);
        Assert.Equal(SpoTransientPhase.AfterSend, error.Phase);
        Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ARefusedConnectionIsTheTypedTransientErrorWithPhaseBeforeSend()
    {
        if (RefusedConnection() is not { } refused)
            return; // this provider has no error that says "never sent"
        var model = Model(readFailure: refused);
        using var space = Open(model);

        var error = Assert.Throws<SpoTransientException>(() => space.Query<Person>().ToList());

        Assert.Equal(SpoTransientPhase.BeforeSend, error.Phase);
        Assert.Same(refused, error.InnerException);
    }

    [ConformanceFact]
    public void AConnectionLostWhereCommitIsSentIsTheUncertainCommitNotTheTransientError()
    {
        var failure = LostConnection();
        var model = Model(commitFailure: failure);
        using var space = Open(model);
        NewPerson(space);

        var error = Assert.Throws<SpoCommitUncertainException>(space.CommitChanges);

        Assert.Equal("SPO1014", error.Code);
        Assert.Same(failure, error.InnerException); // the outcome is unknown, so it is never offered as one that can simply be run again
        Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ALockTimeoutStaysItsOwnTypeAndIsNeverTheTransientError()
    {
        var model = Model(writeFailure: LockTimeout());
        using var space = Open(model);
        NewPerson(space);

        var error = Assert.Throws<SpoLockTimeoutException>(space.CommitChanges);

        Assert.Equal("SPO1113", error.Code);
        Assert.IsNotType<SpoTransientException>(error);
        Assert.DoesNotContain(Marker, error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task ALockTimeoutOfAPlainSaveIsAudited()
    {
        var failures = 2;
        var provider = CommitFaultProvider.Wrap(NewProvider(), onRows: (_, _) =>
        {
            if (failures-- > 0)
                throw LockTimeout();
        });
        var model = new SpoModelBuilder().AddModule<AuditSecurityModule>().UseAudit(SpoAuditLevel.Basic, a => a.NoSeals()).Build(provider);
        using (var space = Open(model))
        {
            space.CreateObject<AuditSecureRecord>().Label = "ann";

            Assert.Throws<SpoLockTimeoutException>(space.CommitChanges);
            Assert.Equal(1, Entries(SpoAuditKind.LockTimeout));
            await Assert.ThrowsAsync<SpoLockTimeoutException>(() => space.CommitChangesAsync());
            Assert.Equal(2, Entries(SpoAuditKind.LockTimeout));
            Assert.Equal(0, Entries(SpoAuditKind.Create)); // nothing was saved

            space.CommitChanges(); // the ObjectSpace stays usable and the save can be repeated
        }
        Assert.Equal(1, Entries(SpoAuditKind.Create));
        Assert.Equal(2, Entries(SpoAuditKind.LockTimeout));

        long Entries(SpoAuditKind kind) => Convert.ToInt64(
            Db.Scalar($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)kind}"), System.Globalization.CultureInfo.InvariantCulture);
    }
}
