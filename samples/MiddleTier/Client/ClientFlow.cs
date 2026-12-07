using Frelis.SPO.Core.Model;
using SpoExample.Module;
using Microsoft.Extensions.DependencyInjection;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.MiddleTier.Client;
using System.Net.Http.Json;

namespace SpoExample.MiddleTier;

/// <summary>
/// What the sample client does, in order. It is a class of its own so that the sample's test runs the same flow against an in-process server.
/// </summary>
public static class ClientFlow
{
    /// <summary>Runs the flow and writes one line per step to <paramref name="output"/>.</summary>
    /// <param name="handler">The transport; the test passes the in-process server's handler. Not disposed here.</param>
    /// <param name="server">The server's address, without the <c>/spo/</c> path.</param>
    /// <param name="loseNextCommitAnswer">Drops the answer of the insert's commit once, so the flow shows what a client does when it cannot tell whether a commit happened.</param>
    public static async Task RunAsync(HttpMessageHandler handler, Uri server, string user, string password, TextWriter output, bool loseNextCommitAnswer)
    {
        using var lossy = new LosingHandler(handler);

        // 1. The application's own sign-in. Frelis SPO only sees the bearer token that comes out of it.
        var token = await SignInAsync(handler, server, user, password);
        output.WriteLine($"Sign-in   {user}: got a token of {token.Length} characters");

        var services = new ServiceCollection();
        services.AddSpoMiddleTierClient(new SpoModelBuilder().AddModule<SampleModule>().Define(), o =>
        {
            o.BaseAddress = new Uri(server, "/spo/");
            o.Handler = lossy;
            o.AllowInsecureHttp = server.Scheme == Uri.UriSchemeHttp; // plain http for localhost only
            o.AccessToken = (_, _) => ValueTask.FromResult<string?>(token);
        });
        // The factory is scoped (it carries the user's session): resolve it from a scope of its own, never from the root provider.
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>();

        await using var space = await factory.CreateObjectSpaceAsync();

        // 2. A filtered list: the filter travels as data and is checked on the server.
        var open = await space.Query<SalesOrder>().Where(o => o.Status == "Open" && o.Customer.StartsWith("A")).OrderBy(o => o.Number).ToListAsync();
        output.WriteLine($"Filter    {open.Count} open orders of customers starting with A: {string.Join(", ", open.Take(4).Select(o => $"#{o.Number} {o.Customer} {o.Total}"))}");

        // Substring search is refused on the server unless the entity is exposed with Search; SalesOrder is.
        var found = await space.Query<SalesOrder>().Where(o => o.Customer.Contains("lob")).CountAsync();
        output.WriteLine($"Search    {found} orders of customers containing \"lob\" (SalesOrder is exposed with Search)");

        // The read-only entity: listing works, a write is refused when it is committed.
        var products = await space.Query<Product>().OrderBy(p => p.Name).ToListAsync();
        output.WriteLine($"Products  {products.Count} read-only products, first: {products[0].Name}");

        // 3. Keyset paging: the server hands out a signed cursor; the client sends it back for the next page.
        var numbers = new List<long>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await space.Query<SalesOrder>().OrderBy(o => o.Number).ToPageAfterAsync(cursor, 5);
            numbers.AddRange(page.Items.Select(o => o.Number));
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null && pages < 20);
        output.WriteLine($"Paging    {numbers.Count} orders in {pages} pages of 5, numbers {numbers[0]}..{numbers[^1]}");

        // 4. An insert and a commit. The number is a sequential value the server assigns in the commit's transaction;
        // the answer carries it back and the client object has it right after the commit, without a reload.
        var order = space.CreateObject<SalesOrder>();
        order.Customer = "Client Sample Ltd";
        order.Total = 120m;
        await space.CommitChangesAsync();
        output.WriteLine($"Commit    inserted order #{order.Number} for {order.Customer}");

        // 5. A lost answer: the server commits, the answer never arrives. The client cannot know, so it throws
        // SpoCommitUncertainException with the request id, and the application asks the server what happened. The client
        // first tries to settle it itself by asking the server; here the network stays down for that too, as it can in real life.
        if (loseNextCommitAnswer)
        {
            lossy.LoseNextCommitAnswer = true;
            await using var second = await factory.CreateObjectSpaceAsync();
            var lost = second.CreateObject<SalesOrder>();
            lost.Customer = "Lost Answer Inc";
            lost.Total = 75m;
            try
            {
                await second.CommitChangesAsync();
            }
            catch (SpoCommitUncertainException uncertain)
            {
                lossy.Offline = false; // the network is back
                var outcome = await factory.GetCommitOutcomeAsync(uncertain.RequestId!.Value);
                output.WriteLine($"Outcome   answer lost, request {uncertain.RequestId}: the server says {outcome}");
            }
        }

        // 6. A named server action: the work runs on the server, in one transaction, behind the "Staff" policy.
        var paid = await factory.RunServerActionAsync<MarkPaidArgs, MarkPaidResult>("MarkPaid", new MarkPaidArgs(order.Number), SampleJson.Default);
        output.WriteLine($"Action    MarkPaid: order #{paid.Number} is now {paid.Status}, total {paid.Total}");

        // 7. A refusal: InternalNote is in the model but the server does not expose it.
        try
        {
            await space.Query<InternalNote>().CountAsync();
            output.WriteLine("Refusal   unexpected: the query was answered");
        }
        catch (SpoMiddleTierClientException refused)
        {
            output.WriteLine($"Refusal   InternalNote is not exposed: {refused.Code}");
        }
    }

    private static async Task<string> SignInAsync(HttpMessageHandler handler, Uri server, string user, string password)
    {
        using var http = new HttpClient(handler, disposeHandler: false) { BaseAddress = server };
        using var response = await http.PostAsJsonAsync("/auth/login", new LoginRequest(user, password), SampleJson.Default.LoginRequest);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync(SampleJson.Default.LoginResponse);
        return body!.Token;
    }

    /// <summary>Sends every request, then optionally throws instead of returning the answer of the next commit.</summary>
    private sealed class LosingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public bool LoseNextCommitAnswer { get; set; }

        /// <summary>While true every request fails before it is sent.</summary>
        public bool Offline { get; set; }

        /// <summary>Disposes this handler, but not the handler of the caller: it is not ours (the test passes the in-process server's handler).</summary>
        protected override void Dispose(bool disposing)
        {
            // The base disposal disposes the inner handler, which belongs to the caller; the base call is left out on purpose.
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Offline)
                throw new HttpRequestException("The network is down (simulated).");
            var response = await base.SendAsync(request, cancellationToken);
            if (LoseNextCommitAnswer && request.RequestUri!.AbsolutePath.EndsWith("/commit", StringComparison.Ordinal))
            {
                (LoseNextCommitAnswer, Offline) = (false, true);
                response.Dispose();
                throw new HttpRequestException("The answer was lost on the way (simulated).");
            }
            return response;
        }
    }
}
