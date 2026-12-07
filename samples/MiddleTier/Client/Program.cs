using SpoExample.MiddleTier;

// usage: SpoExample.MiddleTier.Client [server address] [user] [password]
var server = new Uri(args.Length > 0 ? args[0] : "http://localhost:5080");
var user = args.Length > 1 ? args[1] : "alice";
var password = args.Length > 2 ? args[2] : "alice-demo";

// A redirect would send the bearer token somewhere else; the client library refuses redirects, so turn them off here too.
using var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
try
{
    await ClientFlow.RunAsync(handler, server, user, password, Console.Out, loseNextCommitAnswer: true);
    return 0;
}
catch (HttpRequestException error)
{
    Console.Error.WriteLine($"Cannot reach {server}: {error.Message}. Start the server first (see README.md).");
    return 1;
}
