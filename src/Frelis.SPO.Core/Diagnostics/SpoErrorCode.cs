using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Diagnostics;

/// <summary>FrankenSPO's stable code of an exception, for the trace: the code and nothing else of the exception.</summary>
internal static class SpoErrorCode
{
    /// <summary>The code, or null for an exception that is not FrankenSPO's own or carries none (a driver exception is never looked into).</summary>
    public static string? Of(Exception exception) => exception switch
    {
        SpoObjectSpaceException e => e.Code,
        SpoObjectStateException e => e.Code,
        SpoConstraintViolationException e => e.Code,
        SpoTransientLockException e => e.Code,
        SpoLockConflictException e => e.Code,
        SpoTransientException e => e.Code,
        SpoCiphertextInvalidException e => e.Code,
        SpoTenantKeyUnavailableException e => e.Code,
        SpoTenantKeyMismatchException e => e.Code,
        SpoKeyUnknownException e => e.Code,
        SpoContentErasedException e => e.Code,
        SpoAccessDeniedException e => e.Code,
        SpoFieldNotGrantedException e => e.Code,
        SpoSchemaMismatchException e => e.Code,
        SpoExecutionContextException e => e.Code,
        SpoValueException e => e.Code,
        SpoApplicationConnectionException e => e.Code,
        ObjectSpace.SpoNestedConflictException e => e.Code,
        _ => null,
    };
}
