namespace Frelis.SPO.Security;

/// <summary>What a rule grants on a class of rows, or a member grant on one field (D-89, card P1.F14.4).</summary>
/// <remarks>
/// <para>Experimental (D-64). The values are stored as a bit set in <c>spo_access_rule</c> and <c>spo_member_grant</c>, so a member never changes its number.
/// A rule only grants; there are no deny rules. A member grant uses <see cref="Read"/> and <see cref="Write"/> only.</para>
/// <para>What it does not do: it names the operations; evaluating them for queries and writes comes with cards P1.F14.5 to P1.F14.7.</para>
/// </remarks>
[Flags]
public enum SpoOperations
{
    /// <summary>No operation; never a valid grant.</summary>
    None = 0,

    /// <summary>Read rows of the class.</summary>
    Read = 1,

    /// <summary>Insert new rows.</summary>
    Create = 2,

    /// <summary>Change existing rows.</summary>
    Write = 4,

    /// <summary>Delete rows (soft delete where the class keeps it).</summary>
    Delete = 8,

    /// <summary>Make a soft-deleted row live again.</summary>
    Restore = 16,

    /// <summary>Remove the row of a soft-deleted object for real.</summary>
    Purge = 32,

    /// <summary>Follow a reference to a row of the class.</summary>
    Navigate = 64,

    /// <summary>Every operation above.</summary>
    All = Read | Create | Write | Delete | Restore | Purge | Navigate,
}
