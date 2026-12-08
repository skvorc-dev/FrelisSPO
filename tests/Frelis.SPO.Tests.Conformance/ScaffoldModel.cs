using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The shelf of the scaffolding model; release 1 of the rename case calls its table <c>OldShelf</c>.</summary>
[SpoEntity("6a1e9c20-4b5d-4e6f-8a7b-9c0d1e2f3a01")]
public partial class ScShelf : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>The note of the scaffolding model: release 2, the model as it is now. Each case's release 1 differs from it in one way.</summary>
[SpoIndex(nameof(Code))]
[SpoEntity("6a1e9c20-4b5d-4e6f-8a7b-9c0d1e2f3a02")]
public partial class ScNote : SPOLiteObject<Guid>
{
    [SpoField(1), SpoMaxLength(20)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = "";
    [SpoField(2)] public string? Memo { get => field; set => SetPropertyValue(nameof(Memo), ref field, value); }
    [SpoField(3), SpoColumn("Body")] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(4)] public int? Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
    [SpoField(6), SpoAssociation("ScNote-Shelf")] public partial ScShelf? Shelf { get; set; }
}

/// <summary>A class whose table and column names are SQL keywords, so the script shows them quoted.</summary>
[SpoEntity("6a1e9c20-4b5d-4e6f-8a7b-9c0d1e2f3a03", Table = "Order")]
public partial class ScOrder : SPOLiteObject<Guid>
{
    [SpoField(1), SpoColumn("Select")] public string? Group { get => field; set => SetPropertyValue(nameof(Group), ref field, value); }
}

/// <summary>A class only release 1 of the remove-entity case has.</summary>
[SpoEntity("6a1e9c20-4b5d-4e6f-8a7b-9c0d1e2f3a04")]
public partial class ScGone : SPOLiteObject<Guid>
{
    [SpoField(1)] public string? Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); }
}

/// <summary>Release 2 of the scaffolding model.</summary>
public sealed class ScModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ScShelf.SpoMetadata, ScNote.SpoMetadata, ScOrder.SpoMetadata];
}

/// <summary>
/// The changes the migration scaffolder covers (card P1.F9.4b): each case is release 1 of the model; release 2 is <see cref="ScModule"/>.
/// The metadata of release 1 is release 2's with one change, so the classes keep their IDs and field numbers, as they do between two
/// releases of an application.
/// </summary>
public static class ScaffoldCases
{
    /// <summary>The cases that the scaffolder writes and <c>Migrate</c> applies on every provider.</summary>
    public static IReadOnlyList<string> Applied { get; } =
        ["add-property", "remove-property", "rename-property", "rename-entity", "widen-length", "new-index", "new-entity", "remove-entity", "add-reference"];

    /// <summary>Every case with a golden file: the applied ones, the whole model from nothing, a required property and a nullable one.</summary>
    public static IReadOnlyList<string> Golden { get; } = [.. Applied, "create", "add-required-property", "make-nullable"];

    /// <summary>The cases the scaffolder refuses, with the property it names.</summary>
    public static IReadOnlyList<(string Case, string Property)> Lossy { get; } =
        [("type-change", "Rank"), ("narrow-length", "Code"), ("not-nullable", "Text")];

    /// <summary>Release 2.</summary>
    public static SpoModelBuilder Current() => new SpoModelBuilder().AddModule<ScModule>();

