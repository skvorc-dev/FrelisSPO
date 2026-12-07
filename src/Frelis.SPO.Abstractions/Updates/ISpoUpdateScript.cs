namespace Frelis.SPO.Abstractions.Updates;

/// <summary>A piece of code that changes data once per database when a module is updated (D-187, card P1.F9.7).</summary>
/// <remarks>
/// <para>The <see cref="Id"/> is stored with the run record and decides whether the script ran: it must be a constant (a literal or a
/// <c>const</c>), never computed (analyzer SPO0124). Never change an id after a release. Scripts of a module run in
/// <see cref="Order"/>; the order is a number, never a date.</para>
/// <para>A script runs in one transaction together with its run record. A failure rolls both back and fails the update; the next
/// start tries again. Use the ObjectSpace or its raw SQL (a documented trust boundary) of the <see cref="SpoUpdateContext"/>; never build
/// SQL text with values. Experimental (D-64).</para>
/// </remarks>
public interface ISpoUpdateScript
{
    /// <summary>The constant identifier of the script, unique within its module; at most 100 characters.</summary>
    string Id { get; }

    /// <summary>What the script does, for the run record and for people; it holds no data values.</summary>
    string Description { get; }

    /// <summary>The place of the script among the scripts of the module and phase; lower runs first. Two scripts of one module and phase need different orders.</summary>
    int Order { get; }

    /// <summary>Whether the script runs before or after the schema migrations of the update.</summary>
    SpoUpdatePhase Phase { get; }

    /// <summary>Runs the script on the sync path of an update.</summary>
    /// <param name="context">The module, its database version and the ObjectSpace of the transaction.</param>
    void Run(SpoUpdateContext context);

    /// <summary>Runs the script on the async path of an update; the default runs <see cref="Run"/>.</summary>
    /// <param name="context">The module, its database version and the ObjectSpace of the transaction.</param>
    /// <param name="cancellationToken">Cancels the script; the transaction then rolls back.</param>
    Task RunAsync(SpoUpdateContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Run(context);
        return Task.CompletedTask;
    }
}
