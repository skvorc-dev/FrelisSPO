using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when a field the execution context may not read is used (card P1.F10.9, SPO1169): its property is read on a loaded object, or a
/// query filters, sorts, groups, aggregates or projects over it.
/// </summary>
/// <remarks>The message names the entity class and the property, never a value. A query refused this way did not run.</remarks>
public sealed class SpoFieldNotGrantedException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1169";

    internal SpoFieldNotGrantedException(string entity, string property)
        : base(AbstractionsMessages.FieldNotGranted(entity, property))
    {
        Entity = entity;
        Property = property;
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The CLR name of the entity class.</summary>
    public string Entity { get; }

    /// <summary>The name of the property that is not granted.</summary>
    public string Property { get; }
}
