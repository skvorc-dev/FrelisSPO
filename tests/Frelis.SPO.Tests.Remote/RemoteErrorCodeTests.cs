using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// Errors only the server can find reach a middle-tier client as the exception a local ObjectSpace throws: erased file content (SPO1422) and a personal value without a data subject (SPO1335).
/// </summary>
public abstract class RemoteErrorCodeTests(ProviderFixture fixture) : ConformanceTests(fixture), IDisposable
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-7000-8000-0000000000e1");
    private readonly string root = Path.Combine(Path.GetTempPath(), "spo-re-" + Guid.CreateVersion7().ToString("N"));
    private readonly List<IDisposable> opened = [];

    void IDisposable.Dispose()
    {
        foreach (var one in opened)
            one.Dispose();
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
        Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        private static readonly byte[] Root = [.. Enumerable.Range(1, 32).Select(static i => (byte)i)];

        public byte[]? GetRootKey(Guid tenantId) => (byte[])Root.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult(GetRootKey(tenantId));
    }

    private static void Configure(SpoDataLayerOptions options)
    {
        options.AllowSystemObjectSpace = true;
        options.UseTenantKeys(new FixedRoot());
    }

    private SpoModelDefinition Define() => new SpoModelBuilder().AddModule<PfcModule>().UseTenantMode().UseMiddleTierRequestLog()
        .UseFileStorage<PfcStores>(f => f.AddDatabase(PfcStores.Base).AddFileSystem(PfcStores.Disk, root).Default(PfcStores.Disk))
        .Define();

    // The remote factory (system ObjectSpaces local) and a local one over the same database, which is the oracle.
    private (ISpoObjectSpaceFactory Remote, ISpoObjectSpaceFactory Local) Factories()
    {
        var definition = Define();
        var remote = Db.CreateFactory(definition, Configure);
        var provider = NewProvider();
        var local = SpoDataLayers.Create(d => d.Default(definition.WithRemoteRequestLog(), provider,
            provider.HasConnectionSource ? null : Db.ConnectionString, Configure));
        opened.Add((IDisposable)remote);
        opened.Add((IDisposable)local);
        return (remote, local);
    }

    private static SpoObjectSpaceOptions User() =>
        new() { Context = SpoExecutionContext.Create(c => { c.UserId = "clerk"; c.TenantId = Tenant; }) };

    private static SpoFile NewFile(ISpoObjectSpace space, string name) =>
        SpoFile.FromStream(space, new MemoryStream(Encoding.ASCII.GetBytes("content of " + name)), name + ".txt");

    private static async Task<(Guid Person, Guid Passport)> SeedAsync(ISpoObjectSpaceFactory factory)
    {
        using var space = factory.CreateObjectSpace(User());
        var person = space.CreateObject<PfcPerson>();
        person.Name = "Ada";
        person.Passport = NewFile(space, "passport");
        await space.CommitChangesAsync();
        return (person.Id, person.Passport.Id);
    }

    [ConformanceFact]
    public async Task ErasedContentThrowsTheSameExceptionAsLocally()
    {
        var (remote, local) = Factories();
        var (person, passport) = await SeedAsync(local);
        using (var system = local.CreateSystemObjectSpace("erase", SpoTenantScope.ForTenant(Tenant)))
            await system.PersonalData.DestroySubjectKeyAsync(system.GetObjectByKey<PfcPerson>(person)!, "test");

        using var here = local.CreateObjectSpace(User());
        var expected = await Assert.ThrowsAsync<SpoContentErasedException>(() => here.GetObjectByKey<SpoFile>(passport)!.OpenReadAsync());
        using var there = remote.CreateObjectSpace(User());
        var actual = await Assert.ThrowsAsync<SpoContentErasedException>(async () => await (await there.GetObjectByKeyAsync<SpoFile>(passport))!.OpenReadAsync());

        Assert.Equal((expected.Code, expected.FileId), (actual.Code, actual.FileId));
    }

    [ConformanceFact]
    public async Task APersonalFileWithoutASubjectThrowsTheSameCodeAsLocally()
    {
        var (remote, local) = Factories();

        async Task<string> CommitAsync(ISpoObjectSpaceFactory factory)
        {
            using var space = factory.CreateObjectSpace(User());
            var holder = space.CreateObject<PfcCase>();
            holder.Scan = NewFile(space, "scan");
            var refused = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync());
            Assert.True(space.IsModified);
            return refused.Code;
        }

        Assert.Equal(await CommitAsync(local), await CommitAsync(remote));
    }

    // Probes of the file guards of a commit: the same code on both sides.
    [ConformanceFact]
    public async Task AFileWithoutAnOwnerThrowsTheSameCodeAsLocally()
    {
        var (remote, local) = Factories();

        async Task<string> CommitAsync(ISpoObjectSpaceFactory factory)
        {
            using var space = factory.CreateObjectSpace(User());
            NewFile(space, "orphan");
            return (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync())).Code;
        }

        Assert.Equal(await CommitAsync(local), await CommitAsync(remote));
    }

    [ConformanceFact]
    public async Task AFileWithoutContentThrowsTheSameCodeAsLocally()
    {
        var (remote, local) = Factories();

        async Task<string> CommitAsync(ISpoObjectSpaceFactory factory)
        {
            using var space = factory.CreateObjectSpace(User());
            var holder = space.CreateObject<PfcCase>();
            var empty = space.CreateObject<SpoFile>();
            (empty.FileName, empty.MimeType) = ("empty.txt", "text/plain");
            holder.Open = empty;
            return (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync())).Code;
        }

        Assert.Equal(await CommitAsync(local), await CommitAsync(remote));
    }

    [ConformanceFact]
    public async Task AFileGivenASecondOwnerThrowsTheSameCodeAsLocally()
    {
        var (remote, local) = Factories();
        var (_, passport) = await SeedAsync(local);

        async Task<string> CommitAsync(ISpoObjectSpaceFactory factory)
        {
            using var space = factory.CreateObjectSpace(User());
            var holder = space.CreateObject<PfcCase>();
            holder.Open = await space.GetObjectByKeyAsync<SpoFile>(passport);
            return (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync())).Code;
        }

        Assert.Equal(await CommitAsync(local), await CommitAsync(remote));
    }
}
