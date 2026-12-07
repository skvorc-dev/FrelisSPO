using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Model;

/// <summary>Activation of a model with delayed properties (cards P1.F5e.1 and P1.F5e.5, D-76): what is refused instead of being read in a way nobody tested.</summary>
public sealed class DelayedActivationTests
{
    private static readonly IReadOnlySet<SpoCapability> Atomic = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };

    // A capability stub, not a database mock: Core only reads the declared set.
    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
    }

    private static readonly EntityId Root = new(new Guid("5e1d0a00-0000-4000-8000-0000000000a1"));
    private static readonly EntityId Child = new(new Guid("5e1d0a00-0000-4000-8000-0000000000a2"));

    private static PropertyMetadata Id() => new(1_000_001, "Id", typeof(Guid), false, getValue: _ => Guid.Empty, setValue: (_, _) => { });

    private static PropertyMetadata Scan(bool guarded) =>
        new(1, "Scan", typeof(byte[]), true, getValue: _ => null, setValue: (_, _) => { }) { IsDelayed = true, GuardsReads = guarded };

    private static EntityMetadata Entity(EntityId id, string name, PropertyMetadata scan, HierarchyMetadata? hierarchy = null) =>
        new(id, name, [Id(), scan], () => new object()) { Hierarchy = hierarchy };

    private static void Build(params EntityMetadata[] entities) => CompiledModel.Build(entities, new StubProvider(), Atomic);

    [Fact]
    public void ADelayedPropertyWhoseGetterDoesNotLoadIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => Build(Entity(Root, "Page", Scan(guarded: false))));

        Assert.Equal(SpoModelException.DelayedNotGuarded, error.Code);
        Assert.Contains("Page.Scan", error.Message, StringComparison.Ordinal);
    }

    private static PropertyMetadata Extra(bool delayed = false, bool guarded = true) =>
        new(2, "Extra", typeof(string), true, getValue: _ => null, setValue: (_, _) => { }) { IsDelayed = delayed, GuardsReads = guarded };

    private static readonly HierarchyMetadata Below = new(Root, Root, SpoInheritance.ParentTable, Root, 3, [1_000_001, 1]);

    // Card P1.F5e.5: a class of a hierarchy may have a delayed property. The inherited copy of the root's is the root's getter, checked on the root.
    [Fact]
    public void ADelayedPropertyInAnInheritanceHierarchyActivatesAndItsInheritedCopyNeedsNoGuardOfItsOwn() =>
        Build(Entity(Root, "Page", Scan(guarded: true)), new EntityMetadata(Child, "Plan", [Id(), Scan(guarded: false), Extra(delayed: true)], () => new object()) { Hierarchy = Below });

    [Fact]
    public void AnOwnDelayedPropertyOfADerivedClassWhoseGetterDoesNotLoadIsRefused()
    {
        var error = Assert.Throws<SpoModelException>(() => Build(
            Entity(Root, "Page", Scan(guarded: true)),
            new EntityMetadata(Child, "Plan", [Id(), Scan(guarded: true), Extra(delayed: true, guarded: false)], () => new object()) { Hierarchy = Below }));

        Assert.Equal(SpoModelException.DelayedNotGuarded, error.Code);
        Assert.Contains("Plan.Extra", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AGuardedDelayedPropertyOutsideAHierarchyActivates() => Build(Entity(Root, "Page", Scan(guarded: true)));
}
