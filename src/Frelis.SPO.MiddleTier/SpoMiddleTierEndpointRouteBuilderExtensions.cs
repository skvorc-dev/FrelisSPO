using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier.Pipeline;

namespace Frelis.SPO.MiddleTier;

/// <summary>Maps the middle-tier routes (D-164, card P1.F26.7).</summary>
/// <remarks>
/// Experimental (D-64). Besides the anonymous <c>GET {pattern}/v1/ping</c> (200 when the server's database answers, 503 when it does not, an empty body, no
/// authentication; the answer is a database check at most 5 seconds old), every route is a <c>POST</c> under <c>{pattern}/v1/</c>: <c>session</c>, <c>read</c>, <c>scalar</c>, <c>commit</c>,
/// <c>outcome</c>, <c>file</c>, <c>upload</c> (a body of a JSON part and the content) and <c>action/{name}</c>, JSON both ways with the media type <c>application/json</c> (a successful <c>file</c> answer is the content itself, <c>application/octet-stream</c>). Any other route, method or protocol
/// version under the pattern answers the typed "route unknown" error, or "authentication required" to a caller without a user. No CORS policy is added: cross-origin calls stay closed unless the
/// application opens them on the returned builder.
/// </remarks>
public static class SpoMiddleTierEndpointRouteBuilderExtensions
{
    /// <summary>Maps the routes under <paramref name="pattern"/>, after checking that the server is safe to start.</summary>
    /// <param name="endpoints">The application's endpoints.</param>
    /// <param name="pattern">The base path; <c>/spo</c> by default.</param>
    /// <returns>The group of the routes, for the application's own conventions.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="endpoints"/> or <paramref name="pattern"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="pattern"/> is empty or whitespace.</exception>
    /// <exception cref="SpoMiddleTierException">No authentication scheme (SPO1201); anonymous access outside Development (SPO1203); an exposed
    /// class not in the model (SPO1204); an exposed class whose hierarchy root is security relevant (SPO1490); no <c>AddSpoMiddleTier</c> or no default data layer (SPO1205); a model without
    /// <c>UseMiddleTierRequestLog</c> (SPO1224); no cursor keys outside Development (SPO1229); named server actions without the authorization services, or naming a policy the default policy
    /// provider does not know (SPO1227).</exception>
    public static RouteGroupBuilder MapSpoMiddleTier(this IEndpointRouteBuilder endpoints, string pattern = "/spo")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        var services = endpoints.ServiceProvider;
        var options = services.GetService<SpoMiddleTierOptions>() ?? throw SpoMiddleTierException.NotAdded();
        var operations = services.GetRequiredService<RemoteOperations>();
        var layer = services.GetService<SpoHostingRegistrations>()?.Layers.FirstOrDefault(static l => l.Name is null)
            ?? throw SpoMiddleTierException.NoDefaultLayer();
        var definition = layer.Definition;

        if (options.AnonymousInDevelopment)
        {
            var environment = services.GetRequiredService<IHostEnvironment>();
            if (!environment.IsDevelopment())
                throw SpoMiddleTierException.AnonymousNotDevelopment(environment.EnvironmentName);
        }
        else if (services.GetService<IOptions<AuthenticationOptions>>()?.Value.Schemes.Any() != true)
        {
            throw SpoMiddleTierException.NoAuthentication();
        }

        // Card P1.F26.9: the commit route keeps its markers in the request log, a system table of the served model.
        if (!definition.Options.RemoteRequestLog)
            throw SpoMiddleTierException.NoRequestLog();

        // Card P1.F26.17: a cursor made by one server instance must be accepted by every other, so the keys are configured, not the per-process random
        // key; only Development may run without.
        if (layer.Options.DataLayer.CursorKeys is null && definition.Options.CursorKeys is null)
        {
            var environment = services.GetRequiredService<IHostEnvironment>();
            if (!environment.IsDevelopment())
                throw SpoMiddleTierException.NoCursorKeys(environment.EnvironmentName);
        }

