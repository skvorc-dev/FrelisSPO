using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The classes of <see cref="ObjectSpaceModelTests"/>: references, many-to-many, an aggregated child, a hierarchy, a unique column.</summary>
[SpoEntity("7a1d0c52-6b0e-4a11-9a4d-3f6a2b9c1e01")]
[SpoIndex(nameof(Code), Unique = true)]
public partial class SmoOwner : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }

    [SpoAssociation("Smo-Items")] public partial SpoCollection<SmoItem> Items { get; }
    [SpoAssociation("Smo-Lines"), SpoAggregated] public partial SpoCollection<SmoLine> Lines { get; }
    [SpoAssociation("Smo-Tags")] public partial SpoCollection<SmoTag> Tags { get; }
}

[SpoEntity("7a1d0c52-6b0e-4a11-9a4d-3f6a2b9c1e02")]
public partial class SmoItem : SPOBaseObject
{
    [SpoField(1)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(2), SpoAssociation("Smo-Items")] public partial SmoOwner? Owner { get; set; }
}

[SpoEntity("7a1d0c52-6b0e-4a11-9a4d-3f6a2b9c1e03"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class SmoSpecial : SmoItem
{
    [SpoField(3)] public int Extra { get => field; set => SetPropertyValue(nameof(Extra), ref field, value); }
}

[SpoEntity("7a1d0c52-6b0e-4a11-9a4d-3f6a2b9c1e04")]
public partial class SmoLine : SPOBaseObject
{
    [SpoField(1)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(2), SpoAssociation("Smo-Lines")] public partial SmoOwner? Owner { get; set; }
}

[SpoEntity("7a1d0c52-6b0e-4a11-9a4d-3f6a2b9c1e05")]
public partial class SmoTag : SPOBaseObject
{
    [SpoField(1)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }

    [SpoAssociation("Smo-Tags")] public partial SpoCollection<SmoOwner> Owners { get; }
}

public sealed class ObjectSpaceModelModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [SmoOwner.SpoMetadata, SmoItem.SpoMetadata, SmoSpecial.SpoMetadata, SmoLine.SpoMetadata, SmoTag.SpoMetadata];
}

/// <summary>The class of an object of the reference model.</summary>
public enum SmoKind
{
    Owner,
    Item,
    Special,
    Line,
    Tag,
}

/// <summary>A call that a sequence makes. Which objects it takes is decided by <see cref="SmoStep.A"/> and <see cref="SmoStep.B"/>.</summary>
public enum SmoOp
{
    Create,
    Set,
    SetSame,
    SetBack,
    SetReference,
    CollectionAdd,
    CollectionRemove,
    Link,
    Unlink,
    Delete,
    DuplicateCode,
    FreshCodes,
    Commit,
    Rollback,
    Reload,
    Refresh,
    BeginChild,
    CommitChild,
    DropChild,
    OtherChanges,
    OtherDeletes,
}

/// <summary>
/// One step. The operands are numbers that are taken modulo the objects the step can apply to when it runs, so a sequence stays
/// meaningful when steps are dropped from it; a step that can apply to nothing does nothing.
/// </summary>
public readonly record struct SmoStep(SmoOp Op, int A = 0, int B = 0)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"new(SmoOp.{Op}, {A}, {B})");
}

/// <summary>The generator of the sequences: SplitMix64, so that a seed gives the same steps everywhere and always.</summary>
public struct SmoRandom(ulong seed)
{
    private ulong _state = seed;

    public int Next(int bound)
    {
        unchecked
        {
            var z = _state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return (int)((z ^ (z >> 31)) % (ulong)bound);
        }
    }

    // How often each call is made, relative to the others.
    private static readonly (SmoOp Op, int Weight)[] Weights =
    [
        (SmoOp.Create, 10), (SmoOp.Set, 10), (SmoOp.SetSame, 3), (SmoOp.SetBack, 4), (SmoOp.SetReference, 9),
        (SmoOp.CollectionAdd, 6), (SmoOp.CollectionRemove, 6), (SmoOp.Link, 6), (SmoOp.Unlink, 5), (SmoOp.Delete, 7),
        (SmoOp.DuplicateCode, 3), (SmoOp.FreshCodes, 2), (SmoOp.Commit, 12), (SmoOp.Rollback, 3), (SmoOp.Reload, 4),
        (SmoOp.Refresh, 2), (SmoOp.BeginChild, 4), (SmoOp.CommitChild, 4), (SmoOp.DropChild, 2), (SmoOp.OtherChanges, 3),
        (SmoOp.OtherDeletes, 1),
    ];

