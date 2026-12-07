namespace Frelis.SPO.Core.Schema;

/// <summary>
/// The number that names the hidden keyed-hash column of a searchable protected field in a migration snapshot (D-93, card P1.F16.5): the field's own number
/// plus two million, so a rename of the property is a column rename of both columns.
/// </summary>
/// <remarks>User field numbers are below 1 000 000 and the framework's up to 1 000 015; the numbers of complex value type members start at 2^30. The result is always in between.</remarks>
internal static class SearchNumbers
{
    private const int Offset = 2_000_000;

    public static int Of(int protectedFieldNumber) => Offset + protectedFieldNumber;
}
