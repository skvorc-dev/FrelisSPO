using Microsoft.Extensions.Configuration;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Frelis.SPO.Tests.Infrastructure;
using SpoExample.Module;
using SpoExample.MiddleTier;
using SpoExample.MiddleTier.Server;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier.Sample;

/// <summary>Starts the sample server in process and runs the sample client's flow once, so the sample cannot rot unnoticed.</summary>
public sealed class SampleSmokeTests
{
    private static async Task<(WebApplication App, string Path)> StartAsync(string? key)
    {
        var path = Path.Combine(Path.GetTempPath(), $"spo-sample-{Guid.CreateVersion7():N}.db");
        // No reload of appsettings: a watched configuration file takes an inotify instance per server on Linux that outlives the disposed host.
        // The sample server reads its configuration from memory anyway.
        var app = SampleServer.Build(["--hostBuilder:reloadConfigOnChange=false"], builder =>
        {
            builder.WebHost.UseTestServer().UseTestRequestScopes();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Spo:ConnectionString"] = $"Data Source={path};Pooling=False",
                ["Jwt:Key"] = key,
            });
        });
        await app.StartAsync();
        return (app, path);
    }

    private static void Cleanup(string path)
    {
        foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
            File.Delete(file);
    }

    [Fact]
    public async Task TheClientFlowRunsAgainstTheServerAndPrintsEachStep()
    {
        var (app, path) = await StartAsync(new string('k', 48));
        try
        {
            var output = new StringWriter();
            await ClientFlow.RunAsync(app.GetTestServer().CreateHandler(), new Uri("http://localhost"), "alice", "alice-demo", output, loseNextCommitAnswer: true);

            var text = output.ToString();
            Assert.Contains("Sign-in", text);
            Assert.Contains("Paging", text);
            Assert.Contains("inserted order #", text);
            Assert.Contains("the server says Committed", text);
            Assert.Contains("MarkPaid: order #", text);
            Assert.Contains("InternalNote is not exposed: SPO1215", text);
        }
        finally
        {
            await app.DisposeAsync();
            Cleanup(path);
        }
    }

    [Fact]
    public async Task AWrongPasswordIsRefusedAndAMissingKeyStopsTheServerWithAClearMessage()
    {
        var (app, path) = await StartAsync(new string('k', 48));
        try
        {
            using var http = app.GetTestClient();
            using var wrong = await http.PostAsJsonAsync("/auth/login", new LoginRequest("alice", "nope"), SampleJson.Default.LoginRequest);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, wrong.StatusCode);
            using var anonymous = await http.PostAsync("/spo/v1/query", new StringContent("{}"));
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }
        finally
        {
            await app.DisposeAsync();
            Cleanup(path);
        }

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(key: null));
        Assert.Contains("Jwt:Key", missing.Message);
    }

    [Fact]
    public async Task ASignInFieldPastTheBoundIsRefusedBeforeItIsHashed()
    {
        var (app, path) = await StartAsync(new string('k', 48));
        try
        {
            using var http = app.GetTestClient();
            var tooLong = new string('x', SampleAuth.MaxFieldLength + 1);
            using var password = await http.PostAsJsonAsync("/auth/login", new LoginRequest("alice", tooLong), SampleJson.Default.LoginRequest);
            using var user = await http.PostAsJsonAsync("/auth/login", new LoginRequest(tooLong, "alice-demo"), SampleJson.Default.LoginRequest);
            using var atBound = await http.PostAsJsonAsync("/auth/login", new LoginRequest("alice", new string('x', SampleAuth.MaxFieldLength)), SampleJson.Default.LoginRequest);
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, password.StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, user.StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, atBound.StatusCode);
        }
        finally
        {
            await app.DisposeAsync();
            Cleanup(path);
        }
    }

    [Fact]
    public async Task ATokenSignedWithAnotherAlgorithmIsRefusedEvenWithTheRightKey()
    {
        var key = new string('k', 48);
        var (app, path) = await StartAsync(key);
        try
        {
            string Token(string algorithm) => new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().CreateToken(new Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor
            {
                Subject = new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", "alice")]),
                Issuer = SampleAuth.Issuer,
                Audience = SampleAuth.Audience,
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new Microsoft.IdentityModel.Tokens.SigningCredentials(
                    new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(key)), algorithm),
            });

            async Task<System.Net.HttpStatusCode> Call(string token)
            {
                using var http = app.GetTestClient();
                using var request = new HttpRequestMessage(HttpMethod.Post, "/spo/v1/query") { Content = new StringContent("{}") };
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                using var response = await http.SendAsync(request);
                return response.StatusCode;
            }

            // The pinned algorithm gets past authentication (the route then refuses the request for another reason); the other one is 401.
            Assert.NotEqual(System.Net.HttpStatusCode.Unauthorized, await Call(Token(Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256)));
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, await Call(Token(Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha384)));
        }
        finally
        {
            await app.DisposeAsync();
            Cleanup(path);
        }
    }
}
