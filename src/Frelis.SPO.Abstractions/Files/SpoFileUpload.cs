using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.Files;

// An upload through the middle tier that no commit has claimed yet (card P1.F5d.10). Who may claim it, until when, and what the server found
// the content to be. A model never gives the class out, and FrankenSPO writes and reads its rows itself.
[SpoEntity("01a24a1e-5b10-7c42-8d3a-6f2e9b0c4d11", Table = "spo_file_upload")]
internal sealed partial class SpoFileUpload : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(64)] public string UserHash { get => field; set => SetPropertyValue(nameof(UserHash), ref field, value); } = null!;

    [SpoField(2)] public Guid CompanyId { get => field; set => SetPropertyValue(nameof(CompanyId), ref field, value); }

    [SpoField(3)] public Guid FileClass { get => field; set => SetPropertyValue(nameof(FileClass), ref field, value); }

    [SpoField(4), SpoMaxLength(127)] public string MimeType { get => field; set => SetPropertyValue(nameof(MimeType), ref field, value); } = null!;

    [SpoField(5)] public long Size { get => field; set => SetPropertyValue(nameof(Size), ref field, value); }

    [SpoField(6)] public byte[] Sha256 { get => field; set => SetPropertyValue(nameof(Sha256), ref field, value); } = null!;

    [SpoField(7)] public int? Width { get => field; set => SetPropertyValue(nameof(Width), ref field, value); }

    [SpoField(8)] public int? Height { get => field; set => SetPropertyValue(nameof(Height), ref field, value); }

    [SpoField(9)] public DateTime ExpiresAt { get => field; set => SetPropertyValue(nameof(ExpiresAt), ref field, value); }

    // The commits that used this upload and failed for good; the server consumes the upload at its bound (MaxFailedCommitsPerUpload).
    [SpoField(10)] public int FailedCommits { get => field; set => SetPropertyValue(nameof(FailedCommits), ref field, value); }
}
