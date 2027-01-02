using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Query;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Client;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Client;

[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0f01")]
public partial class ClCard : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("ClCard-Scan")] public partial SpoFile? Scan { get; set; }
    [SpoAssociation("ClCardPage-Card"), SpoAggregated] public partial SpoCollection<ClCardPage> Pages { get; }

    // A server whose commit cannot tell what happened (card P1.AUD.F11b), for a card named so.
    protected override void OnSavingServer(SpoSavingContext save)
    {
        if (Name == "uncertain")
            throw new SpoCommitUncertainException([], SpoCommitResult.Empty, new IOException("the answer is lost"));
        // The server call is cancelled behind the stage-out, before the database content is written (card P1.CR.22).
        if (Name == "cancelled-server")
            save.Space.Cancel();
    }

    // The server call is cancelled in the saving pass, before any content is written (card P1.CR.21). Both sides run this hook in one process and
    // nothing in it tells them apart: the client's commit calls it first, the server's apply second, so the second call of a commit is the server's.
    private static int cancelledCalls;

    protected override void OnSaving(SpoSavingContext save)
    {
        if (Name == "cancelled" && Interlocked.Increment(ref cancelledCalls) % 2 == 0)
            save.Space.Cancel();
    }
}

[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0f02")]
public partial class ClCardPage : SpoFile
{
    [SpoField(1000), SpoAssociation("ClCardPage-Card")] public partial ClCard? Card { get; set; }

    internal void ChangeFrameworkFileField(int field)
    {
        if (field == 12)
            ProtectedName = [1, 2, 3];
        else if (field == 14)
            DetectedType = "application/pdf";
        else
            ContentId = Id;
    }

    internal string? Detected => DetectedType;
}

public sealed class ClFileModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ClCard.SpoMetadata, ClCardPage.SpoMetadata];
}

public enum ClFileStores { Main }

