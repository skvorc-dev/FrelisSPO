namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Declares the longest text a <see cref="string"/> property stores (D-130).</summary>
/// <remarks>
/// <para>On a persistent <see cref="string"/> property it bounds that property. On an entity class it bounds the class's
/// <see cref="string"/> <c>Id</c>; a reference to that class, and a link table column that holds its key, take the same length.</para>
/// <para>The length is counted as .NET counts it (<see cref="string.Length"/>, UTF-16 code units), which is never less than the
/// characters a database counts, so a value that passes always fits its column. A longer value fails the commit before the first
/// statement (<c>SPO1077</c>), naming the entity's table, the column and the limit, never the value. Where the database has a
/// bounded text type the column gets it (PostgreSQL <c>varchar(n)</c>, SQL Server <c>nvarchar(n)</c>); SQLite keeps <c>TEXT</c>.</para>
/// <para>It declares no minimum length and no other rule about the value. The value is read at compile time, never by reflection
/// at run time. Experimental (D-64).</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SpoMaxLengthAttribute : Attribute
{
    /// <summary>The largest length that can be declared.</summary>
    public const int Maximum = 1_073_741_823;

    /// <summary>Declares the length.</summary>
    /// <param name="length">The longest text, in UTF-16 code units; from 1 to <see cref="Maximum"/>.</param>
    public SpoMaxLengthAttribute(int length) => Length = length;

    /// <summary>The longest text, in UTF-16 code units.</summary>
    public int Length { get; }
}
