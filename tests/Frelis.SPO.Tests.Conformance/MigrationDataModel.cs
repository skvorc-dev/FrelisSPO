using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Tests.Conformance;

public enum MdKind
{
    Zero = 0,
    One = 1,
    Minus = -1,
    Huge = int.MaxValue,
}

[SpoEntity("5b0d7a11-2c4e-4f7a-9d31-6e8a0c1b2d01")]
public partial class MdCategory : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A class derived in a later release: the categories that are there become rows of the root's own class.</summary>
[SpoEntity("5b0d7a11-2c4e-4f7a-9d31-6e8a0c1b2d06"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class MdSpecial : MdCategory
{
    [SpoField(10)] public int Weight { get => field; set => SetPropertyValue(nameof(Weight), ref field, value); }
}

/// <summary>A second derived class, which a later release takes out again.</summary>
[SpoEntity("5b0d7a11-2c4e-4f7a-9d31-6e8a0c1b2d07"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class MdRetired : MdCategory
{
    [SpoField(20)] public int Grade { get => field; set => SetPropertyValue(nameof(Grade), ref field, value); }
}

[SpoEntity("5b0d7a11-2c4e-4f7a-9d31-6e8a0c1b2d02")]
public partial class MdTag : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoAssociation("MdRow-Tags")] public partial SpoCollection<MdRow> Rows { get; }
}

/// <summary>A row of every stored type, with a self reference, a reference, a link table, owned lines, soft delete and a number.</summary>
[SpoIndex(nameof(Big))]
[SpoIndex(nameof(Code), Unique = true, Condition = SpoIndexCondition.NotDeleted)]
[SpoIndex(nameof(Num), nameof(Day))]
[SpoEntity("5b0d7a11-2c4e-4f7a-9d31-6e8a0c1b2d03")]
public partial class MdRow : SPOObject<int>
{
    [SpoField(1)] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
    [SpoField(2), SpoMaxLength(40)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(3)] public long Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }
    [SpoField(4)] public int? Num { get => field; set => SetPropertyValue(nameof(Num), ref field, value); }
    [SpoField(5)] public double D { get => field; set => SetPropertyValue(nameof(D), ref field, value); }
    [SpoField(6), SpoPrecision(18, 4)] public decimal M { get => field; set => SetPropertyValue(nameof(M), ref field, value); }
    [SpoField(7)] public byte[]? Blob { get => field; set => SetPropertyValue(nameof(Blob), ref field, value); }
    [SpoField(8)] public DateTime At { get => field; set => SetPropertyValue(nameof(At), ref field, value); }
    [SpoField(9)] public DateTimeOffset Off { get => field; set => SetPropertyValue(nameof(Off), ref field, value); }
    [SpoField(10)] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(11)] public TimeOnly Time { get => field; set => SetPropertyValue(nameof(Time), ref field, value); }
    [SpoField(12)] public Guid Key { get => field; set => SetPropertyValue(nameof(Key), ref field, value); }
    [SpoField(13)] public MdKind Kind { get => field; set => SetPropertyValue(nameof(Kind), ref field, value); }
    [SpoField(14), SpoEnumFormat(SpoEnumFormat.TextCamelCase)] public MdKind Mood { get => field; set => SetPropertyValue(nameof(Mood), ref field, value); }
    [SpoField(15)] public bool Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    [SpoField(16), SpoAssociation("MdRow-Category")] public partial MdCategory? Category { get; set; }
    [SpoField(17), SpoAssociation("MdRow-Parent")] public partial MdRow? Parent { get; set; }
    [SpoField(18), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoAssociation("MdRow-Tags")] public partial SpoCollection<MdTag> Tags { get; }
    [SpoAssociation("MdLine-Row"), SpoAggregated] public partial SpoCollection<MdLine> Lines { get; }
}

[SpoEntity("5b0d7a11-2c4e-4f7a-9d31-6e8a0c1b2d04")]
public partial class MdLine : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("MdLine-Row")] public partial MdRow? Row { get; set; }
    [SpoField(2), SpoPrecision(18, 4)] public decimal Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

[SpoView("5b0d7a11-2c4e-4f7a-9d31-6e8a0c1b2d05")]
public partial class MdRowView : SPOBaseView<int>, ISpoView<MdRowView>
{
    public partial string Code { get; init; }

    public static IQueryable<MdRowView> Define(ISpoViewSource s) =>
        s.Query<MdRow>().Select(r => new MdRowView { Id = r.Id, Code = r.Code });
}

/// <summary>One release of the model: the entities with one change, so IDs and field numbers stay as between two releases.</summary>
public sealed record MdRelease(IReadOnlyList<EntityMetadata> Entities, IReadOnlyList<ViewMetadata> Views)
{
    public static MdRelease Full { get; } = new(
        [MdCategory.SpoMetadata, MdTag.SpoMetadata, MdRow.SpoMetadata, MdLine.SpoMetadata], [MdRowView.SpoMetadata]);

    /// <summary>This release with the row class replaced.</summary>
    public MdRelease WithRow(Func<EntityMetadata, EntityMetadata> change) => With(MdRow.SpoMetadata.Id, change);

    public MdRelease With(EntityId id, Func<EntityMetadata, EntityMetadata> change) =>
        this with { Entities = [.. Entities.Select(e => e.Id == id ? change(e) : e)] };

    public static EntityMetadata Entity(EntityMetadata m, Func<PropertyMetadata, PropertyMetadata?> change, string? table = null,
        Func<IndexMetadata, bool>? index = null)
    {
        var properties = m.Properties.Select(change).OfType<PropertyMetadata>().ToList();
        var numbers = properties.Select(static p => p.Number).ToHashSet();
        return new EntityMetadata(m.Id, m.ClrName, properties, m.CreateInstance, table ?? m.TableName, m.BaseObject, m.TablePrefix)
        {
            Associations = m.Associations,
            Indexes = [.. m.Indexes.Where(i => i.FieldNumbers.All(n => numbers.Contains(n) || n < 0 || !m.Properties.Any(p => p.Number == n)) && (index?.Invoke(i) ?? true))],
        };
    }

    public static PropertyMetadata Copy(PropertyMetadata p, string? column = null, int? maxLength = null, bool noLength = false,
        SpoColumnDefaultExpressions? columnDefault = null) =>
        new(p.Number, p.ClrName, p.ClrType, p.IsNullable, p.EnumUnderlyingType, p.GetValue, p.SetValue, p.EnumMembers, column ?? p.ColumnName)
        {
            Precision = p.Precision,
            Scale = p.Scale,
            MaxLength = noLength ? null : maxLength ?? p.MaxLength,
            Collation = p.Collation,
            CollationIgnoresCase = p.CollationIgnoresCase,
            Sequential = p.Sequential,
            EnumFormat = p.EnumFormat,
            ReferencedType = p.ReferencedType,
            ColumnDefault = columnDefault,
        };
}

/// <summary>The module of the release set in <see cref="Next"/> when the builder creates it.</summary>
public sealed class MdModule : ISpoModule
{
    internal static readonly AsyncLocal<MdRelease?> Next = new();
    private readonly MdRelease release = Next.Value ?? MdRelease.Full;

    public IEnumerable<EntityMetadata> Entities => release.Entities;

    public IEnumerable<ViewMetadata> Views => release.Views;
}
