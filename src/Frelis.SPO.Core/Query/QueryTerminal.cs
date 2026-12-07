namespace Frelis.SPO.Core.Query;

/// <summary>What a query expression ends in: the rows themselves, one row, or a scalar.</summary>
internal enum QueryTerminal
{
    List,
    First,
    FirstOrDefault,
    Single,
    SingleOrDefault,
    Count,
    LongCount,
    Any,
    Sum,
    Min,
    Max,
    Average,
}
