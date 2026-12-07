namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Marks a persistent <see cref="int"/> or <see cref="long"/> property as a gap-free sequential number (D-87).</summary>
/// <remarks>
/// <para>The property is an <see cref="int"/>, a <see cref="long"/> or the nullable form of one. Unassigned is <c>0</c> or
/// <see langword="null"/>; assigned numbers start at 1. Several properties of one class may be sequential.</para>
/// <para><see cref="SeriesBy"/> splits the numbers into series; <see cref="AssignWhen"/> says when an object gets its number.
/// The values are read at compile time, never by reflection at run time.</para>
/// <para>The commit assigns the number inside its transaction, behind the row locks of the server hooks and in front of
/// <c>OnSavingServer</c>, so a server hook can read it. A number that is set is kept as it is. The first use of a series goes on
/// behind the highest number stored in the table. Savers of one series wait for each other until the transaction ends: that is
/// the price of numbers without a gap.</para>
/// <para>The number is the save's: a number the application sets or changes fails the commit (SPO1124), and so does a changed
/// series field once the number is assigned (SPO1125). A commit that fails takes its numbers off the objects again and leaves
/// no gap. A hard delete leaves its number unused; use soft delete where no number may be lost.</para>
/// <para>The administrative calls are on the ObjectSpace: <c>SetNextNumber</c> starts a series at a number,
/// <c>AcceptSuppliedNumbers</c> lets an import bring its numbers, <c>CheckNumbers</c> compares the counters with the stored
/// numbers and repairs them. Experimental (D-64).</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class SpoSequentialAttribute : Attribute
{
    /// <summary>The most properties <see cref="SeriesBy"/> can name.</summary>
    public const int MaxSeriesFields = 4;

    /// <summary>
    /// The names of the properties whose values make up a series: zero to four stored, non-nullable fields of the same class.
    /// Without any, the class has one series. Use <c>nameof</c>.
    /// </summary>
    /// <remarks>A series field is a <see cref="string"/>, <see cref="bool"/>, <see cref="int"/>, <see cref="long"/>, <see cref="Guid"/>, <see cref="DateOnly"/> or an enum.</remarks>
    public string[]? SeriesBy { get; set; }

    /// <summary>
    /// The name of a <see cref="bool"/> property of the class that says whether the object gets its number now; without it the
    /// number is assigned when the object is inserted. The property need not be stored. Use <c>nameof</c>.
    /// </summary>
    public string? AssignWhen { get; set; }
}
