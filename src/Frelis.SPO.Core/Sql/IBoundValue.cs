namespace Frelis.SPO.Core.Sql;

/// <summary>A statement parameter a provider wraps with its column before it reaches the driver; diagnostics look at the value inside (card P1.F23.4).</summary>
internal interface IBoundValue
{
    /// <summary>The stored value the driver is given.</summary>
    object Value { get; }
}
