using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Benchmarks;

// Soft delete and versioning are off: the row keeps id, the two audit times (the floor, D-92) and the data columns,
// the same shape the EF Core entity maps (D-108).
[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f69999", Table = "benchmark_items")]
[SpoSoftDelete(false)]
[SpoVersioning(false)]
public partial class BenchmarkItem : SPOBaseObject
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public DateTime OwnModifiedAt { get => ModifiedAt; set => ModifiedAt = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public Guid OwnId { get => Id; set => Id = value; }

    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public DateTime OwnCreatedAt { get => CreatedAt; set => CreatedAt = value; }

    [SpoField(2)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(3)]
    public string Description { get => field; set => SetPropertyValue(nameof(Description), ref field, value); } = "";

    [SpoField(4)]
    public int Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }
}

public sealed record BenchmarkDto
{
    public string Name { get; init; } = "";
    public int Value { get; init; }

    public BenchmarkDto() { }

    public BenchmarkDto(string name, int value)
    {
        Name = name;
        Value = value;
    }
}

public sealed class BenchmarkModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BenchmarkItem.SpoMetadata];
}
