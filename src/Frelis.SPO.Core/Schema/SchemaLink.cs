using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Schema;

/// <summary>
/// The generated link table of a many-to-many association (D-83, card P1.F5c.6): two collections with one association name, one on
/// each class. A row holds the <c>Id</c> of an object of each class; the pair is the primary key.
/// </summary>
/// <param name="AssociationName">The association name both ends carry; the migration snapshot names the table by it.</param>
/// <param name="Table">The link table: two columns, the pair as primary key, one foreign key per column.</param>
/// <param name="First">The end class whose name sorts first (ordinal), so the column order never depends on registration order.</param>
/// <param name="FirstEnd">The collection of <paramref name="First"/>.</param>
/// <param name="FirstColumn">The column that holds the <c>Id</c> of the <paramref name="First"/> object.</param>
/// <param name="Second">The other end class.</param>
/// <param name="SecondEnd">The collection of <paramref name="Second"/>.</param>
/// <param name="SecondColumn">The column that holds the <c>Id</c> of the <paramref name="Second"/> object.</param>
internal sealed record SchemaLink(
    string AssociationName, SchemaTable Table, EntityMetadata First, AssociationMetadata FirstEnd, string FirstColumn,
    EntityMetadata Second, AssociationMetadata SecondEnd, string SecondColumn);
