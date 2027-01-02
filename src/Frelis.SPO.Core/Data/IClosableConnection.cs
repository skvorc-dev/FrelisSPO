namespace Frelis.SPO.Core.Data;

/// <summary>
/// A provider connection that can say, without asking the server, that its driver has closed it. A driver does so when a statement meets a
/// connection the server ended.
/// </summary>
internal interface IClosableConnection
{
    /// <summary>True when the driver connection is closed or broken; no statement can run on it any more.</summary>
    bool IsClosed { get; }
}
