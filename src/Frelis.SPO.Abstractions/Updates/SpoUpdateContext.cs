using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Abstractions.Updates;

/// <summary>What an update script or seeder gets (D-187): its module, the database version of the module, the unit and the ObjectSpace.</summary>
/// <remarks>
/// The ObjectSpace is a system ObjectSpace on the transaction of the script. In phase <see cref="SpoUpdatePhase.BeforeSchema"/> the
/// database still has its old structure, so entity operations on a changed table fail: use the ObjectSpace's <c>ExecuteSql</c>
/// with the old names. Raw SQL is a trust boundary; values are always parameters. Experimental (D-64).
/// </remarks>
public sealed class SpoUpdateContext
{
    internal SpoUpdateContext(string module, long databaseVersion, long versionAtStart, SpoUpdatePhase? phase, SpoUpdateUnit unit, ISpoObjectSpace objectSpace, string applicationVersion)
    {
        Module = module;
        DatabaseVersion = databaseVersion;
        VersionAtStart = versionAtStart;
        Phase = phase;
        TenantId = unit.TenantId;
        CompanyId = unit.CompanyId;
        ObjectSpace = objectSpace;
        ApplicationVersion = applicationVersion;
    }

    /// <summary>The module's migration stream id.</summary>
    public string Module { get; }

    /// <summary>The newest migration version of the module's stream in the database right now; 0 when the stream has no row yet.</summary>
    public long DatabaseVersion { get; }

    /// <summary>The newest migration version of the stream when this update started, before any of its migrations; 0 for a new stream.</summary>
    public long VersionAtStart { get; }

    /// <summary>The phase of the running script, or null for a seeder.</summary>
    public SpoUpdatePhase? Phase { get; }

    /// <summary>The tenant this run is for, or null without tenant mode.</summary>
    public Guid? TenantId { get; }

    /// <summary>The company this run is for, or null without company mode.</summary>
    public Guid? CompanyId { get; }

    /// <summary>The application version recorded with the run.</summary>
    public string ApplicationVersion { get; }

    /// <summary>The system ObjectSpace of the transaction; the script changes data through it, and its changes commit with the run record.</summary>
    public ISpoObjectSpace ObjectSpace { get; }
}
