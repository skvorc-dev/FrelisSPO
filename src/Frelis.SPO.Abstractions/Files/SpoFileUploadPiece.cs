using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Files;

// One piece of the content of an unclaimed upload (card P1.F5d.10), numbered as the pieces of a stored file are.
[SpoEntity("01a24a1e-5b10-7c42-8d3a-6f2e9b0c4d12", Table = "spo_file_upload_piece")]
internal sealed partial class SpoFileUploadPiece : SPOLiteObject<Guid>
{
    [SpoField(1)] public Guid UploadId { get => field; set => SetPropertyValue(nameof(UploadId), ref field, value); }

    [SpoField(2)] public int Seq { get => field; set => SetPropertyValue(nameof(Seq), ref field, value); }

    [SpoField(3)] public byte[] Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); } = null!;
}
