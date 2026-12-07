namespace Frelis.SPO.Abstractions.Updates;

/// <summary>An update script that has not run yet in one database, as <c>GetMigrationStatus</c> lists it (D-187); nothing was run to find it.</summary>
/// <param name="Module">The module's stream id.</param>
/// <param name="Id">The script id.</param>
/// <param name="Description">The script's description.</param>
/// <param name="Phase">The phase.</param>
/// <param name="Order">The order within the module and phase.</param>
public sealed record SpoPendingUpdateScript(string Module, string Id, string Description, SpoUpdatePhase Phase, int Order);
