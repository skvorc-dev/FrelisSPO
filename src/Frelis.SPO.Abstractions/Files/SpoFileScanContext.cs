namespace Frelis.SPO.Abstractions.Files;

/// <summary>What a scanner is told about content (D-90, card P1.F5d.6).</summary>
/// <remarks>Experimental (D-64).</remarks>
/// <param name="FileName">The name the caller gave; never to be used as a path.</param>
/// <param name="MimeType">The type detected from the content.</param>
/// <param name="Size">The length in bytes.</param>
/// <param name="FileClass">The class of the file that is being created.</param>
public sealed record SpoFileScanContext(string FileName, string MimeType, long Size, Type FileClass);