        RequireActionPolicies(options, services);
        var allowlist = Allowlist(options, definition);
        var check = new Operations.PathCheck(definition, allowlist, options);
        new Operations.ReadOperations(options, check, services.GetService<TimeProvider>() ?? TimeProvider.System, allowlist).Register(operations);
        new Operations.CommitOperation(options, allowlist).Register(operations);
        new Operations.PermissionsOperation(allowlist, definition).Register(operations);
        new Operations.ActionOperation(options, allowlist).Register(operations);
        var pipeline = new RemotePipeline(options, operations, allowlist, SpoModelFingerprint.Of(definition), check, definition, new Operations.FileOperation(options, allowlist));
        var group = endpoints.MapGroup(pattern);
        var version = SpoWireProtocol.VersionSegment + "/";
        Map(group, version + SpoWireProtocol.SessionRoute, pipeline, RemoteRoute.Session);
        Map(group, version + SpoWireProtocol.ReadRoute, pipeline, RemoteRoute.Read);
        Map(group, version + SpoWireProtocol.ScalarRoute, pipeline, RemoteRoute.Scalar);
        Map(group, version + SpoWireProtocol.CommitRoute, pipeline, RemoteRoute.Commit);
        Map(group, version + SpoWireProtocol.OutcomeRoute, pipeline, RemoteRoute.Outcome);
        Map(group, version + SpoWireProtocol.PermissionsRoute, pipeline, RemoteRoute.Permissions);
        Map(group, version + SpoWireProtocol.FileRoute, pipeline, RemoteRoute.File);
        Map(group, version + SpoWireProtocol.UploadRoute, pipeline, RemoteRoute.Upload);
        Map(group, version + SpoWireProtocol.ActionRoutePrefix + "{name}", pipeline, RemoteRoute.Action);
        // Card P1.F26.44: the ping is the one GET and the one anonymous route. It is not part of the pipeline: no authenticator, identity or model
        // fingerprint runs before it, so a client whose credential expired still learns whether the server is up. AllowAnonymous wins over a
        // requirement the application put on the group.
        group.MapGet(version + SpoWireProtocol.PingRoute, PingAsync).AllowAnonymous();
        group.Map("{**rest}", pipeline.UnknownAsync);
        return group;
    }

    // 200 or 503, an empty body and no header that tells anything about the server (card P1.F26.44, D-185).
    private static async Task PingAsync(HttpContext http)
    {
        bool available;
        try
        {
            available = await http.RequestServices.GetRequiredService<PingProbe>().IsAvailableAsync(http.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            return; // the caller is gone
        }
        http.Response.StatusCode = available ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable;
        http.Response.Headers.CacheControl = "no-store";
        http.Response.ContentLength = 0;
    }

    private static void Map(RouteGroupBuilder group, string route, RemotePipeline pipeline, RemoteRoute kind) =>
        group.MapPost(route, http => pipeline.HandleAsync(http, kind));

    // Card P1.F26.11: fail closed at startup. A policy of the default provider is checked by name here; a custom provider builds its policies on
    // demand, so its answer comes per request (a policy it does not know then fails the request, never lets it through).
    private static void RequireActionPolicies(SpoMiddleTierOptions options, IServiceProvider services)
    {
        if (options.Actions.Count == 0)
            return;
        if (services.GetService<IAuthorizationService>() is null)
            throw SpoMiddleTierException.NoAuthorization();
        if (services.GetService<IAuthorizationPolicyProvider>() is not DefaultAuthorizationPolicyProvider)
            return;
        var authorization = services.GetRequiredService<IOptions<AuthorizationOptions>>().Value;
        foreach (var action in options.Actions.Values)
            if (authorization.GetPolicy(action.Policy) is null)
                throw SpoMiddleTierException.UnknownActionPolicy(action.Name, action.Policy);
    }

    // Classes are found by their full name, as the model names its entities; no reflection over members. A security table is never
    // exposed: the flag lives on the hierarchy root (the attribute is not inherited), so a derived user class is refused through its root.
    private static RemoteAllowlist Allowlist(SpoMiddleTierOptions options, SpoModelDefinition definition)
    {
        var byName = definition.Entities.ToDictionary(static e => e.ClrName, static e => e, StringComparer.Ordinal);
        var byId = definition.Entities.ToDictionary(static e => e.Id);
        var entities = new Dictionary<Guid, SpoRemoteAccess>();
        foreach (var (type, access) in options.Exposed)
        {
            var name = (type.FullName ?? type.Name).Replace('+', '.');
            if (!byName.TryGetValue(name, out var entity))
                throw SpoMiddleTierException.UnknownExposedClass(name);
            if (IsSecurityTable(entity, byId))
                throw SpoMiddleTierException.SecurityTableExposed(name);
            entities[entity.Id.Value] = access;
        }
        return new RemoteAllowlist(entities);
    }

    // The hierarchy root is the class itself when it derives from a framework base. A root missing from the model fails closed:
    // the flag cannot be read, and a security table must not be served.
    private static bool IsSecurityTable(EntityMetadata entity, Dictionary<EntityId, EntityMetadata> byId)
    {
        if (entity.Hierarchy is not { } hierarchy)
            return entity.SecurityRelevant;
        return !byId.TryGetValue(hierarchy.RootId, out var root) || root.SecurityRelevant;
    }
}
