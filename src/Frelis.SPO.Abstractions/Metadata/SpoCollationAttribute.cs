namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Declares how the database compares and sorts the text of one <see cref="string"/> property (D-154).</summary>
/// <remarks>
/// <para>The column gets a FrankenSPO collation: <see cref="Unicode"/> for the general Unicode order, or a culture name such as
/// <c>hr-HR</c> for that language's alphabet (Croatian: <c>c &lt; č &lt; ć</c>, <c>d &lt; dž &lt; đ</c>, <c>s &lt; š</c>,
/// <c>z &lt; ž</c>). Equality, <c>ORDER BY</c> and the indexes of the column follow it. With <see cref="IgnoreCase"/> two texts that
/// differ only in case are equal, so a unique index refuses <c>čokolada</c> after <c>ČOKOLADA</c>. Texts the order cannot tell apart
/// are ordered by code point, so the order is total and the same on every run and machine with the same ICU version.</para>
/// <para>On SQLite FrankenSPO registers the collations on every connection it opens; on PostgreSQL it creates them as ICU collations of the
/// schema (nondeterministic when ignoring case); on SQL Server the column gets a Windows collation such as <c>Croatian_100_CI_AS_SC</c>,
/// from a fixed list of cultures (another is refused, <c>SPO1237</c>). A model that declares one on another provider is refused at
/// activation (<c>SPO1233</c>); so is an unknown culture, or any collation in a process with invariant
/// globalization (<c>SPO1232</c>): it would sort by code point and break the indexes, so it fails closed. String matches
/// (<c>StartsWith</c>, <c>EndsWith</c>, <c>Contains</c>) do not follow the collation. Accent-insensitive comparison is not offered.</para>
/// <para>The value is read at compile time, never by reflection at run time. Experimental (D-64).</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoCollationAttribute : Attribute
{
    /// <summary>The name of the general Unicode order, which belongs to no one language.</summary>
    public const string Unicode = "unicode";

    /// <summary>Declares the collation.</summary>
    /// <param name="name"><see cref="Unicode"/>, or the name of a culture such as <c>hr-HR</c>.</param>
    public SpoCollationAttribute(string name) => Name = name;

    /// <summary><see cref="Unicode"/>, or the name of a culture, as written.</summary>
    public string Name { get; }

    /// <summary>Whether two texts that differ only in case are equal. False by default.</summary>
    public bool IgnoreCase { get; init; }
}
