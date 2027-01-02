using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

#if (namespace != "")
namespace TemplateNamespace;

#endif
[SpoEntity("979a5d19-8f66-45a6-8a3c-5f3020a322d8")]
#if (base == "lite")
public partial class Spo_Entity_Item : SPOLiteObject<TemplateKey>
#elif (base == "base" && key == "guid")
public partial class Spo_Entity_Item : SPOBaseObject
#else
public partial class Spo_Entity_Item : SPOObject<TemplateKey>
#endif
{
    private string text = "";

    [SpoField(1)]
    public string Text
    {
        get => text;
        set => SetPropertyValue(nameof(Text), ref text, value);
    }
}
