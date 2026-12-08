using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Tests.Hosting;

[SpoEntity("01a1e490-edb3-7d94-8dcf-dd7382e18d9a")]
public partial class HsNote : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class HostingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HsNote.SpoMetadata];
}

internal static class HostingModel
{
    public static SpoModelDefinition Definition() => new SpoModelBuilder().AddModule<HostingModule>().Define();

    public static SpoModelDefinition WithTags() => new SpoModelBuilder().AddModule<HostingModule>().AddModule<HostingTagModule>().Define();
}

[SpoEntity("01a1e4b2-5c3e-7a41-9b0e-6f2d8c1a7e53")]
public partial class HsTag : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class HostingTagModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HsTag.SpoMetadata];
}

/// <summary>A SQLite database file of one test, deleted at the end; pooling off, so nothing holds the file.</summary>
internal sealed class TempDatabase : IDisposable
{
    public TempDatabase(string marker = "")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"spo-hosting-{marker}{Guid.CreateVersion7():N}.db");
        ConnectionString = $"Data Source={Path};Pooling=False";
    }

    public string Path { get; }

    public string ConnectionString { get; }

    public void Dispose()
    {
        foreach (var file in new[] { Path, Path + "-wal", Path + "-shm", Path + "-journal" })
            File.Delete(file);
    }
}
