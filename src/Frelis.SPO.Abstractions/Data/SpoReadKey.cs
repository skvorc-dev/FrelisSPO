using System.ComponentModel;

namespace Frelis.SPO.Abstractions.Data;

/// <summary>Reads only the key (slot 0) of the current row and whether the row is soft-deleted, before any object is created (D-107).</summary>
/// <param name="reader">The row, bound to the entity's table.</param>
/// <param name="isDeleted">Whether the row is soft-deleted; always false for an entity without a soft-delete column.</param>
/// <returns>The key.</returns>
/// <remarks>Bound by generated metadata to the entity's generated <c>ReadKey</c>; Core calls it. Hidden and experimental like <see cref="ISpoRowReader"/>.</remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate object SpoReadKey(ISpoRowReader reader, out bool isDeleted);
