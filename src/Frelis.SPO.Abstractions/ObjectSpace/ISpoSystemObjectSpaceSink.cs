namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// Is told each time a system ObjectSpace is created (D-166, card P1.F10.20; experimental, D-64), for example to write an audit line.
/// </summary>
/// <remarks>
/// Registered with <c>SpoDataLayerOptions.UseSystemObjectSpaceSink</c>. Called once per successful <c>CreateSystemObjectSpace</c>,
/// after every check passed and the ObjectSpace exists; never for a refusal (<c>SPO1131</c>, <c>SPO1171</c>, an invalid reason, a
/// missing tenant). With several sinks, they run in the order registered. A sink that throws fails the creation with its own
/// exception: the new ObjectSpace is disposed, so none leaks, and the sinks after it are not called. A sink must not call the
/// ObjectSpace.
/// </remarks>
public interface ISpoSystemObjectSpaceSink
{
    /// <summary>A system ObjectSpace was created.</summary>
    /// <param name="creation">The data layer, the kind of scope and the reason; never an id or a value.</param>
    void SystemObjectSpaceCreated(SpoSystemObjectSpaceCreation creation);
}
