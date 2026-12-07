using Frelis.SPO.Abstractions.Providers;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>Opens the connection of an ObjectSpace at its first database call (P1.F9.1b): the connection with the schema checked.</summary>
/// <remarks>A data layer implements it: it opens on the call's path, activates the layer on the first open and checks the schema as the model does.</remarks>
internal interface ISpoConnectionOpener
{
    /// <summary>Opens a connection, activating the layer first if needed, on the sync path.</summary>
    ISpoConnection Open();

    /// <summary>Opens a connection, activating the layer first if needed, without blocking.</summary>
    ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken);

    /// <summary>Called once when the ObjectSpace is disposed: a layer resolved at run time counts its open ObjectSpaces (card P1.F10.13).</summary>
    void Release()
    {
    }
}
