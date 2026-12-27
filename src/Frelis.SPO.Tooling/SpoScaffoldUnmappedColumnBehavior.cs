namespace Frelis.SPO.Tooling;

/// <summary>How source generation handles a column it cannot map.</summary>
public enum SpoScaffoldUnmappedColumnBehavior
{
    /// <summary>Skip the table when one of its columns cannot be mapped.</summary>
    SkipTable,

    /// <summary>Keep the table and leave a comment for each unmapped column.</summary>
    OmitColumn,
}
