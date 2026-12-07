using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Files;

// An upload through the middle tier that no commit has claimed yet (card P1.F5d.10). Who may claim it, until when, and what the server found
// the content to be. A model never gives the class out, and FrankenSPO writes and reads its rows itself.
[SpoEntity("01a24a1e-5b10-7c42-8d3a-6f2e9b0c4d11", Table = "spo_file_upload")]
internal sealed partial class SpoFileUpload : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(64)] public partial string UserHash { get; set; }

    [SpoField(2)] public partial Guid CompanyId { get; set; }

    [SpoField(3)] public partial Guid FileClass { get; set; }

    [SpoField(4), SpoMaxLength(127)] public partial string MimeType { get; set; }

    [SpoField(5)] public partial long Size { get; set; }

    [SpoField(6)] public partial byte[] Sha256 { get; set; }

    [SpoField(7)] public partial int? Width { get; set; }

    [SpoField(8)] public partial int? Height { get; set; }

    [SpoField(9)] public partial DateTime ExpiresAt { get; set; }
}
