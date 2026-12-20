using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

[SpoEntity("00000000-0000-4000-8000-000000000000")]
public partial class Sales_Order : SPOLiteObject<System.Guid>
{
    private string text = "";

    [SpoField(1)]
    public string Text
    {
        get => text;
        set => SetPropertyValue(nameof(Text), ref text, value);
    }
}
