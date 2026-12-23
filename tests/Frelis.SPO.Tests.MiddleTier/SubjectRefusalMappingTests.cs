using System.Text;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Operations;
using Frelis.SPO.MiddleTier.Pipeline;
using Xunit;
using static Frelis.SPO.Tests.MiddleTier.MiddleTierModel;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>The server's mapping of a write refused for a restricted or erased data subject (D-94, SPO1482 and SPO1481).</summary>
public sealed class SubjectRefusalMappingTests
{
    private static readonly Frelis.SPO.Core.Model.SpoModelDefinition Definition =
        new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<MiddleTierCascadeModule>().Define();

    // Folders are exposed; pages are not.
    private static readonly RemoteAllowlist Allowlist = new(new Dictionary<Guid, SpoRemoteAccess> { [FolderId] = SpoRemoteAccess.Read });

    private static string Body(SpoWireError error) => Encoding.UTF8.GetString(SpoWireJson.Write(error, SpoWireJsonContext.Default.SpoWireError));

    [Fact]
    public void ARestrictionTravelsAsItsCodeClassesAndOperationOnly()
    {
        var mapped = ReadErrors.Map(new SpoSubjectRestrictedException(MtPage.SpoMetadata.ClrName, SpoWriteOperation.Delete, MtFolder.SpoMetadata.ClrName),
            Definition, Allowlist, null)!;

        Assert.Equal(403, mapped.Status);
        Assert.Equal(new SpoWireError { Code = "SPO1482", SubjectEntity = FolderId, Operation = (int)SpoWriteOperation.Delete }, mapped.Envelope);
        Assert.DoesNotContain(PageId.ToString(), Body(mapped.Envelope), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("MtPage", Body(mapped.Envelope), StringComparison.Ordinal);
    }

    [Fact]
    public void AnErasureTravelsAsItsCodeClassesAndFieldNumber()
    {
        var mapped = ReadErrors.Map(new SpoSubjectErasedException(MtFolder.SpoMetadata.ClrName, nameof(MtFolder.Name), MtPage.SpoMetadata.ClrName),
            Definition, Allowlist, null)!;

        Assert.Equal(403, mapped.Status);
        Assert.Equal(new SpoWireError { Code = "SPO1481", Entity = FolderId, Field = 1 }, mapped.Envelope);
        Assert.DoesNotContain("MtPage", Body(mapped.Envelope), StringComparison.Ordinal);
    }

    [Fact]
    public void AnErasureOfAnUnexposedClassNamesNoFieldOrAssociation()
    {
        var mapped = ReadErrors.Map(new SpoSubjectErasedException(MtPage.SpoMetadata.ClrName, "Title", MtPage.SpoMetadata.ClrName),
            Definition, Allowlist, null)!;

        Assert.Equal(new SpoWireError { Code = "SPO1481" }, mapped.Envelope);
    }

    [Fact]
    public void AnErasedProtectedFileTravelsByItsAssociationName()
    {
        var association = MtFolder.SpoMetadata.Associations[0].Name;

        var mapped = ReadErrors.Map(new SpoSubjectErasedException(MtFolder.SpoMetadata.ClrName, association, MtFolder.SpoMetadata.ClrName),
            Definition, Allowlist, null)!;

        Assert.Equal(new SpoWireError { Code = "SPO1481", Entity = FolderId, SubjectEntity = FolderId, Association = association }, mapped.Envelope);
    }
}
