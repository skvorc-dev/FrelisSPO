namespace Frelis.SPO.Core.Model;

/// <summary>
/// An exception of the security package as the middle tier sees it: its stable code and nothing else. Neither the middle tier nor Core references
/// that package, so the server maps the few codes it sends to a client through this.
/// </summary>
internal interface ISpoWireSecurityFailure
{
    /// <summary>The stable error code.</summary>
    string Code { get; }
}
