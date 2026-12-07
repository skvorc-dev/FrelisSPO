namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Content that is refused as a file or an image; nothing of it is kept (D-90, cards P1.F5d.2 and P1.F5d.3).</summary>
/// <remarks>Experimental (D-64). The message names the limit or the detected type, never a file name.</remarks>
public sealed class SpoFileRejectedException : Exception
{
    internal SpoFileRejectedException(SpoFileRejection reason, string message)
        : base(message)
    {
        Reason = reason;
    }

    /// <summary>Why the content is refused.</summary>
    public SpoFileRejection Reason { get; }

    /// <summary>The scanner's reason code when it refused the content, otherwise null.</summary>
    public string? ScanReason { get; internal init; }

    /// <summary>The stable error code: SPO1603 to SPO1608 for the checks in the order of <see cref="SpoFileRejection"/>, SPO1627 and SPO1628 for a scanner.</summary>
    public string Code => Reason switch
    {
        SpoFileRejection.RefusedByScanner => "SPO1627",
        SpoFileRejection.ScannerFailed => "SPO1628",
        _ => "SPO" + (1603 + (int)Reason).ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}
