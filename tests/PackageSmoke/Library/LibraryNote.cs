using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace SmokeLibrary;

/// <summary>An entity of the model library.</summary>
[SpoEntity("01a1e479-524f-7736-ace1-ab67fce4035e")]
public partial class LibraryNote : SPOObject<string>
{
    /// <summary>The text.</summary>
    [SpoField(2)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

/// <summary>The module of the model library.</summary>
public sealed class LibraryModule : ISpoModule
{
    /// <inheritdoc />
    public IEnumerable<EntityMetadata> Entities => [LibraryNote.SpoMetadata];
}
