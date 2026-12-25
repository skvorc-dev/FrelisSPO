using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Client;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Infrastructure;

namespace Frelis.SPO.Tests.Remote;

/// <summary>The generated data and users, stored in one database, with a local data layer and a middle-tier server over it.</summary>
internal sealed class SmWorld : IAsyncDisposable
{
    public static readonly Guid[] Tenants = [new("7d1e4a10-5b2c-7d31-8e6f-00000000a001"), new("7d1e4a10-5b2c-7d31-8e6f-00000000a002")];

    public static readonly Guid[] Companies =
        [new("7d1e4a10-5b2c-7d31-8e6f-00000000c001"), new("7d1e4a10-5b2c-7d31-8e6f-00000000c002"), new("7d1e4a10-5b2c-7d31-8e6f-00000000c003")];

    private const string Scheme = "SecurityModel";
    private static readonly byte[] CursorKey = [.. Enumerable.Range(1, 32).Select(static i => (byte)i)];

    private readonly Dictionary<string, SpoRemoteIdentity> tokens = new(StringComparer.Ordinal);
    private readonly List<ServiceProvider> clients = [];
    private ProviderDatabase database = null!;
    private SpoModelDefinition definition = null!;
    private ISpoObjectSpaceFactory factory = null!;
    private ISpoSecurity security = null!;
    private WebApplication? app;

    public SmData Data { get; private set; } = null!;

