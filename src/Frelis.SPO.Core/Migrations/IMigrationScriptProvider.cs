using Frelis.SPO.Abstractions.Migrations;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Implemented by a provider that can write the SQL script of migration operations (P1.F9.4b); Core finds it with a type test.</summary>
/// <remarks>
/// The script is for an administrator to review or run: the statements the executor would run, through the same renderer, inside one
/// transaction. The checks the executor makes against the live database are comments. Nothing is run and no history row is written.
/// </remarks>
internal interface IMigrationScriptProvider
{
    /// <summary>The lines of the script: statements without a terminator, and comments that start with <c>--</c>.</summary>
    /// <param name="operations">The operations, with names without the application prefix (D-56).</param>
    /// <param name="tablePrefix">The application table prefix the script is for.</param>
    /// <exception cref="SpoMigrationOperationException">The provider cannot express an operation (for example SPO1141).</exception>
    IReadOnlyList<string> RenderScript(IReadOnlyList<SpoMigrationOperation> operations, string? tablePrefix);
}
