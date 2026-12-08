using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace Frelis.SPO.Benchmarks;

// The line-of-business scenarios (card P1.F6.1) run on three sets of classes with the same columns, one set per mode, because
// tenant mode and company mode are properties of a whole model: plain (BenchmarkItem and the two classes below), company-owned,
// and secured (tenant mode with a query filter and one withheld field). Soft delete and versioning are off, as for BenchmarkItem.

[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60101", Table = "plain_owners")]
[SpoSoftDelete(false)]
[SpoVersioning(false)]
public partial class PlainOwner : SPOBaseObject
{
    [SpoField(1)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("PlainChild-Owner")]
    public partial SpoCollection<PlainChild> Children { get; }
}

[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60102", Table = "plain_children")]
[SpoSoftDelete(false)]
[SpoVersioning(false)]
public partial class PlainChild : SPOBaseObject
{
    [SpoField(1)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2)]
    public int Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }

    [SpoField(3), SpoAssociation("PlainChild-Owner")]
    public partial PlainOwner? Owner { get; set; }
}

[SpoCompanyOwned]
[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60201", Table = "company_items")]
[SpoSoftDelete(false)]
[SpoVersioning(false)]
public partial class CompanyItem : SPOBaseObject
{
    [SpoField(2)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(3)]
    public string Description { get => field; set => SetPropertyValue(nameof(Description), ref field, value); } = "";

    [SpoField(4)]
    public int Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }
}

[SpoCompanyOwned]
[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60202", Table = "company_owners")]
[SpoSoftDelete(false)]
[SpoVersioning(false)]
public partial class CompanyOwner : SPOBaseObject
{
    [SpoField(1)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("CompanyChild-Owner")]
    public partial SpoCollection<CompanyChild> Children { get; }
}

[SpoCompanyOwned]
[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60203", Table = "company_children")]
[SpoSoftDelete(false)]
[SpoVersioning(false)]
public partial class CompanyChild : SPOBaseObject
{
    [SpoField(1)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2)]
    public int Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }

    [SpoField(3), SpoAssociation("CompanyChild-Owner")]
    public partial CompanyOwner? Owner { get; set; }
}

[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60301", Table = "secured_items")]
[SpoSoftDelete(false)]
[SpoVersioning(false)]
public partial class SecuredItem : SPOBaseObject
{
    [SpoField(2)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(3)]
    public string Description { get => field; set => SetPropertyValue(nameof(Description), ref field, value); } = "";

    [SpoField(4)]
    public int Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }

    // The withheld field: the field-access seam denies reading it, so it is never selected.
    [SpoField(5)]
    public string? Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); }
}

[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60302", Table = "secured_owners")]
[SpoSoftDelete(false)]
[SpoVersioning(false)]
public partial class SecuredOwner : SPOBaseObject
{
    [SpoField(1)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("SecuredChild-Owner")]
    public partial SpoCollection<SecuredChild> Children { get; }
}

[SpoEntity("01931f82-7489-7001-a1b2-c3d4e5f60303", Table = "secured_children")]
[SpoSoftDelete(false)]
[SpoVersioning(false)]
public partial class SecuredChild : SPOBaseObject
{
    [SpoField(1)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2)]
    public int Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }

    [SpoField(3), SpoAssociation("SecuredChild-Owner")]
    public partial SecuredOwner? Owner { get; set; }
}

public sealed class PlainLobModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BenchmarkItem.SpoMetadata, PlainOwner.SpoMetadata, PlainChild.SpoMetadata];
}

public sealed class CompanyLobModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CompanyItem.SpoMetadata, CompanyOwner.SpoMetadata, CompanyChild.SpoMetadata];
}

public sealed class SecuredLobModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SecuredItem.SpoMetadata, SecuredOwner.SpoMetadata, SecuredChild.SpoMetadata];
}
