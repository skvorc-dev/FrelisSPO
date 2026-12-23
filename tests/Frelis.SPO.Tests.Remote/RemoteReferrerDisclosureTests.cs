using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>A folder that is deleted for good.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4f01"), SpoSoftDelete(false)]
public sealed partial class RrFolder : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("RrDoc-Folder")] public partial SpoCollection<RrDoc> Docs { get; }
}

/// <summary>A document in a folder; a read rule hides the ones with a high level.</summary>
[SpoEntity("5c1d7e90-3a4b-4c25-8d6f-0e1a2b3c4f02")]
public sealed partial class RrDoc : SPOLiteObject<int>
{
    [SpoField(1)] public int Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }

    [SpoField(2), SpoAssociation("RrDoc-Folder")] public partial RrFolder? Folder { get; set; }
}

public sealed class RemoteReferrerModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RrFolder.SpoMetadata, RrDoc.SpoMetadata];
}

/// <summary>
/// What a delete blocked by referrers tells a remote client (card DOCS.PROOF3, site/middle-tier.md, "Writes and errors"): the keys of referring rows the
/// caller may read, never a key or a count of the hidden ones.
/// </summary>
/// <remarks>Derive it with the provider's <see cref="RemoteFixture"/>.</remarks>
public abstract class RemoteReferrerDisclosureTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int Visible = 700101;
    private const int Hidden = 987654;

    private sealed class HideHighLevels : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == RrDoc.SpoMetadata.ClrName && operation == SpoOperation.Read ? SpoFilter.FromLambda<RrDoc>(d => d.Level < 100) : null;
    }

    private (SpoModel Model, Guid Folder) Seed(params (int Id, int Level)[] docs)
    {
        Guid id;
        using (var space = Db.OpenObjectSpace(new SpoModelBuilder().AddModule<RemoteReferrerModule>().Build(NewProvider())))
        {
            var folder = space.CreateObject<RrFolder>();
            folder.Name = "f";
            foreach (var (key, level) in docs)
            {
                var doc = space.CreateObject<RrDoc>(key);
                (doc.Level, doc.Folder) = (level, folder);
            }
            space.CommitChanges();
            id = folder.Id;
        }
        return (new SpoModelBuilder().AddModule<RemoteReferrerModule>().UseQueryFilter(new HideHighLevels()).Build(NewProvider()), id);
    }

    private SpoReferencedObjectException Delete(SpoModel model, Guid folder)
    {
        using var space = Db.OpenObjectSpace(model);
        space.Delete(space.GetObjectByKey<RrFolder>(folder)!);
        return Assert.Throws<SpoReferencedObjectException>(space.CommitChanges);
    }

    private long Folders() => Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"RrFolder\""), CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void ABlockedDeleteNamesOnlyTheReferringRowsTheRemoteCallerMayRead()
    {
        var (model, folder) = Seed((Visible, 1), (Hidden, 500));

        var error = Delete(model, folder);

        var referrers = Assert.Single(error.Referrers);
        Assert.Equal([Visible], referrers.Keys.Select(k => (int)k.Values[0]));
        Assert.Equal(0, referrers.HiddenCount);
        Assert.DoesNotContain(Hidden.ToString(CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
        Assert.Equal(1L, Folders());
    }

    [ConformanceFact]
    public void ADeleteBlockedOnlyByHiddenRowsGivesTheRemoteCallerNoKeyAndNoCount()
    {
        var (model, folder) = Seed((Hidden, 500), (Hidden + 1, 500));

        var error = Delete(model, folder);

        Assert.All(error.Referrers, r =>
        {
            Assert.Empty(r.Keys);
            Assert.Equal(0, r.HiddenCount);
        });
        Assert.DoesNotContain(Hidden.ToString(CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
        Assert.Equal(1L, Folders());
    }
}
