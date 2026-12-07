namespace Frelis.SPO.MiddleTier;

/// <summary>The operations a middle-tier server allows on an exposed entity (D-164, card P1.F26.7).</summary>
/// <remarks>
/// Experimental (D-64). Checked for every entity a request touches or returns. Restoring a soft-deleted row and changing a many-to-many
/// link count as <see cref="Update"/>.
/// </remarks>
[Flags]
public enum SpoRemoteAccess
{
    /// <summary>Nothing; not a valid value for <see cref="SpoMiddleTierOptions.Expose{T}(SpoRemoteAccess)"/>.</summary>
    None = 0,

    /// <summary>Get, query, load, refresh, count and aggregates.</summary>
    Read = 1,

    /// <summary>Insert new rows.</summary>
    Create = 2,

    /// <summary>Change saved rows, restore soft-deleted ones, and change links.</summary>
    Update = 4,

    /// <summary>Delete rows, soft or hard as the model declares.</summary>
    Delete = 8,

    /// <summary>
    /// Substring search (<c>Contains</c>, <c>EndsWith</c>) on this entity's string fields (card P1.F26.18, D-173). Not part of <see cref="All"/>:
    /// a match with a leading wildcard scans every row, so it is an opt-in per entity, together with <see cref="Read"/>.
    /// </summary>
    /// <remarks>
    /// Checked on the entity that declares the searched field, also when it is reached through a reference or a collection condition, and on every
    /// class below it. A term shorter than <see cref="SpoMiddleTierOptions.MinSearchTermLength"/> is still refused, and a filter may hold at most
    /// <see cref="SpoMiddleTierOptions.MaxSearchClauses"/> such matches. <c>StartsWith</c> needs no flag.
    /// </remarks>
    Search = 16,

    /// <summary>Every operation except <see cref="Search"/>.</summary>
    All = Read | Create | Update | Delete,
}
