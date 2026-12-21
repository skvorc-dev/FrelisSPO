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
