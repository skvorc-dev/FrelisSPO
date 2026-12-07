namespace Frelis.SPO.Core.Remote;

/// <summary>The body of the <c>file</c> route: the stored file whose content the client asks for, by the id of its class and of its row (D-90, card P1.F5d.10).</summary>
/// <remarks>The client names no owner: the server finds it from the row and gives the content only to a caller who may read it.</remarks>
internal sealed record SpoRemoteFileRequest
{
    public required Guid Entity { get; init; }

    public required Guid Id { get; init; }
}
