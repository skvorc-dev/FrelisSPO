using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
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
