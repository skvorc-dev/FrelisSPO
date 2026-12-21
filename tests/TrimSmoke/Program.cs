using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Frelis.SPO.Tests.TrimSmoke;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args is not [var file, "trim" or "aot"])
            throw new ArgumentException("Supply a new SQLite database path and either trim or aot.");
        if (args[1] == "aot")
            Verify(!RuntimeFeature.IsDynamicCodeSupported, "Native AOT runtime");
        if (File.Exists(file))
            throw new InvalidOperationException("The smoke database path must be unused.");

        await CheckPostgreSqlProviderAsync();
        await SecuritySmoke.RunAsync(file + ".security");

        var connection = new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString();
        (Guid Order, Guid Envelope) keys;
        await using (var services = Services(Model(upgrade: false), connection))
        {
            var factory = services.GetRequiredService<ISpoObjectSpaceFactory>();
            Verify((await factory.GetMigrationStatusAsync()).State == SpoMigrationState.Empty, "empty database");
            await factory.MigrateAsync();
            keys = await SeedAsync(factory);
        }

        var upgraded = Model(upgrade: true);
        await using var upgradedServices = Services(upgraded, connection);
        var upgradedFactory = upgradedServices.GetRequiredService<ISpoObjectSpaceFactory>();
        Verify((await upgradedFactory.GetMigrationStatusAsync()).State == SpoMigrationState.Pending, "pending migration");
        await upgradedFactory.MigrateAsync();
        Verify((await upgradedFactory.GetMigrationStatusAsync()).State == SpoMigrationState.Current, "applied migration");

        var snapshot = await ReadAsync(upgradedFactory, keys);
        Console.WriteLine("TRIM-SMOKE " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot))));
        return 0;
    }

    private static SpoModelDefinition Model(bool upgrade)
    {
        var builder = new SpoModelBuilder().AddModule<SmokeModule>()
            .UseFileStorage<SmokeStore>(files => files.AddDatabase(SmokeStore.Database).Default(SmokeStore.Database));
        if (upgrade)
            builder.UseMigrations([new SpoMigrationRegistration("app", 1, "IncreaseQuantity", new IncreaseQuantity())]);
        return builder.Define();
    }

    private static async Task CheckPostgreSqlProviderAsync()
    {
        // Resolving the factory creates the provider and its data source. The smoke never activates this layer.
        const string connection = "Host=localhost;Database=trim_smoke;Username=trim_smoke";
        await using var services = Services(Model(upgrade: false), connection, provider: "postgresql");
        _ = services.GetRequiredService<ISpoObjectSpaceFactory>();
    }

    private static ServiceProvider Services(SpoModelDefinition definition, string connection, string provider = "sqlite") =>
        new ServiceCollection().AddSpo(definition, options =>
        {
            options.Database = provider;
            options.ConnectionString = connection;
            options.SchemaMode = SpoSchemaMode.RequireCurrent;
            options.AllowSystemObjectSpace = true;
            options.UseTenantKeys(new SmokeKeys());
        }).BuildServiceProvider();

    private static async Task<(Guid Order, Guid Envelope)> SeedAsync(ISpoObjectSpaceFactory factory)
    {
        await using var space = factory.CreateSystemObjectSpace("publish smoke seed");
        var order = space.CreateObject<SmokeOrder>();
        order.Title = "order";
        var envelope = space.CreateObject<SmokeEnvelope>();
        envelope.Secret = "protected smoke value";
        using var content = new MemoryStream("receipt"u8.ToArray());
        envelope.Receipt = await SpoFile.FromStreamAsync(space, content, "receipt.txt");
        foreach (var quantity in new[] { 2, 4 })
        {
            var line = space.CreateObject<SmokeLine>();
            line.Order = order;
            line.Sku = "material";
            line.Qty = quantity;
        }
        await space.CommitChangesAsync();
        return (order.Id, envelope.Id);
    }

    private static async Task<string> ReadAsync(ISpoObjectSpaceFactory factory, (Guid Order, Guid Envelope) keys)
    {
        await using var space = factory.CreateSystemObjectSpace("publish smoke read");
        var root = await space.GetObjectByKeyAsync<SmokeDocument>(keys.Order);
        if (root is not SmokeOrder { Title: "order", Check: "saved by hook" } order)
            throw new InvalidOperationException("Smoke check failed for the hierarchy or saving hook.");
        Verify(order.Lines.Count == 2, "association");
        var envelope = await space.GetObjectByKeyAsync<SmokeEnvelope>(keys.Envelope);
        if (envelope is not { Secret: "protected smoke value", Receipt: { } file })
            throw new InvalidOperationException("Smoke check failed for the protected field or file mapping.");
        using var content = await file.OpenReadAsync();
        using var reader = new StreamReader(content);
        var receipt = await reader.ReadToEndAsync();
        Verify(receipt == "receipt", "file content");

        var lines = space.Query<SmokeLine>().Where(SpoFilter.Parse<SmokeLine>("Qty ge 2")).OrderBy(line => line.Qty);
        var page = await lines.ToPageAsync(page: 1, size: 1);
        Verify(page.TotalCount == 2 && page.Items is [{ Qty: 3 }], "saved filter and page");
        var generated = await lines.Select(line => new LineProjection(line.Sku, line.Qty)).ToListAsync();
        Verify(generated is [{ Sku: "material", Quantity: 3 }, { Sku: "material", Quantity: 5 }], "generated projection");
        var fallback = await lines.Select(line => new PrivateProjection(line.Qty)).ToListAsync();
        Verify(fallback is [{ Quantity: 3 }, { Quantity: 5 }], "metadata projection");
        var groupAmount = await ReadGroupAsync(space);
        var view = await space.Query<SmokeLineView>().OrderBy(line => line.Qty).Select(line => line.Qty).ToListAsync();
        Verify(view is [3, 5], "view");
        return string.Create(CultureInfo.InvariantCulture,
            $"{order.Title}|{order.Check}|{envelope.Secret}|{receipt}|{order.Lines.Count}|{page.TotalCount}|{generated[0].Quantity}|{fallback[1].Quantity}|{groupAmount}|{view[0]}|{view[1]}");
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The anonymous projection's constructor is named by the expression, and its Key and Amount getters are read here.")]
    private static async Task<int> ReadGroupAsync(ISpoObjectSpace space)
    {
        var groups = await space.Query<SmokeLine>().GroupBy(line => line.Sku)
            .Select(group => new { group.Key, Amount = group.Sum(line => line.Qty) }).ToListAsync();
        Verify(groups is [{ Key: "material", Amount: 8 }], "grouped projection");
        return groups[0].Amount;
    }

    private static void Verify(bool condition, string step)
    {
        if (!condition)
            throw new InvalidOperationException($"Smoke check failed for {step}.");
    }

    private sealed record PrivateProjection(int Quantity);

    // Used only by the smoke app and its temporary SQLite database.
    private sealed class SmokeKeys : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => tenantId == Guid.Empty ? Enumerable.Repeat((byte)19, 32).ToArray() : null;

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(GetRootKey(tenantId));
        }
    }
}
