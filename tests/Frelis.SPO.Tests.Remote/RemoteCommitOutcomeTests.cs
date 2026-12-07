using System.Globalization;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier.Client;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// What a commit whose outcome the server itself does not know becomes over the wire, and supplied audit values (card P1.F26.24b).
/// </summary>
/// <remarks>
/// <para>The server's commit is uncertain when its database's COMMIT fails or its acknowledgement is lost; locally that is SPO1014 and a discarded
/// ObjectSpace. The request-log marker was in that transaction, so the server answers SPO1014 and the client settles it with <c>outcome</c>: committed,
/// or definitely not (SPO1223). Only when <c>outcome</c> cannot settle it either is the remote commit uncertain.</para>
/// <para>With <c>KeepSuppliedAuditTimes</c> a local commit keeps the audit values the code supplied; a remote client refuses them (SPO1218), since
/// they are server-set fields (D-164 (3)).</para>
/// <para>Derive it with the provider's <see cref="RemoteFixture"/>.</para>
/// </remarks>
public abstract class RemoteCommitOutcomeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly DateTime Save = new(2026, 11, 6, 10, 0, 0, DateTimeKind.Utc);
    private readonly FakeTime _time = new(new DateTimeOffset(Save, TimeSpan.Zero));

    // A model whose provider (the test server's) runs the fault around the database's COMMIT of the first `failures` commits.
    private ISpoObjectSpace Open(bool before, int failures)
    {
        var left = failures;
        void Fault()
        {
            if (Interlocked.Decrement(ref left) >= 0)
                throw new IOException("commit fault");
        }
        var provider = before ? CommitFaultProvider.Wrap(NewProvider(), beforeCommit: Fault) : CommitFaultProvider.Wrap(NewProvider(), afterCommit: Fault);
        return Db.OpenObjectSpace(new SpoModelBuilder().AddModule<TransactionModule>().UseTimeProvider(_time).Build(provider));
    }

    private static Person NewPerson(ISpoObjectSpace space, string name)
    {
        var created = space.CreateObject<Person>();
        created.Name = name;
        created.Balance = 1m;
        created.Level = Tier.Basic;
        created.Joined = DateTimeOffset.UnixEpoch;
        return created;
    }

    private long Count() => Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"Person\""), CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void AServerCommitWhoseAcknowledgementWasLostIsSettledAsCommitted()
    {
        using var space = Open(before: false, failures: 1);
        var person = NewPerson(space, "acknowledgement lost");

        space.CommitChanges(); // locally SPO1014; the marker tells the server the commit happened

        Assert.False(space.IsNewObject(person));
        Assert.Equal(Save, person.CreatedAt);
        Assert.Equal(1L, Count());
        person.Name = "and the ObjectSpace goes on";
        space.CommitChanges();
        Assert.Equal("and the ObjectSpace goes on", Db.Scalar("SELECT \"Name\" FROM \"Person\""));
    }

    [ConformanceFact]
    public void AServerCommitThatFailedBeforeTheDatabaseCommitIsDefinitelyNotDoneAndKeepsTheChanges()
    {
        using var space = Open(before: true, failures: 1);
        var person = NewPerson(space, "not committed");

        var error = Assert.Throws<SpoMiddleTierClientException>(space.CommitChanges);

        Assert.Equal(SpoMiddleTierClientException.NotCommitted, error.Code);
        Assert.Equal(0L, Count());
        Assert.True(space.IsNewObject(person));
        space.CommitChanges(); // the same pending changes, under a new request id
        Assert.Equal(1L, Count());
    }

    [ConformanceFact]
    public async Task AServerCommitThatOutcomeCannotSettleIsTheUncertainCommit()
    {
        var space = Open(before: true, failures: int.MaxValue); // the void marker of outcome fails too
        var person = NewPerson(space, "unknown");

        var uncertain = await Assert.ThrowsAsync<SpoCommitUncertainException>(() => space.CommitChangesAsync(CancellationToken.None));

        Assert.Equal(SpoCommitUncertainException.ErrorCode, uncertain.Code);
        Assert.Equal(new SpoChangeSummary(typeof(Person).FullName!, person.Id, SpoChangeOperation.Added), Assert.Single(uncertain.Changes));
        Assert.NotNull(uncertain.RequestId);
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync(CancellationToken.None)); // discarded
        await space.DisposeAsync();
        Assert.Equal(0L, Count());
    }

    // ---- card P1.F26.36: outcome answers per entry, as a repeat of the commit ----

    private int _armed;

    // A model over a provider whose next commit, once armed, loses its acknowledgement after the database's COMMIT; the server shares the test's
    // flow, so the hook script steers the server's copies of the hooks.
    private SpoModel ArmableModel<TModule>()
        where TModule : ISpoModule, new()
    {
        Db.ServerSharesTheTestFlow = true;
        _ = DhScript.Now; // created in the test's own flow, before the first commit
        var provider = CommitFaultProvider.Wrap(NewProvider(), afterCommit: () =>
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
                throw new IOException("commit fault");
        });
        return new SpoModelBuilder().AddModule<TModule>().UseTimeProvider(_time).Build(provider);
    }

    private static DhItem NewItem(ISpoObjectSpace space, string label, int amount)
    {
        var item = space.CreateObject<DhItem>();
        (item.Label, item.Amount) = (label, amount);
        return item;
    }

    private long Persons(string name) =>
        Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"Person\" WHERE \"Name\" = '{name}'"), CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void AnEntryTheServerFoundUnchangedStaysTrackedWhenTheAnswerWasLost()
    {
        var model = ArmableModel<TransactionModule>();
        Guid sameId, otherId;
        using (var seed = Db.OpenObjectSpace(model))
        {
            (sameId, otherId) = (NewPerson(seed, "same").Id, NewPerson(seed, "other").Id);
            seed.CommitChanges();
        }
        using var space = Db.OpenObjectSpace(model);
        var same = space.GetObjectByKey<Person>(sameId)!;
        var other = space.GetObjectByKey<Person>(otherId)!;
        // Only a server-set audit field changed (stamped over without KeepSuppliedAuditTimes): the entry carries no field and the server answers
        // it unchanged, while the other entry is written, so the commit leaves a marker.
        same.OwnModifiedAt = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        other.Name = "other changed";
        _armed = 1;

        space.CommitChanges(); // locally SPO1014; outcome settles it as committed

        Assert.Equal(0, _armed);
        Assert.Equal(1L, Persons("other changed"));
        // Still tracked: the same instance, without a server read, and its next edit is saved.
        Assert.Same(same, space.GetObjectByKey<Person>(sameId));
        same.Name = "same edited";
        space.CommitChanges();
        Assert.Equal(1L, Persons("same edited"));
    }

    [ConformanceFact]
    public void ARowAServerHookCreatedReachesTheClientWhenTheAnswerWasLost()
    {
        var model = ArmableModel<DhModule>();
        using var space = Db.OpenObjectSpace(model);
        var doc = space.CreateObject<DhDoc>();
        doc.Number = "D-1";
        Guid? made = null;
        // OnSaving runs on the client and again on the server's copy; only the server's copy creates the companion.
        DhScript.Now.Saving = (entity, save) =>
        {
            if (entity is DhDoc && !ReferenceEquals(entity, doc) && made is null)
                made = NewItem(save.Space, "companion", 7).Id;
        };
        _armed = 1;

        space.CommitChanges(); // locally SPO1014; outcome settles it as committed

        Assert.Equal(0, _armed);
        Assert.NotNull(made);
        // In the client's ObjectSpace as after a normal commit: with the row gone from the database, only a tracked object can answer.
        Db.Execute("DELETE FROM \"DhItem\"");
        var companion = space.GetObjectByKey<DhItem>(made.Value);
        Assert.NotNull(companion);
        Assert.Equal(("companion", 7), (companion.Label, companion.Amount));
        Assert.False(space.IsNewObject(companion));
    }

    private ISpoObjectSpace OpenKeeping() => Db.OpenObjectSpace(new SpoModelBuilder().AddModule<SuppliedAuditModule>().UseTimeProvider(_time)
        .UseBaseObject(o => o.KeepSuppliedAuditTimes()).Build(NewProvider()));

    [ConformanceFact]
    public void ASuppliedAuditValueIsRefusedBeforeTheWireWhenTheModelKeepsThem()
    {
        var supplied = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        using (var space = OpenKeeping())
        {
            var person = NewPerson(space, "imported");
            person.OwnCreatedAt = supplied;
            var refused = Assert.Throws<SpoFieldRefusedException>(space.CommitChanges);
            Assert.Equal((SpoFieldRefusedException.ErrorCode, 0, Person.SpoMetadata.Id.Value), (refused.Code, refused.Index, refused.Entity));
            Assert.Equal(0L, Count());

            person.OwnCreatedAt = default;
            person.OwnModifiedBy = "importer";
            Assert.Equal(SpoFieldRefusedException.ErrorCode, Assert.Throws<SpoFieldRefusedException>(space.CommitChanges).Code);
            person.OwnModifiedBy = null;
            space.CommitChanges(); // nothing supplied: the server stamps, as locally
            Assert.Equal(Save, person.CreatedAt);

            person.OwnModifiedAt = supplied;
            Assert.Equal(SpoFieldRefusedException.ErrorCode, Assert.Throws<SpoFieldRefusedException>(space.CommitChanges).Code);
        }
        Assert.Equal(1L, Count());
    }
}
