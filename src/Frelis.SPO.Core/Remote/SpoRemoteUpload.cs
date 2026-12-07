namespace Frelis.SPO.Core.Remote;

/// <summary>What a client says about the content it uploads on the <c>upload</c> route (D-90, card P1.F5d.10); the content follows it in the body.</summary>
/// <remarks>All of it is a claim: the server reads, counts, hashes, types and scans the content itself.</remarks>
internal sealed record SpoRemoteUploadRequest
{
    /// <summary>The most bytes this part of an upload body may take.</summary>
    public const int MaxLength = 4096;

    public required Guid Entity { get; init; }

    public required string FileName { get; init; }

    public string? MimeType { get; init; }
}

/// <summary>The answer of the <c>upload</c> route: the token a commit claims the content with, and what the server found the content to be.</summary>
internal sealed record SpoRemoteUploadAnswer
{
    public required Guid Upload { get; init; }

    public required long Size { get; init; }

    public required byte[] Sha256 { get; init; }

    public required string MimeType { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }
}
