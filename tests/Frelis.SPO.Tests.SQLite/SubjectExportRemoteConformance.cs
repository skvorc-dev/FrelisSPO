using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite.Remote;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000001842"), SpoDataSubject]
public partial class RemoteExportSubject : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = null!;
}

public sealed class RemoteExportSubjectModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RemoteExportSubject.SpoMetadata];
}

public sealed class SubjectExportRemoteTests(SqliteRemoteFixture fixture) : ConformanceTests(fixture), IClassFixture<SqliteRemoteFixture>
{
    [Fact]
    public async Task BothFormsRefuseAnOrdinaryRemoteObjectSpace()
    {
        var model = new SpoModelBuilder().AddModule<RemoteExportSubjectModule>().Build(NewProvider());
        using var space = Open(model);
        Assert.True(Assert.IsType<SpoObjectSpace>(space).IsRemote);
        var key = new SpoKeyValue(SpoGuid.NewVersion7(TimeProvider.System));
        using var output = new MemoryStream();

        var sync = Assert.Throws<SpoObjectSpaceException>(() => space.PersonalData.ExportSubject<RemoteExportSubject>(key));
        var async = await Assert.ThrowsAsync<SpoObjectSpaceException>(() =>
            space.PersonalData.ExportSubjectAsync<RemoteExportSubject>(key, new() { IncludeFiles = true }, output, CancellationToken.None));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, sync.Code);
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, async.Code);
        Assert.Equal(0, output.Length);
    }
}
