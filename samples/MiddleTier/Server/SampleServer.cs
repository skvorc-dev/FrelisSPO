using Frelis.SPO.Core.Model;
using SpoExample.Module;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Hosting;
using Frelis.SPO.MiddleTier;

namespace SpoExample.MiddleTier.Server;

/// <summary>Builds the sample's middle-tier server: SQLite behind <c>/spo</c>, the application's own JWT sign-in at <c>/auth/login</c>.</summary>
public static class SampleServer
{
    /// <summary>Builds the application without starting it.</summary>
    /// <param name="args">The command-line arguments.</param>
    /// <param name="configure">Runs before <c>builder.Build()</c>, for example to add a test server or override configuration; or null.</param>
    /// <returns>The built application, with every route mapped.</returns>
    /// <exception cref="InvalidOperationException">The signing key <c>Jwt:Key</c> is missing or shorter than 32 bytes.</exception>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configure?.Invoke(builder);
        var jwtKey = SampleAuth.AddJwtSignIn(builder);

        builder.Services.AddSpo(new SpoModelBuilder().AddModule<SampleModule>().UseMiddleTierRequestLog().Define(), o =>
        {
            o.Database = "sqlite";
            o.ConnectionString = builder.Configuration["Spo:ConnectionString"] ?? "Data Source=middletier-sample.db";
            // Derived from the JWT key, so the sample has one secret to configure.
            o.UseCursorKeys([HMACSHA256.HashData(jwtKey, Encoding.UTF8.GetBytes("spo-sample-cursor"))]);
        });
        builder.Services.AddSpoMiddleTier(o => o
            .Expose<Product>(SpoRemoteAccess.Read)
            .Expose<SalesOrder>(SpoRemoteAccess.All | SpoRemoteAccess.Search)
            // InternalNote is in the model but not exposed: every remote access to it is refused.
            .MapIdentity(user => user.FindFirstValue("sub") is { } sub
                ? new SpoRemoteIdentity { UserId = sub, Roles = [.. user.FindAll("role").Select(c => c.Value)] }
                : null)
            .MapAction<MarkPaidArgs, MarkPaidResult>("MarkPaid", MarkPaidAsync, SampleJson.Default, policy: SampleAuth.StaffPolicy));
        builder.Services.AddHostedService<SampleSeed>();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        SampleAuth.MapLogin(app, jwtKey);
        app.MapSpoMiddleTier("/spo");
        return app;
    }

    // The middle tier runs the handler inside one transaction; what it wants saved it commits itself.
    private static async Task<MarkPaidResult> MarkPaidAsync(SpoActionContext context, MarkPaidArgs args, CancellationToken ct)
    {
        // There is no application refusal type on the wire: a thrown exception rolls back and answers the generic SPO1225.
        var order = await context.ObjectSpace.FindObjectAsync<SalesOrder>(o => o.Number == args.Number, ct)
            ?? throw new InvalidOperationException($"No sales order {args.Number}.");
        order.Status = "Paid";
        await context.ObjectSpace.CommitChangesAsync(ct);
        return new MarkPaidResult(order.Number, order.Status, order.Total);
    }
}

/// <summary>Seeds demo data into an empty database before the server takes requests.</summary>
internal sealed class SampleSeed(ISpoObjectSpaceFactory factory) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var space = factory.CreateObjectSpace();
        if (await space.Query<Product>().AnyAsync(cancellationToken))
            return;
        foreach (var (name, price) in new[] { ("Keyboard", 49.90m), ("Mouse", 19.90m), ("Monitor", 229m), ("Dock", 149m), ("Cable", 9.90m) })
        {
            var product = space.CreateObject<Product>();
            (product.Name, product.Price) = (name, price);
        }

        string[] customers = ["Acme", "Globex", "Initech", "Umbrella"];
        for (var i = 0; i < 12; i++)
        {
            var order = space.CreateObject<SalesOrder>();
            (order.Customer, order.Total) = (customers[i % customers.Length], 50m + (i * 37.5m));
            if (i % 4 == 3)
                order.Status = "Paid";
        }

        // Product and orders in one commit: a failed seed leaves the database empty and the next start tries again.
        await space.CommitChangesAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
