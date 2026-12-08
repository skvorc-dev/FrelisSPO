using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Files;

// The pieces of the content of images, as SpoFileContent holds those of files (card P1.F5d.4).
[SpoEntity("01a24576-72fb-7ce8-8411-47f4e6c0f6fe", Table = "spo_image_content")]
internal sealed partial class SpoImageContent : SPOLiteObject<Guid>
{
    [SpoField(1)] public Guid FileId { get => field; set => SetPropertyValue(nameof(FileId), ref field, value); }

    [SpoField(2)] public int Seq { get => field; set => SetPropertyValue(nameof(Seq), ref field, value); }

    [SpoField(3)] public byte[] Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); } = null!;
}
