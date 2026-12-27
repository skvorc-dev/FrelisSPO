using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Security;

/// <summary>
/// The package's own reads of the security tables through a committing ObjectSpace (card P1.F14.6): who may change security data, the role-name check, the
/// version row and the commit's re-check. They run without the context's query filters and field accesses, so the rules of a context never decide whether
/// the package can see the roles it judges that context by; the tenant and company scope stays.
/// </summary>
/// <remarks>
/// Only projections and the package's own sealed classes are read inside it, so no application hook runs without the filters. A row with a secret that
/// becomes a tracked object is read with <see cref="ElevateRows"/>, because the application can ask the ObjectSpace for its values. An ObjectSpace that is not
/// Core's (none exists today) is read as it is.
/// </remarks>
internal static class PackageReads
{
    /// <summary>Starts an elevated read of <paramref name="space"/>; dispose the result to end it.</summary>
    internal static SpoObjectSpace.Elevated Elevate(ISpoObjectSpace space) => space is SpoObjectSpace own ? own.Elevate() : default;

    /// <summary>Starts an elevated read that makes tracked objects: the fields the context may not read stay withheld in them.</summary>
    internal static SpoObjectSpace.Elevated ElevateRows(ISpoObjectSpace space) => space is SpoObjectSpace own ? own.ElevateRows() : default;

    /// <summary>Makes <paramref name="space"/> forget the answers of its seams, because newer knowledge of the context was installed (card P1.F14.6b).</summary>
    internal static void ForgetAnswers(ISpoObjectSpace space)
    {
        if (space is SpoObjectSpace own)
            own.ForgetSecurityAnswers();
    }
}
