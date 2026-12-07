using System.Collections.ObjectModel;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Immutable description of a complex value type (<see cref="SpoValueTypeAttribute"/>) as one property of an entity uses it (D-131, card P1.F2b.11).</summary>
/// <remarks>
/// Produced by the source generator. The members are <see cref="PropertyMetadata"/> entries with their own field numbers, which are unique within
/// the value type; their delegates are null until the value type is read and written (card P1.F2b.12). The owner's property takes one slot per
/// member: member <c>i</c> (in <see cref="Members"/> order, which is field-number order) has the slot of the owner's property plus <c>i</c>.
/// Experimental (D-64).
/// </remarks>
public sealed class ValueTypeMetadata
{
    /// <summary>The highest field number of a member; the migration snapshot names a member column by its owner's and its own number.</summary>
    public const int MaxMemberNumber = 999;

    /// <summary>Creates the description; the members are copied and ordered by field number.</summary>
    /// <param name="clrType">The value type itself, without the nullable wrapper.</param>
    /// <param name="members">The persistent members; at least one, with numbers from 1 to <see cref="MaxMemberNumber"/>, each once.</param>
    public ValueTypeMetadata(Type clrType, IEnumerable<PropertyMetadata> members)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        ArgumentNullException.ThrowIfNull(members);
        var ordered = members.OrderBy(static m => m.Number).ToArray();
        if (ordered.Length == 0)
            throw new ArgumentException("A value type needs at least one member.", nameof(members));
        for (var i = 0; i < ordered.Length; i++)
            if (ordered[i].Number > MaxMemberNumber || (i > 0 && ordered[i].Number == ordered[i - 1].Number))
                throw new ArgumentException("Member field numbers are unique and at most " + MaxMemberNumber + ".", nameof(members));
        ClrType = clrType;
        Members = new ReadOnlyCollection<PropertyMetadata>(ordered);
    }

    /// <summary>Creates a value from the values of its members in <see cref="Members"/> order (boxed, null for a null member); null on hand-written metadata.</summary>
    /// <remarks>Set by the generator. Used where a value is rebuilt as a whole (an original value, a rollback). Experimental (D-64).</remarks>
    public Func<object?[], object>? Create { get; init; }

    /// <summary>Splits a value into the values of its members in <see cref="Members"/> order (boxed); null on hand-written metadata.</summary>
    /// <remarks>Set by the generator. Experimental (D-64).</remarks>
    public Func<object, object?[]>? Split { get; init; }

    /// <summary>The value type, without the nullable wrapper.</summary>
    public Type ClrType { get; }

    /// <summary>The persistent members in field-number order.</summary>
    public IReadOnlyList<PropertyMetadata> Members { get; }
}
