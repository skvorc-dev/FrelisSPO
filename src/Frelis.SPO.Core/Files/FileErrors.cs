using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Files;

/// <summary>The errors of file content and file stores, with their messages (D-90, cards P1.F5d.2 and P1.F5d.3).</summary>
internal static class FileErrors
{
    public static SpoFileRejectedException Rejected(SpoFileRejection reason, string detail) => new(reason, CoreMessages.FileRejected(reason, detail));

    public static SpoFileRejectedException Scanned(SpoFileRejection reason, string? scanReason) =>
        new(reason, CoreMessages.FileRejected(reason, scanReason ?? string.Empty)) { ScanReason = scanReason };

    public static SpoFileStoreException Store(string code, string store) => new(code, store, CoreMessages.FileStoreContent(code, store));

    /// <summary>A store that is registered wrongly, found when the model is defined.</summary>
    public static SpoModelException Registration(string code, string detail) => new(code, CoreMessages.FileStoreRegistration(code, detail));
}
