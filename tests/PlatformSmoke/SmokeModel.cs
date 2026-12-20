using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.PlatformSmoke;

[SpoEntity("b0de050e-6796-4111-be39-33519e51d7a4")]
public sealed partial class SmokeRow : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Score { get => field; set => SetPropertyValue(nameof(Score), ref field, value); }
}

public sealed class SmokeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SmokeRow.SpoMetadata];
}

internal sealed record SmokeProjection(string Name, int Score);
