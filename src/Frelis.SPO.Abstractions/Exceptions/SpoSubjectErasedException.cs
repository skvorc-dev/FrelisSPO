using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when a commit attempts to write a personal, non-retained field of a row that belongs to an erased data subject (D-94, SPO1481).
/// </summary>
/// <remarks>
/// Erasure is final: a returning person must be created as a new row with a new key. Retained fields and unrelated fields remain writable.
/// The message names the entity, field, and subject entity, never any personal value or key text. Experimental (D-64).
/// </remarks>
public sealed class SpoSubjectErasedException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1481";

    internal SpoSubjectErasedException(string entity, string field, string subjectEntity)
        : base(AbstractionsMessages.SubjectErased(entity, field, subjectEntity))
    {
        Entity = entity;
        Field = field;
        SubjectEntity = subjectEntity;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The CLR name of the entity whose personal field was being written.</summary>
    public string Entity { get; }

    /// <summary>The CLR name of the personal, non-retained field.</summary>
    public string Field { get; }

    /// <summary>The CLR name of the erased data-subject entity.</summary>
    public string SubjectEntity { get; }
}
