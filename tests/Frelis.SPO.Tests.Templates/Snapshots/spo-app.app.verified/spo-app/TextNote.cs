using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Example.Sales_Order;

[SpoEntity("00000000-0000-4000-8000-000000000000")]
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
