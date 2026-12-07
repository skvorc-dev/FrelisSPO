using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>
/// Card P1.F26.20, from the security review of 2026-11-24: the commit route's aggregated cascades stay inside the allowlist, the request ids of
/// <c>commit</c> and <c>outcome</c> are bound and checked, referrer and deleted-row failures carry nothing hidden, and what a server <c>OnSaved</c>
/// leaves pending is discarded. Each case is the hostile one.
/// </summary>
public sealed class RemoteCommitHardeningTests
{
    private static Task<TestServerHost> CascadeHostAsync(Action<SpoMiddleTierOptions> expose) =>
        TestServerHost.StartAsync(expose, definition: MiddleTierModel.CascadeDefinition());

    private static async Task<T> InSpaceAsync<T>(TestServerHost host, Func<ISpoObjectSpace, Task<T>> work)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>());
    }

    // A folder with one page and one image; soft-deleted (with what it owns) when asked.
    private static Task<Guid> SeedFolderAsync(TestServerHost host, bool deleted = false, bool owned = true) => InSpaceAsync(host, async space =>
    {
        var folder = space.CreateObject<MtFolder>();
        folder.Name = "f";
        if (owned)
        {
            space.CreateObject<MtPage>().Folder = folder;
            space.CreateObject<MtImage>().Folder = folder;
        }
        await space.CommitChangesAsync();
        if (deleted)
        {
            space.Delete(folder);
            await space.CommitChangesAsync();
        }
        return folder.Id;
    });

    private static Task<(int Live, int All)> CountAsync<T>(TestServerHost host)
        where T : SPOLiteObject => InSpaceAsync(host, space => Task.FromResult((space.Query<T>().Count(), space.Query<T>().IncludeDeleted().Count())));

    private static SpoChangeSet Delete(Guid entity, Guid key, long? version) =>
        CommitWire.Of(new SpoChangeDelete { Entity = entity, Key = SpoWireValue.From(key), Version = version });

    private static SpoChangeSet Restore(Guid key, long version) =>
        CommitWire.Of(new SpoChangeRestore { Entity = MiddleTierModel.FolderId, Key = SpoWireValue.From(key), Version = version });

    // ---- Aggregated cascades ----

    [Fact]
    public async Task ADeleteOfAnOwnerWithAnUnexposedAggregatedChildIsRefusedBeforeAnyWriteWhetherChildrenExistOrNot()
    {
        await using var host = await CascadeHostAsync(o => o.Expose<MtFolder>().Expose<MtFile>().Expose<MtImage>().Expose<MtPage>(SpoRemoteAccess.Read));
        var withPages = await SeedFolderAsync(host);
        var empty = await SeedFolderAsync(host, owned: false);

        // The same answer for an owner with owned rows and one without: the refusal tells nothing about the data.
        foreach (var folder in new[] { withPages, empty })
        {
            var (status, error) = await CommitWire.FailAsync(host, Delete(MiddleTierModel.FolderId, folder, 1));
            Assert.Equal((403, "SPO1215", MiddleTierModel.PageId), (status, error?.Code, error?.Entity));
        }

        Assert.Equal((2, 2), await CountAsync<MtFolder>(host));
        Assert.Equal((1, 1), await CountAsync<MtPage>(host));
        Assert.Equal(0, await CommitWire.CountMarkersAsync(host));
    }

    [Fact]
    public async Task ADeleteWhoseCascadeReachesAnUnexposedClassBelowAHierarchyBaseIsRefused()
    {
        // Files are exposed; images, a class below them, only for read.
        await using var host = await CascadeHostAsync(o => o.Expose<MtFolder>().Expose<MtPage>().Expose<MtFile>().Expose<MtImage>(SpoRemoteAccess.Read));
        var folder = await SeedFolderAsync(host);

        var (status, error) = await CommitWire.FailAsync(host, Delete(MiddleTierModel.FolderId, folder, 1));

        Assert.Equal((403, "SPO1215", MiddleTierModel.ImageId), (status, error?.Code, error?.Entity));
        Assert.Equal((1, 1), await CountAsync<MtFile>(host));
        Assert.Equal(0, await CommitWire.CountMarkersAsync(host));
    }

    [Fact]
    public async Task ARestoreNeedsUpdateOnEveryClassItsCascadeRestores()
    {
        // Pages may be deleted but not updated: a restore of their owner would restore them.
        await using var host = await CascadeHostAsync(o => o.Expose<MtFolder>().Expose<MtFile>().Expose<MtImage>()
            .Expose<MtPage>(SpoRemoteAccess.Read | SpoRemoteAccess.Delete));
        var folder = await SeedFolderAsync(host, deleted: true);

        var (status, error) = await CommitWire.FailAsync(host, Restore(folder, 2));

        Assert.Equal((403, "SPO1215", MiddleTierModel.PageId), (status, error?.Code, error?.Entity));
        Assert.Equal((0, 1), await CountAsync<MtFolder>(host));
        Assert.Equal((0, 1), await CountAsync<MtPage>(host));
    }

    [Fact]
    public async Task ACascadeInsideTheAllowlistDeletesAndRestoresWhatTheOwnerOwns()
    {
        await using var host = await CascadeHostAsync(o => o.Expose<MtFolder>().Expose<MtPage>().Expose<MtFile>().Expose<MtImage>());
        var folder = await SeedFolderAsync(host);

        Assert.Equal(SpoRemoteEntryStatus.Saved, Assert.Single((await CommitWire.CommitAsync(host, Delete(MiddleTierModel.FolderId, folder, 1))).Entries).Status);
        Assert.Equal((0, 1), await CountAsync<MtPage>(host));
        Assert.Equal((0, 1), await CountAsync<MtImage>(host));

        Assert.Equal(SpoRemoteEntryStatus.Saved, Assert.Single((await CommitWire.CommitAsync(host, Restore(folder, 2))).Entries).Status);
        Assert.Equal((1, 1), await CountAsync<MtPage>(host));
        Assert.Equal((1, 1), await CountAsync<MtImage>(host));
    }

    // ---- Request ids ----

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("3f2b8c1e-9d4a-4b7e-8c21-5a6f7e8d9c0b")] // version 4
    [InlineData("01a9b6c0-3f21-1c4d-8e5a-2b7d9f1c0a11")] // version 1
    public async Task AnOutcomeForAnIdThatIsNotAUuidV7IsMalformedAndWritesNoMarker(string asked)
    {
        await using var host = await TestServerHost.StartAsync();
        var body = TestServerHost.Json(new SpoRemoteOutcomeRequest { RequestId = Guid.Parse(asked) }, SpoWireJsonContext.Default.SpoRemoteOutcomeRequest);

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.OutcomeRoute, body));

        Assert.Equal((400, "SPO1200"), (status, error?.Code));
        Assert.Equal(0, await CommitWire.CountMarkersAsync(host));
    }

    [Fact]
    public async Task ACommitWhoseRequestIdIsNotAUuidV7IsMalformedEvenWhenTheHeaderMatches()
    {
        await using var host = await TestServerHost.StartAsync();
        var set = CommitWire.Insert("a", Guid.Parse("3f2b8c1e-9d4a-4b7e-8c21-5a6f7e8d9c0b"));

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, CommitWire.Body(set), requestId: set.RequestId));

        Assert.Equal((400, "SPO1200"), (status, error?.Code));
        Assert.Equal(0, await CommitWire.CountOrdersAsync(host));
        Assert.Equal(0, await CommitWire.CountMarkersAsync(host));
    }

    // ---- Masking ----

    [Fact]
    public async Task AReferencedObjectAnswersItsCodeAndEntityOnlyWithoutTheUnexposedReferringClass()
    {
        await using var host = await CascadeHostAsync(o => o.Expose<MtClient>());
        var client = await InSpaceAsync(host, async space =>
        {
            var created = space.CreateObject<MtClient>();
            created.Name = "c";
            for (var i = 0; i < 7; i++)
                space.CreateObject<MtTicket>().Client = created;
            await space.CommitChangesAsync();
            return created.Id;
        });

        var (status, error, body) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, CommitWire.Body(Delete(MiddleTierModel.ClientId, client, null))));

        Assert.Equal((409, "SPO1110", MiddleTierModel.ClientId), (status, error?.Code, error?.Entity));
        Assert.Null(error?.Key);
        Assert.DoesNotContain(MiddleTierModel.TicketId.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(nameof(MtTicket), body, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?<![0-9A-Za-z_])7(?![0-9A-Za-z_])", body.Replace(MiddleTierModel.ClientId.ToString(), "", StringComparison.OrdinalIgnoreCase)); // the key 7 as a value, not a digit inside an id or a number
        Assert.Equal(1, await InSpaceAsync(host, space => Task.FromResult(space.Query<MtClient>().Count())));
    }

    [Fact]
    public async Task AnInsertOnTheKeyOfASoftDeletedRowTheCallerCannotReadAnswersAsThePlainUniqueViolation()
    {
        // Card P1.F26.24b: without read access to the class, the deleted row is one the caller cannot see.
        await using var host = await CascadeHostAsync(o => o.Expose<MtFolder>(SpoRemoteAccess.Create | SpoRemoteAccess.Update | SpoRemoteAccess.Delete)
            .Expose<MtPage>().Expose<MtFile>().Expose<MtImage>());
        var deleted = await SeedFolderAsync(host, deleted: true, owned: false);
        var live = await SeedFolderAsync(host, owned: false);

        var answers = new List<(int Status, string Body)>();
        foreach (var key in new[] { deleted, live })
        {
            var set = CommitWire.Of(new SpoChangeInsert { Entity = MiddleTierModel.FolderId, Key = SpoWireValue.From(key), Fields = [CommitWire.Field(1, "again")] });
            var (status, error, body) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, CommitWire.Body(set)));
            Assert.Equal((409, "SPO1028", MiddleTierModel.FolderId), (status, error?.Code, error?.Entity));
            answers.Add((status, body));
        }

        // A row the caller cannot see and a live one answer byte for byte the same.
        Assert.Equal(answers[0], answers[1]);
        Assert.Equal((1, 2), await CountAsync<MtFolder>(host));
    }

    [Fact]
    public async Task AnInsertOnTheKeyOfASoftDeletedRowTheCallerMayReadIsSpo1071NamingTheEntry()
    {
        await using var host = await CascadeHostAsync(o => o.Expose<MtFolder>().Expose<MtPage>().Expose<MtFile>().Expose<MtImage>());
        var deleted = await SeedFolderAsync(host, deleted: true, owned: false);
        var live = await SeedFolderAsync(host, owned: false);

        var answers = new List<(int, string?, Guid?, int?)>();
        foreach (var key in new[] { deleted, live })
        {
            var set = CommitWire.Of(new SpoChangeInsert { Entity = MiddleTierModel.FolderId, Key = SpoWireValue.From(key), Fields = [CommitWire.Field(1, "again")] });
            var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, CommitWire.Body(set)));
            answers.Add((status, error?.Code, error?.Entity, error?.Index));
        }

        // The caller may read the soft-deleted row (restore and include-deleted work remotely), so the answer names it as a local commit does.
        Assert.Equal([(409, "SPO1071", MiddleTierModel.FolderId, 0), (409, "SPO1028", MiddleTierModel.FolderId, (int?)null)], answers);
        Assert.Equal((1, 2), await CountAsync<MtFolder>(host));
    }

    // One shot whose Image (typed to the derived MtMemo) holds the key of a plain MtDoc row, or, when dangling, a key no row holds.
    private static async Task<Guid> SeedShotAsync(TestServerHost host, bool dangling)
    {
        var file = await InSpaceAsync(host, async space =>
        {
            var created = space.CreateObject<MtDoc>();
            created.Title = "plain";
            await space.CommitChangesAsync();
            return created.Id;
        });
        var shot = await InSpaceAsync(host, async space =>
        {
            var created = space.CreateObject<MtShot>();
            await space.CommitChangesAsync();
            return created.Id;
        });
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={host.DatabasePath};Pooling=False");
        connection.Open();
        using var update = connection.CreateCommand();
        update.CommandText = "PRAGMA foreign_keys = OFF; UPDATE \"MtShot\" SET \"Image\" = $image WHERE \"Id\" = $shot;";
        update.Parameters.AddWithValue("$image", (dangling ? Guid.CreateVersion7() : file).ToByteArray(bigEndian: true));
        update.Parameters.AddWithValue("$shot", shot.ToByteArray(bigEndian: true));
        Assert.Equal(1, update.ExecuteNonQuery());
        return shot;
    }

    private static async Task<(int Status, string? Code, string Body)> ImageOfAsync(TestServerHost host, Guid shot)
    {
        var read = new SpoRemoteLoad { Entity = MiddleTierModel.ShotId, Association = "Image", OwnerKeys = [SpoWireValue.From(shot)] };
        var (status, error, body) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, TestServerHost.Json(read, SpoWireJsonContext.Default.SpoRemoteRead)));
        return (status, error?.Code, body);
    }

    [Fact]
    public async Task AReferenceToARowOfAnotherClassIsSpo1191ForACallerWhoMayReadThatClass()
    {
        await using var host = await CascadeHostAsync(o => o.Expose<MtShot>().Expose<MtMemo>().Expose<MtDoc>());
        var shot = await SeedShotAsync(host, dangling: false);

        var answer = await ImageOfAsync(host, shot);

        Assert.Equal((409, "SPO1191"), (answer.Status, answer.Code));
    }

    // Card P1.F26.37: a server hook reads a mistyped derived reference with the same rule as a read route: the error for a class the caller may read,
    // an empty reference for any other.
    [Fact]
    public async Task AServerHookReadingAMistypedReferenceGetsSpo1191OnlyForAClassTheCallerMayRead()
    {
        await using var readable = await CascadeHostAsync(o => o.Expose<MtShot>().Expose<MtMemo>().Expose<MtDoc>());
        await using var unreadable = await CascadeHostAsync(o => o.Expose<MtShot>().Expose<MtMemo>());
        var readableShot = await SeedShotAsync(readable, dangling: false);
        var unreadableShot = await SeedShotAsync(unreadable, dangling: false);

        async Task<(int Status, string? Code)> RenameAsync(TestServerHost host, Guid shot)
        {
            var set = CommitWire.Of(new SpoChangeUpdate { Entity = MiddleTierModel.ShotId, Key = SpoWireValue.From(shot), Fields = [CommitWire.Field(1, "read-image")] });
            var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, CommitWire.Body(set)));
            return (status, error?.Code);
        }

        Assert.Equal((409, "SPO1191"), await RenameAsync(readable, readableShot));
        Assert.Equal((200, null), await RenameAsync(unreadable, unreadableShot));
        Assert.Equal("image-null", (await InSpaceAsync(unreadable, space => space.GetObjectByKeyAsync<MtShot>(new SpoKeyValue(unreadableShot))))!.Name);
    }

    [Fact]
    public async Task AReferenceToARowOfAClassTheCallerMayNotReadAnswersAsAKeyNoRowHolds()
    {
        await using var hiddenHost = await CascadeHostAsync(o => o.Expose<MtShot>().Expose<MtMemo>());
        await using var absentHost = await CascadeHostAsync(o => o.Expose<MtShot>().Expose<MtMemo>());
        var hiddenShot = await SeedShotAsync(hiddenHost, dangling: false);
        var absentShot = await SeedShotAsync(absentHost, dangling: true);

        var hidden = await ImageOfAsync(hiddenHost, hiddenShot);
        var absent = await ImageOfAsync(absentHost, absentShot);

        // The same status and code, and the same shape of body (the keys differ per database): nothing tells that a row of the other class exists.
        Assert.Equal((200, null), (hidden.Status, hidden.Code));
        Assert.Equal((absent.Status, absent.Code, absent.Body.Length), (hidden.Status, hidden.Code, hidden.Body.Length));
        Assert.DoesNotContain("SPO1191", hidden.Body, StringComparison.Ordinal);
    }

    // ---- What OnSaved leaves pending ----

    [Theory]
    [InlineData("touch-saved")]
    [InlineData("touch-saved-fail")]
    public async Task ChangesAServerOnSavedLeavesPendingAreDiscardedAndLoggedNeverCommitted(string name)
    {
        await using var host = await TestServerHost.StartAsync();
        var logs = new CollectingLoggerProvider();
        host.App.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        var set = CommitWire.Insert(name);

        var answer = await CommitWire.CommitAsync(host, set);

        var row = Assert.Single(answer.Entries).Row!;
        Assert.Equal("server:" + name, CommitWire.Value(row, CommitWire.NoteField, typeof(string)));
        var key = (Guid)set.Entries[0].Key.ToClr(SpoWireType.Of(typeof(Guid)))!;
        var stored = await InSpaceAsync(host, space => space.GetObjectByKeyAsync<MtOrder>(new SpoKeyValue(key)));
        Assert.Equal(("server:" + name, 1L), (stored!.Note, stored.SystemVersion));
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning);
        Assert.DoesNotContain(logs.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task ACommitWhoseHooksLeaveNothingPendingLogsNoWarning()
    {
        await using var host = await TestServerHost.StartAsync();
        var logs = new CollectingLoggerProvider();
        host.App.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);

        await CommitWire.CommitAsync(host, CommitWire.Insert("quiet"));

        Assert.Empty(logs.Entries);
    }

    // ---- Card P1.F14.17: soft-delete existence oracle and delete-then-restore link (both SPO1168) ----

    private sealed class HideSecretFoldersFilter : ISpoQueryFilter
    {
        public Frelis.SPO.Abstractions.Query.SpoFilter? FilterFor(Frelis.SPO.Abstractions.Metadata.EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == MtFolder.SpoMetadata.ClrName
                ? Frelis.SPO.Abstractions.Query.SpoFilter.FromLambda<MtFolder>(f => f.Name != "secret")
                : null;
    }

    private static Task<TestServerHost> FilteredCascadeHostAsync()
    {
        var definition = new Frelis.SPO.Core.Model.SpoModelBuilder()
            .AddModule<MiddleTierCascadeModule>()
            .UseMiddleTierRequestLog()
            .UseQueryFilter(new HideSecretFoldersFilter())
            .Define();
        return TestServerHost.StartAsync(o => o.Expose<MtFolder>().Expose<MtPage>().Expose<MtFile>().Expose<MtImage>(), definition: definition);
    }

    [Fact]
    public async Task ASoftDeleteWithReferenceToHiddenOrMissingTargetBothReturnSpo1168()
    {
        await using var host = await FilteredCascadeHostAsync();
        var (publicFolder, secretFolder, page) = await InSpaceAsync(host, async space =>
        {
            var pub = space.CreateObject<MtFolder>();
            pub.Name = "public";
            var secret = space.CreateObject<MtFolder>();
            secret.Name = "secret";
            var p = space.CreateObject<MtPage>();
            p.Folder = pub;
            await space.CommitChangesAsync();
            return (pub.Id, secret.Id, p.Id);
        });
        _ = publicFolder;

        // Existence oracle probe 1: SpoChangeDelete setting Folder to an existing hidden folder -> 403 SPO1168.
        var hiddenSet = CommitWire.Of(new SpoChangeDelete
        {
            Entity = MiddleTierModel.PageId,
            Key = SpoWireValue.From(page),
            Version = 1,
            Fields = [new SpoWireField(2, SpoWireValue.From(secretFolder))],
        });
        var (hiddenStatus, hiddenError) = await CommitWire.FailAsync(host, hiddenSet);
        Assert.Equal((403, "SPO1168"), (hiddenStatus, hiddenError?.Code));

        // Existence oracle probe 2: SpoChangeDelete setting Folder to a nonexistent folder -> same 403 SPO1168.
        var missingSet = CommitWire.Of(new SpoChangeDelete
        {
            Entity = MiddleTierModel.PageId,
            Key = SpoWireValue.From(page),
            Version = 1,
            Fields = [new SpoWireField(2, SpoWireValue.From(Guid.CreateVersion7()))],
        });
        var (missingStatus, missingError) = await CommitWire.FailAsync(host, missingSet);
        Assert.Equal((403, "SPO1168"), (missingStatus, missingError?.Code));

        Assert.Equal((1, 1), await CountAsync<MtPage>(host));
    }

    [Fact]
    public async Task ADeleteThenRestoreWithHiddenReferenceReturnsSpo1168()
    {
        await using var host = await FilteredCascadeHostAsync();
        var (page, folder) = await InSpaceAsync(host, async space =>
        {
            var f = space.CreateObject<MtFolder>();
            f.Name = "public";
            var p = space.CreateObject<MtPage>();
            p.Folder = f;
            await space.CommitChangesAsync();
            space.Delete(p);
            await space.CommitChangesAsync();
            return (p.Id, f.Id);
        });

        // Now hide the folder in the DB so the caller can no longer read it.
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={host.DatabasePath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE \"MtFolder\" SET \"Name\" = 'secret' WHERE \"Id\" = $id";
            cmd.Parameters.AddWithValue("$id", folder.ToByteArray(bigEndian: true));
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }

        // Restoring the page without touching Folder must still check Folder and refuse with 403 SPO1168.
        var restoreSet = CommitWire.Of(new SpoChangeRestore
        {
            Entity = MiddleTierModel.PageId,
            Key = SpoWireValue.From(page),
            Version = 2,
        });
        var (status, error) = await CommitWire.FailAsync(host, restoreSet);
        Assert.Equal((403, "SPO1168"), (status, error?.Code));
        Assert.Equal((0, 1), await CountAsync<MtPage>(host));
    }
}
