namespace Frelis.SPO.Core.Diagnostics;

/// <summary>A provider connection whose statements can be traced. The model sets the scope when it opens the connection (P1.F5.9).</summary>
internal interface ISpoTracedConnection
{
    /// <summary>The trace of this connection; null when the model has no trace, and then a statement costs one null check.</summary>
    SpoTraceScope? Trace { get; set; }
}