/// <summary>Card P1.F5d.10 (D-90): a middle-tier client reads the content of a file through the server, under the caller's rules.</summary>
public sealed class RemoteFileTests
{
    // "limited" may read only the cards named "mine".
    private sealed class OnlyMine : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == ClCard.SpoMetadata.ClrName && context.UserId == "limited"
                ? SpoFilter.FromLambda<ClCard>(x => x.Name == "mine")
                : null;
    }

    private sealed class NoViruses : ISpoFileScanner
    {
        public async Task<SpoFileScanResult> ScanAsync(Stream content, SpoFileScanContext context, CancellationToken cancellationToken)
        {
            using var reader = new StreamReader(content, leaveOpen: true);
            return (await reader.ReadToEndAsync(cancellationToken)).Contains("virus", StringComparison.Ordinal)
                ? SpoFileScanResult.Rejected("found")
                : SpoFileScanResult.Clean;
        }
    }

    private static SpoModelDefinition Definition(bool tenants = false, bool filtered = false, string? folder = null, ISpoFileStore? store = null)
    {
        var builder = new SpoModelBuilder().AddModule<ClFileModule>().UseMiddleTierRequestLog()
            .UseFileStorage<ClFileStores>(f =>
            {
                (store is not null ? f.Add(ClFileStores.Main, store) : folder is null ? f.AddDatabase(ClFileStores.Main) : f.AddFileSystem(ClFileStores.Main, folder)).Default(ClFileStores.Main).UseScanner(new NoViruses());
            });
        if (tenants)
            builder.UseTenantMode();
        if (filtered)
            builder.UseQueryFilter(new OnlyMine());
        return builder.Define();
    }

    private static readonly Guid TenantA = Guid.CreateVersion7();
    private static readonly Guid TenantB = Guid.CreateVersion7();

    private sealed class Rig(ClientHost host, ServiceProvider client, SpoModelDefinition definition) : IAsyncDisposable
    {
        public string User = "alice";

        public ClientHost Host => host;

        public SpoModelDefinition Definition => definition;

        public static async Task<Rig> StartAsync(bool tenants = false, bool filtered = false, Action<SpoMiddleTierOptions>? server = null, bool exposeCard = true,
            Func<HttpMessageHandler, HttpMessageHandler>? handler = null, string? folder = null, ISpoFileStore? store = null,
            bool loopback = false, TimeSpan? fileTimeout = null)
        {
            var definition = RemoteFileTests.Definition(tenants, filtered, folder, store);
            var host = await ClientHost.StartAsync(o =>
            {
                o.Expose<SpoFile>().Expose<ClCardPage>();
                o.Expose<SpoImage>();
                if (exposeCard)
                    o.Expose<ClCard>();
                o.MapIdentity(user => user.FindFirstValue("sub") is { } sub
                    ? new SpoRemoteIdentity { UserId = sub, Roles = [], AllowedCompanyIds = [], TenantId = tenants ? (sub == "bob" ? TenantB : TenantA) : null }
                    : null);
                server?.Invoke(o);
            }, definition: definition, loopback: loopback);
            Rig? rig = null;
            var client = ClientHost.Client(handler?.Invoke(host.Server) ?? host.Server, o =>
            {
                o.BaseAddress = host.Address;
                o.AllowInsecureHttp = loopback; // The test host is bound to an ephemeral loopback socket.
                if (fileTimeout is { } timeout)
                    o.FileTimeout = timeout;
                o.AccessToken = (_, _) => ValueTask.FromResult<string?>(rig!.User);
                o.AccessTokenSync = _ => rig!.User;
            }, definition: definition);
            return rig = new Rig(host, client, definition);
        }

        // Written on the server, as the same user would.
        public async Task SeedAsync(string name, byte[]? scan = null, params byte[][] pages)
        {
            var context = SpoExecutionContext.Create(b =>
            {
                b.UserId = "alice";
                if (Definition.Options.TenantMode)
                    b.TenantId = TenantA;
            });
            await using var space = host.Services.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
            var card = space.CreateObject<ClCard>();
            card.Name = name;
            if (scan is not null)
                card.Scan = await SpoFile.FromStreamAsync(space, new MemoryStream(scan), "scan.bin");
            foreach (var page in pages)
                card.Pages.Add(await SpoFileBase.CreateFromStreamAsync<ClCardPage>(space, new MemoryStream(page), "page.bin", CancellationToken.None));
            await space.CommitChangesAsync();
        }

        public async Task<ISpoObjectSpace> OpenAsync() => await client.GetRequiredService<SpoMiddleTierObjectSpaceFactory>().CreateObjectSpaceAsync();

        public async ValueTask DisposeAsync()
        {
            await client.DisposeAsync();
            await host.DisposeAsync();
        }
    }

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    private static byte[] Large(int bytes)
    {
        var content = new byte[bytes];
        for (var i = 0; i < bytes; i++)
            content[i] = (byte)(' ' + i % 91);
        return content;
    }

    private static async Task<ClCard> CardAsync(ISpoObjectSpace space, string name) =>
        (await space.Query<ClCard>().Include(x => x.Scan).Include(x => x.Pages).Where(x => x.Name == name).ToListAsync()).Single();

    private static async Task<byte[]> BytesAsync(SpoFileBase file)
    {
        await using var content = await file.OpenReadAsync();
        var held = new MemoryStream();
        await content.CopyToAsync(held);
        return held.ToArray();
    }

    [Fact]
    public async Task AClientReadsTheContentOfAFileAndOfAnAttachmentAndVerifiesIt()
    {
        await using var rig = await Rig.StartAsync();
        var scan = Large(3 * 1024 * 1024 + 17); // more than one stored piece
        await rig.SeedAsync("a", scan, Text("page one"));
        await using var space = await rig.OpenAsync();
        var card = await CardAsync(space, "a");

        Assert.Equal(scan, await BytesAsync(card.Scan!));
        Assert.Equal(Text("page one"), await BytesAsync(card.Pages.Single()));
        await card.Scan!.VerifyAsync();

        using var sync = card.Scan.OpenRead();
        var held = new MemoryStream();
        sync.CopyTo(held);
        Assert.Equal(scan, held.ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnInterruptedFileBodyDoesNotCompleteAndTheNextDownloadWorks(bool useAsync, bool deadline)
    {
        const int prefixLength = 256 * 1024;
        var bytes = Large(3 * 1024 * 1024 + 17);
        var store = new HookedStore();
        await using var rig = await Rig.StartAsync(store: store, loopback: true,
            fileTimeout: TimeSpan.FromSeconds(deadline ? 5 : 30));
        await rig.SeedAsync("download", bytes);
        await using var space = await rig.OpenAsync();
        var file = (await CardAsync(space, "download")).Scan!;
        Assert.Equal(bytes, await BytesAsync(file));

        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.OnOpen = content => new PausedPrefix(content, prefixLength, finish.Task);
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await using var download = useAsync ? await file.OpenReadAsync(watchdog.Token) : file.OpenRead();
            var received = new byte[prefixLength];
            if (useAsync)
                await download.ReadExactlyAsync(received, watchdog.Token);
            else
                await Task.Run(() => download.ReadExactly(received)).WaitAsync(watchdog.Token);
            Assert.Equal(bytes[..prefixLength], received);

            // Returning short from the store makes the live file route abort. Otherwise the transport's deadline closes the response.
            if (!deadline)
                finish.TrySetResult();
            var failure = await Assert.ThrowsAsync<SpoMiddleTierClientException>(async () =>
            {
                if (useAsync)
                    await download.ReadExactlyAsync(new byte[1], watchdog.Token);
                else
                    await Task.Run(download.ReadByte).WaitAsync(watchdog.Token);
            });
            Assert.Equal(SpoMiddleTierClientException.Unreachable, failure.Code);
        }
        finally
        {
            finish.TrySetResult();
            store.OnOpen = null;
        }

        Assert.Equal(bytes, await BytesAsync(file));
    }

    private sealed class PausedPrefix(byte[] bytes, int length, Task finish) : MemoryStream(bytes, 0, length, writable: false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                await finish.WaitAsync(cancellationToken);
            return read;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACleanShortFileResponseFailsLengthVerification(bool useAsync)
    {
        var bytes = Large(3 * 1024 * 1024 + 17);
        await using var rig = await Rig.StartAsync(handler: server => new ScriptedHandler(server)
        {
            Before = (route, _, _) => ValueTask.FromResult<HttpResponseMessage?>(route == SpoWireProtocol.FileRoute
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes[..(256 * 1024)]) }
                : null),
        });
        await rig.SeedAsync("download", bytes);
        await using var space = await rig.OpenAsync();
        var file = (await CardAsync(space, "download")).Scan!;
        await using var body = useAsync ? await file.OpenReadAsync() : file.OpenRead();
        using var prefix = new MemoryStream();

        var failure = useAsync
            ? await Assert.ThrowsAsync<SpoFileStoreException>(() => body.CopyToAsync(prefix))
            : Assert.Throws<SpoFileStoreException>(() => body.CopyTo(prefix));
        Assert.Equal(SpoFileStoreException.ContentMismatch, failure.Code);
        Assert.Equal(bytes[..(256 * 1024)], prefix.ToArray());
    }

    [Fact]
    public async Task CloneCopiesAStoredFileOverTheWire()
    {
        await using var rig = await Rig.StartAsync();
        var bytes = Text("owned file");
        await rig.SeedAsync("original", bytes);
        await using (var space = await rig.OpenAsync())
        {
            var original = await CardAsync(space, "original");
            var clone = await space.CloneAsync(original);
            clone.Name = "clone";
            Assert.NotEqual(original.Scan!.Id, Assert.IsType<SpoFile>(clone.Scan).Id);
            await space.CommitChangesAsync();
        }

        await using var read = await rig.OpenAsync();
        var saved = await CardAsync(read, "clone");
        var file = Assert.IsType<SpoFile>(saved.Scan);
        Assert.Equal(saved.Id.ToString("D"), file.OwnerId);
        Assert.Equal(bytes, await BytesAsync(file));
    }

    [Fact]
    public async Task AFileOfAnotherTenantIsNotThere()
    {
        await using var rig = await Rig.StartAsync(tenants: true);
        await rig.SeedAsync("a", Text("secret of tenant A"), Text("page of tenant A"));
        await using var space = await rig.OpenAsync();
        var card = await CardAsync(space, "a");

        rig.User = "bob";

        foreach (var file in new SpoFileBase[] { card.Scan!, card.Pages.Single() })
        {
            var error = await Assert.ThrowsAsync<SpoFileStoreException>(() => BytesAsync(file));
            Assert.Equal(SpoFileStoreException.ContentNotStored, error.Code);
        }
    }

    [Fact]
    public async Task ARuleOnTheOwnerHoldsForItsFiles()
    {
        await using var rig = await Rig.StartAsync(filtered: true);
        await rig.SeedAsync("mine", Text("mine"), Text("my page"));
        await rig.SeedAsync("theirs", Text("theirs"), Text("their page"));
        await using var space = await rig.OpenAsync();
        var mine = await CardAsync(space, "mine");
        var theirs = await CardAsync(space, "theirs");

        rig.User = "limited"; // the objects were read before; the server judges each request by its caller

        Assert.Equal(Text("mine"), await BytesAsync(mine.Scan!));
        Assert.Equal(Text("my page"), await BytesAsync(mine.Pages.Single()));
        foreach (var file in new SpoFileBase[] { theirs.Scan!, theirs.Pages.Single() })
        {
            var error = await Assert.ThrowsAsync<SpoFileStoreException>(() => BytesAsync(file));
            Assert.Equal(SpoFileStoreException.ContentNotStored, error.Code);
        }
    }

    [Fact]
    public async Task AFileWhoseOwnerIsNotExposedOrIsDeletedIsNotThere()
    {
        await using (var hidden = await Rig.StartAsync(exposeCard: false))
        {
            await hidden.SeedAsync("a", Text("kept"));
            await using var space = await hidden.OpenAsync();
            var file = (await space.Query<SpoFile>().ToListAsync()).Single();
            var error = await Assert.ThrowsAsync<SpoFileStoreException>(() => BytesAsync(file));
            Assert.Equal(SpoFileStoreException.ContentNotStored, error.Code);
        }

        await using var rig = await Rig.StartAsync();
        await rig.SeedAsync("a", Text("kept"));
        await using var client = await rig.OpenAsync();
        var card = await CardAsync(client, "a");
        await using (var deleting = await rig.OpenAsync())
        {
            deleting.Delete(await CardAsync(deleting, "a"));
            await deleting.CommitChangesAsync();
        }
        var gone = await Assert.ThrowsAsync<SpoFileStoreException>(() => BytesAsync(card.Scan!));
        Assert.Equal(SpoFileStoreException.ContentNotStored, gone.Code);
    }

    [Fact]
    public void AFileSubclassOutsideTheFrameworkAssemblyUsesTheParentsCurrentLayout()
    {
        _ = Definition();
        var parentFields = SpoFile.SpoMetadata.Properties.Select(property => property.Number).Order().ToArray();
        Assert.Equal(parentFields, ClCardPage.SpoMetadata.Hierarchy!.ParentFieldNumbers);
        Assert.Contains(12, parentFields);
        Assert.Contains(13, parentFields);
        Assert.Contains(14, parentFields);
    }

    [Theory]
    [InlineData(12, "ProtectedName", false)]
    [InlineData(12, "ProtectedName", true)]
    [InlineData(13, "ContentId", false)]
    [InlineData(13, "ContentId", true)]
    [InlineData(14, "DetectedType", false)]
    [InlineData(14, "DetectedType", true)]
    public async Task ALocalFileSubclassCannotChangeAFrameworkFileField(int field, string name, bool insert)
    {
        await using var rig = await Rig.StartAsync();
        if (!insert)
            await rig.SeedAsync("a", null, Text("a page"));
        await using var space = rig.Host.Services.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace();
        ClCardPage page;
        if (insert)
        {
            var card = space.CreateObject<ClCard>();
            card.Name = "a";
            page = await SpoFileBase.CreateFromStreamAsync<ClCardPage>(space, new MemoryStream(Text("a page")), "page.bin", CancellationToken.None);
            card.Pages.Add(page);
        }
        else
            page = (await CardAsync(space, "a")).Pages.Single();
        page.ChangeFrameworkFileField(field);

        var refusal = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync());
        Assert.Equal(SpoObjectSpaceException.SystemFieldChanged, refusal.Code);
        Assert.Contains(name, refusal.Message, StringComparison.Ordinal);
    }

    // No client code runs these checks for a hand-made request: the extra field is put into the body on its way.
    [Theory]
    [InlineData(5)] // Store
    [InlineData(7)] // OwnerId
    [InlineData(12)] // ProtectedName
    [InlineData(13)] // ContentId
    [InlineData(14)] // DetectedType
    public async Task AHandMadeCommitCannotSetWhatTheServerSetsOnAFileRow(int field)
    {
        await using var rig = await Rig.StartAsync(handler: server => new ScriptedHandler(server)
        {
            Before = async (route, request, ct) =>
            {
                if (route != "commit")
                    return null;
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
                var fields = body["entries"]![0]!["fields"]!.AsArray();
                var extra = fields[0]!.DeepClone();
                extra[0] = field; // a field travels as [number, value]
                fields.Add(extra);
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                return null;
            },
        });
        await rig.SeedAsync("a", null, Text("a page"));
        await using (var space = await rig.OpenAsync())
        {
            (await CardAsync(space, "a")).Pages.Single().FileName = "renamed.bin";
            var refused = await Assert.ThrowsAsync<SpoFieldRefusedException>(() => space.CommitChangesAsync());
            Assert.Equal(field, refused.Field);
        }

        await using var again = await rig.OpenAsync();
        var kept = (await CardAsync(again, "a")).Pages.Single();
        Assert.Equal("page.bin", kept.FileName);
        Assert.Equal(Text("a page"), await BytesAsync(kept));
    }

    [Fact]
    public async Task ARemoteFileKeepsTheTypeItsContentWasDetectedAsAndTheServerSetsIt()
    {
        await using var rig = await Rig.StartAsync();
        ClCardPage page;
        await using (var space = await rig.OpenAsync())
        {
            var card = space.CreateObject<ClCard>();
            card.Name = "a";
            page = await SpoFileBase.CreateFromStreamAsync<ClCardPage>(space, new MemoryStream(Text("plain words")), "page.bin", CancellationToken.None);
            card.Pages.Add(page);
            await space.CommitChangesAsync();
            Assert.Equal("text/plain", page.Detected); // the server's change comes back with the commit
        }
        await using (var server = rig.Host.Services.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace())
            Assert.Equal("text/plain", server.GetObjectByKey<ClCardPage>(page.Id)!.Detected);

        await using var edit = await rig.OpenAsync();
        var stored = (await CardAsync(edit, "a")).Pages.Single();
        stored.MimeType = "application/pdf";
        await Assert.ThrowsAnyAsync<Exception>(() => edit.CommitChangesAsync());
        await using (var again = await rig.OpenAsync())
            Assert.Equal("text/plain", (await CardAsync(again, "a")).Pages.Single().MimeType);

        await using var fresh = await rig.OpenAsync();
        var page2 = (await CardAsync(fresh, "a")).Pages.Single();
        page2.MimeType = "text/csv";
        await fresh.CommitChangesAsync();
        await using var last = await rig.OpenAsync();
        Assert.Equal("text/csv", (await CardAsync(last, "a")).Pages.Single().MimeType);
    }

    private static async Task<ClCard> NewCardAsync(ISpoObjectSpace space, string name, byte[] content)
    {
        var card = space.CreateObject<ClCard>();
        card.Name = name;
        card.Scan = await SpoFile.FromStreamAsync(space, new MemoryStream(content), "scan.bin");
        return card;
    }

    [Fact]
    public async Task AClientUploadsAFileAndAnAttachmentAndReadsThemBack()
    {
        await using var rig = await Rig.StartAsync();
        var scan = Large(3 * 1024 * 1024 + 5);
        await using (var space = await rig.OpenAsync())
        {
            var card = await NewCardAsync(space, "a", scan);
            card.Pages.Add(await SpoFileBase.CreateFromStreamAsync<ClCardPage>(space, new MemoryStream(Text("page")), "page.bin", CancellationToken.None));
            Assert.Equal(scan.Length, card.Scan!.Size);
            await space.CommitChangesAsync();
            // The same objects stay usable: a name can change, and the content is the stored one.
            card.Scan.FileName = "renamed.bin";
            await space.CommitChangesAsync();
            Assert.Equal(scan, await BytesAsync(card.Scan));
        }
        await using var again = await rig.OpenAsync();
        var read = await CardAsync(again, "a");
        Assert.Equal("renamed.bin", read.Scan!.FileName);
        Assert.Equal(scan, await BytesAsync(read.Scan));
        Assert.Equal(Text("page"), await BytesAsync(read.Pages.Single()));
        Assert.Equal(nameof(ClFileStores.Main), read.Scan.Store);

        // Replaced remotely: the old file goes with the reference.
        read.Scan = await SpoFile.FromStreamAsync(again, new MemoryStream(Text("newer")), "newer.bin");
        await again.CommitChangesAsync();
        Assert.Equal(Text("newer"), await BytesAsync(read.Scan));
    }

    [Fact]
    public async Task AnUploadOfAnotherUserOrTenantIsNotThereAndStaysForItsOwner()
    {
        await using var rig = await Rig.StartAsync(tenants: true);
        await using var space = await rig.OpenAsync();
        await NewCardAsync(space, "a", Text("mine"));

        foreach (var other in new[] { "bob", "carol" }) // another tenant, and another user of the same one
        {
            rig.User = other;
            var refused = await Assert.ThrowsAsync<SpoFileStoreException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoFileStoreException.ContentNotStored, refused.Code);
        }

        rig.User = "alice";
        await space.CommitChangesAsync();
        Assert.Equal(Text("mine"), await BytesAsync((await CardAsync(space, "a")).Scan!));
    }

    [Fact]
    public async Task AnExpiredUploadIsNotThere()
    {
        await using var rig = await Rig.StartAsync(server: o => o.UploadLifetime = TimeSpan.FromMilliseconds(1));
        await using var space = await rig.OpenAsync();
        await NewCardAsync(space, "a", Text("late"));
        await Task.Delay(20);

        var refused = await Assert.ThrowsAsync<SpoFileStoreException>(() => space.CommitChangesAsync());
        Assert.Equal(SpoFileStoreException.ContentNotStored, refused.Code);
    }

    [Fact]
    public async Task AnUploadIsClaimedOnce()
    {
        string? first = null;
        await using var rig = await Rig.StartAsync(handler: server => new ScriptedHandler(server)
        {
            Before = async (route, request, ct) =>
            {
                if (route != "commit")
                    return null;
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
                foreach (var entry in body["entries"]!.AsArray())
                    if (entry!["upload"] is { } token)
                    {
                        // The second commit names the upload the first one used.
                        if (first is null)
                            first = token.GetValue<string>();
                        else
                            entry["upload"] = first;
                    }
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                return null;
            },
        });
        await using var space = await rig.OpenAsync();
        await NewCardAsync(space, "a", Text("same"));
        await space.CommitChangesAsync();
        await NewCardAsync(space, "b", Text("same"));

        var refused = await Assert.ThrowsAsync<SpoFileStoreException>(() => space.CommitChangesAsync());

        Assert.Equal(SpoFileStoreException.ContentNotStored, refused.Code);
        await using var again = await rig.OpenAsync();
        Assert.Equal(1, await again.Query<ClCard>().CountAsync());
    }

    [Fact]
    public async Task AnInsertWithTheIdOfAnExistingFileLeavesItsContentAlone()
    {
        var folder = Path.Combine(Path.GetTempPath(), "spo-remote-" + Guid.NewGuid().ToString("N"));
        try
        {
            Guid? victimId = null;
            var forged = false;
            await using var rig = await Rig.StartAsync(folder: folder, handler: server => new ScriptedHandler(server)
            {
                Before = async (route, request, ct) =>
                {
                    if (route != "commit" || victimId is null)
                        return null;
                    // A hand-made commit: the new file row carries the id of a file that is stored already.
                    var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
                    foreach (var entry in body["entries"]!.AsArray())
                    {
                        if (entry!["upload"] is not null)
                        {
                            entry["key"] = victimId.Value.ToString();
                            forged = true;
                        }
                        else if (entry["fields"] is JsonArray fields && fields.Count > 1 && fields[1]![0]!.GetValue<int>() == 2)
                            fields[1]![1] = victimId.Value.ToString();
                    }
                    request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                    return null;
                },
            });
            await using (var space = await rig.OpenAsync())
            {
                var card = await NewCardAsync(space, "victim", Text("the content of the victim"));
                await space.CommitChangesAsync();
                victimId = card.Scan!.Id;
            }

            await using (var space = await rig.OpenAsync())
            {
                await NewCardAsync(space, "other", Text("other content"));
                await Assert.ThrowsAnyAsync<Exception>(() => space.CommitChangesAsync());
            }

            Assert.True(forged);
            await using var again = await rig.OpenAsync();
            Assert.Equal(Text("the content of the victim"), await BytesAsync((await CardAsync(again, "victim")).Scan!));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // A store in memory whose write can run something once the bytes are in, as a second request would between the first one's check and insert.
    private sealed class HookedStore : ISpoFileStore
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte[]> Content = new();

        public Func<Task>? AfterWrite;

        public Func<byte[], Stream>? OnOpen { get; set; }

        public async Task WriteAsync(Guid id, Stream content, long expectedSize, ReadOnlyMemory<byte> expectedSha256, CancellationToken cancellationToken)
        {
            var copy = new MemoryStream();
            await content.CopyToAsync(copy, cancellationToken);
            Content[id] = copy.ToArray();
            if (AfterWrite is { } hook)
            {
                AfterWrite = null;
                await hook();
            }
        }

        public Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken)
        {
            var content = Content[id];
            return Task.FromResult(OnOpen?.Invoke(content) ?? new MemoryStream(content, writable: false));
        }

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken)
        {
            Content.TryRemove(id, out _);
            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<Guid> ListAsync(DateTimeOffset olderThan, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            foreach (var id in Content.Keys)
                yield return id;
        }
    }

    [Fact]
    public async Task ARequestThatLosesTheInsertRaceNeverDeletesTheContentTheWinnerCommitted()
    {
        var store = new HookedStore();
        var shared = Guid.CreateVersion7();
        var bytes = Text("the same bytes in two uploads");
        await using var rig = await Rig.StartAsync(store: store, handler: server => new ScriptedHandler(server)
        {
            Before = async (route, request, ct) =>
            {
                if (route != "commit")
                    return null;
                // Hand-made commits: both new files carry the same client-chosen id, so both pass the check for a stored one.
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
                foreach (var entry in body["entries"]!.AsArray())
                {
                    if (entry!["upload"] is not null)
                        entry["key"] = shared.ToString();
                    else if (entry["fields"] is JsonArray fields && fields.Count > 1 && fields[1]![0]!.GetValue<int>() == 2)
                        fields[1]![1] = shared.ToString();
                }
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                return null;
            },
        });
        await using var loser = await rig.OpenAsync();
        await using var winner = await rig.OpenAsync();
        await NewCardAsync(loser, "loser", bytes);
        await NewCardAsync(winner, "winner", bytes);
        // Behind the loser's write and in front of its insert, the other request commits the same id.
        store.AfterWrite = () => winner.CommitChangesAsync();

        await Assert.ThrowsAnyAsync<Exception>(() => loser.CommitChangesAsync());

        await using var again = await rig.OpenAsync();
        var kept = (await CardAsync(again, "winner")).Scan!;
        Assert.Equal(bytes, await BytesAsync(kept));
        await kept.VerifyAsync();
    }

    [Fact]
    public async Task ACommitThatFailsAfterTheStageOutTakesItsContentBackOutOfTheStore()
    {
        var folder = Path.Combine(Path.GetTempPath(), "spo-remote-" + Guid.NewGuid().ToString("N"));
        try
        {
            Guid? taken = null;
            await using var rig = await Rig.StartAsync(folder: folder, handler: server => new ScriptedHandler(server)
            {
                Before = async (route, request, ct) =>
                {
                    if (route != "commit" || taken is null)
                        return null;
                    // The new card names a key a card holds already: the insert fails in the transaction, behind the stage-out.
                    var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
                    foreach (var entry in body["entries"]!.AsArray())
                        if (entry!["upload"] is null)
                            entry["key"] = taken.Value.ToString();
                    request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                    return null;
                },
            });
            await using (var space = await rig.OpenAsync())
            {
                var card = await NewCardAsync(space, "first", Text("first content"));
                await space.CommitChangesAsync();
                taken = card.Id;
            }
            var before = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count();

            await using (var space = await rig.OpenAsync())
            {
                await NewCardAsync(space, "second", Text("second content"));
                await Assert.ThrowsAnyAsync<Exception>(() => space.CommitChangesAsync());
            }

            Assert.Equal(before, Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count());
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // Card P1.AUD.F11: the upload is claimed inside the transaction, so a commit that fails there leaves it claimable; each attempt with a new file id
    // writes to the store again. None of them may leave bytes behind, and the claim still serves the one commit that succeeds.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepeatedFailingCommitsOfOneUploadLeaveNoContentInTheStoreAndALaterCommitStillWorks(bool fileSystem)
    {
        var folder = Path.Combine(Path.GetTempPath(), "spo-remote-" + Guid.NewGuid().ToString("N"));
        var application = new HookedStore();
        try
        {
            Guid? taken = null;
            var attack = false;
            int Held() => fileSystem ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count() : application.Content.Count;
            await using var rig = await Rig.StartAsync(server: o => o.MaxFailedCommitsPerUpload = 6, folder: fileSystem ? folder : null, store: fileSystem ? null : application, handler: server => new ScriptedHandler(server)
            {
                Before = async (route, request, ct) =>
                {
                    if (route != "commit" || !attack)
                        return null;
                    // The card names a key a card holds already, so the insert fails in the transaction behind the stage-out; the file carries
                    // a new id each time, and the upload token is the same.
                    var fresh = Guid.CreateVersion7().ToString();
                    var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
                    foreach (var entry in body["entries"]!.AsArray())
                    {
                        if (entry!["upload"] is not null)
                            entry["key"] = fresh;
                        else
                        {
                            entry["key"] = taken!.Value.ToString();
                            if (entry["fields"] is JsonArray fields && fields.Count > 1 && fields[1]![0]!.GetValue<int>() == 2)
                                fields[1]![1] = fresh;
                        }
                    }
                    request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                    return null;
                },
            });
            await using (var space = await rig.OpenAsync())
            {
                var card = await NewCardAsync(space, "first", Text("first content"));
                await space.CommitChangesAsync();
                taken = card.Id;
            }
            var before = Held();

            await using var attacker = await rig.OpenAsync();
            var scan = Large(100_000);
            await NewCardAsync(attacker, "second", scan);
            var uploaded = Held(); // the upload itself waits in the store until it is claimed
            attack = true;
            for (var i = 0; i < 5; i++)
            {
                await Assert.ThrowsAnyAsync<Exception>(() => attacker.CommitChangesAsync());
                Assert.True(uploaded == Held(), $"attempt {i}: expected {uploaded} held {Held()}");
            }

            attack = false;
            await attacker.CommitChangesAsync();
            Assert.Equal(before + 1, Held());
            await using var again = await rig.OpenAsync();
            Assert.Equal(scan, await BytesAsync((await CardAsync(again, "second")).Scan!));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUploadPastTheServersLimitIsRefusedAndNothingWaits(bool knownLength)
    {
        await using var rig = await Rig.StartAsync(server: o => (o.MaxUploadBytes, o.MaxPendingUploadsPerUser) = (1000, 1));
        await using var space = await rig.OpenAsync();
        Stream large = knownLength ? new MemoryStream(Large(2 * 1024 * 1024)) : new Unmeasured(Large(2 * 1024 * 1024));

        var refused = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => SpoFile.FromStreamAsync(space, large, "big.bin"));

        Assert.Equal(413, refused.StatusCode);
        // Nothing waits: the one place a user has is still free, and then it is taken.
        await NewCardAsync(space, "a", Text("small"));
        var full = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => SpoFile.FromStreamAsync(space, new MemoryStream(Text("more")), "more.bin"));
        Assert.Equal(429, full.StatusCode);
    }

    private sealed class Unmeasured(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public async Task ContentTheScannerOrTheTypeCheckRefusesNeverWaits()
    {
        await using var rig = await Rig.StartAsync(server: o => o.MaxPendingUploadsPerUser = 1);
        await using var space = await rig.OpenAsync();

        var scanned = await Assert.ThrowsAsync<SpoFileRejectedException>(() => SpoFile.FromStreamAsync(space, new MemoryStream(Text("a virus")), "a.txt"));
        Assert.Equal(SpoFileRejection.RefusedByScanner, scanned.Reason);
        var typed = await Assert.ThrowsAsync<SpoFileRejectedException>(() => SpoImage.FromStreamAsync(space, new MemoryStream(Text("no picture")), "a.png"));
        Assert.Equal(SpoFileRejection.NotAnImage, typed.Reason);

        await NewCardAsync(space, "a", Text("clean"));
        await space.CommitChangesAsync();
    }

    [Fact]
    public async Task AUserHoldsNoMoreTransfersAtOnceThanTheServerAllows()
    {
        await using var rig = await Rig.StartAsync(server: o => o.MaxFileTransfersPerUser = 1);
        await rig.SeedAsync("a", Large(8 * 1024 * 1024));
        await using var space = await rig.OpenAsync();
        await using var other = await rig.OpenAsync();
        var first = (await CardAsync(space, "a")).Scan!;
        var second = (await CardAsync(other, "a")).Scan!;

        await using var open = await first.OpenReadAsync(); // not read on: the server's transfer waits for the reader

        var refused = await Assert.ThrowsAsync<SpoMiddleTierClientException>(() => second.OpenReadAsync());
        Assert.Equal(429, refused.StatusCode);
        await open.CopyToAsync(Stream.Null);
    }
    // Card P1.AUD.F11b: the commits of "second" fail behind the stage-out while <failing> is set, as a card holds the key of the file's card.
    private static Func<string, HttpRequestMessage, CancellationToken, ValueTask<HttpResponseMessage?>> FailingCommits(Func<bool> failing, Func<Guid?> taken) =>
        async (route, request, ct) =>
        {
            if (route != "commit" || !failing())
                return null;
            var fresh = Guid.CreateVersion7().ToString();
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            foreach (var entry in body["entries"]!.AsArray())
            {
                if (entry!["upload"] is not null)
                    entry["key"] = fresh;
                else
                {
                    entry["key"] = taken()!.Value.ToString();
                    if (entry["fields"] is JsonArray fields && fields.Count > 1 && fields[1]![0]!.GetValue<int>() == 2)
                        fields[1]![1] = fresh;
                }
            }
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            return null;
        };

    [Fact]
    public async Task TheDefaultOfFailedCommitsPerUploadIsThreeAndItMustBePositive()
    {
        var options = new SpoMiddleTierOptions();
        Assert.Equal(3, options.MaxFailedCommitsPerUpload);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxFailedCommitsPerUpload = 0);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task UploadsThatFailedCommitsUseUpAreConsumedAndALaterCommitWritesNothing()
    {
        var store = new HookedStore();
        Guid? taken = null;
        var failing = false;
        await using var rig = await Rig.StartAsync(store: store, server: o => o.MaxFailedCommitsPerUpload = 2,
            handler: server => new ScriptedHandler(server) { Before = FailingCommits(() => failing, () => taken) });
        await using (var space = await rig.OpenAsync())
        {
            taken = (await NewCardAsync(space, "first", Text("first content"))).Id;
            await space.CommitChangesAsync();
        }
        var before = store.Content.Count;

        await using var attacker = await rig.OpenAsync();
        await NewCardAsync(attacker, "second", Large(50_000));
        failing = true;
        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAnyAsync<Exception>(() => attacker.CommitChangesAsync());

        failing = false; // an honest commit now finds the upload gone
        var gone = await Assert.ThrowsAsync<SpoFileStoreException>(() => attacker.CommitChangesAsync());
        Assert.Equal(SpoFileStoreException.ContentNotStored, gone.Code);
        Assert.Equal(before, store.Content.Count);
        await using var again = await rig.OpenAsync();
        Assert.Empty(await again.Query<ClCard>().Where(x => x.Name == "second").ToListAsync());
        Assert.Equal(1, await again.Query<ClCard>().CountAsync());
    }

    // Card P1.CR.21: the classification of a cancellation is taken while the call is in flight; a cancelled call that wrote no content costs the upload nothing.
    [Fact]
    public async Task ACommitCancelledBeforeAnyContentIsWrittenDoesNotCountAgainstTheUpload()
    {
        var store = new HookedStore();
        await using var rig = await Rig.StartAsync(store: store, server: o => o.MaxFailedCommitsPerUpload = 1);
        await using var user = await rig.OpenAsync();
        var scan = Large(50_000);
        var card = await NewCardAsync(user, "cancelled", scan);

        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAnyAsync<Exception>(() => user.CommitChangesAsync());
        Assert.Empty(store.Content);

        card.Name = "fine"; // the upload is still claimable: the bound is one, and no failed commit was counted
        await user.CommitChangesAsync();
        await using var again = await rig.OpenAsync();
        Assert.Equal(scan, await BytesAsync((await CardAsync(again, "fine")).Scan!));
    }

    // Card P1.CR.22: content kept in the database is written inside the transaction, so a cancellation in the server's hooks before that write
    // has cost the server no write and does not count against the upload.
    [Fact]
    public async Task ACommitCancelledBeforeDatabaseContentIsWrittenDoesNotCountAgainstTheUpload()
    {
        await using var rig = await Rig.StartAsync(server: o => o.MaxFailedCommitsPerUpload = 1);
        await using var user = await rig.OpenAsync();
        var scan = Large(50_000);
        var card = await NewCardAsync(user, "cancelled-server", scan);

        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAnyAsync<Exception>(() => user.CommitChangesAsync());

        card.Name = "fine"; // the bound is one and no failed commit was counted: the upload is still claimable
        await user.CommitChangesAsync();
        await using var again = await rig.OpenAsync();
        Assert.Equal(scan, await BytesAsync((await CardAsync(again, "fine")).Scan!));
    }

    // Card P1.CR.21: one failed commit counts once per upload, also when the change set names the upload twice.
    [Fact]
    public async Task AChangeSetThatNamesOneUploadTwiceCountsOneFailedCommit()
    {
        var store = new HookedStore();
        Guid? taken = null;
        var failing = false;
        await using var rig = await Rig.StartAsync(store: store, server: o => o.MaxFailedCommitsPerUpload = 2, handler: server => new ScriptedHandler(server)
        {
            Before = async (route, request, ct) =>
            {
                if (route != "commit" || !failing)
                    return null;
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
                var entries = body["entries"]!.AsArray();
                var uploads = entries.Where(static e => e!["upload"] is not null).ToList();
                var renamed = new Dictionary<string, string>();
                foreach (var entry in uploads)
                {
                    renamed[entry!["key"]!.GetValue<string>()] = Guid.CreateVersion7().ToString();
                    entry["key"] = renamed[entry["key"]!.GetValue<string>()];
                    entry["upload"] = uploads[0]!["upload"]!.DeepClone(); // both file rows name the first upload
                }
                var first = true;
                foreach (var entry in entries.Where(static e => e!["upload"] is null))
                {
                    if (first)
                        entry!["key"] = taken!.Value.ToString(); // the insert of this card fails behind the stage-out
                    first = false;
                    if (entry!["fields"] is JsonArray fields && fields.Count > 1 && fields[1]![0]!.GetValue<int>() == 2
                        && renamed.TryGetValue(fields[1]![1]!.GetValue<string>(), out var link))
                        fields[1]![1] = link;
                }
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                return null;
            },
        });
        await using (var space = await rig.OpenAsync())
        {
            taken = (await NewCardAsync(space, "first", Text("first content"))).Id;
            await space.CommitChangesAsync();
        }

        await using var user = await rig.OpenAsync();
        var scan = Large(50_000);
        await NewCardAsync(user, "second", scan);
        await NewCardAsync(user, "third", Large(60_000));
        failing = true;
        await Assert.ThrowsAnyAsync<Exception>(() => user.CommitChangesAsync()); // one failed commit: below the bound of two

        failing = false;
        await user.CommitChangesAsync();
        await using var again = await rig.OpenAsync();
        Assert.Equal(scan, await BytesAsync((await CardAsync(again, "second")).Scan!));
    }

    [Fact]
    public async Task OneFailureLessThanTheBoundLeavesTheUploadClaimable()
    {
        var store = new HookedStore();
        Guid? taken = null;
        var failing = false;
        await using var rig = await Rig.StartAsync(store: store, handler: server => new ScriptedHandler(server) { Before = FailingCommits(() => failing, () => taken) });
        await using (var space = await rig.OpenAsync())
        {
            taken = (await NewCardAsync(space, "first", Text("first content"))).Id;
            await space.CommitChangesAsync();
        }

        await using var user = await rig.OpenAsync();
        var scan = Large(50_000);
        await NewCardAsync(user, "second", scan);
        failing = true;
        for (var i = 0; i < 2; i++) // the default bound is 3
            await Assert.ThrowsAnyAsync<Exception>(() => user.CommitChangesAsync());

        failing = false;
        await user.CommitChangesAsync();
        await using var again = await rig.OpenAsync();
        Assert.Equal(scan, await BytesAsync((await CardAsync(again, "second")).Scan!));
    }

    [Fact]
    public async Task AnUncertainCommitDoesNotCountAgainstTheUpload()
    {
        await using var rig = await Rig.StartAsync(server: o => o.MaxFailedCommitsPerUpload = 1);
        await using var user = await rig.OpenAsync();
        var card = await NewCardAsync(user, "uncertain", Text("kept"));

        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAnyAsync<Exception>(() => user.CommitChangesAsync());

        card.Name = "certain";
        await user.CommitChangesAsync();
        await using var again = await rig.OpenAsync();
        Assert.Equal(Text("kept"), await BytesAsync((await CardAsync(again, "certain")).Scan!));
    }

    [Fact]
    public async Task LocalCommitsThatFailAreNotBoundedByTheUploadLimit()
    {
        await using var rig = await Rig.StartAsync(server: o => o.MaxFailedCommitsPerUpload = 1);
        await rig.SeedAsync("taken");
        Guid held;
        await using (var read = await rig.OpenAsync())
            held = (await CardAsync(read, "taken")).Id;
        await using var space = rig.Host.Services.GetRequiredService<ISpoObjectSpaceFactory>().CreateObjectSpace();
        var content = Text("local content");
        var card = space.CreateObject<ClCard>(new SpoKeyValue(held)); // the key of a stored card: the insert fails
        card.Name = "local";
        card.Scan = await SpoFile.FromStreamAsync(space, new MemoryStream(content), "scan.bin");
        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAnyAsync<Exception>(() => space.CommitChangesAsync());

        space.Delete(card);
        var fresh = space.CreateObject<ClCard>();
        fresh.Name = "fresh";
        fresh.Scan = await SpoFile.FromStreamAsync(space, new MemoryStream(content), "scan.bin");
        await space.CommitChangesAsync();
        await using var again = await rig.OpenAsync();
        Assert.Equal(content, await BytesAsync((await CardAsync(again, "fresh")).Scan!));
    }
}
