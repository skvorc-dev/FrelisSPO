using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Tests.Remote;

/// <summary>A shared class of a tenant that every role reads.</summary>
[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5001")]
public sealed partial class SmCategory : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string? Region { get => field; set => SetPropertyValue(nameof(Region), ref field, value); }
    [SpoField(2)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
}

[SpoCompanyOwned]
[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5002")]
public sealed partial class SmFolder : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public int Kind { get => field; set => SetPropertyValue(nameof(Kind), ref field, value); }
    [SpoAssociation("SmItem-Folder")] public partial SpoCollection<SmItem> Items { get; }
}

[SpoCompanyOwned]
[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5003")]
public sealed partial class SmTag : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    [SpoAssociation("SmItem-Tags")] public partial SpoCollection<SmItem> Items { get; }
}

[SpoCompanyOwned]
[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5004")]
public partial class SmItem : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(20)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3)] public int? Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
    [SpoField(4), SpoMaxLength(20)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(5), SpoMaxLength(20)] public string? Owner { get => field; set => SetPropertyValue(nameof(Owner), ref field, value); }
    [SpoField(6), SpoAssociation("SmItem-Category")] public partial SmCategory? Category { get; set; }
    [SpoField(7), SpoAssociation("SmItem-Folder")] public partial SmFolder? Folder { get; set; }
    [SpoField(8)] public int Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); }
    /// <summary>No rule reads it, so a set statement may write it.</summary>
    [SpoField(9)] public int Memo { get => field; set => SetPropertyValue(nameof(Memo), ref field, value); }
    [SpoAssociation("SmItem-Tags")] public partial SpoCollection<SmTag> Tags { get; }
}

[SpoEntity("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5005"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class SmSpecial : SmItem
{
    [SpoField(10)] public int? Extra { get => field; set => SetPropertyValue(nameof(Extra), ref field, value); }
}

/// <summary>A view over two classes without a rule of its own: it shows rows only to somebody who may read every row of both.</summary>
[SpoView("7d1e4a10-5b2c-4d31-9e6f-1a2b3c4d5006")]
public sealed partial class SmItemView : SPOBaseView<Guid>, ISpoView<SmItemView>
{
    public partial string Name { get; init; }
    public partial int Amount { get; init; }
    public partial int Secret { get; init; }
    public partial string? FolderTitle { get; init; }

    public static IQueryable<SmItemView> Define(ISpoViewSource s) =>
        s.Query<SmItem>().Select(x => new SmItemView { Id = x.Id, Name = x.Name, Amount = x.Amount, Secret = x.Secret, FolderTitle = x.Folder!.Title });
}

public sealed class SecurityModelModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [SmCategory.SpoMetadata, SmFolder.SpoMetadata, SmTag.SpoMetadata, SmItem.SpoMetadata, SmSpecial.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [SmItemView.SpoMetadata];
}
