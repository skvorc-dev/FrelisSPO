using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace SpoExample.Module;

/// <summary>An entity with a number the server assigns on commit, so the platform round trip proves a server-set value comes back.</summary>
[SpoEntity("01a9b6c0-3f21-7c4d-8e5a-2b7d9f1c0f01")]
public partial class PlatformTicket : SPOBaseObject
{
    private string title = "";
    private long number;

    [SpoField(1)]
    public string Title
    {
        get => title;
        set => SetPropertyValue(nameof(Title), ref title, value);
    }

    [SpoField(2), SpoSequential]
    public long Number
    {
        get => number;
        set => SetPropertyValue(nameof(Number), ref number, value);
    }
}
