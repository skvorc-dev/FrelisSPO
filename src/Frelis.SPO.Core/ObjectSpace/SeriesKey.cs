using System.Globalization;
using System.Text;
using Frelis.SPO.Core.Data;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>The key of one series of a sequential property in the counter table (D-87, card P1.F8.2b).</summary>
/// <remarks>
/// <para>It is built from the <b>CLR values</b> of the series fields, never from their stored forms, so a change of a storage
/// format (an enum from integer to text, a Guid from bytes to text) does not move a series to another counter.</para>
/// <para>Form: for each value, in <c>SeriesBy</c> order, a type tag, the length of its text, a colon and the text. The length
/// makes the key unambiguous: no value can contain something that reads as the start of the next one.</para>
/// <list type="bullet">
/// <item><c>s</c>: a <see cref="string"/>, as it is (ordinal, case-sensitive).</item>
/// <item><c>i</c>: an <see cref="int"/>, a <see cref="long"/> or an enum by its underlying integer, in invariant digits.</item>
/// <item><c>b</c>: a <see cref="bool"/>, <c>0</c> or <c>1</c>.</item>
/// <item><c>g</c>: a <see cref="Guid"/>, lower-case with hyphens.</item>
/// <item><c>d</c>: a <see cref="DateOnly"/>, <c>yyyy-MM-dd</c>.</item>
/// </list>
/// <para>A class with one series has the empty key. The key is always passed to the database as a parameter.</para>
/// </remarks>
internal static class SeriesKey
{
    /// <summary>
    /// The longest key, in UTF-16 units. With the entity id and the field number it is the primary key of the counter table, and
    /// 440 characters keep that key inside the 900 bytes SQL Server allows a clustered key.
    /// </summary>
    public const int MaxLength = 440;

    /// <summary>
    /// The longest key in tenant mode (D-88, card P1.F10.3a): the 16 bytes of the tenant column lead the counter key, so 432 characters
    /// keep it inside SQL Server's 900 bytes. It applies on every provider, so a model behaves the same everywhere.
    /// </summary>
    public const int TenantMaxLength = 432;

    /// <summary>
    /// The longest key in company mode with tenant mode (D-157, card P1.F10.5a-3): the tenant and the company column, 32 bytes, lead the
    /// counter key, so 424 characters keep it inside SQL Server's 900 bytes. Company mode without tenant mode has 16 bytes in front, as
    /// tenant mode alone, and takes <see cref="TenantMaxLength"/>.
    /// </summary>
    public const int TenantCompanyMaxLength = 424;

    /// <summary>The longest key of a model with or without tenant mode and company mode.</summary>
    public static int MaxLengthFor(bool tenantMode, bool companyMode = false) =>
        tenantMode && companyMode ? TenantCompanyMaxLength : tenantMode || companyMode ? TenantMaxLength : MaxLength;

    /// <summary>Builds the key of the series with the given values.</summary>
    /// <param name="values">The values of the series fields, in declared order; none of them null.</param>
    /// <param name="table">The table of the entity, for the error.</param>
    /// <param name="column">The column of the sequential property, for the error.</param>
    /// <param name="maxLength">The longest key: <see cref="MaxLengthFor"/> of the model.</param>
    /// <exception cref="SpoValueException">The key is longer than <paramref name="maxLength"/> (<c>SPO1123</c>); the message names the table and the column, never a value.</exception>
    /// <exception cref="ArgumentException">A value is null or of a type a series cannot use.</exception>
    public static string Build(IReadOnlyList<object> values, string table, string column, int maxLength = MaxLength)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
            return string.Empty;
        var key = new StringBuilder();
        foreach (var value in values)
        {
            var (tag, text) = value switch
            {
                string s => ('s', s),
                bool b => ('b', b ? "1" : "0"),
                int i => ('i', i.ToString(CultureInfo.InvariantCulture)),
                long l => ('i', l.ToString(CultureInfo.InvariantCulture)),
                Enum e => ('i', Convert.ToInt64(e, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)),
                Guid g => ('g', g.ToString("D", CultureInfo.InvariantCulture)),
                DateOnly d => ('d', d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                _ => throw new ArgumentException("A series value is a string, bool, int, long, Guid, DateOnly or an enum.", nameof(values)),
            };
            key.Append(tag).Append(text.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(text);
            if (key.Length > maxLength)
                throw SpoValueException.SeriesKeyTooLong(table, column, maxLength);
        }
        return key.ToString();
    }
}
