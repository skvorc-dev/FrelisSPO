using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Remote;

/// <summary>The provider stub of a client model (D-164): it enforces nothing and opens nothing; the server's own provider does both.</summary>
/// <remarks>
/// A client model is the same metadata bound to this stub, so it checks nothing a provider would limit (identifier length, parameters per
/// command) and carries no dialect. It claims every capability and both migration switches only so that binding the model succeeds: whether
/// the real database can enforce them is the server's check at its own startup. Opening a connection through it is refused (SPO1216).
/// </remarks>
internal sealed class SpoRemoteProvider : ISpoProvider, ITenantSwitchProvider, ICompanySwitchProvider, Frelis.SPO.Core.Data.IDatabaseKeyProvider, Frelis.SPO.Core.Data.ILegacyColumnProvider, Frelis.SPO.Core.Data.IDatabaseValueProvider
{
    public static SpoRemoteProvider Instance { get; } = new();

    public bool GeneratesKeyInTenantMode => true;

    private SpoRemoteProvider()
    {
    }

    public string Name => "remote";

    public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>(Enum.GetValues<SpoCapability>());

    // Never stricter than the server: the client sends no SQL, so these limits are the server's business.
    public int MaxIdentifierLength => 1024;

    public int MaxParameters => int.MaxValue;

    public bool HasConnectionSource => true;

    public ISpoConnection Open() => throw NoDatabase();

    public ISpoConnection Open(string connectionString) => throw NoDatabase();

    public ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken) => throw NoDatabase();

    public ValueTask<ISpoConnection> OpenAsync(string connectionString, CancellationToken cancellationToken) => throw NoDatabase();

    internal static SpoObjectSpaceException NoDatabase() =>
        new(SpoObjectSpaceException.RemoteRefused, CoreMessages.RemoteModelHasNoDatabase);
}
