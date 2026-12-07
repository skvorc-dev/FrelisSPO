namespace Frelis.SPO.Abstractions.Query;

/// <summary>What one output column of a grouped query holds (G-01, D-66).</summary>
public enum SpoGroupFunction
{
    /// <summary>A grouping key column, as stored.</summary>
    Key,

    /// <summary>The number of rows in the group.</summary>
    Count,

    /// <summary>The sum of the non-null values of a column; null when there are none.</summary>
    Sum,

    /// <summary>The smallest non-null value of a column; null when there are none.</summary>
    Min,

    /// <summary>The largest non-null value of a column; null when there are none.</summary>
    Max,

    /// <summary>The mean of the non-null values of a column; null when there are none.</summary>
    Average,
}
