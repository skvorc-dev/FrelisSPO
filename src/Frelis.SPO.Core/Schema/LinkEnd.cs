namespace Frelis.SPO.Core.Schema;

/// <summary>A link table seen from one of its two collections (D-83): the column of the collection's owner and the column of its items.</summary>
/// <param name="Link">The link table.</param>
/// <param name="OwnerColumn">The column that holds the <c>Id</c> of the object whose collection it is.</param>
/// <param name="ItemColumn">The column that holds the <c>Id</c> of an object in the collection.</param>
internal sealed record LinkEnd(SchemaLink Link, string OwnerColumn, string ItemColumn);
