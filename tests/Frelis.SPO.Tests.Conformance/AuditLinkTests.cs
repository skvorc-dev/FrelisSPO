using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001561")]
[SpoAudit(SpoAuditLevel.Basic)]
public sealed partial class AuditBasicTag : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoAssociation("AuditArticle_Tag")] public partial SpoCollection<AuditValuesArticle> Articles { get; }
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001562")]
[SpoAudit(SpoAuditLevel.Values)]
public sealed partial class AuditValuesArticle : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoAssociation("AuditArticle_Tag")] public partial SpoCollection<AuditBasicTag> Tags { get; }
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001563")]
[SpoAudit(SpoAuditLevel.Changes)]
public sealed partial class AuditAggParent : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoAssociation("AuditAggParent_Child"), SpoAggregated] public partial SpoCollection<AuditAggChild> Children { get; }
}

[SpoEntity("7a1b2c3d-4e5f-4a6b-8c7d-000000001564")]
[SpoAudit(SpoAuditLevel.Changes)]
public sealed partial class AuditAggChild : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(100)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
    [SpoField(2), SpoAssociation("AuditAggParent_Child")] public partial AuditAggParent? Parent { get; set; }
}

public sealed class AuditLinkModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        AuditBasicTag.SpoMetadata,
        AuditValuesArticle.SpoMetadata,
        AuditAggParent.SpoMetadata,
        AuditAggChild.SpoMetadata,
    ];
}

/// <summary>
/// Conformance tests for many-to-many link auditing and aggregated child owner references (D-92, card P1.F15.6).
/// </summary>
public abstract class AuditLinkTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private long Count(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    private string? Text(string sql)
    {
        var v = Db.Scalar(sql);
        return v is null || v is DBNull ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    [ConformanceFact]
    public async Task ManyToManyLinkBetweenBasicAndValuesWritesLinkAddedAndLinkRemovedWithBothEnds()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditLinkModule>()
            .UseAudit(SpoAuditLevel.Basic, a => a.NoSeals())
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await factory.ActivateAsync();
        var ctx = SpoExecutionContext.Create(b => b.UserId = "editor");

        Guid articleId;
        Guid tagId;
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var article = space.CreateObject<AuditValuesArticle>();
            article.Title = "Post 1";
            var tag = space.CreateObject<AuditBasicTag>();
            tag.Name = "news";
            article.Tags.Add(tag);
            await space.CommitChangesAsync();
            articleId = article.Id;
            tagId = tag.Id;
        }

        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.LinkAdded} AND \"related_entity_id\" IS NOT NULL AND \"related_entity_key\" IS NOT NULL"));
        Assert.Equal(0L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"entry_hash\" IS NULL"));

        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var article = (await space.GetObjectByKeyAsync<AuditValuesArticle>(articleId))!;
            var tag = (await space.GetObjectByKeyAsync<AuditBasicTag>(tagId))!;
            article.Tags.Remove(tag);
            await space.CommitChangesAsync();
        }

        Assert.Equal(1L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.LinkRemoved} AND \"related_entity_id\" IS NOT NULL AND \"related_entity_key\" IS NOT NULL"));
    }

    [ConformanceFact]
    public async Task AggregatedChildEntriesPointToOwnerOnCreateAndCascadeDelete()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder()
            .AddModule<AuditLinkModule>()
            .UseAudit(SpoAuditLevel.Basic, a => a.NoSeals())
            .Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await factory.ActivateAsync();
        var ctx = SpoExecutionContext.Create(b => b.UserId = "editor");

        Guid parentId;
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var parent = space.CreateObject<AuditAggParent>();
            parent.Name = "Order 1";
            var c1 = space.CreateObject<AuditAggChild>();
            c1.Label = "Line 1";
            c1.Parent = parent;
            var c2 = space.CreateObject<AuditAggChild>();
            c2.Label = "Line 2";
            c2.Parent = parent;
            await space.CommitChangesAsync();
            parentId = parent.Id;
        }

        // Both child Create entries carry the parent's key in related_entity_key.
        Assert.Equal(2L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Create} AND \"entity_name\" LIKE '%AuditAggChild%' AND \"related_entity_key\" = '{parentId:D}'"));

        // Cascade delete of parent writes Delete for both children, each pointing to the parent.
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = ctx }))
        {
            var parent = (await space.GetObjectByKeyAsync<AuditAggParent>(parentId))!;
            space.Delete(parent);
            await space.CommitChangesAsync();
        }

        Assert.Equal(2L, Count($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Delete} AND \"entity_name\" LIKE '%AuditAggChild%' AND \"related_entity_key\" = '{parentId:D}'"));
    }
}
