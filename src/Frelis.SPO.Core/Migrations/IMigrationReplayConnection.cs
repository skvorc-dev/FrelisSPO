using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Implemented by a provider's connection that can replay the migrations on an empty database (MG-08); Core finds it with a type test.</summary>
internal interface IMigrationReplayConnection
{
    /// <summary>
    /// Applies every migration of the model, in order, to the empty database, then checks the structure against the model with the
    /// <c>CheckOnly</c> rules. The history table is not written: the replay tests the migrations themselves.
    /// </summary>
    /// <exception cref="SpoSchemaMismatchException">The migrations did not produce the model; every difference is listed.</exception>
    /// <exception cref="InvalidOperationException">The database is not empty.</exception>
    void ReplayMigrations(SchemaModel model);
}
