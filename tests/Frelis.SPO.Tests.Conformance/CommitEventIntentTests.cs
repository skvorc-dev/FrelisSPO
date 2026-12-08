using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("8c2f4a6e-1b3d-4e5f-9a7b-2c4e6f8a0b31")]
public partial class AuditRow : SPOBaseObject
{
    [SpoField(1)] public string Subject { get => field; set => SetPropertyValue(nameof(Subject), ref field, value); } = "";
    [SpoField(2)] public string Action { get => field; set => SetPropertyValue(nameof(Action), ref field, value); } = "";
    [SpoField(3)] public string Who { get => field; set => SetPropertyValue(nameof(Who), ref field, value); } = "";
}

public sealed class SaveHookModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Person.SpoMetadata, AuditRow.SpoMetadata, LiteNote.SpoMetadata];
}

/// <summary>
/// What the save interceptor was used for, on the commit events that replace it (card P1.F5.8, D-79): seeing the pending objects
/// and their field changes, creating an object in the same commit, rejecting, the empty pending set, the order behind the hooks.
/// </summary>
/// <remarks>
/// The events belong to one ObjectSpace, where the interceptor belonged to the model: an application subscribes where it opens the
/// ObjectSpace. Each test names the interceptor test whose intent it keeps.
/// </remarks>
public abstract class CommitEventIntentTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Recorder
    {
        public List<IReadOnlyList<(SPOLiteObject Object, string Operation)>> Calls { get; } = [];
        public List<string?> Users { get; } = [];
        public SpoCommittingEventArgs? Kept { get; private set; }
        public bool AddAudit { get; init; }
        public Exception? Reject { get; set; }
        public Action<SpoCommittingEventArgs>? Also { get; init; }

        // What an audit module does: one handler on Committing that looks at the pending objects and writes a row for each.
        public void Attach(ISpoObjectSpace space) => space.Committing += (sender, e) =>
        {
            var own = (ISpoObjectSpace)sender!;
            Calls.Add([.. e.Pending.Select(obj => (obj, Operation(own, obj)))]);
            Users.Add(own.Context.UserId);
            Kept = e;
            if (AddAudit)
                foreach (var obj in e.Pending)
                {
                    // The audit rows of an earlier, failed attempt are pending too: they are not audited again.
                    if (obj is AuditRow || e.Pending.OfType<AuditRow>().Any(row => row.Subject == obj.GetType().Name))
                        continue;
                    var row = own.CreateObject<AuditRow>();
                    row.Subject = obj.GetType().Name;
                    row.Action = Operation(own, obj);
                    row.Who = own.Context.UserId ?? "";
                }
            Also?.Invoke(e);
            if (Reject is not null)
                throw Reject;
        };

        // The operation of a pending object, from the state readers.
        private static string Operation(ISpoObjectSpace space, SPOLiteObject obj) =>
            space.IsNewObject(obj) ? "Insert" : space.IsObjectToDelete(obj) ? "Delete" : "Update";
    }

    private SpoModel Model() => new SpoModelBuilder().AddModule<SaveHookModule>().Build(NewProvider());

    private ISpoObjectSpace Open(SpoModel model, params Recorder[] recorders)
    {
        var space = model.OpenObjectSpace(Db);
        foreach (var recorder in recorders)
            recorder.Attach(space);
        return space;
    }

    private long Count<T>(SpoModel model) where T : SPOLiteObject
    {
        using var space = model.OpenObjectSpace(Db);
        return space.Query<T>().Count();
    }

    // Was: AnObjectAddedByTheInterceptorIsCommittedAtomicallyWithTheSave
    [ConformanceFact]
    public void AnObjectCreatedByACommittingHandlerIsCommittedAtomicallyWithTheCommit()
    {
        var recorder = new Recorder { AddAudit = true };
        var model = Model();
        using (var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "u-1")))
        {
            recorder.Attach(space);
            space.CreateObject<Person>().Name = "Ann";
            space.CommitChanges();
        }

        Assert.Equal(1, Count<Person>(model));
        using var read = model.OpenObjectSpace(Db);
        var audit = Assert.Single(read.Query<AuditRow>().ToList());
        Assert.Equal(("Person", "Insert", "u-1"), (audit.Subject, audit.Action, audit.Who));
        Assert.NotEqual(default, audit.CreatedAt); // it went through the normal insert path
    }

    // Was: ARejectRollsBackWritesNothingAndLeavesTrackingAsAfterAnyFailedSave
    [ConformanceFact]
    public void ARejectingHandlerWritesNothingAndLeavesTrackingAsAfterAnyFailedCommit()
    {
        var recorder = new Recorder { AddAudit = true, Reject = new InvalidOperationException("no") };
        var model = Model();
        using var space = Open(model, recorder);
        var ann = space.CreateObject<Person>();
        ann.Name = "Ann";

        var ex = Assert.Throws<InvalidOperationException>(() => space.CommitChanges());

        Assert.Equal("no", ex.Message);
        Assert.Equal(0, Count<Person>(model));
        Assert.Equal(0, Count<AuditRow>(model));

        // Tracking is as after any failed commit (D-123): Ann is still pending, and so is the audit row the handler created; nothing
        // a handler did is undone. The retry writes both, once.
        Assert.Equal(2, space.ModifiedObjects.Count);
        recorder.Reject = null;
        space.CommitChanges();
        Assert.Equal(1, Count<Person>(model));
        Assert.Equal(1, Count<AuditRow>(model));
        Assert.Same(ann, space.GetObjectByKey<Person>(ann.Id));
    }

    // Was: TheChangeSetIsInSaveOrderWithOperationsAndKeys
    [ConformanceFact]
    public void ThePendingSetHasEveryObjectWithItsOperationAndKey()
    {
        var recorder = new Recorder();
        var model = Model();
        Person update, soft;
        LiteNote plain;
        using (var seed = model.OpenObjectSpace(Db))
        {
            update = seed.CreateObject<Person>();
            update.Name = "Updated";
            soft = seed.CreateObject<Person>();
            soft.Name = "Soft";
            plain = seed.CreateObject<LiteNote>(Guid.NewGuid());
            plain.Text = "p";
            seed.CommitChanges();
        }

        using var space = Open(model, recorder);
        var u = space.GetObjectByKey<Person>(update.Id)!;
        var s = space.GetObjectByKey<Person>(soft.Id)!;
        var p = space.GetObjectByKey<LiteNote>(plain.Id)!;
        var firstNew = space.CreateObject<Person>();
        firstNew.Name = "New 1";
        var secondNew = space.CreateObject<Person>();
        secondNew.Name = "New 2";
        u.Name = "Changed";
        space.Delete(s);
        space.Delete(p);
        space.CommitChanges();

        var changes = Assert.Single(recorder.Calls);
        // New objects first, in the order they were created; then the stored ones.
        Assert.Equal(["Insert", "Insert"], changes.Take(2).Select(c => c.Operation));
        Assert.Same(firstNew, changes[0].Object);
        Assert.Same(secondNew, changes[1].Object);
        Assert.Equal(
            new (SPOLiteObject, string)[] { (u, "Update"), (s, "Delete"), (p, "Delete") }.OrderBy(c => c.Item1.GetHashCode()),
            changes.Skip(2).OrderBy(c => c.Object.GetHashCode()));
        Assert.Equal(update.Id, ((Person)changes.Single(c => c.Operation == "Update").Object).Id);
    }

    // Was: AnUpdateReportsOnlyTheChangedFieldsWithOriginalAndCurrentValues
    [ConformanceFact]
    public void ObjectSavingReportsOnlyTheChangedFieldsWithOriginalAndCurrentValues()
    {
        var model = Model();
        Person ann;
        using (var seed = model.OpenObjectSpace(Db))
        {
            ann = seed.CreateObject<Person>();
            ann.Name = "Ann";
            ann.Age = null;
            seed.CommitChanges();
        }

        using var space = model.OpenObjectSpace(Db);
        var fields = new List<(string Field, object? Original, object? Current)>();
        space.ObjectSaving += (_, e) =>
        {
            Assert.False(e.IsNew);
            var person = (Person)e.Object;
            foreach (var name in e.Context.ChangedProperties)
                fields.Add(name == nameof(Person.Name)
                    ? (name, e.Context.Original<string>(name), person.Name)
                    : (name, e.Context.Original<int?>(name), person.Age));
        };
        var loaded = space.GetObjectByKey<Person>(ann.Id)!;
        loaded.Name = "Anna";
        loaded.Age = 41;
        space.CommitChanges();

        Assert.Equal([("Name", "Ann", "Anna"), ("Age", null, 41)], fields);
    }

    // Was: ASoftDeleteIsReportedAsSoftDeleteAndAPlainDeleteAsDelete
    [ConformanceFact]
    public void ObjectDeletingTellsASoftDeleteFromARealDelete()
    {
        var model = Model();
        Person person;
        LiteNote note;
        using (var seed = model.OpenObjectSpace(Db))
        {
            person = seed.CreateObject<Person>();
            person.Name = "P";
            note = seed.CreateObject<LiteNote>(Guid.NewGuid());
            seed.CommitChanges();
        }

        using var space = model.OpenObjectSpace(Db);
        var deletes = new List<(string Type, bool Soft)>();
        var saves = 0;
        space.ObjectDeleting += (_, e) => deletes.Add((e.Object.GetType().Name, e.IsSoftDelete));
        space.ObjectSaving += (_, _) => saves++;
        space.Delete(space.GetObjectByKey<Person>(person.Id)!);
        space.Delete(space.GetObjectByKey<LiteNote>(note.Id)!);
        space.CommitChanges();

        Assert.Equal([("LiteNote", false), ("Person", true)], deletes.Order());
        Assert.Equal(0, saves); // a delete is no save
    }

    // Was: TheExecutionContextIsVisibleToTheInterceptor
    [ConformanceFact]
    public void TheExecutionContextIsVisibleToTheHandlers()
    {
        var recorder = new Recorder();
        var model = Model();
        var fromSaving = new List<string?>();
        using (var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "alice")))
        {
            recorder.Attach(space);
            space.ObjectSaving += (_, e) => fromSaving.Add(e.Context.ExecutionContext.UserId);
            space.CreateObject<Person>().Name = "x";
            space.CommitChanges();
        }
        using (var space = Open(model, recorder))
        {
            space.CreateObject<Person>().Name = "y";
            space.CommitChanges();
        }

        Assert.Equal(["alice", null], recorder.Users);
        Assert.Equal(["alice"], fromSaving);
    }

    // Was: TheAsyncSavePathCallsTheAsyncTwin
    [ConformanceFact]
    public async Task TheAsyncCommitRaisesTheSameEvents()
    {
        var recorder = new Recorder { AddAudit = true };
        var model = Model();
        await using (var space = Open(model, recorder))
        {
            space.CreateObject<Person>().Name = "Async";
            await space.CommitChangesAsync(CancellationToken.None);
        }

        Assert.Single(recorder.Calls);
        Assert.Equal(1, Count<AuditRow>(model));
    }

    // Was: TheSyncSavePathDoesNotCallTheAsyncTwin
    [ConformanceFact]
    public void TheSyncCommitRaisesTheEventsOnce()
    {
        var recorder = new Recorder();
        var model = Model();
        using var space = Open(model, recorder);
        space.CreateObject<Person>().Name = "Sync";
        space.CommitChanges();

        Assert.Single(recorder.Calls);
    }

    // Was: InterceptorsRunOncePerSaveInRegistrationOrderAndNotForTheObjectsTheyAdd
    [ConformanceFact]
    public void CommittingHandlersRunOncePerCommitInSubscriptionOrderAndNotAgainForTheObjectsTheyCreate()
    {
        var order = new List<string>();
        var first = new Recorder { AddAudit = true, Also = _ => order.Add("first") };
        var second = new Recorder { Also = e => order.Add($"second sees {e.Pending.Count}") };
        var model = Model();
        using (var space = Open(model, first, second))
        {
            space.CreateObject<Person>().Name = "One";
            space.CommitChanges();
        }

        // The pending set is a snapshot: the audit row the first handler created is not in it, and Committing is not raised again for it.
        Assert.Equal(["first", "second sees 1"], order);
        Assert.Single(Assert.Single(first.Calls));
        Assert.Equal(1, Count<AuditRow>(model));
    }

    // Was: AnInterceptorThatChangesAKeyFailsTheSaveAndWritesNothing
    [ConformanceFact]
    public void AHandlerThatSetsTheIdOfAStoredObjectFailsTheCommitAndWritesNothing()
    {
        var model = Model();
        Guid id;
        using (var seed = model.OpenObjectSpace(Db))
        {
            var person = seed.CreateObject<Person>();
            person.Name = "Key";
            id = person.Id;
            seed.CommitChanges();
        }

        using var space = model.OpenObjectSpace(Db);
        var loaded = space.GetObjectByKey<Person>(id)!;
        loaded.Name = "Changed";
        // The Id of a stored object is fixed: its setter refuses the value, and the exception fails the commit before anything is written.
        space.Committing += (_, e) => ((Person)e.Pending.First()).OwnId = Guid.NewGuid();

        var ex = Assert.Throws<SpoObjectStateException>(() => space.CommitChanges());

        Assert.Equal("SPO1072", ex.Code);
        Assert.Equal(id, loaded.Id);
        using var read = model.OpenObjectSpace(Db);
        Assert.Equal("Key", read.GetObjectByKey<Person>(id)!.Name);
    }

    // Was: ASaveWithNothingPendingStillCallsTheInterceptorWithAnEmptyChangeSet
    [ConformanceFact]
    public void ACommitWithNothingPendingStillRaisesCommittingWithAnEmptySet()
    {
        var recorder = new Recorder();
        var model = Model();
        using var space = Open(model, recorder);

        space.CommitChanges();

        Assert.Empty(Assert.Single(recorder.Calls));
    }

    // Was: TheSaveContextCannotBeUsedToAddAfterTheCallEnded
    [ConformanceFact]
    public void TheCommittingArgumentsCannotBeUsedAfterTheEventEnded()
    {
        var recorder = new Recorder();
        var model = Model();
        using var space = Open(model, recorder);
        var person = space.CreateObject<Person>();
        space.CommitChanges();

        Assert.Throws<InvalidOperationException>(() => recorder.Kept!.Exclude(person));
    }

    // Was: WithoutAnInterceptorSavingIsUnchanged
    [ConformanceFact]
    public void WithoutASubscriberCommittingIsUnchanged()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(Db))
        {
            space.CreateObject<Person>().Name = "Plain";
            space.CommitChanges();
            Assert.Equal(0, ((SpoObjectSpace)space).EventArgsCreated);
        }

        Assert.Equal(1, Count<Person>(model));
        Assert.Equal(0, Count<AuditRow>(model));
    }
}
