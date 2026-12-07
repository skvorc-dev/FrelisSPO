namespace Frelis.SPO.Abstractions.Availability;

/// <summary>Whether the database of a data layer answers (D-185).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoAvailabilityState
{
    /// <summary>The last check or real call succeeded. A layer that is not watched stays here.</summary>
    Available = 0,

    /// <summary>A check or a real call failed and the monitor is retrying; the application is told before each try.</summary>
    Retrying = 1,

    /// <summary>Every retry failed. The monitor keeps checking at the normal interval, so the application comes back by itself.</summary>
    Unavailable = 2,
}
