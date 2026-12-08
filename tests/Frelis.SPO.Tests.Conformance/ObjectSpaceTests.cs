using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum Tier : byte { Basic = 1, Gold = 2 }

[SpoEntity("6f1c0b5e-2d4a-4c8e-9a1b-0e7d3f5a8c11")]
public partial class Person : SPOBaseObject
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string? OwnModifiedBy { get => ModifiedBy; set => ModifiedBy = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public DateTime OwnModifiedAt { get => ModifiedAt; set => ModifiedAt = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public Guid OwnId { get => Id; set => Id = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public string? OwnCreatedBy { get => CreatedBy; set => CreatedBy = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public DateTime OwnCreatedAt { get => CreatedAt; set => CreatedAt = value; }

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int? Age { get => field; set => SetPropertyValue(nameof(Age), ref field, value); }
    [SpoField(3)][SpoPrecision(18, 4)] public decimal Balance { get => field; set => SetPropertyValue(nameof(Balance), ref field, value); }
    [SpoField(4)] public Tier Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
    [SpoField(5)] public byte[]? Photo { get => field; set => SetPropertyValue(nameof(Photo), ref field, value); }
    [SpoField(6)] public DateTimeOffset Joined { get => field; set => SetPropertyValue(nameof(Joined), ref field, value); }
}

[SpoEntity("0a7b9c1d-3e5f-4a6b-8c2d-1f3e5a7b9c22")]
public partial class Gadget : SPOBaseObject
{
    private ISpoObjectSpace? _spy;

    [SpoField(1)]
    public string Label
    {
        get
        {
            // Used by the re-entrancy test: reading the property calls back into the ObjectSpace. The `field` keyword keeps the generated
            // row code going through this getter (D-76).
            _spy?.GetObjectByKey<Gadget>(Guid.NewGuid());
            return field;
        }
        set => SetPropertyValue(ref field, value);
    } = "";

    public void Spy(ISpoObjectSpace space) => _spy = space;
    public void StopSpying() => _spy = null;
}

public sealed class SampleModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Person.SpoMetadata, Gadget.SpoMetadata];
}

public sealed class NotAnEntity : SPOBaseObject;

public sealed class FakeTime(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;
    public override DateTimeOffset GetUtcNow() => Now;
}

public abstract class ObjectSpaceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero));

    private SpoModel Model() => new SpoModelBuilder().AddModule<SampleModule>().UseTimeProvider(_time).Build(NewProvider());
    private ISpoObjectSpace Open() => Model().OpenObjectSpace(Db);

    private Person NewPerson(ISpoObjectSpace space, string name = "Ann")
    {
        var created = space.CreateObject<Person>();
        created.Name = name;
        created.Age = 30;
        created.Balance = 1.50m;
        created.Level = Tier.Gold;
        created.Photo = [1, 2, 3];
        created.Joined = new DateTimeOffset(2025, 1, 2, 3, 4, 5, Db.Offset(TimeSpan.FromHours(2)));
        return created;
    }

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), System.Globalization.CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void AddedEntityGetsUuidV7FromTimeProviderAndIsReadByANewObjectSpace()
    {
        Guid id;
        using (var space = Open())
        {
            var person = NewPerson(space);
            Assert.NotEqual(Guid.Empty, person.Id);
            Assert.Equal(7, (person.Id.ToString("N")[12] - '0'));
            space.CommitChanges();
            id = person.Id;
            Assert.Equal(_time.Now.UtcDateTime, person.CreatedAt);
            Assert.Equal(person.CreatedAt, person.ModifiedAt);
        }

        using var second = Open();
        var read = second.GetObjectByKey<Person>(id)!;
        Assert.Equal(("Ann", 30, 1.50m, Tier.Gold), (read.Name, read.Age, read.Balance, read.Level));
        Assert.Equal([1, 2, 3], read.Photo);
        Assert.Equal(Db.Offset(TimeSpan.FromHours(2)), read.Joined.Offset);
        Assert.Equal(_time.Now.UtcDateTime, read.CreatedAt);
        Assert.Equal(DateTimeKind.Utc, read.CreatedAt.Kind);
        Assert.Null(second.GetObjectByKey<Person>(Guid.NewGuid()));
    }

    [ConformanceFact]
    public void ExistingIdIsKept()
    {
        var id = Guid.CreateVersion7();
        using (var space = Open())
        {
            var person = NewPerson(space);
            person.OwnId = id;
            space.CommitChanges();
        }

        using var check = Open();
        Assert.NotNull(check.GetObjectByKey<Person>(id));
    }

    [ConformanceFact]
    public void ChangingTheIdOfAnAddedEntitySavesItUnderTheNewId()
    {
        // D-110: a new object's Id may change until the first commit; the commit re-keys it.
        var id = Guid.CreateVersion7();
        using (var space = Open())
        {
            var person = NewPerson(space);
            person.OwnId = id;
            space.CommitChanges();
            Assert.Same(person, space.GetObjectByKey<Person>(id));
        }

        Assert.Equal(1, Count("Person"));
        using var check = Open();
        Assert.NotNull(check.GetObjectByKey<Person>(id));
    }

    [ConformanceFact]
    public void ChangingTheIdOfALoadedEntityFailsWithSpo1072AtTheSetterAndSpo1069PastIt()
    {
        Guid id;
        using (var setup = Open())
        {
            id = NewPerson(setup).Id;
            setup.CommitChanges();
        }

        using var space = Open();
        var person = space.GetObjectByKey<Person>(id)!;
        var modified = person.ModifiedAt;
        Assert.Equal("SPO1072", Assert.Throws<SpoObjectStateException>(() => person.OwnId = Guid.CreateVersion7()).Code);
        Assert.Equal(id, person.Id);
        person.SystemSetId(Guid.CreateVersion7()); // past the setter, the commit-time check still refuses it
        person.Name = "Changed";
        Assert.Equal("SPO1069", Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges()).Code);
        Assert.Equal(modified, person.ModifiedAt);

        person.SystemSetId(id);
        space.CommitChanges();
        using var check = Open();
        Assert.Equal("Changed", check.GetObjectByKey<Person>(id)!.Name);
    }

    [ConformanceFact]
    public void ChangedEntityIsUpdatedWithNewModifiedAtOnly()
    {
        Guid id;
        using (var space = Open())
        {
            id = NewPerson(space).Id;
            space.CommitChanges();
        }

        _time.Now = _time.Now.AddHours(1);
        using (var space = Open())
        {
            var person = space.GetObjectByKey<Person>(id)!;
            person.Name = "Anna";
            person.Age = null;
            space.CommitChanges();
            Assert.Equal(_time.Now.UtcDateTime, person.ModifiedAt);
        }

        using var check = Open();
        var read = check.GetObjectByKey<Person>(id)!;
        Assert.Equal("Anna", read.Name);
        Assert.Null(read.Age);
        Assert.Equal(1.50m, read.Balance);
        Assert.Equal(_time.Now.AddHours(-1).UtcDateTime, read.CreatedAt);
        Assert.Equal(_time.Now.UtcDateTime, read.ModifiedAt);
    }

    [ConformanceFact]
    public void UnchangedEntityIsNotWritten()
    {
        Guid id;
        using (var space = Open())
        {
            id = NewPerson(space).Id;
            space.CommitChanges();
        }

        _time.Now = _time.Now.AddHours(1);
        using (var space = Open())
        {
            var person = space.GetObjectByKey<Person>(id)!;
            person.Photo = [1, 2, 3]; // equal content, new array: not a change
            space.CommitChanges();
            Assert.Equal(_time.Now.AddHours(-1).UtcDateTime, person.ModifiedAt);
        }
    }

    [ConformanceFact]
    public void SecondSaveAfterSuccessDoesNotWriteAgain()
    {
        using var space = Open();
        var person = NewPerson(space);
        space.CommitChanges();
        var modified = person.ModifiedAt;
        _time.Now = _time.Now.AddHours(1);
        space.CommitChanges();
        Assert.Equal(modified, person.ModifiedAt);
        Assert.Equal(1, Count("Person"));
    }

    [ConformanceFact]
    public void IdentityMapReturnsTheSameInstance()
    {
        using var space = Open();
        var added = NewPerson(space);
        Assert.Same(added, space.GetObjectByKey<Person>(added.Id));
        space.CommitChanges();
        Assert.Same(added, space.GetObjectByKey<Person>(added.Id));

        using var other = Open();
        var first = other.GetObjectByKey<Person>(added.Id);
        Assert.Same(first, other.GetObjectByKey<Person>(added.Id));
        Assert.NotSame(added, first);
    }

    [ConformanceFact]
    public void DifferentInstanceWithTrackedKeyIsRejected()
    {
        using var space = Open();
        var person = NewPerson(space);
        Assert.Throws<ArgumentException>(() => space.CreateObject<Person>(person.Id));
    }

    [ConformanceFact]
    public void TypeOutsideTheModelIsRejected()
    {
        using var space = Open();
        var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject<NotAnEntity>());
        Assert.Equal("SPO1008", ex.Code);
        Assert.Equal("SPO1008", Assert.Throws<SpoObjectSpaceException>(() => space.GetObjectByKey<NotAnEntity>(Guid.NewGuid())).Code);
    }

    [ConformanceFact]
    public void FailedSaveRollsBackKeepsPendingChangesAndSucceedsAfterTheFix()
    {
        Guid existing;
        using (var setup = Open())
        {
            existing = NewPerson(setup, "Old").Id;
            setup.CommitChanges();
        }

        _time.Now = _time.Now.AddHours(1);
        using var space = Open();
        var loaded = space.GetObjectByKey<Person>(existing)!;
        var loadedModified = loaded.ModifiedAt;
        loaded.Name = "Changed";
        var added = NewPerson(space, "New");
        added.OwnCreatedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Break the save: remove the table the insert needs, so the second statement fails after the first succeeded.
        Db.Execute("ALTER TABLE \"Person\" RENAME TO \"PersonMoved\"");

        Assert.ThrowsAny<Exception>(() => space.CommitChanges());
        Assert.Equal(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), added.CreatedAt); // restored
        Assert.Equal(default, added.ModifiedAt);
        Assert.Equal(loadedModified, loaded.ModifiedAt);
        Assert.Equal("Changed", loaded.Name);

        Db.Execute("ALTER TABLE \"PersonMoved\" RENAME TO \"Person\"");

        space.CommitChanges();
        Assert.Equal(2, Count("Person"));
        using var check = Open();
        Assert.Equal("Changed", check.GetObjectByKey<Person>(existing)!.Name);
        Assert.Equal(_time.Now.UtcDateTime, check.GetObjectByKey<Person>(existing)!.ModifiedAt);
    }

    [ConformanceFact]
    public void FailedInsertLeavesNoRowsAndCreatedAtRestored()
    {
        Guid taken;
        using (var setup = Open())
        {
            taken = NewPerson(setup, "taken").Id;
            setup.CommitChanges();
        }

        using var space = Open();
        var first = NewPerson(space, "A");
        var second = NewPerson(space, "B");
        second.OwnId = taken; // a row has this key; the database rejects the duplicate
        Assert.ThrowsAny<Exception>(() => space.CommitChanges());
        Assert.Equal(1, Count("Person"));
        Assert.Equal(default, first.CreatedAt);
        Assert.Equal(default, second.ModifiedAt);
    }

    [ConformanceFact]
    public void UpdateOfDeletedRowFailsWithSpo1017AndRollsBack()
    {
        Guid id;
        using (var setup = Open())
        {
            id = NewPerson(setup).Id;
            setup.CommitChanges();
        }

        using var space = Open();
        var person = space.GetObjectByKey<Person>(id)!;
        Db.Execute("DELETE FROM \"Person\"");

        person.Name = "Gone";
        var modified = person.ModifiedAt;
        var ex = Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges());
        Assert.Equal("SPO1017", ex.Code);
        Assert.Contains("Person", ex.Message);
        Assert.Equal(modified, person.ModifiedAt);
        Assert.Equal("Gone", person.Name);
    }

    [ConformanceFact]
    public void InsertBeforeAFailingUpdateIsRolledBack()
    {
        Guid id;
        using (var setup = Open())
        {
            id = NewPerson(setup).Id;
            setup.CommitChanges();
        }

        using var space = Open();
        var loaded = space.GetObjectByKey<Person>(id)!;
        var added = NewPerson(space, "New");
        Db.Execute("DELETE FROM \"Person\"");

        loaded.Name = "Gone";
        Assert.Equal("SPO1017", Assert.Throws<SpoConcurrencyException>(() => space.CommitChanges()).Code);
        Assert.Equal(0, Count("Person"));
        Assert.Equal(default, added.CreatedAt);
    }

    [ConformanceFact]
    public void CallDuringSaveFromAGetterIsReportedAsConcurrentUseAndTheSpaceStaysUsable()
    {
        using var space = Open();
        var gadget = space.CreateObject<Gadget>();
        gadget.Label = "g";
        gadget.Spy(space);
        var ex = Assert.Throws<SpoObjectSpaceException>(() => space.CommitChanges());
        Assert.Equal("SPO1010", ex.Code);
        Assert.Equal(0, Count("Gadget"));

        gadget.StopSpying();
        space.CommitChanges();
        Assert.Equal(1, Count("Gadget"));
    }

    [ConformanceFact]
    public async Task ConcurrentCallFromAnotherThreadIsReported()
    {
        using var space = Open();
        var gadget = space.CreateObject<Gadget>();
        gadget.Label = "g";
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var saveExited = new CancellationTokenSource();
        gadget.Spy(new BlockingSpace(entered, release));
        var saveDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Dedicated thread avoids ThreadPool starvation under heavy parallel test runs while the test thread waits.
        var worker = new Thread(() =>
        {
            try
            {
                space.CommitChanges();
                saveExited.Cancel();
                saveDone.SetResult();
            }
            catch (Exception ex)
            {
                saveExited.Cancel();
                saveDone.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = nameof(ConcurrentCallFromAnotherThreadIsReported),
        };
        worker.Start();
        try
        {
            entered.Wait(saveExited.Token);
        }
        catch (OperationCanceledException)
        {
            // CommitChanges finished or threw before entering BlockingSpace; awaiting saveDone.Task below surfaces any error.
        }
        if (entered.IsSet)
        {
            try
            {
                Assert.Equal("SPO1010", Assert.Throws<SpoObjectSpaceException>(() => space.GetObjectByKey<Person>(Guid.NewGuid())).Code);
            }
            finally
            {
                release.Set();
            }
        }
        try
        {
            await saveDone.Task;
        }
        finally
        {
            worker.Join();
        }
        Assert.True(entered.IsSet);
        Assert.Equal(1, Count("Gadget"));
    }

    private sealed class BlockingSpace(ManualResetEventSlim inside, ManualResetEventSlim release) : ISpoObjectSpace
    {
        public bool IsDisposed => false;
        [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Runtime type access is unavailable in this test double.")]
        public IQueryable Query(Type entityType) => throw new NotSupportedException();
        [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Runtime type access is unavailable in this test double.")]
        public object? GetObjectByKey(Type entityType, SpoKeyValue key) => throw new NotSupportedException();
        [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Runtime type access is unavailable in this test double.")]
        public Task<object?> GetObjectByKeyAsync(Type entityType, SpoKeyValue key, CancellationToken cancellationToken) => throw new NotSupportedException();
        [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Runtime type access is unavailable in this test double.")]
        public object? FindObject(Type entityType, SpoFilter filter) => throw new NotSupportedException();
        [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Runtime type access is unavailable in this test double.")]
        public Task<object?> FindObjectAsync(Type entityType, SpoFilter filter, CancellationToken cancellationToken) => throw new NotSupportedException();

        public T? GetObjectByKey<T>(SpoKeyValue key) where T : class
        {
            inside.Set();
            release.Wait();
            return null;
        }

        public ISpoObjectSpace? Parent => null;
        public bool IsNested => false;
        public ISpoObjectSpace CreateNestedObjectSpace() => throw new NotSupportedException();
        public bool IsNonPersistent => false;
        public ISpoObjectSpace CreateNonPersistentObjectSpace() => throw new NotSupportedException();
        public T CreateObject<T>() where T : SPOLiteObject => throw new NotSupportedException();
        public void SetNextNumber(SpoSeries series, long next) => throw new NotSupportedException();
        public Task SetNextNumberAsync(SpoSeries series, long next, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IDisposable AcceptSuppliedNumbers() => throw new NotSupportedException();
        public Frelis.SPO.Abstractions.ObjectSpace.SpoNumberCheck CheckNumbers<T>(System.Linq.Expressions.Expression<Func<T, long>> property, bool repair = false) where T : SPOLiteObject => throw new NotSupportedException();
        public Task<Frelis.SPO.Abstractions.ObjectSpace.SpoNumberCheck> CheckNumbersAsync<T>(System.Linq.Expressions.Expression<Func<T, long>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject => throw new NotSupportedException();
        public Frelis.SPO.Abstractions.ObjectSpace.SpoNumberCheck CheckNumbers<T>(System.Linq.Expressions.Expression<Func<T, long?>> property, bool repair = false) where T : SPOLiteObject => throw new NotSupportedException();
        public Task<Frelis.SPO.Abstractions.ObjectSpace.SpoNumberCheck> CheckNumbersAsync<T>(System.Linq.Expressions.Expression<Func<T, long?>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject => throw new NotSupportedException();
        public Frelis.SPO.Abstractions.ObjectSpace.SpoNumberCheck CheckNumbers<T>(System.Linq.Expressions.Expression<Func<T, int>> property, bool repair = false) where T : SPOLiteObject => throw new NotSupportedException();
        public Task<Frelis.SPO.Abstractions.ObjectSpace.SpoNumberCheck> CheckNumbersAsync<T>(System.Linq.Expressions.Expression<Func<T, int>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject => throw new NotSupportedException();
        public Frelis.SPO.Abstractions.ObjectSpace.SpoNumberCheck CheckNumbers<T>(System.Linq.Expressions.Expression<Func<T, int?>> property, bool repair = false) where T : SPOLiteObject => throw new NotSupportedException();
        public Task<Frelis.SPO.Abstractions.ObjectSpace.SpoNumberCheck> CheckNumbersAsync<T>(System.Linq.Expressions.Expression<Func<T, int?>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject => throw new NotSupportedException();
        public T Clone<T>(T source, SpoCloneOptions? options = null) where T : SPOLiteObject => throw new NotSupportedException();
        public Task<T> CloneAsync<T>(T source, SpoCloneOptions? options = null, CancellationToken cancellationToken = default) where T : SPOLiteObject => throw new NotSupportedException();
        public T CreateObject<T>(SpoKeyValue key) where T : SPOLiteObject => throw new NotSupportedException();
        public void Delete(SPOLiteObject obj) => throw new NotSupportedException();
        public void Delete(IEnumerable<SPOLiteObject> objects) => throw new NotSupportedException();
#pragma warning disable CS0067 // the events of a stand-in that never commits are never raised
        public event EventHandler<SpoCommittingEventArgs>? Committing;
        public event EventHandler<SpoObjectSavingEventArgs>? ObjectSaving;
        public event EventHandler<SpoObjectDeletingEventArgs>? ObjectDeleting;
        public event EventHandler<SpoObjectEventArgs>? ObjectSaved;
        public event EventHandler<SpoObjectEventArgs>? ObjectDeleted;
        public event EventHandler<SpoCommittedEventArgs>? Committed;

        public event EventHandler<SpoBulkExecutedEventArgs>? BulkExecuted;
        public event EventHandler<SpoCommitFailedEventArgs>? CommitFailed;
        public event EventHandler<SpoCommitCancelledEventArgs>? CommitCancelled;
        public event EventHandler<SpoObjectChangedEventArgs>? ObjectChanged;
        public event EventHandler<SpoObjectsChangedEventArgs>? ObjectsChanged;
        public event EventHandler<SpoObjectEventArgs>? ObjectLoaded;
        public event EventHandler? ModifiedChanged;
        public event EventHandler? RollingBack;
        public event EventHandler? RolledBack;
        public event EventHandler<SpoObjectEventArgs>? ObjectReloaded;
        public event EventHandler? Refreshing;
        public event EventHandler<SpoRefreshedEventArgs>? Refreshed;
        public event EventHandler<SpoNestedCommittingEventArgs>? NestedCommitting;
        public event EventHandler<SpoNestedCommittedEventArgs>? NestedCommitted;
#pragma warning restore CS0067
        public void Rollback() => throw new NotSupportedException();
        public void Restore(SPOLiteObject obj) => throw new NotSupportedException();
        public void Purge(SPOLiteObject obj) => throw new NotSupportedException();
        public void ReloadObject(SPOLiteObject obj) => throw new NotSupportedException();
        public Task ReloadObjectAsync(SPOLiteObject obj, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void Refresh() => throw new NotSupportedException();
        public Task RefreshAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IReadOnlyList<SPOLiteObject> ModifiedObjects => throw new NotSupportedException();
        public bool IsModified => throw new NotSupportedException();
        public bool IsModifiedObject(SPOLiteObject obj) => throw new NotSupportedException();
        public bool IsNewObject(SPOLiteObject obj) => throw new NotSupportedException();
        public Guid GetTenantOf(SPOLiteObject obj) => throw new NotSupportedException();
        public Guid GetCompanyOf(SPOLiteObject obj) => throw new NotSupportedException();
        public void SetCompanyOf(SPOLiteObject obj, Guid companyId) => throw new NotSupportedException();
        public bool IsObjectToDelete(SPOLiteObject obj) => throw new NotSupportedException();
        public void Discard(SPOLiteObject obj) => throw new NotSupportedException();
        public SpoPendingIntent GetPendingIntent(SPOLiteObject obj) => throw new NotSupportedException();
        public object? GetOriginalValue(SPOLiteObject obj, string propertyName) => throw new NotSupportedException();
        public bool IsGranted(SPOLiteObject obj, string propertyName) => throw new NotSupportedException();
        public bool IsErased(SPOLiteObject obj) => throw new NotSupportedException();
        public bool IsErased(SPOLiteObject obj, string propertyName) => throw new NotSupportedException();
        public SPOLiteObject CreateObject(Type type) => throw new NotSupportedException();
        public Task<T?> GetObjectByKeyAsync<T>(SpoKeyValue key, CancellationToken cancellationToken = default) where T : class => throw new NotSupportedException();
        public SpoCommitResult CommitChanges() => throw new NotSupportedException();
        public Task<SpoCommitResult> CommitChangesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public T? GetForUpdate<T>(SpoKeyValue key, SpoLockMode mode, SpoLockWait? wait = null) where T : SPOLiteObject => throw new NotSupportedException();

        public ISpoSqlQuery<T> SqlQuery<T>(ref SpoSqlInterpolatedStringHandler sql) => throw new NotSupportedException();

        public ISpoSqlQuery<T> SqlQuery<T>(string sql, SpoSqlParameters parameters) => throw new NotSupportedException();

        public ISpoSqlQuery<T> SqlQuery<T>(ref SpoSqlInterpolatedStringHandler sql, SpoSqlOptions options) => throw new NotSupportedException();

        public ISpoSqlQuery<T> SqlQuery<T>(string sql, SpoSqlParameters parameters, SpoSqlOptions options) => throw new NotSupportedException();
        public int ExecuteSql(ref SpoSqlInterpolatedStringHandler sql, SpoSqlWriteOptions? options = null) => throw new NotSupportedException();
        public int ExecuteSql(string sql, SpoSqlParameters parameters, SpoSqlWriteOptions? options = null) => throw new NotSupportedException();
        public Task<int> ExecuteSqlAsync(SpoSqlInterpolatedStringHandler sql, SpoSqlWriteOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> ExecuteSqlAsync(string sql, SpoSqlParameters parameters, SpoSqlWriteOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T?> GetForUpdateAsync<T>(SpoKeyValue key, SpoLockMode mode, SpoLockWait? wait = null, CancellationToken cancellationToken = default) where T : SPOLiteObject => throw new NotSupportedException();
        public void ExecuteInTransaction(Action<ISpoTransactionScope> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public TResult ExecuteInTransaction<TResult>(Func<ISpoTransactionScope, TResult> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ExecuteInTransactionAsync(Func<ISpoTransactionScope, Task> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<ISpoTransactionScope, Task<TResult>> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IQueryable<T> Query<T>() where T : class => throw new NotSupportedException();
        public CancellationToken CancellationToken => default;
        public void Cancel() { }
        public T GetObject<T>(T obj) where T : SPOLiteObject => throw new NotSupportedException();
        public Task<T> GetObjectAsync<T>(T obj, CancellationToken cancellationToken = default) where T : SPOLiteObject => throw new NotSupportedException();
        public T? FindObject<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate) where T : class => throw new NotSupportedException();
        public Task<T?> FindObjectAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) where T : class => throw new NotSupportedException();
        public T? FindObject<T>(Abstractions.Query.SpoFilter filter) where T : class => throw new NotSupportedException();
        public Task<T?> FindObjectAsync<T>(Abstractions.Query.SpoFilter filter, CancellationToken cancellationToken = default) where T : class => throw new NotSupportedException();
        public void Load<T, TProperty>(T entity, System.Linq.Expressions.Expression<Func<T, TProperty>> navigation) where T : SPOLiteObject => throw new NotSupportedException();
        public void Load<T, TProperty>(IEnumerable<T> entities, System.Linq.Expressions.Expression<Func<T, TProperty>> navigation) where T : SPOLiteObject => throw new NotSupportedException();
        public Task LoadAsync<T, TProperty>(T entity, System.Linq.Expressions.Expression<Func<T, TProperty>> navigation, CancellationToken cancellationToken) where T : SPOLiteObject => throw new NotSupportedException();
        public Task LoadAsync<T, TProperty>(IEnumerable<T> entities, System.Linq.Expressions.Expression<Func<T, TProperty>> navigation, CancellationToken cancellationToken) where T : SPOLiteObject => throw new NotSupportedException();
        public void LoadDelayed<T, TProperty>(T entity, System.Linq.Expressions.Expression<Func<T, TProperty>> property) where T : SPOLiteObject => throw new NotSupportedException();
        public void LoadDelayed<T, TProperty>(IEnumerable<T> entities, System.Linq.Expressions.Expression<Func<T, TProperty>> property) where T : SPOLiteObject => throw new NotSupportedException();
        public Task LoadDelayedAsync<T, TProperty>(T entity, System.Linq.Expressions.Expression<Func<T, TProperty>> property, CancellationToken cancellationToken = default) where T : SPOLiteObject => throw new NotSupportedException();
        public Task LoadDelayedAsync<T, TProperty>(IEnumerable<T> entities, System.Linq.Expressions.Expression<Func<T, TProperty>> property, CancellationToken cancellationToken = default) where T : SPOLiteObject => throw new NotSupportedException();
        public bool IsDelayedLoaded(SPOLiteObject obj, string propertyName) => throw new NotSupportedException();
        public IQueryable<TChild> Query<TParent, TChild>(TParent parent, System.Linq.Expressions.Expression<Func<TParent, SpoCollection<TChild>>> collection) where TParent : SPOLiteObject where TChild : SPOLiteObject => throw new NotSupportedException();
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [ConformanceFact]
    public void CallsAfterDisposeThrowObjectDisposedException()
    {
        var space = Open();
        space.Dispose();
        space.Dispose();
        Assert.Throws<ObjectDisposedException>(() => NewPerson(space));
        Assert.Throws<ObjectDisposedException>(() => space.GetObjectByKey<Person>(Guid.NewGuid()));
        Assert.Throws<ObjectDisposedException>(() => space.CommitChanges());
    }

    [ConformanceFact]
    public async Task AsyncPathsAddSaveGetAndUpdate()
    {
        await using var space = Open();
        var person = NewPerson(space);
        await space.CommitChangesAsync(CancellationToken.None);
        await using var other = Open();
        var read = (await other.GetObjectByKeyAsync<Person>(person.Id, CancellationToken.None))!;
        read.Name = "Async";
        await other.CommitChangesAsync(CancellationToken.None);
        await using var third = Open();
        Assert.Equal("Async", (await third.GetObjectByKeyAsync<Person>(person.Id, CancellationToken.None))!.Name);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => space.CommitChangesAsync(cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => space.GetObjectByKeyAsync<Person>(person.Id, cancelled.Token));
    }

    [ConformanceFact]
    public void HostileTextIsStoredLiterally()
    {
        const string text = "'); DROP TABLE Person; -- % _";
        Guid id;
        using (var space = Open())
        {
            id = NewPerson(space, text).Id;
            space.CommitChanges();
        }
        using var check = Open();
        Assert.Equal(text, check.GetObjectByKey<Person>(id)!.Name);
        Assert.Equal(1, Count("Person"));
    }

    [ConformanceFact]
    public void ReopeningWithMismatchingSchemaIsRejected()
    {
        using (Open()) { }
        Db.Execute("ALTER TABLE \"Person\" DROP COLUMN \"Photo\"");
        Assert.ThrowsAny<Exception>(() => Open());
    }

    [ConformanceFact]
    public void BuildReportsSchemaErrorsAtActivation()
    {
        var ex = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<DuplicateTableModule>().Build(NewProvider()));
        Assert.Equal("SPO1005", ex.Code);
    }

    [ConformanceFact]
    public void OpenObjectSpaceMatchesConnectionSourceCapability()
    {
        var model = Model();
        var provider = NewProvider();

        if (provider.HasConnectionSource)
        {
            // Provider owns its connection source (PostgreSQL, D-59): parameterless succeeds, string overload fails with SPO1032
            using var space = model.OpenObjectSpace();
            Assert.NotNull(space);

            var ex = Assert.Throws<SpoModelException>(() => model.OpenObjectSpace("some-connection-string"));
            Assert.Equal(SpoModelException.ConnectionStringMismatch, ex.Code);
            Assert.Equal("SPO1032", ex.Code);
        }
        else
        {
            // Provider requires a connection string (SQLite): parameterless fails with SPO1032, string overload succeeds
            var ex = Assert.Throws<SpoModelException>(() => model.OpenObjectSpace());
            Assert.Equal(SpoModelException.ConnectionStringMismatch, ex.Code);
            Assert.Equal("SPO1032", ex.Code);

            using var space = model.OpenObjectSpace(Db.ConnectionString);
            Assert.NotNull(space);
        }
    }

    private sealed class DuplicateTableModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
        [
            new EntityMetadata(new EntityId(Guid.NewGuid()), "A.Thing", [new PropertyMetadata(1, "X", typeof(int), false)]),
            new EntityMetadata(new EntityId(Guid.NewGuid()), "B.Thing", [new PropertyMetadata(1, "X", typeof(int), false)]),
        ];
    }
}
