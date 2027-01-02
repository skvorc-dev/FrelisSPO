using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Spo.Starter_App;

[SpoEntity("e3a9ba05-2357-4ab8-a970-15b338dbc62a")]
public partial class TextNote : SPOBaseObject
{
    private string text = "";

    [SpoField(1)]
    public string Text
    {
        get => text;
        set => SetPropertyValue(nameof(Text), ref text, value);
    }
}
