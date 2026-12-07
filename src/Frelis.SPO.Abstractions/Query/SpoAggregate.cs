namespace Frelis.SPO.Abstractions.Query;

/// <summary>An aggregate over one column of the rows a query selects (D-32).</summary>
public enum SpoAggregate
{
    /// <summary>The sum of the non-null values; null when there are none.</summary>
    Sum,

    /// <summary>The smallest non-null value; null when there are none.</summary>
    Min,

    /// <summary>The largest non-null value; null when there are none.</summary>
    Max,

    /// <summary>The mean of the non-null values as a double; null when there are none.</summary>
    Average,
}
