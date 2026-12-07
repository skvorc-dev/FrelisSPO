using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Samples.BrowserSqlite;

[SpoEntity("019cc35b-3eef-7135-896b-50d874b107b1")]
public partial class BrowserRow : SPOLiteObject<int>
{
    [SpoField(1)] public partial string Label { get; set; }
    [SpoField(2)] public partial int Rank { get; set; }
}

public sealed class BrowserModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BrowserRow.SpoMetadata];
}
