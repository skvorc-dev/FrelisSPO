namespace Frelis.SPO.Core.Model;

/// <summary>Marks a provider whose timestamp type keeps microseconds (PostgreSQL <c>timestamptz</c>, D-61), so generated times are cut to the microsecond.</summary>
/// <remarks>Internal: providers reach it through <c>InternalsVisibleTo</c>; it is not part of the public API.</remarks>
internal interface IMicrosecondTimestamps;