    /// <summary>Release 1 of a case; null for <c>create</c>, which starts from no table.</summary>
    public static SpoModelBuilder? Before(string name) => name switch
    {
        "create" => null,
        "add-property" => new SpoModelBuilder().AddModule<ScAddPropertyV1Module>(),
        "add-required-property" => new SpoModelBuilder().AddModule<ScAddRequiredPropertyV1Module>(),
        "remove-property" => new SpoModelBuilder().AddModule<ScRemovePropertyV1Module>(),
        "rename-property" => new SpoModelBuilder().AddModule<ScRenamePropertyV1Module>(),
        "rename-entity" => new SpoModelBuilder().AddModule<ScRenameEntityV1Module>(),
        "widen-length" => new SpoModelBuilder().AddModule<ScWidenLengthV1Module>(),
        "make-nullable" => new SpoModelBuilder().AddModule<ScMakeNullableV1Module>(),
        "new-index" => new SpoModelBuilder().AddModule<ScNewIndexV1Module>(),
        "new-entity" => new SpoModelBuilder().AddModule<ScNewEntityV1Module>(),
        "remove-entity" => new SpoModelBuilder().AddModule<ScRemoveEntityV1Module>(),
        "add-reference" => new SpoModelBuilder().AddModule<ScAddReferenceV1Module>(),
        "type-change" => new SpoModelBuilder().AddModule<ScTypeChangeV1Module>(),
        "narrow-length" => new SpoModelBuilder().AddModule<ScNarrowLengthV1Module>(),
        "not-nullable" => new SpoModelBuilder().AddModule<ScNotNullableV1Module>(),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    internal static EntityMetadata Note(Func<PropertyMetadata, PropertyMetadata?> change, IEnumerable<IndexMetadata>? indexes = null)
    {
        var m = ScNote.SpoMetadata;
        return new EntityMetadata(m.Id, m.ClrName, m.Properties.Select(change).OfType<PropertyMetadata>(), m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix)
        {
            Associations = m.Associations,
            Indexes = indexes is null ? m.Indexes : [.. indexes],
        };
    }

    internal static PropertyMetadata Copy(PropertyMetadata p, Type? type = null, bool? nullable = null, string? column = null, int? maxLength = null,
        bool clearLength = false) =>
        new(p.Number, p.ClrName, type ?? p.ClrType, nullable ?? p.IsNullable, p.EnumUnderlyingType, p.GetValue, p.SetValue, p.EnumMembers, column ?? p.ColumnName)
        {
            Precision = p.Precision,
            Scale = p.Scale,
            MaxLength = clearLength ? null : maxLength ?? p.MaxLength,
            Sequential = p.Sequential,
            EnumFormat = p.EnumFormat,
            ReferencedType = p.ReferencedType,
        };

    internal static IEnumerable<EntityMetadata> With(EntityMetadata note) => [ScShelf.SpoMetadata, note, ScOrder.SpoMetadata];
}

public sealed class ScAddPropertyV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => ScaffoldCases.With(ScaffoldCases.Note(p => p.Number == 4 ? null : p));
}

public sealed class ScAddRequiredPropertyV1Module : ISpoModule
{
    // Without Text, a string that is not nullable: the added column needs a default the scaffolder cannot know.
    public IEnumerable<EntityMetadata> Entities => ScaffoldCases.With(ScaffoldCases.Note(p => p.Number == 3 ? null : p));
}

public sealed class ScRemovePropertyV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities
    {
        get
        {
            var m = ScNote.SpoMetadata;
            return ScaffoldCases.With(new EntityMetadata(m.Id, m.ClrName, [.. m.Properties, new PropertyMetadata(5, "Obsolete", typeof(string), true)],
                m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix) { Associations = m.Associations, Indexes = m.Indexes });
        }
    }
}

public sealed class ScRenamePropertyV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => ScaffoldCases.With(ScaffoldCases.Note(p => p.Number == 3 ? ScaffoldCases.Copy(p, column: "Content") : p));
}

public sealed class ScRenameEntityV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities
    {
        get
        {
            var m = ScShelf.SpoMetadata;
            return [new EntityMetadata(m.Id, m.ClrName, m.Properties, m.CreateInstance, "OldShelf", m.BaseObject, m.TablePrefix) { Associations = m.Associations },
                ScNote.SpoMetadata, ScOrder.SpoMetadata];
        }
    }
}

public sealed class ScWidenLengthV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => ScaffoldCases.With(ScaffoldCases.Note(p => p.Number == 1 ? ScaffoldCases.Copy(p, maxLength: 10) : p));
}

public sealed class ScMakeNullableV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => ScaffoldCases.With(ScaffoldCases.Note(p => p.Number == 2 ? ScaffoldCases.Copy(p, nullable: false) : p));
}

public sealed class ScNewIndexV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => ScaffoldCases.With(ScaffoldCases.Note(p => p, []));
}

public sealed class ScNewEntityV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ScShelf.SpoMetadata, ScNote.SpoMetadata];
}

public sealed class ScRemoveEntityV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        .. ScaffoldCases.With(ScNote.SpoMetadata),
        ScGone.SpoMetadata,
    ];
}

public sealed class ScAddReferenceV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities
    {
        get
        {
            var m = ScNote.SpoMetadata;
            return ScaffoldCases.With(new EntityMetadata(m.Id, m.ClrName, m.Properties.Where(p => p.Number != 6), m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix)
            {
                Indexes = m.Indexes,
            });
        }
    }
}

public sealed class ScTypeChangeV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => ScaffoldCases.With(ScaffoldCases.Note(p => p.Number == 4 ? ScaffoldCases.Copy(p, type: typeof(string)) : p));
}

public sealed class ScNarrowLengthV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => ScaffoldCases.With(ScaffoldCases.Note(p => p.Number == 1 ? ScaffoldCases.Copy(p, maxLength: 30) : p));
}

public sealed class ScNotNullableV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => ScaffoldCases.With(ScaffoldCases.Note(p => p.Number == 3 ? ScaffoldCases.Copy(p, nullable: true) : p));
}
