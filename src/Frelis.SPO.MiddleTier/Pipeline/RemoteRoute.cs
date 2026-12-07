namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>The routes of protocol version 1 (D-164).</summary>
internal enum RemoteRoute
{
    Session,
    Read,
    Scalar,
    Commit,
    Outcome,
    Permissions,
    Action,
    File,
    Upload,
}
