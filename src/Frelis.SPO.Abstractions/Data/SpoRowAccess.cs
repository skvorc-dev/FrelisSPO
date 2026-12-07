using System.Collections.ObjectModel;
using System.ComponentModel;

namespace Frelis.SPO.Abstractions.Data;

/// <summary>The generated typed row code of one entity, bound through delegates so Core reaches it without reflection (D-107).</summary>
/// <remarks>
/// <para>
/// Created by the source generator inside the entity class, so the delegates can call its <c>ReadKey</c>, <c>ReadOwn</c> and
/// <c>WriteOwn</c> even where they are private (a sealed class); the entity gains no public member for it. Hand-written metadata has none,
/// and Core then reads and writes the entity through the boxed property delegates.
/// </para>
/// <para>Hidden and experimental like <see cref="ISpoRowReader"/> and <see cref="ISpoRowWriter"/>; it is not meant to be called by applications.</para>
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SpoRowAccess
{
    /// <summary>Creates the binding.</summary>
    /// <param name="readKey">Reads the key and the soft-delete flag of the current row.</param>
    /// <param name="read">Reads every slot of the current row into an instance; Core calls it while the instance is loading.</param>
    /// <param name="write">Writes the instance's slots; the flag is true for the changed slots only (an update), false for every slot (an insert).</param>
    /// <param name="slots">The slot of each persistent property, in the order of the entity metadata's properties; -1 for a property without one.</param>
    public SpoRowAccess(SpoReadKey readKey, Action<object, ISpoRowReader> read, Action<object, ISpoRowWriter, bool> write, IEnumerable<int> slots)
    {
        ArgumentNullException.ThrowIfNull(readKey);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(slots);
        ReadKey = readKey;
        Read = read;
        Write = write;
        Slots = new ReadOnlyCollection<int>(slots.ToArray());
    }

    /// <summary>Reads the key and the soft-delete flag of the current row, before any instance is created.</summary>
    public SpoReadKey ReadKey { get; }

    /// <summary>Reads every slot of the current row into an instance (the base levels' slots, then the class's own).</summary>
    public Action<object, ISpoRowReader> Read { get; }

    /// <summary>Writes the instance's slots in slot order: all of them (an insert), or only those whose change bit is set (an update).</summary>
    public Action<object, ISpoRowWriter, bool> Write { get; }

    /// <summary>The slot of each persistent property, in the order of the entity metadata's properties; -1 for a property without one.</summary>
    public IReadOnlyList<int> Slots { get; }
}
