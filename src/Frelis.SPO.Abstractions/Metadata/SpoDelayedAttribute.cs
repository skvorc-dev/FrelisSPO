namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks a persistent property whose value is left out of the default select list of its entity and loaded when it is first read (D-76, D-83).</summary>
/// <remarks>
/// <para>Meant for big values: a scan, a long text. A row that is read for any reason does not carry the column; the property reads as not loaded until the first
/// read loads it with one keyed statement for that object and property, or until <c>LoadDelayed</c> or <c>LoadDelayedAsync</c> loads it on purpose. After that it is
/// an ordinary property of the object.</para>
/// <para>Allowed on a generated <c>partial</c> <see cref="SpoFieldAttribute"/> property of a reference type (<see cref="string"/>, <c>byte[]</c>) or of a
/// nullable value type. Not on <c>Id</c>, a reference, a sequential number, a complex value type or a non-nullable value type: the default value of an unloaded
/// slot could be mistaken for data. A query may filter and sort on the column (in SQL) and a projection that selects it reads it. Writing the property without
/// reading it stores the new value and loads nothing; the old value stays unknown, so <c>GetOriginalValue</c> says so (SPO1450). The load still obeys field
/// access, the tenant and company filters, the read filter and the decryption of protected fields. Experimental (D-64).</para>
/// <para>Delayed properties of one class that share a <see cref="Group"/> load together: the first read of any of them, or <c>LoadDelayed</c> on
/// any of them, reads every one of the group that is not loaded yet with one statement (D-184, card P1.F5e.6).</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoDelayedAttribute : Attribute
{
    /// <summary>The name of the group the property loads with; null, the default, loads it alone.</summary>
    /// <remarks>
    /// Names are compared as written, within one class. A group needs at least two delayed properties (SPO0190), and its name is not empty
    /// (SPO0191). A write to one member loads nothing; a member the context may not read is left out of the load. Experimental (D-64, D-184).
    /// </remarks>
    public string? Group { get; set; }
}