    public static List<SmoStep> Sequence(ulong seed, int length)
    {
        var random = new SmoRandom(seed);
        var total = Weights.Sum(static w => w.Weight);
        var steps = new List<SmoStep>(length);
        for (var i = 0; i < length; i++)
        {
            var pick = random.Next(total);
            var index = 0;
            while (pick >= Weights[index].Weight)
                pick -= Weights[index++].Weight;
            var a = random.Next(1000);
            steps.Add(new SmoStep(Weights[index].Op, a, random.Next(1000)));
        }
        return steps;
    }
}

/// <summary>An object as the reference model holds it in an ObjectSpace.</summary>
public sealed class SmoObject
{
    public required Guid Id { get; init; }
    public required SmoKind Kind { get; init; }

    /// <summary>Rank, Extra, Code and the reference Owner (its id, or null).</summary>
    public Dictionary<string, object?> Values { get; private init; } = new(StringComparer.Ordinal);

    /// <summary>The changed properties with the value each had before its first change.</summary>
    public Dictionary<string, object?> Original { get; private init; } = new(StringComparer.Ordinal);

    public bool IsNew { get; set; }
    public bool Deleted { get; set; }

    /// <summary>Marked by the cascade of a commit that did not finish: a reload of the owner takes the mark back.</summary>
    public bool Cascaded { get; set; }

    public long Version { get; set; }

    /// <summary>In a child: the parent's object is new. The documents do not say what state its copy reports.</summary>
    public bool ParentNew { get; set; }

    public string Pending => IsNew ? "Insert" : Deleted ? "Delete" : Original.Count > 0 ? "Update" : "None";

    public void Set(string name, object? value)
    {
        if (Equals(Values[name], value))
            return;
        if (!IsNew)
            Original.TryAdd(name, Values[name]);
        Values[name] = value;
    }

    public SmoObject Copy() => new()
    {
        Id = Id,
        Kind = Kind,
        Values = new(Values, StringComparer.Ordinal),
        Original = new(Original, StringComparer.Ordinal),
        IsNew = IsNew,
        Deleted = Deleted,
        Version = Version,
        ParentNew = ParentNew,
    };
}

/// <summary>A row of the reference database.</summary>
public sealed record SmoRow(SmoKind Kind, Dictionary<string, object?> Values, long Version, bool Deleted);

/// <summary>The unit of work of the reference model: the tracked objects and the pending many-to-many changes.</summary>
public sealed class SmoSession
{
    public SortedDictionary<Guid, SmoObject> Objects { get; } = [];
    public HashSet<(Guid Owner, Guid Tag)> Added { get; } = [];
    public HashSet<(Guid Owner, Guid Tag)> Removed { get; } = [];

    /// <summary>The links of the database as this ObjectSpace sees them, before its own changes.</summary>
    public HashSet<(Guid Owner, Guid Tag)> Links { get; init; } = [];

    public bool Linked(Guid owner, Guid tag) => Added.Contains((owner, tag)) || (Links.Contains((owner, tag)) && !Removed.Contains((owner, tag)));

    public void Link(Guid owner, Guid tag)
    {
        if (!Removed.Remove((owner, tag)) && !Links.Contains((owner, tag)))
            Added.Add((owner, tag));
    }

    public void Unlink(Guid owner, Guid tag)
    {
        if (!Added.Remove((owner, tag)) && Links.Contains((owner, tag)))
            Removed.Add((owner, tag));
    }

    /// <summary>A live object, one that is not marked for delete.</summary>
    public bool Live(Guid id) => Objects.TryGetValue(id, out var item) && !item.Deleted;

    /// <summary>An owned line whose owner is marked for delete: the commit deletes it, and no document says when it is marked.</summary>
    public bool Doomed(SmoObject item) =>
        item.Kind == SmoKind.Line && item.Values["Owner"] is Guid owner && Objects.TryGetValue(owner, out var o) && o.Deleted;

    /// <summary>The unit of work of a nested ObjectSpace: copies without change marks. What the parent marked for delete is hidden.</summary>
    public SmoSession Child()
    {
        var child = new SmoSession { Links = [.. Links.Concat(Added).Except(Removed)] };
        foreach (var item in Objects.Values.Where(static o => !o.Deleted))
        {
            var copy = item.Copy();
            copy.Original.Clear();
            copy.ParentNew = item.IsNew || item.ParentNew;
            copy.IsNew = false;
            child.Objects.Add(copy.Id, copy);
        }
        return child;
    }
}
