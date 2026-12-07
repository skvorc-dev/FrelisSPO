using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.Schema;

/// <summary>
/// The number that names a column of a complex value type member in a migration snapshot (D-131, card P1.F2b.11): the pair (owner field number,
/// member field number) packed into one integer, so a rename of the property, the member or the value type is a column rename and every rule
/// that works on field numbers keeps working.
/// </summary>
/// <remarks>
/// The packed numbers start at 2^30, above every field number of an entity (user fields are below 1 000 000, the framework's up to 1 000 012),
/// and hold the owner in 20 bits and the member (1 to 999) in 10 bits, so the largest is 2^31 - 1.
/// </remarks>
internal static class ValueMemberNumbers
{
    private const int First = 1 << 30;
    private const int MemberBits = 10;

    public static int Of(int ownerNumber, int memberNumber) => First | (ownerNumber << MemberBits) | memberNumber;

    public static bool IsMember(int number) => number >= First;

    public static (int Owner, int Member) Split(int number) => ((number & (First - 1)) >> MemberBits, number & ((1 << MemberBits) - 1));
}
