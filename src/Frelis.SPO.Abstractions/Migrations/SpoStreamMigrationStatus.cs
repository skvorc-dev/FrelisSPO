namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>The migration state of one stream in one database.</summary>
/// <param name="Stream">The stream ID.</param>
/// <param name="CurrentVersion">The newest version recorded in the history, or null if the stream has no row.</param>
/// <param name="LatestVersion">The newest version the application knows for the stream.</param>
/// <param name="PendingCount">How many migrations of the stream <c>Migrate</c> would apply.</param>
public sealed record SpoStreamMigrationStatus(string Stream, long? CurrentVersion, long LatestVersion, int PendingCount);
