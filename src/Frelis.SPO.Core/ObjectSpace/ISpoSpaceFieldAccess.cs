using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>A field access that also gets the ObjectSpace it decides for (card P1.F14.6); the internal twin of <see cref="ISpoFieldAccess"/>, as <see cref="ISpoSpaceQueryFilter"/> is for filters.</summary>
internal interface ISpoSpaceFieldAccess : ISpoFieldAccess
{
    /// <summary>Whether <paramref name="context"/> may read or write <paramref name="field"/> of <paramref name="type"/>, as the ObjectSpace knows it.</summary>
    SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context, ISpoObjectSpace space);
}
