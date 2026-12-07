namespace Frelis.SPO.Core.Model;

/// <summary>
/// The replay-equals-create check an application runs in its own tests (migrations.md, Fresh installs; MG-08).
/// </summary>
/// <remarks>
/// It is a static class, not a method on <see cref="SpoModel"/>, because it is an assertion for tests and CI, not something the running
/// application does: it keeps the model's surface unchanged and reads as a check in a test. Experimental (D-64).
/// </remarks>
public static class SpoMigrationVerifier
{
    /// <summary>
    /// Replays every migration of the model on an empty database, in order, then checks the structure against the model with the same rules
    /// as <c>CheckOnly</c>. Passing means that migrations build the schema a fresh install creates.
    /// </summary>
    /// <param name="model">The model with its migrations registered.</param>
    /// <param name="connectionString">The provider's connection string to an empty database, or null for a provider that owns its connection source.</param>
    /// <exception cref="Frelis.SPO.Abstractions.Schema.SpoSchemaMismatchException">The result differs from the model; every difference is listed in <c>Differences</c> (SPO1004). The database is left as it was before the replay.</exception>
    /// <exception cref="Frelis.SPO.Abstractions.Migrations.SpoMigrationRunException">A migration failed (SPO1056), and the message names it.</exception>
    /// <exception cref="InvalidOperationException">The database is not empty, or a stream declares a squash point (its earlier migrations are not in the model, so the replay cannot start from empty).</exception>
    /// <remarks>
    /// The check compares the same things <c>CheckOnly</c> compares: columns with their type and nullability, and the primary key. Foreign
    /// keys are not compared, so a PostgreSQL foreign key that a migration creates as deferrable does not count as a difference.
    /// </remarks>
    public static void ReplayMatchesModel(SpoModel model, string? connectionString = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        model.ReplayMigrations(connectionString);
    }
}
