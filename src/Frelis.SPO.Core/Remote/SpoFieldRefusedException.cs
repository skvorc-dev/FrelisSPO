using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Remote;

/// <summary>
/// Thrown when a change set sets a field the server sets, or one the caller may not write (SPO1218, D-164 "Change set and answer"): the key of a
/// saved row, a sequential number or a frozen series field, an audit time or "by" column, the version, a soft-delete field, the tenant, the
/// company or the type column, or a field the field access does not grant for write.
/// </summary>
/// <remarks>
/// Internal for now, like <see cref="SpoWireException"/>: the server maps it to the error envelope with the entity id and the field number. Raised
/// before anything is written; the message names the entry, the entity and the field number, never a value.
/// </remarks>
internal sealed class SpoFieldRefusedException : Exception
{
    /// <summary>A change set sets a field the server sets or the caller may not write.</summary>
    public const string ErrorCode = "SPO1218";

    public SpoFieldRefusedException(int index, Guid entity, string entityName, int field)
        : base(CoreMessages.RemoteFieldRefused(index, field, entityName))
    {
        Index = index;
        Entity = entity;
        Field = field;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The index of the entry in the change set.</summary>
    public int Index { get; }

    /// <summary>The entity id the entry names.</summary>
    public Guid Entity { get; }

    /// <summary>The field number that was refused.</summary>
    public int Field { get; }
}
