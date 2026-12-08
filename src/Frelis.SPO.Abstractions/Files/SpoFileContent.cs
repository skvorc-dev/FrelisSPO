using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Files;

// One piece of the content of a file kept in the database (card P1.F5d.4). The class exists so the content tables are declared, migrated
// and checked like every table; a model never gives it out, and FrankenSPO writes and reads its rows itself.
[SpoEntity("01a24576-72f0-7314-9627-0f19d5811dec", Table = "spo_file_content")]
internal sealed partial class SpoFileContent : SPOLiteObject<Guid>
{
    [SpoField(1)] public Guid FileId { get => field; set => SetPropertyValue(nameof(FileId), ref field, value); }

    [SpoField(2)] public int Seq { get => field; set => SetPropertyValue(nameof(Seq), ref field, value); }

    [SpoField(3)] public byte[] Data { get => field; set => SetPropertyValue(nameof(Data), ref field, value); } = null!;
}