    private sealed class TokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.Ordinal))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim("token", header["Bearer ".Length..])], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    // The test server has no synchronous send, and the client's blocking calls use one.
    private sealed class SyncHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.Run(() => SendAsync(request, cancellationToken), CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>Stores <paramref name="data"/> and the roles of <paramref name="users"/>; a server is started when asked for.</summary>
    public static async Task<SmWorld> CreateAsync(ProviderDatabase database, SmData data, IReadOnlyList<SmUser> users, bool remote)
    {
        var world = new SmWorld { database = database };
        var builder = new SpoModelBuilder().AddModule<SecurityModelModule>().UseTenantMode().UseCompanyMode().UseMiddleTierRequestLog().UseSecurity(o =>
        {
            o.ExternalIdentity();
            o.ProtectField<SmItem>(x => x.Secret);
        });
        world.definition = builder.Define();
        var provider = database.CreateProvider();
        world.factory = SpoDataLayers.Create(d => d.Default(world.definition, provider, provider.HasConnectionSource ? null : database.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
        world.security = SpoSecurity.Create(world.definition, world.factory);
        // The stored data of each world is its own copy: the oracle changes it as the writes it expects happen.
        world.Data = data with { Items = [.. data.Items] };
        foreach (var tenant in Enumerable.Range(0, Tenants.Length))
            await world.SeedAsync(tenant, users);
        if (remote)
            await world.StartServerAsync();
        return world;
    }

    public ISpoObjectSpace System(int tenant) => factory.CreateSystemObjectSpace("oracle", SpoTenantScope.ForTenant(Tenants[tenant], Companies));

    private async Task SeedAsync(int tenant, IReadOnlyList<SmUser> users)
    {
        using var space = System(tenant);
        var categories = new Dictionary<Guid, SmCategory>();
        foreach (var row in Data.Categories.Where(c => c.Tenant == tenant))
        {
            var category = space.CreateObject<SmCategory>(row.Id);
            (category.Region, category.Rank) = (row.Region, row.Rank);
            categories[row.Id] = category;
        }
        var folders = new Dictionary<Guid, SmFolder>();
        foreach (var row in Data.Folders.Where(f => f.Tenant == tenant))
        {
            var folder = space.CreateObject<SmFolder>(row.Id);
            (folder.Title, folder.Kind) = (row.Title, row.Kind);
            space.SetCompanyOf(folder, Companies[row.Company]);
            folders[row.Id] = folder;
        }
        var tags = new Dictionary<Guid, SmTag>();
        foreach (var row in Data.Tags.Where(t => t.Tenant == tenant))
        {
            var tag = space.CreateObject<SmTag>(row.Id);
            tag.Label = row.Label;
            space.SetCompanyOf(tag, Companies[row.Company]);
            tags[row.Id] = tag;
        }
        var deleted = new List<SmItem>();
        foreach (var row in Data.Items.Where(i => i.Tenant == tenant))
        {
            var item = row.Special ? space.CreateObject<SmSpecial>(row.Id) : space.CreateObject<SmItem>(row.Id);
            (item.Name, item.Amount, item.Level, item.Note, item.Owner, item.Secret, item.Memo) =
                (row.Name, row.Amount, row.Level, row.Note, row.Owner, row.Secret, row.Memo);
            item.Category = row.Category is { } c ? categories[c.Id] : null;
            item.Folder = row.Folder is { } f ? folders[f.Id] : null;
            space.SetCompanyOf(item, Companies[row.Company]);
            foreach (var tag in row.Tags)
                item.Tags.Add(tags[tag.Id]);
            if (row.Deleted)
                deleted.Add(item);
        }
        foreach (var user in users.Where(u => u.Tenant == tenant))
        {
            foreach (var role in user.Roles.Values.SelectMany(r => r).DistinctBy(r => r.Name))
                Store(space, role);
        }
        await space.CommitChangesAsync();
        foreach (var item in deleted)
            space.Delete(item);
        await space.CommitChangesAsync();
    }

    private static void Store(ISpoObjectSpace space, SmRole role)
    {
        var stored = space.CreateObject<SpoRole>();
        stored.Name = role.Name;
        void Rule(Guid entity, SpoOperations operations, string? criteria)
        {
            var rule = space.CreateObject<SpoAccessRule>();
            (rule.Role, rule.EntityId, rule.Operations, rule.Criteria) = (stored, entity, (int)operations, criteria);
        }
        Rule(SmCategory.SpoMetadata.Id.Value, SpoOperations.Read | SpoOperations.Navigate, null);
        Rule(SmTag.SpoMetadata.Id.Value, SpoOperations.Read | SpoOperations.Navigate, null);
        foreach (var rule in role.Rules)
        {
            // A reader may also follow references to what it reads.
            var operations = (rule.Operations & SpoOperations.Read) != 0 ? rule.Operations | SpoOperations.Navigate : rule.Operations;
            switch (rule.Class)
            {
                case SmClass.Item:
                    // The derived class gets the same grant: what a grant on the base class alone means for it is not settled by the docs.
                    Rule(SmItem.SpoMetadata.Id.Value, operations, rule.Where is null ? null : Json<SmItem>(rule.Where));
                    Rule(SmSpecial.SpoMetadata.Id.Value, operations, rule.Where is null ? null : Json<SmSpecial>(rule.Where));
                    break;
                default:
                    var kind = rule.FolderKind ?? 0;
                    Rule(SmFolder.SpoMetadata.Id.Value, operations,
                        rule.FolderKind is null ? null : SpoFilter.FromLambda<SmFolder>(f => f.Kind == kind).ToJson());
                    break;
            }
        }
        if (role.View is { } view)
        {
            var limit = view.AmountBelow ?? 0;
            Rule(SmItemView.SpoMetadata.Id.Value, SpoOperations.Read,
                view.AmountBelow is null ? null : SpoFilter.FromLambda<SmItemView>(v => v.Amount < limit).ToJson());
        }
        var access = (role.SecretRead ? SpoOperations.Read : 0) | (role.SecretWrite ? SpoOperations.Write : 0);
        if (access == 0)
            return;
        foreach (var metadata in new[] { SmItem.SpoMetadata, SmSpecial.SpoMetadata })
        {
            var grant = space.CreateObject<SpoMemberGrant>();
            (grant.Role, grant.EntityId, grant.FieldNumber, grant.Operations) = (stored, metadata.Id.Value, 8, (int)access);
        }
    }

    private static string Json<T>(SmCriterion criterion)
        where T : SmItem
    {
        var row = Expression.Parameter(typeof(T), "x");
        return SpoFilter.FromLambda(Expression.Lambda<Func<T, bool>>(Build(criterion, row), row)).ToJson();
    }

    private static Expression Build(SmCriterion criterion, Expression row)
    {
        Expression Field(SmField field) => Expression.Property(row, field.ToString());
        switch (criterion)
        {
            case SmCriterion.Number n:
                var left = Field(n.Field);
                Expression right = Expression.Constant(n.Value, typeof(int?));
                if (left.Type == typeof(int))
                {
                    if (n.Value is { } value)
                        right = Expression.Constant(value);
                    else
                        left = Expression.Convert(left, typeof(int?));
                }
                return n.Op switch
                {
                    SmOp.Eq => Expression.Equal(left, right),
                    SmOp.Ne => Expression.NotEqual(left, right),
                    SmOp.Lt => Expression.LessThan(left, right),
                    SmOp.Le => Expression.LessThanOrEqual(left, right),
                    SmOp.Gt => Expression.GreaterThan(left, right),
                    _ => Expression.GreaterThanOrEqual(left, right),
                };
            case SmCriterion.Text t:
                var text = Expression.Constant(t.Value, typeof(string));
                return t.Equal ? Expression.Equal(Field(t.Field), text) : Expression.NotEqual(Field(t.Field), text);
            case SmCriterion.OwnerIsUser o:
                var user = Expression.Property(null, typeof(SpoFilterContext), nameof(SpoFilterContext.UserId));
                var owner = Expression.Property(row, nameof(SmItem.Owner));
                return o.Equal ? Expression.Equal(owner, user) : Expression.NotEqual(owner, user);
            case SmCriterion.NoCategory c:
                var category = Expression.Property(row, nameof(SmItem.Category));
                var none = Expression.Constant(null, typeof(SmCategory));
                return c.Equal ? Expression.Equal(category, none) : Expression.NotEqual(category, none);
            case SmCriterion.And a:
                return Expression.AndAlso(Build(a.Left, row), Build(a.Right, row));
            case SmCriterion.Or o:
                return Expression.OrElse(Build(o.Left, row), Build(o.Right, row));
            case SmCriterion.Not x:
                return Expression.Not(Build(x.Inner, row));
            default:
                throw new InvalidOperationException();
        }
    }

    /// <summary>A new ObjectSpace of the user, local or through the middle tier.</summary>
    public async Task<ISpoObjectSpace> OpenAsync(SmUser user, bool remote)
    {
        var allowed = user.Allowed.Select(c => Companies[c]).ToList();
        var active = user.Active.Select(c => Companies[c]).ToList();
        var names = user.Roles.ToDictionary(p => Companies[p.Key], p => (IReadOnlyCollection<string>)[.. p.Value.Select(r => r.Name)]);
        var roles = names[Companies[user.Current]];
        if (!remote)
        {
            var context = security.CreateContext(new SpoExternalIdentity
            {
                UserId = user.UserId,
                TenantId = Tenants[user.Tenant],
                Roles = user.Uniform ? roles : null,
                CompanyRoles = user.Uniform ? null : names,
                AllowedCompanyIds = allowed,
            }, Companies[user.Current], active);
            return factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context });
        }

        var token = $"{user.UserId}-{user.GetHashCode():x}-{string.Join('+', roles)}";
        lock (tokens)
            tokens[token] = new SpoRemoteIdentity { UserId = user.UserId, TenantId = Tenants[user.Tenant], Roles = roles, AllowedCompanyIds = allowed };
        var services = new ServiceCollection();
        services.AddSpoMiddleTierClient(definition, o =>
        {
            o.BaseAddress = new Uri("https://server.test/spo/");
            o.Handler = new SyncHandler(app!.GetTestServer().CreateHandler()); // Safe: a remote way runs only in a world with a server.
            o.AccessToken = (_, _) => ValueTask.FromResult<string?>(token);
            o.AccessTokenSync = _ => token;
        });
        var provider = services.BuildServiceProvider();
        clients.Add(provider);
        var others = active.Where(c => c != Companies[user.Current]);
        return await provider.GetRequiredService<SpoMiddleTierObjectSpaceFactory>()
            .CreateObjectSpaceAsync(new SpoMiddleTierObjectSpaceOptions { CompanyIds = [Companies[user.Current], .. others] });
    }

    private async Task StartServerAsync()
    {
        var web = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            Args = ["--hostBuilder:reloadConfigOnChange=false"],
        });
        web.WebHost.UseTestServer().UseTestRequestScopes();
        web.Logging.ClearProviders();
        var provider = database.CreateProvider();
        web.Services.AddSpo(definition, o =>
        {
            o.DataLayer.AllowSystemObjectSpace = true;
            o.DataLayer.UseProvider(provider, provider.HasConnectionSource ? null : database.ConnectionString);
            o.DataLayer.UseCursorKeys([CursorKey]);
        });
        web.Services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, TokenHandler>(Scheme, null);
        web.Services.AddSpoMiddleTier(o =>
        {
            o.Expose<SmCategory>();
            o.Expose<SmFolder>();
            o.Expose<SmTag>();
            o.Expose<SmItem>();
            o.Expose<SmSpecial>();
            o.MapIdentity(principal =>
            {
                lock (tokens)
                    return principal.FindFirst("token")?.Value is { } token && tokens.TryGetValue(token, out var identity) ? identity : null;
            });
        });
        app = web.Build();
        app.UseAuthentication();
        app.MapSpoMiddleTier("/spo");
        SpoSecurity.Create(definition, app.Services.GetRequiredService<ISpoObjectSpaceFactory>());
        await app.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in clients)
            await client.DisposeAsync();
        if (app is not null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
        ((IDisposable)factory).Dispose();
        database.Dispose();
    }
}
