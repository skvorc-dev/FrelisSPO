using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Samples.BrowserSqlite;

[SpoEntity("019cc35b-3eef-7135-896b-50d874b107b1")]
public partial class BrowserRow : SPOLiteObject<int>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = null!;
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

public sealed class BrowserModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BrowserRow.SpoMetadata];
}
