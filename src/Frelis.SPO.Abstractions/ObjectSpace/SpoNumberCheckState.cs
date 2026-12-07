namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What <c>CheckNumbers</c> found for one series of a sequential property (D-87).</summary>
public enum SpoNumberCheckState
{
    /// <summary>The series has numbers and no counter yet: not an error. Its counter starts behind the highest stored number at the first save.</summary>
    StartsOnFirstUse,

    /// <summary>The counter is at or below the highest stored number: the next save of the series would take a number that is in use.</summary>
    Behind,

    /// <summary>The counter was behind and this call raised it past the highest stored number.</summary>
    Repaired,
}
