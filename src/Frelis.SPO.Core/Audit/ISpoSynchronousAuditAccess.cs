using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.Audit;

/// <summary>Lets the built-in audit access adapter make its decision through the synchronous security path.</summary>
internal interface ISpoSynchronousAuditAccess
{
    bool IsAllowed(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken);
}
