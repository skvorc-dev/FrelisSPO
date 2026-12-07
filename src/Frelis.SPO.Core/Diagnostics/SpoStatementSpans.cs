namespace Frelis.SPO.Core.Diagnostics;

/// <summary>Whether each statement FrankenSPO runs gets its own span, a child of the operation's span (card P1.F23.2).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoStatementSpans
{
    /// <summary>The default: statement spans for SQLite, whose driver emits none, and none for PostgreSQL and SQL Server, whose drivers emit their own, so spans are not doubled.</summary>
    Auto = 0,

    /// <summary>A statement span for every statement, whatever the provider.</summary>
    On = 1,

    /// <summary>No statement spans; the operation spans remain.</summary>
    Off = 2,
}
