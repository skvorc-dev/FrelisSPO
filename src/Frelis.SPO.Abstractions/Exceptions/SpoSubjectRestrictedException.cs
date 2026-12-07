using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when a commit or bulk write attempts to change a row in a restricted data subject's set (D-94, SPO1482).
/// </summary>
/// <remarks>
/// Processing restriction blocks all writes (updates, deletes, inserts, link changes, reverts, and bulk writes) touching the restricted
/// person's set, including on system ObjectSpaces unless an audited override (<see cref="ISpoPersonalData.OverrideRestriction"/>) is active.
/// Reads and exports remain allowed. The message names the entity, operation, and subject entity, never any personal value or key text.
/// Experimental (D-64).
/// </remarks>
public sealed class SpoSubjectRestrictedException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1482";

    internal SpoSubjectRestrictedException(string entity, SpoWriteOperation operation, string subjectEntity)
        : base(AbstractionsMessages.SubjectRestricted(entity, operation.ToString(), subjectEntity))
    {
        Entity = entity;
        Operation = operation;
        SubjectEntity = subjectEntity;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The CLR name of the entity being written.</summary>
    public string Entity { get; }

    /// <summary>The write operation that was refused.</summary>
    public SpoWriteOperation Operation { get; }

    /// <summary>The CLR name of the restricted data-subject entity.</summary>
    public string SubjectEntity { get; }
}
