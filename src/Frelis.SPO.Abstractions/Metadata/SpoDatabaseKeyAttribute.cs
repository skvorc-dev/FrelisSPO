namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Declares that the database generates the <c>Id</c> of an entity class at insert (identity, serial or autoincrement; D-135).</summary>
/// <remarks>
/// <para>
/// The key type of the class must be <c>int</c> or <c>long</c> (SPO0182). In an inheritance hierarchy it is declared on the root and holds
/// for every class of it (SPO0079 on a derived class). Created schemas declare the column as generated, and <c>CheckOnly</c> reports a key
/// column of an existing database that is not generated.
/// </para>
/// <para>
/// Experimental (D-64). A new object has <c>Id == 0</c> until the commit that inserts it: the insert reads the key back, <c>OnSaving</c>
/// and <c>OnSavingServer</c> see 0, and <c>OnSaved</c> sees the key; <c>PropertyChanged</c> for <c>Id</c> is raised once, behind the commit.
/// When the commit fails or rolls back the object has <c>Id == 0</c> again and the next commit inserts it with a new key, so the numbers
/// have gaps; use <see cref="SpoSequentialAttribute"/> for numbers without gaps. The application never gives the key (SPO1495), and
/// <c>GetObjectByKey</c> with 0 finds nothing. A reference to a new object holds the object, and its row is written after the object's; an
/// optional reference of a cycle is set behind the inserts, and a cycle of required references is refused (SPO1500). Inside a transaction
/// block an inner commit gives the key and a rollback takes it back. The target has to be inserted by the same commit or earlier (SPO1501).
/// A nested ObjectSpace refuses creation (SPO1498). A middle-tier client receives the key after a readable insert commits.
/// SQLite, PostgreSQL and SQL Server support generated keys on new tables. SQLite refuses them in tenant mode (SPO1492).
/// Migration scaffolding can create a generated key on a new table. Changing an existing key's generation is provider-dependent.
/// The value is read at compile time, never by reflection at runtime.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoDatabaseKeyAttribute : Attribute;
