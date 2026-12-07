using Frelis.SPO.Core.Model;
using SpoExample.Module;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.MiddleTier.Client;

namespace Frelis.SPO.Samples.Platforms;

/// <summary>The round trip every platform runs: open a remote ObjectSpace, create and commit, read it back, ask <c>outcome</c>.</summary>
public static class PlatformRoundTrip
{
    /// <summary>The bearer token the sample server accepts: it is the user id. A sample value, never a real credential.</summary>
    public const string SampleToken = "platform-user";

    /// <summary>Runs the round trip against <paramref name="baseAddress"/> (for example <c>http://localhost:5080/spo/</c>) and returns a one-line result.</summary>
    /// <exception cref="InvalidOperationException">A step did not give the expected result.</exception>
    public static async Task<string> RunAsync(Uri baseAddress, HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
    {
        var services = new ServiceCollection();
        services.AddSpoMiddleTierClient(new SpoModelBuilder().AddModule<SampleModule>().Define(), o =>
        {
            o.BaseAddress = baseAddress;
            o.AllowInsecureHttp = baseAddress.Scheme == Uri.UriSchemeHttp; // the sample server listens on loopback without TLS
            o.Handler = handler;
            o.AccessToken = static (_, _) => ValueTask.FromResult<string?>(SampleToken);
        });
        // The factory is scoped (it carries the user's session): resolve it from a scope of its own, never from the root provider.
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();

        var title = "ticket " + Guid.CreateVersion7().ToString("N");
        long number;
        await using (var writer = await factory.CreateObjectSpaceAsync(null, cancellationToken))
        {
            var ticket = writer.CreateObject<PlatformTicket>();
            ticket.Title = title;
            await writer.CommitChangesAsync(cancellationToken);
            number = ticket.Number;
        }
        if (number <= 0)
            throw new InvalidOperationException("The server did not set the number.");

        await using (var reader = await factory.CreateObjectSpaceAsync(null, cancellationToken))
        {
            var found = await reader.Query<PlatformTicket>().Where(t => t.Title == title).ToListAsync(cancellationToken);
            if (found.Count != 1 || found[0].Number != number)
                throw new InvalidOperationException("The committed ticket did not come back.");
        }

        // A request id that was never sent is void: the server writes the void marker, so a late request with that id is refused.
        var outcome = await factory.GetCommitOutcomeAsync(Guid.CreateVersion7(), cancellationToken);
        if (outcome != SpoCommitOutcome.Voided)
            throw new InvalidOperationException($"outcome was {outcome}, expected Voided.");
        return $"ROUNDTRIP OK number={number}";
    }
}
