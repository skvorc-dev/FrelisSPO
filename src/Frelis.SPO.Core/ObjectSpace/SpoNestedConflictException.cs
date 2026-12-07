using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>Thrown when a nested ObjectSpace cannot commit into its parent (D-82, card P1.F5b.2b).</summary>
/// <remarks>
/// <para>
/// <b>Nothing was merged</b>: every object of the child was checked first, and <see cref="Conflicts"/> holds every problem, not only the
/// first. The child keeps its changes. A conflict about a changed or deleted object stays for this child: take the objects again in a new
/// child and make the changes there.
/// </para>
/// <para>The message names the number of conflicts and the first one's entity, property and kind, never values. Experimental (D-64).</para>
/// </remarks>
public sealed class SpoNestedConflictException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1315";

    internal SpoNestedConflictException(IReadOnlyList<SpoNestedConflict> conflicts, string entity)
        : base(CoreMessages.NestedCommitConflict(
            conflicts.Count, conflicts[0].PropertyName is { } property ? entity + "." + property : entity, conflicts[0].Kind.ToString()))
    {
        Conflicts = conflicts;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>Every conflict of the commit, in the order the child's objects were checked; never empty.</summary>
    public IReadOnlyList<SpoNestedConflict> Conflicts { get; }
}
