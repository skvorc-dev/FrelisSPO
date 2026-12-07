namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Why content is refused as a file or an image (D-90, card P1.F5d.2).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoFileRejection
{
    /// <summary>Larger than a size limit.</summary>
    TooLarge,

    /// <summary>Of a type the limits do not allow.</summary>
    TypeNotAllowed,

    /// <summary>The file name or the given media type does not fit what the content is.</summary>
    TypeMismatch,

    /// <summary>An image is asked for and the content is none.</summary>
    NotAnImage,

    /// <summary>The header of an image cannot be read.</summary>
    MalformedImage,

    /// <summary>The image declares more pixels than the limit.</summary>
    TooManyPixels,

    /// <summary>The application's scanner refused the content; <see cref="SpoFileRejectedException.ScanReason"/> says why.</summary>
    RefusedByScanner,

    /// <summary>The application's scanner failed, so the content is refused.</summary>
    ScannerFailed,
}
