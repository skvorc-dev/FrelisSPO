namespace Frelis.SPO.Abstractions.Entities;

/// <summary>The base for a read-only view row with a GUID identifier.</summary>
public abstract class SPOBaseView : SPOBaseView<Guid>
{
    /// <summary>Initializes the base of a view row.</summary>
    protected SPOBaseView() { }
}
