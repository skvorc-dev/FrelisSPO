using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public abstract class AuditLinkVisibilityTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class ReadAuditAccess : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(permission == SpoAuditPermission.Read);
    }

    private sealed class EndpointFilter(string rule) : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context)
        {
            if (operation != SpoOperation.Read)
                return null;
            return rule switch
            {
                "deny-tag" when type.Id == AuditBasicTag.SpoMetadata.Id => SpoFilter.False,
                "deny-article" when type.Id == AuditValuesArticle.SpoMetadata.Id => SpoFilter.False,
                "restrict-article" when type.Id == AuditValuesArticle.SpoMetadata.Id => SpoFilter.FromLambda<AuditValuesArticle>(a => a.Title == "allowed"),
                "allow-article" when type.Id == AuditValuesArticle.SpoMetadata.Id => SpoFilter.True,
                "deny-credit" when type.Id == HaCreditNote.SpoMetadata.Id => SpoFilter.False,
                "deny-root" when type.Id == HaDocument.SpoMetadata.Id => SpoFilter.False,
                _ => null,
            };
        }
    }

    private ISpoObjectSpaceFactory Factory(string rule, bool hierarchy = false)
    {
        var builder = new SpoModelBuilder().UseAudit(SpoAuditLevel.Changes, a => a.NoSeals());
        if (hierarchy)
            builder.AddModule<HierarchyAssociationModule>();
        else
            builder.AddModule<AuditLinkModule>();
        return Db.CreateFactory(builder.Define(), o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseAuditAccess(new ReadAuditAccess());
            o.UseQueryFilter(new EndpointFilter(rule));
        });
    }

    private static ISpoObjectSpace OpenReader(ISpoObjectSpaceFactory factory) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = "link-auditor") });

    private static bool IsLink(SpoAuditEntry e) => e.Kind is SpoAuditKind.LinkAdded or SpoAuditKind.LinkRemoved;

    [ConformanceTheory]
    [InlineData("deny-tag", false)]
    [InlineData("deny-article", false)]
    [InlineData("restrict-article", false)]
    [InlineData("allow-article", true)]
    public async Task BothEndsMustBeReadableForLinkAuditQueriesAndForObject(string rule, bool visible)
    {
        using var factory = Factory(rule);
        await factory.ActivateAsync();
        Guid tagId;
        Guid articleId;
        using (var sys = factory.CreateSystemObjectSpace("seed-links"))
        {
            var tag = sys.CreateObject<AuditBasicTag>();
            tag.Name = "label";
            var article = sys.CreateObject<AuditValuesArticle>();
            article.Title = "allowed";
            article.Tags.Add(tag);
            await sys.CommitChangesAsync();
            tagId = tag.Id;
            articleId = article.Id;
            article.Tags.Remove(tag);
            await sys.CommitChangesAsync();
            Assert.Equal(2, (await sys.Audit.Query().ToListAsync()).Count(IsLink));
        }
        using var reader = OpenReader(factory);
        foreach (var kind in new[] { SpoAuditKind.LinkAdded, SpoAuditKind.LinkRemoved })
        {
            var query = reader.Audit.Query().ByKind(kind);
            Assert.Equal(visible ? 1L : 0L, await query.CountAsync());
            Assert.Equal(visible ? 1 : 0, (await query.Take(1).ToListAsync()).Count);
            Assert.Equal(visible ? 1 : 0, query.ToList().Count);
        }
        // The visible endpoint's history must not disclose a hidden related endpoint.
        SPOLiteObject endpoint = rule == "deny-tag"
            ? (await reader.GetObjectByKeyAsync<AuditValuesArticle>(articleId))!
            : (await reader.GetObjectByKeyAsync<AuditBasicTag>(tagId))!;
        var history = await reader.Audit.ForObjectAsync(endpoint, includeAggregated: true);
        Assert.Equal(visible ? 2 : 0, history.Count(IsLink));
    }

    [ConformanceTheory]
    [InlineData("deny-credit", 1)]
    [InlineData("deny-root", 0)]
    public async Task ConcreteAndUnloadedHierarchyEndsRespectReadRestrictionsBeforePaging(string rule, int visibleAdded)
    {
        using var factory = Factory(rule, hierarchy: true);
        await factory.ActivateAsync();
        Guid tagId;
        Guid invoiceId;
        using (var sys = factory.CreateSystemObjectSpace("seed-hierarchy"))
        {
            var tag = sys.CreateObject<HaTag>(Guid.NewGuid());
            tag.Label = "tag";
            var invoice = sys.CreateObject<HaInvoice>(Guid.NewGuid());
            invoice.Number = "invoice";
            invoice.Tags.Add(tag);
            await sys.CommitChangesAsync();
            tagId = tag.Id;
            invoiceId = invoice.Id;
            var credit = sys.CreateObject<HaCreditNote>(Guid.NewGuid());
            credit.Number = "credit";
            credit.Tags.Add(tag);
            // The restricted concrete entry is newer than the visible invoice link.
            await sys.CommitChangesAsync();
        }
        using (var sys = factory.CreateSystemObjectSpace("delete-unloaded-links"))
        {
            var tag = (await sys.GetObjectByKeyAsync<HaTag>(tagId))!;
            Assert.False(tag.Documents.IsLoaded);
            sys.Delete(tag);
            await sys.CommitChangesAsync();
            var removed = await sys.Audit.Query().ByKind(SpoAuditKind.LinkRemoved).ToListAsync();
            Assert.Equal(2, removed.Count);
            Assert.All(removed, e => Assert.Equal(HaDocument.SpoMetadata.Id.Value, e.EntityId));
            Assert.Equal(2L, await sys.Audit.Query().ByKind(SpoAuditKind.LinkAdded).CountAsync());
        }
        using var reader = OpenReader(factory);
        var added = reader.Audit.Query().ByKind(SpoAuditKind.LinkAdded);
        Assert.Equal((long)visibleAdded, await added.CountAsync());
        var firstPage = await added.Take(1).ToListAsync();
        Assert.Equal(visibleAdded, firstPage.Count);
        if (visibleAdded != 0)
            Assert.Equal(invoiceId.ToString("D"), Assert.Single(firstPage).EntityKey);
        Assert.Empty(await added.Skip(1).Take(1).ToListAsync());
        Assert.Empty(await reader.Audit.Query().ByKind(SpoAuditKind.LinkRemoved).ToListAsync());
        Assert.Equal(0L, await reader.Audit.Query().ByKind(SpoAuditKind.LinkRemoved).CountAsync());
    }
}
