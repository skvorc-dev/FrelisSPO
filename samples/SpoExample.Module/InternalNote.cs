using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace SpoExample.Module;

/// <summary>In the model, but the middle-tier server does not expose it: any remote access is refused.</summary>
[SpoEntity("01a9c000-5e00-7a10-8b00-0000000000a3")]
public partial class InternalNote : SPOLiteObject<Guid>
{
    private string text = "";

    [SpoField(1)]
    public string Text
    {
        get => text;
        set => SetPropertyValue(nameof(Text), ref text, value);
    }
}
