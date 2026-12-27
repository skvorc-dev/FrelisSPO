using System.Reflection;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using SpoExample.Module;

namespace McpFixtures;

public static class InvalidModel
{
    public static SpoModelDefinition Define()
    {
        Console.WriteLine("Factory stdout sentinel");
        Console.Error.WriteLine("Factory stderr sentinel");
        return new SpoModelBuilder().AddModule<DuplicateModule>().Define();
    }
}

public sealed class DuplicateModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities
    {
        get
        {
            var customer = new SampleModule().Entities.First();
            return [customer, customer];
        }
    }
}

public static class DevelopmentModel
{
    public static SpoModelDefinition DefineScoped() => new SpoModelBuilder().AddModule<DevelopmentModule>().UseTenantMode().Define();

    // Classes from the source generator, and files with their content in the database.
    public static SpoModelDefinition DefineGenerated() => new SpoModelBuilder().AddModule<SampleModule>()
        .UseFileStorage<FixtureStores>(files => files.AddDatabase(FixtureStores.Database).Default(FixtureStores.Database)).Define();

    // SQLite has no schemas, so this model defines but cannot be bound to the provider.
    public static SpoModelDefinition DefineSchema() => new SpoModelBuilder().AddModule<DevelopmentModule>().UseSchema("app").Define();

    public static SpoModelDefinition Define()
    {
        var builder = new SpoModelBuilder().AddModule<DevelopmentModule>();
        var method = typeof(SpoModelBuilder).GetMethod("UseTenantKeys", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The protection configuration method is missing.");
        method.Invoke(builder, [new UnreadableTestKeys(), null, null]);
        return builder.Define();
    }

    private sealed class UnreadableTestKeys : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => throw new InvalidOperationException("Development inspection checked a key.");
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Development inspection checked a key.");
    }
}

public enum FixtureStores
{
    Database = 1,
}

public sealed class DevelopmentModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        new(new EntityId(Guid.Parse("0191ab10-1234-7000-8000-0123456789ab")), "McpFixtures.Inspection",
        [
            new(1000001, "Id", typeof(Guid), false, columnName: "Id"),
            new(1, "PublicName", typeof(string), false, columnName: "PublicName"),
            new(2, "Sensitive", typeof(string), true, columnName: "Sensitive") { Protection = new ProtectionMetadata(false) },
            new(3, "Computed", typeof(string), true, columnName: "Computed"),
        ], tableName: "Inspection"),
    ];
}

public static class PreviewQueries
{
    public static IQueryable<object> Items(ISpoObjectSpace space) => Enumerable.Empty<object>().AsQueryable();

    public static IQueryable<object> Overloaded(ISpoObjectSpace space) => Items(space);

    public static IQueryable<T> Overloaded<T>(ISpoObjectSpace space) => Enumerable.Empty<T>().AsQueryable();

    public static IQueryable<T> GenericOnly<T>(ISpoObjectSpace space) => Enumerable.Empty<T>().AsQueryable();
}

public static class AmbiguousModel
{
    public static SpoModelDefinition Define() => new SpoModelBuilder().AddModule<AmbiguousModule>().Define();
}

public sealed class AmbiguousModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        new(new EntityId(Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3701")), "McpFixtures.Ambiguous", [], tableName: "first_item"),
        new(new EntityId(Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3702")), "McpFixtures.Ambiguous", [], tableName: "second_item"),
    ];
}
