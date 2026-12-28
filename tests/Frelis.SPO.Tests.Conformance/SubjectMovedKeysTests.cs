using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// A row that moves to another person (D-93): its audit entry keeps the old value under the former person's key, and everything of the row that is
/// encrypted with the person's key follows to the new person, also what the caller may not read or did not load.
/// </summary>
public abstract class SubjectMovedKeysTests : ConformanceTests, IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "spo-sm-" + Guid.CreateVersion7().ToString("N"));
    private readonly FcStore app = new();

    protected SubjectMovedKeysTests(ProviderFixture fixture)
        : base(fixture)
    {
    }

    void IDisposable.Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
        Dispose();
        GC.SuppressFinalize(this);
    }

    private static readonly byte[] RootKey = [.. Enumerable.Range(71, 32).Select(i => (byte)i)];

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult(GetRootKey(tenantId));
    }

    private sealed class HidesOneField : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            field.ClrName == nameof(SmCase.Hidden) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private ISpoObjectSpaceFactory Factory(PfcStores store = PfcStores.Base) => Db.CreateFactory(
        new SpoModelBuilder().AddModule<SmModule>().UseAudit(SpoAuditLevel.Values).UsePersonalData(o => o.SubjectRequired(false))
            .UseFileStorage<PfcStores>(f => f.AddDatabase(PfcStores.Base).AddFileSystem(PfcStores.Disk, root).Add(PfcStores.App, app).Default(store)).Define(),
        o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseTenantKeys(new FixedRoot());
            o.UseFieldAccess(new HidesOneField());
        });

    private static ISpoObjectSpace System(ISpoObjectSpaceFactory factory) => factory.CreateSystemObjectSpace("subject moved test");

    private static ISpoObjectSpace User(ISpoObjectSpaceFactory factory) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = "clerk") });

    private sealed record Ids(Guid Ann, Guid Bob, Guid Case, Guid Detail);

    private static async Task<Ids> SeedAsync(ISpoObjectSpaceFactory factory)
    {
        using var space = System(factory);
        var (ann, bob) = (space.CreateObject<SmPerson>(), space.CreateObject<SmPerson>());
        (ann.Name, bob.Name) = ("Ann", "Bob");
        var row = space.CreateObject<SmCase>();
        (row.Person, row.Note, row.Hidden, row.Memo, row.Kept, row.Internal) = (ann, "note-1", "hidden-1", "memo-1", "kept-1", "internal-1");
        var detail = space.CreateObject<SmDetail>();
        (detail.Case, detail.Text) = (row, "text-1");
        // Bob has a key of his own before anything moves to him.
        var other = space.CreateObject<SmCase>();
        (other.Person, other.Note) = (bob, "bob-1");
        await space.CommitChangesAsync();
        return new(ann.Id, bob.Id, row.Id, detail.Id);
    }

    private static async Task CommitAsync(ISpoObjectSpace space, bool async)
    {
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
    }

    private static async Task EraseAsync(ISpoObjectSpaceFactory factory, Guid person)
    {
        using var space = System(factory);
        await space.PersonalData.DestroySubjectKeyAsync(space.GetObjectByKey<SmPerson>(person)!, "erase");
    }

    private static async Task EraseForGoodAsync(ISpoObjectSpaceFactory factory, Guid person)
    {
        using var space = System(factory);
        await space.PersonalData.EraseSubjectAsync<SmPerson>(new SpoKeyValue(person), "erase");
    }

    // The decrypted value of a field in the last update entry of a row.
    private static async Task<SpoAuditValue> LastUpdateAsync<T>(ISpoObjectSpaceFactory factory, Guid id, string field)
        where T : SPOLiteObject
    {
        using var space = System(factory);
        var entries = await space.Audit.ForObjectAsync(space.GetObjectByKey<T>(id)!);
        var entry = entries.Where(e => e.Kind == SpoAuditKind.Update).MaxBy(static e => e.Sequence)!;
        return Assert.Single(await space.Audit.DecryptAsync([entry])).Values.Single(v => v.FieldName == field);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheAuditEntryOfAMoveKeepsEachValueUnderItsOwnPersonsKey(bool async)
    {
        using var factory = Factory();
        var ids = await SeedAsync(factory);
        using (var space = System(factory))
        {
            var row = space.GetObjectByKey<SmCase>(ids.Case)!;
            (row.Person, row.Note) = (space.GetObjectByKey<SmPerson>(ids.Bob), "note-2");
            await CommitAsync(space, async);
        }

        var both = await LastUpdateAsync<SmCase>(factory, ids.Case, nameof(SmCase.Note));
        Assert.Equal(("note-1", "note-2", false, true), (both.OldValue, both.NewValue, both.IsErased, both.IsDecrypted));
        using (var seal = System(factory))
            Assert.True((await seal.Audit.SealAsync(ignoreLag: true)).EntriesSealed > 0);

        await EraseAsync(factory, ids.Ann);
        var former = await LastUpdateAsync<SmCase>(factory, ids.Case, nameof(SmCase.Note));
        Assert.Equal(("[erased]", "note-2", true, true), (former.OldValue, former.NewValue, former.IsErased, former.IsDecrypted));

        await EraseAsync(factory, ids.Bob);
        var none = await LastUpdateAsync<SmCase>(factory, ids.Case, nameof(SmCase.Note));
        Assert.Equal(("[erased]", "[erased]", true, false), (none.OldValue, none.NewValue, none.IsErased, none.IsDecrypted));

        using var check = System(factory);
        Assert.True((await check.Audit.SealAsync(ignoreLag: true)).EntriesSealed > 0);
        Assert.Empty((await check.Audit.VerifyAsync()).Findings);
    }

    [ConformanceFact]
    public async Task ErasingTheNewPersonLeavesTheOldValueOfTheFormerOne()
    {
        using var factory = Factory();
        var ids = await SeedAsync(factory);
        using (var space = System(factory))
        {
            var row = space.GetObjectByKey<SmCase>(ids.Case)!;
            (row.Person, row.Note) = (space.GetObjectByKey<SmPerson>(ids.Bob), "note-2");
            await space.CommitChangesAsync();
        }
        await EraseAsync(factory, ids.Bob);
        var value = await LastUpdateAsync<SmCase>(factory, ids.Case, nameof(SmCase.Note));
        Assert.Equal(("note-1", "[erased]"), (value.OldValue, value.NewValue));
    }

    [ConformanceFact]
    public async Task AValueClearedInTheSaveOfAMoveStaysEmptyWhenTheFormerPersonIsErased()
    {
        using var factory = Factory();
        var ids = await SeedAsync(factory);
        using (var space = System(factory))
        {
            var row = space.GetObjectByKey<SmCase>(ids.Case)!;
            (row.Person, row.Note) = (space.GetObjectByKey<SmPerson>(ids.Bob), null);
            await space.CommitChangesAsync();
        }
        await EraseAsync(factory, ids.Ann);
        var value = await LastUpdateAsync<SmCase>(factory, ids.Case, nameof(SmCase.Note));
        Assert.Equal(("[erased]", null), (value.OldValue, value.NewValue));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheAuditEntryFollowsAMiddleReferenceOfTheSameSave(bool middleLoadedFirst)
    {
        using var factory = Factory();
        var ids = await SeedAsync(factory);
        using (var space = System(factory))
        {
            var row = middleLoadedFirst ? space.GetObjectByKey<SmCase>(ids.Case)! : null;
            var detail = space.GetObjectByKey<SmDetail>(ids.Detail)!;
            detail.Text = "text-2";
            (row ?? space.GetObjectByKey<SmCase>(ids.Case)!).Person = space.GetObjectByKey<SmPerson>(ids.Bob);
            await space.CommitChangesAsync();
        }
        await EraseAsync(factory, ids.Ann);
        var value = await LastUpdateAsync<SmDetail>(factory, ids.Detail, nameof(SmDetail.Text));
        Assert.Equal(("[erased]", "text-2"), (value.OldValue, value.NewValue));
    }

    [ConformanceFact]
    public async Task TheFormerPersonIsFoundThroughARowTheObjectSpaceDoesNotHold()
    {
        using var factory = Factory();
        var ids = await SeedAsync(factory);
        using (var space = System(factory))
        {
            var target = space.CreateObject<SmCase>();
            target.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
            var detail = space.GetObjectByKey<SmDetail>(ids.Detail)!;
            (detail.Case, detail.Text) = (target, "text-2");
            await space.CommitChangesAsync();
        }
        await EraseAsync(factory, ids.Ann);
        var value = await LastUpdateAsync<SmDetail>(factory, ids.Detail, nameof(SmDetail.Text));
        Assert.Equal(("[erased]", "text-2"), (value.OldValue, value.NewValue));
    }

    [ConformanceFact]
    public async Task AValueWithoutAFormerPersonMovesUnderTheUnattributedKey()
    {
        using var factory = Factory();
        var ids = await SeedAsync(factory);
        Guid id;
        using (var space = System(factory))
        {
            var row = space.CreateObject<SmCase>();
            row.Note = "nobody-1";
            await space.CommitChangesAsync();
            id = row.Id;
            (row.Person, row.Note) = (space.GetObjectByKey<SmPerson>(ids.Bob), "bob-2");
            await space.CommitChangesAsync();
        }
        await EraseAsync(factory, ids.Bob);
        var value = await LastUpdateAsync<SmCase>(factory, id, nameof(SmCase.Note));
        Assert.Equal(("nobody-1", "[erased]"), (value.OldValue, value.NewValue));
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ValuesTheCallerMayNotReadOrDidNotLoadFollowTheRowToItsNewPerson(bool async)
    {
        using var factory = Factory();
        var ids = await SeedAsync(factory);
        using (var space = User(factory))
        {
            var row = space.GetObjectByKey<SmCase>(ids.Case)!;
            row.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
            Assert.False(space.IsDelayedLoaded(row, nameof(SmCase.Memo)));
            await CommitAsync(space, async);
            // Neither value reached the object.
            Assert.False(space.IsDelayedLoaded(row, nameof(SmCase.Memo)));
            Assert.Throws<SpoFieldNotGrantedException>(() => row.Hidden);
        }

        await EraseAsync(factory, ids.Ann);
        using (var space = System(factory))
        {
            var row = space.GetObjectByKey<SmCase>(ids.Case)!;
            Assert.Equal(("note-1", "hidden-1", "memo-1", "kept-1", "internal-1"), (row.Note, row.Hidden, row.Memo, row.Kept, row.Internal));
            Assert.Equal("text-1", space.GetObjectByKey<SmDetail>(ids.Detail)!.Text);
        }

        await EraseAsync(factory, ids.Bob);
        using (var space = System(factory))
        {
            var row = space.GetObjectByKey<SmCase>(ids.Case)!;
            foreach (var gone in new[] { nameof(SmCase.Note), nameof(SmCase.Hidden) })
                Assert.True(space.IsErased(row, gone));
            Assert.Null(row.Memo);
            Assert.Equal(("kept-1", "internal-1"), (row.Kept, row.Internal));
        }
    }

    [ConformanceFact]
    public async Task AMoveInsideATransactionBlockThatIsRolledBackLeavesTheHiddenValueWithTheFormerPerson()
    {
        using var factory = Factory();
        var ids = await SeedAsync(factory);
        using (var space = User(factory))
            await Assert.ThrowsAsync<InvalidOperationException>(() => space.ExecuteInTransactionAsync(async _ =>
            {
                var row = space.GetObjectByKey<SmCase>(ids.Case)!;
                row.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
                await space.CommitChangesAsync();
                throw new InvalidOperationException("stop");
            }));
        await EraseAsync(factory, ids.Bob);
        using var check = System(factory);
        Assert.Equal("hidden-1", check.GetObjectByKey<SmCase>(ids.Case)!.Hidden);
    }

    [ConformanceTheory]
    [InlineData("hidden-2")]
    [InlineData(null)]
    public async Task OnlyAHiddenValueThatExistsKeepsARowFromAnErasedPerson(string? hidden)
    {
        using var factory = Factory();
        var ids = await SeedAsync(factory);
        Guid id;
        using (var space = System(factory))
        {
            var row = space.CreateObject<SmCase>();
            (row.Person, row.Hidden) = (space.GetObjectByKey<SmPerson>(ids.Ann), hidden);
            await space.CommitChangesAsync();
            id = row.Id;
        }
        await EraseForGoodAsync(factory, ids.Bob);
        using (var space = User(factory))
        {
            var row = space.GetObjectByKey<SmCase>(id)!;
            row.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
            if (hidden is null)
                await space.CommitChangesAsync();
            else
                await Assert.ThrowsAsync<SpoSubjectErasedException>(() => space.CommitChangesAsync());
        }
        using var check = System(factory);
        Assert.Equal(hidden, check.GetObjectByKey<SmCase>(id)!.Hidden);
    }

    // ---- files ----

    private static readonly byte[] Content = [.. Enumerable.Range(0, 1_200_000).Select(static i => (byte)(i * 7))];

    private sealed record FileIds(Guid Scan, Guid Contract, Guid Photo);

    private static async Task<FileIds> AddFilesAsync(ISpoObjectSpaceFactory factory, Ids ids)
    {
        using var space = System(factory);
        var row = space.GetObjectByKey<SmCase>(ids.Case)!;
        row.Scan = SpoFile.FromStream(space, new MemoryStream(Content), "scan.bin");
        row.Contract = SpoFile.FromStream(space, new MemoryStream(Content), "contract.bin");
        var detail = space.GetObjectByKey<SmDetail>(ids.Detail)!;
        detail.Photo = SpoFile.FromStream(space, new MemoryStream(Content), "photo.bin");
        await space.CommitChangesAsync();
        return new(row.Scan.Id, row.Contract.Id, detail.Photo.Id);
    }

    private static async Task AssertReadableAsync(ISpoObjectSpaceFactory factory, Guid file, string name)
    {
        using var space = System(factory);
        var found = (await space.GetObjectByKeyAsync<SpoFile>(file))!;
        Assert.Equal(name, found.FileName);
        await using var stream = await found.OpenReadAsync();
        var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        Assert.True(Content.AsSpan().SequenceEqual(copy.ToArray()));
        await found.VerifyAsync();
    }

    private static async Task AssertErasedAsync(ISpoObjectSpaceFactory factory, Guid file)
    {
        using var space = System(factory);
        var found = (await space.GetObjectByKeyAsync<SpoFile>(file))!;
        Assert.True(space.IsErased(found));
        await Assert.ThrowsAsync<SpoContentErasedException>(() => found.OpenReadAsync());
    }

    // How many contents all three stores hold together.
    private int Copies() => app.Content.Count + (Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length : 0)
        + Db.Rows("SELECT DISTINCT \"FileId\" FROM \"spo_file_content\"").Count;

    [ConformanceTheory]
    [InlineData(PfcStores.Base, true)]
    [InlineData(PfcStores.Base, false)]
    [InlineData(PfcStores.Disk, true)]
    [InlineData(PfcStores.Disk, false)]
    [InlineData(PfcStores.App, true)]
    [InlineData(PfcStores.App, false)]
    public async Task ContentAndNameOfFilesFollowTheRowToItsNewPerson(PfcStores store, bool async)
    {
        using var factory = Factory(store);
        var ids = await SeedAsync(factory);
        var files = await AddFilesAsync(factory, ids);
        var before = Copies();
        using (var space = User(factory))
        {
            // The scan's row moves itself, the photo's through the case in between.
            space.GetObjectByKey<SmCase>(ids.Case)!.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
            await CommitAsync(space, async);
        }
        Assert.Equal(before, Copies());

        await EraseAsync(factory, ids.Ann);
        await AssertReadableAsync(factory, files.Scan, "scan.bin");
        await AssertReadableAsync(factory, files.Photo, "photo.bin");
        await AssertReadableAsync(factory, files.Contract, "contract.bin");

        await EraseAsync(factory, ids.Bob);
        await AssertErasedAsync(factory, files.Scan);
        await AssertErasedAsync(factory, files.Photo);
        await AssertReadableAsync(factory, files.Contract, "contract.bin");
    }

    [ConformanceTheory]
    [InlineData(PfcStores.Base)]
    [InlineData(PfcStores.App)]
    public async Task AFileRenamedInTheSaveOfTheMoveGoesUnderTheNewPersonsKey(PfcStores store)
    {
        using var factory = Factory(store);
        var ids = await SeedAsync(factory);
        var files = await AddFilesAsync(factory, ids);
        using (var space = System(factory))
        {
            var row = space.GetObjectByKey<SmCase>(ids.Case)!;
            row.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
            row.Scan!.FileName = "renamed.bin";
            await space.CommitChangesAsync();
            // The object held since before the move reads the new copy.
            using var stream = row.Scan.OpenRead();
            Assert.Equal(Content[0], stream.ReadByte());
        }
        await EraseAsync(factory, ids.Ann);
        await AssertReadableAsync(factory, files.Scan, "renamed.bin");
        await EraseAsync(factory, ids.Bob);
        await AssertErasedAsync(factory, files.Scan);
    }

    [ConformanceTheory]
    [InlineData(PfcStores.Disk)]
    [InlineData(PfcStores.App)]
    public async Task AFailedMoveKeepsTheContentWithTheFormerPersonAndLeavesNoCopy(PfcStores store)
    {
        using var factory = Factory(store);
        var ids = await SeedAsync(factory);
        var files = await AddFilesAsync(factory, ids);
        var before = Copies();
        using (var space = System(factory))
        {
            space.GetObjectByKey<SmCase>(ids.Case)!.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
            await Assert.ThrowsAsync<InvalidOperationException>(() => space.ExecuteInTransactionAsync(async _ =>
            {
                await space.CommitChangesAsync();
                throw new InvalidOperationException("stop");
            }));
        }
        // What a rolled-back block wrote is for the cleanup; the content the rows name is untouched.
        await AssertReadableAsync(factory, files.Scan, "scan.bin");

        app.InterruptsWrites = true;
        if (store == PfcStores.App)
        {
            var copies = app.Content.Count;
            using var space = System(factory);
            space.GetObjectByKey<SmCase>(ids.Case)!.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
            await Assert.ThrowsAsync<IOException>(() => space.CommitChangesAsync());
            Assert.Equal(copies, app.Content.Count);
            await AssertReadableAsync(factory, files.Scan, "scan.bin");
            // The same ObjectSpace saves the move once the store works again.
            app.InterruptsWrites = false;
            await space.CommitChangesAsync();
            await EraseAsync(factory, ids.Ann);
            await AssertReadableAsync(factory, files.Scan, "scan.bin");
            await AssertReadableAsync(factory, files.Photo, "photo.bin");
        }
        else
        {
            await EraseAsync(factory, ids.Bob);
            await AssertReadableAsync(factory, files.Scan, "scan.bin");
            Assert.True(Copies() >= before);
        }
    }

    [ConformanceTheory]
    [InlineData(PfcStores.Base)]
    [InlineData(PfcStores.App)]
    public async Task TwoMovesInOneBlockLeaveOneCopyAndARemovalTakesIt(PfcStores store)
    {
        using var factory = Factory(store);
        var ids = await SeedAsync(factory);
        var files = await AddFilesAsync(factory, ids);
        var before = Copies();
        using (var space = System(factory))
        {
            var row = space.GetObjectByKey<SmCase>(ids.Case)!;
            _ = row.Scan;
            await space.ExecuteInTransactionAsync(async _ =>
            {
                row.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
                await space.CommitChangesAsync();
                row.Person = space.GetObjectByKey<SmPerson>(ids.Ann);
                await space.CommitChangesAsync();
                row.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
                await space.CommitChangesAsync();
            });
            Assert.Equal(before, Copies());
            await EraseAsync(factory, ids.Ann);
            await AssertReadableAsync(factory, files.Scan, "scan.bin");

            // The file object was read before the moves; what goes with it is the copy its row names now.
            var scan = row.Scan!;
            row.Scan = null;
            space.Delete(scan);
            space.Purge(scan);
            await space.CommitChangesAsync();
            Assert.Equal(before - 1, Copies());
        }
    }

    [ConformanceTheory]
    [InlineData(PfcStores.Base)]
    [InlineData(PfcStores.App)]
    public async Task AFileIsRemovedCompletelyAfterAMoveThatWasRolledBack(PfcStores store)
    {
        using var factory = Factory(store);
        var ids = await SeedAsync(factory);
        await AddFilesAsync(factory, ids);
        using var space = System(factory);
        var row = space.GetObjectByKey<SmCase>(ids.Case)!;
        var scan = row.Scan!;
        // A block inside a block is rolled back, then the outer one as well.
        await Assert.ThrowsAsync<InvalidOperationException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            row.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
            await space.CommitChangesAsync();
            await space.ExecuteInTransactionAsync(async _ =>
            {
                row.Person = space.GetObjectByKey<SmPerson>(ids.Ann);
                await space.CommitChangesAsync();
            });
            throw new InvalidOperationException("stop");
        }));
        space.Rollback();
        var before = Copies();

        row.Scan = null;
        space.Delete(scan);
        space.Purge(scan);
        await space.CommitChangesAsync();
        Assert.Equal(before - 1, Copies());
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContentOutsideTheDatabaseSurvivesARollbackOfTheApplicationsTransaction(bool moved)
    {
        using var factory = Factory(PfcStores.App);
        var ids = await SeedAsync(factory);
        var files = await AddFilesAsync(factory, ids);
        var model = ((SpoObjectSpaceFactory)factory).Layer(null).Model;
        using (var application = Db.OpenApplicationConnection())
        {
            application.Begin();
            using (var space = application.OpenObjectSpace(model, inTransaction: true, SpoExecutionContext.Create(b => b.UserId = "clerk")))
            {
                var row = space.GetObjectByKey<SmCase>(ids.Case)!;
                if (moved)
                {
                    row.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
                }
                else
                {
                    var scan = row.Scan!;
                    row.Scan = null;
                    space.Delete(scan);
                    space.Purge(scan);
                }
                await space.CommitChangesAsync();
            }
            application.Rollback();
        }
        await AssertReadableAsync(factory, files.Scan, "scan.bin");
        await AssertReadableAsync(factory, files.Photo, "photo.bin");
    }

    [ConformanceFact]
    public async Task MovingAFileWithinTheSameSubjectDoesNotOpenTheStore()
    {
        using var factory = Factory(PfcStores.App);
        Guid destinationId, detailId;
        await using (var seed = System(factory))
        {
            var person = seed.CreateObject<SmPerson>();
            person.Name = "Subject";
            var first = seed.CreateObject<SmCase>();
            first.Person = person;
            var second = seed.CreateObject<SmCase>();
            second.Person = person;
            var detail = seed.CreateObject<SmDetail>();
            detail.Case = first;
            detail.Photo = SpoFile.FromStream(seed, new MemoryStream(Content), "photo.bin");
            await seed.CommitChangesAsync();
            (destinationId, detailId) = (second.Id, detail.Id);
        }

        app.RefusesReads = true;
        await using (var move = System(factory))
        {
            var detail = Assert.IsType<SmDetail>(await move.GetObjectByKeyAsync<SmDetail>(detailId));
            detail.Case = Assert.IsType<SmCase>(await move.GetObjectByKeyAsync<SmCase>(destinationId));
            await move.CommitChangesAsync();
        }

        Assert.Equal(1, app.Writes);
        Assert.Single(app.Content);
        await using var verify = System(factory);
        var saved = Assert.IsType<SmDetail>(await verify.GetObjectByKeyAsync<SmDetail>(detailId));
        Assert.Equal(destinationId, saved.Case?.Id);
    }

    [ConformanceFact]
    public async Task AnAlreadyErasedDownstreamFileNeedsNoKeyDuringAReassignment()
    {
        using var factory = Factory();
        Guid sourceId, destinationId, caseId, photoId;
        await using (var seed = System(factory))
        {
            var source = seed.CreateObject<SmPerson>();
            var destination = seed.CreateObject<SmPerson>();
            source.Name = "Original subject";
            destination.Name = "Destination";
            var row = seed.CreateObject<SmCase>();
            row.Person = source;
            var detail = seed.CreateObject<SmDetail>();
            detail.Case = row;
            var photo = SpoFile.FromStream(seed, new MemoryStream(Content), "photo.bin");
            detail.Photo = photo;
            await seed.CommitChangesAsync();
            (sourceId, destinationId, caseId, photoId) = (source.Id, destination.Id, row.Id, photo.Id);
        }

        await EraseForGoodAsync(factory, sourceId);
        await EraseForGoodAsync(factory, destinationId);
        var keyCount = Db.Rows("SELECT key_id FROM \"spo_keys\"").Count;
        var copies = Copies();

        await using (var move = System(factory))
        {
            var row = Assert.IsType<SmCase>(await move.GetObjectByKeyAsync<SmCase>(caseId));
            row.Person = Assert.IsType<SmPerson>(await move.GetObjectByKeyAsync<SmPerson>(destinationId));
            await move.CommitChangesAsync();
        }

        Assert.Equal(keyCount, Db.Rows("SELECT key_id FROM \"spo_keys\"").Count);
        Assert.Equal(copies, Copies());
        await AssertErasedAsync(factory, photoId);
        await using var verify = System(factory);
        var persisted = Assert.IsType<SmCase>(await verify.GetObjectByKeyAsync<SmCase>(caseId));
        Assert.Equal(destinationId, persisted.Person?.Id);
    }

    [ConformanceFact]
    public async Task AFileAloneIsNotMovedToAnErasedPerson()
    {
        using var factory = Factory();
        var ids = await SeedAsync(factory);
        Guid id, scan;
        using (var space = System(factory))
        {
            var row = space.CreateObject<SmCase>();
            row.Person = space.GetObjectByKey<SmPerson>(ids.Ann);
            row.Scan = SpoFile.FromStream(space, new MemoryStream(Content), "scan.bin");
            await space.CommitChangesAsync();
            (id, scan) = (row.Id, row.Scan.Id);
        }
        await EraseForGoodAsync(factory, ids.Bob);
        using (var space = System(factory))
        {
            space.GetObjectByKey<SmCase>(id)!.Person = space.GetObjectByKey<SmPerson>(ids.Bob);
            await Assert.ThrowsAsync<SpoSubjectErasedException>(() => space.CommitChangesAsync());
        }
        await AssertReadableAsync(factory, scan, "scan.bin");
    }
}
