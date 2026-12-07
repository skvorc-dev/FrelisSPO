using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frelis.SPO.Core.Remote;

/// <summary>Protocol enums travel as camel-case names; a number or an unknown name is refused rather than read as an undefined member.</summary>
internal sealed class SpoWireEnumConverter<TEnum> : JsonStringEnumConverter<TEnum>
    where TEnum : struct, Enum
{
    public SpoWireEnumConverter()
        : base(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    {
    }
}
