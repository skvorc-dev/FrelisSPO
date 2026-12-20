using System.Diagnostics.CodeAnalysis;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Tests.TrimSmoke;

[SpoEntity("d151f455-9db4-4b79-8e42-c3fd401b0410")]
public abstract partial class SmokeDocument : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public string Check { get => field; set => SetPropertyValue(nameof(Check), ref field, value); } = "";

    protected override void OnSaving(SpoSavingContext context) => Check = "saved by hook";
}

[SpoEntity("d151f455-9db4-4b79-8e42-c3fd401b0411"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class SmokeOrder : SmokeDocument
{
    [SpoAssociation("SmokeOrder-Lines"), SpoAggregated] public partial SpoCollection<SmokeLine> Lines { get; }
}

[SpoEntity("d151f455-9db4-4b79-8e42-c3fd401b0412")]
public sealed partial class SmokeLine : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SmokeOrder-Lines")] public partial SmokeOrder? Order { get; set; }
    [SpoField(2)] public string Sku { get => field; set => SetPropertyValue(nameof(Sku), ref field, value); } = "";
    [SpoField(3)] public int Qty { get => field; set => SetPropertyValue(nameof(Qty), ref field, value); }
}

[SpoEntity("d151f455-9db4-4b79-8e42-c3fd401b0414")]
public sealed partial class SmokeEnvelope : SPOBaseObject
{
    [SpoField(1), SpoPrivacy] public string? Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); }
    [SpoField(2), SpoAssociation("SmokeEnvelope-Receipt")] public partial SpoFile? Receipt { get; set; }
}

[SpoView("d151f455-9db4-4b79-8e42-c3fd401b0413")]
public partial class SmokeLineView : SPOBaseView, ISpoView<SmokeLineView>
{
    public partial int Qty { get; init; }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The expression names the exact Id and Qty setters, and the generated view reader directly writes both members.")]
    public static IQueryable<SmokeLineView> Define(ISpoViewSource source) =>
        source.Query<SmokeLine>().Where(line => line.Qty > 0)
            .Select(line => new SmokeLineView { Id = line.Id, Qty = line.Qty });
}

public sealed class SmokeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SmokeDocument.SpoMetadata, SmokeOrder.SpoMetadata, SmokeLine.SpoMetadata, SmokeEnvelope.SpoMetadata];

    public IEnumerable<ViewMetadata> Views => [SmokeLineView.SpoMetadata];
}

internal sealed record LineProjection(string Sku, int Quantity);

internal enum SmokeStore { Database }

internal sealed class IncreaseQuantity : SpoMigration
{
    protected override void Up(SpoMigrationBuilder migration) =>
        migration.Sql("sqlite", """UPDATE "SmokeLine" SET "Qty" = "Qty" + 1""");
}
