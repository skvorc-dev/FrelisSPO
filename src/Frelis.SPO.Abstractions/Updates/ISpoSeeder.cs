namespace Frelis.SPO.Abstractions.Updates;

/// <summary>Idempotent "create if missing" code of a module that runs on a new database, after every update that applied anything, and whenever its name or <see cref="Version"/> has not been stamped yet (D-187).</summary>
/// <remarks>
/// Each seeder is stamped by module, <see cref="Name"/>, <see cref="Version"/> and unit so a new or raised-version seeder runs at the next
/// start without a migration. It also runs again after each update that applied anything and must change nothing when its data exists (see
/// <see cref="SpoObjectSpaceUpdateExtensions.FindOrCreate{T}"/>). It runs in its own transaction with a system ObjectSpace. Experimental (D-64).
/// </remarks>
public interface ISpoSeeder
{
    /// <summary>The name of the seeder for messages and stamps; a constant, unique within its module.</summary>
    string Name { get; }

    /// <summary>The version of this seeder (default 1); raise it when the seeder adds or changes seeded data so it runs at the next start without a migration.</summary>
    int Version => 1;

    /// <summary>Creates what is missing.</summary>
    /// <param name="context">The module, its database version and the ObjectSpace of the transaction.</param>
    void Run(SpoUpdateContext context);

    /// <summary>The async twin of <see cref="Run"/>; the default runs <see cref="Run"/>.</summary>
    /// <param name="context">The module, its database version and the ObjectSpace of the transaction.</param>
    /// <param name="cancellationToken">Cancels the seeder; the transaction then rolls back.</param>
    Task RunAsync(SpoUpdateContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Run(context);
        return Task.CompletedTask;
    }
}
