using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Operations;
using Frelis.SPO.MiddleTier.Pipeline;
using Xunit;
using static Frelis.SPO.Tests.MiddleTier.MiddleTierModel;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>
/// The server's mapping of value and model errors (card P1.F26.22): a value error by its code with the entity id and field number of its column,
/// found in the served model, and only for an exposed class; three model errors by their code; and never a table, column, class name or value.
/// </summary>
public sealed class ReadErrorsTests
{
    private static readonly SpoModelDefinition Definition = new SpoModelBuilder().AddModule<MiddleTierCascadeModule>().Define();

    private static readonly SpoModel Model = Definition.BindRemote();

    // Folders, files and images are exposed; pages are not.
    private static readonly RemoteAllowlist Allowlist = new(new Dictionary<Guid, SpoRemoteAccess>
    {
        [FolderId] = SpoRemoteAccess.Read,
        [FileId] = SpoRemoteAccess.Read | SpoRemoteAccess.Create,
        [ImageId] = SpoRemoteAccess.Read,
    });

    // The stored table and column of a field, as a provider names them in a SpoValueException.
    private static (string Table, string Column) Stored(Type entity, int field)
    {
        var info = Model.FindEntity(entity)!;
        return info.StoredName(info.FindColumnByNumber(field));
    }

    private static SpoWireError Envelope(Exception failure, RemoteAllowlist? allowlist = null, SpoModel? model = null)
    {
        var mapped = ReadErrors.Map(failure, Definition, allowlist ?? Allowlist, () => model ?? Model);
        Assert.NotNull(mapped);
        return mapped!.Envelope;
    }

    private static string Body(SpoWireError error) => Encoding.UTF8.GetString(SpoWireJson.Write(error, SpoWireJsonContext.Default.SpoWireError));

    public static TheoryData<string> ValueCodes() =>
    [
        "SPO1007", "SPO1018", "SPO1019", "SPO1022", "SPO1026", "SPO1036", "SPO1037", "SPO1039", "SPO1075", "SPO1077", "SPO1084", "SPO1105", "SPO1123",
        "SPO1187", "SPO1231", "SPO1261",
    ];

    [Theory]
    [MemberData(nameof(ValueCodes))]
    public void AValueErrorTravelsWithItsCodeEntityIdAndFieldNumberOnly(string code)
    {
        var (table, column) = Stored(typeof(MtFolder), 1);

        var mapped = ReadErrors.Map(SpoValueException.FromServer(code, table, column), Definition, Allowlist, () => Model)!;

        Assert.Equal(400, mapped.Status);
        Assert.Equal((code, FolderId, 1), (mapped.Envelope.Code, mapped.Envelope.Entity, mapped.Envelope.Field));
        var body = Body(mapped.Envelope);
        Assert.DoesNotContain(table, body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Name\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public void AColumnOfAHierarchyNamesTheClassThatOwnsTheTableOrTheClassThatHasTheField()
    {
        var (fileTable, path) = Stored(typeof(MtFile), 1);
        var (imageTable, width) = Stored(typeof(MtImage), 3);

        Assert.Equal((FileId, 1), (Envelope(SpoValueException.TextTooLong(fileTable, path, 10)).Entity, Envelope(SpoValueException.TextTooLong(fileTable, path, 10)).Field));
        // The image's own field is stored in its parent's table: only the image has it.
        Assert.Equal(fileTable, imageTable);
        var error = Envelope(SpoValueException.StoredValueInvalid(imageTable, width));
        Assert.Equal((ImageId, 3), (error.Entity, error.Field));
    }

    // Card P1.F26.42: the classes of a hierarchy share the path column; the error names its class, only when the caller may read that class.
    [Fact]
    public void AColumnSharedByAHierarchyNamesTheClassOfTheValueWhenTheCallerMayReadIt()
    {
        var (table, path) = Stored(typeof(MtFile), 1);
        SpoValueException OfImage() => SpoValueException.TextTooLong(table, path, 10).For(MtImage.SpoMetadata.ClrName);

        Assert.Equal((ImageId, 1), (Envelope(OfImage()).Entity, Envelope(OfImage()).Field));
        foreach (var access in new SpoRemoteAccess[] { 0, SpoRemoteAccess.Create })
        {
            var allowed = new Dictionary<Guid, SpoRemoteAccess> { [FileId] = SpoRemoteAccess.Read };
            if (access != 0)
                allowed[ImageId] = access;
            var error = Envelope(OfImage(), new RemoteAllowlist(allowed));
            Assert.Equal((FileId, 1), (error.Entity, error.Field));
            Assert.DoesNotContain(ImageId.ToString(), Body(error), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ASystemFieldIsNamedByItsBaseFieldNumber()
    {
        var (table, column) = Stored(typeof(MtFolder), BaseFieldNumbers.CreatedBy);

        var error = Envelope(SpoValueException.TextTooLong(table, column, 250));

        Assert.Equal((FolderId, BaseFieldNumbers.CreatedBy), (error.Entity, error.Field));
    }

    [Fact]
    public void AValueErrorOfAClassThatIsNotExposedOrUnknownTravelsByItsCodeOnly()
    {
        var (pageTable, text) = Stored(typeof(MtPage), 1);
        var (folderTable, name) = Stored(typeof(MtFolder), 1);

        foreach (var error in new[]
        {
            Envelope(SpoValueException.TextContainsNul(pageTable, text)),
            Envelope(SpoValueException.TextContainsNul("spo_requests", "request_id")),
            Envelope(SpoValueException.TextContainsNul(folderTable, "NoSuchColumn")),
            ReadErrors.Map(SpoValueException.TextContainsNul(folderTable, name), Definition, null, () => Model)!.Envelope,
            ReadErrors.Map(SpoValueException.TextContainsNul(folderTable, name), Definition, Allowlist, () => null)!.Envelope,
            ReadErrors.Map(SpoValueException.TextContainsNul(folderTable, name), Definition)!.Envelope,
        })
        {
            Assert.Equal(("SPO1026", null, null), (error.Code, error.Entity, error.Field));
        }
        // A value error without table and column (a provider's own length error).
        Assert.Equal(("SPO1261", null, null), (Envelope(SpoValueException.ValueTooLong()).Code, Envelope(SpoValueException.ValueTooLong()).Entity, Envelope(SpoValueException.ValueTooLong()).Field));
    }

    [Fact]
    public void AFieldAccessThatDeniesARequiredFieldIsSpo1170WithEntityAndField()
    {
        var failure = new SpoObjectSpaceException(SpoObjectSpaceException.FieldAccessRequired, "a message with names")
        {
            EntityName = MtFolder.SpoMetadata.ClrName,
            PropertyName = nameof(MtFolder.Name),
        };

        var mapped = ReadErrors.Map(failure, Definition, Allowlist, () => Model)!;

        Assert.Equal(403, mapped.Status);
        Assert.Equal(("SPO1170", FolderId, 1), (mapped.Envelope.Code, mapped.Envelope.Entity, mapped.Envelope.Field));
        Assert.DoesNotContain("message", Body(mapped.Envelope), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SpoObjectSpaceException.UnknownStoredType)]
    [InlineData(SpoObjectSpaceException.QueryFilterEntityMismatch)]
    public void AnInconsistentStoredTypeOrFilterIsItsCodeWithTheExposedEntityOnly(string code)
    {
        var exposed = new SpoObjectSpaceException(code, "names", new Frelis.SPO.Abstractions.Entities.SpoKeyValue(Guid.CreateVersion7()))
        {
            EntityName = MtFile.SpoMetadata.ClrName,
        };
        var hidden = new SpoObjectSpaceException(code, "names") { EntityName = MtPage.SpoMetadata.ClrName };

        var mapped = ReadErrors.Map(exposed, Definition, Allowlist, () => Model)!;

        Assert.Equal(500, mapped.Status);
        Assert.Equal((code, FileId, null, null), (mapped.Envelope.Code, mapped.Envelope.Entity, mapped.Envelope.Field, mapped.Envelope.Key));
        Assert.Equal((code, null), (Envelope(hidden).Code, Envelope(hidden).Entity));
    }

    // Card P1.F26.23: a column the server refuses by the local translator's rule travels as entity id and field number, never as its name.
    [Fact]
    public void ARefusedQueryColumnTravelsAsEntityAndFieldOnlyForAnExposedClass()
    {
        var mapped = ReadErrors.Map(SpoQueryNotSupportedException.ForColumn("Name", "decimal", FolderId, 1), Definition, Allowlist, () => Model)!;

        Assert.Equal(400, mapped.Status);
        Assert.Equal((SpoQueryNotSupportedException.ErrorCode, FolderId, 1), (mapped.Envelope.Code, mapped.Envelope.Entity, mapped.Envelope.Field));
        Assert.DoesNotContain("Name", Body(mapped.Envelope), StringComparison.Ordinal);
        var hidden = Envelope(SpoQueryNotSupportedException.ForColumn("Title", "decimal", PageId, 1));
        Assert.Equal((SpoQueryNotSupportedException.ErrorCode, (Guid?)null, (int?)null), (hidden.Code, hidden.Entity, hidden.Field));
    }

    [Fact]
    public void OtherObjectSpaceErrorsStayTheGenericFailure() =>
        Assert.Null(ReadErrors.Map(new SpoObjectSpaceException(SpoObjectSpaceException.ConcurrentUse, "x") { EntityName = MtFolder.SpoMetadata.ClrName },
            Definition, Allowlist, () => Model));

    // Card P1.F26.27: an entity id and field number travel only for an exposed class, on every branch that carries one.
    public static TheoryData<string> ClassBranches() => ["notGranted", "refused", "concurrency", "unique", "referenced", "rejected", "restricted", "erased"];

    private static Exception Failure(string branch, string clrName, Guid id) => branch switch
    {
        "notGranted" => new Frelis.SPO.Abstractions.Exceptions.SpoFieldNotGrantedException(clrName, "Name"),
        "refused" => new SpoFieldRefusedException(0, id, clrName, 1),
        "concurrency" => new SpoConcurrencyException(clrName, new SpoKeyValue(1L)),
        "unique" => new SpoUniqueViolationException(null, "t", "ix", ["c"], clrName),
        "restricted" => new Frelis.SPO.Abstractions.Exceptions.SpoSubjectRestrictedException(clrName, SpoWriteOperation.Update, clrName),
        "erased" => new Frelis.SPO.Abstractions.Exceptions.SpoSubjectErasedException(clrName, "Name", clrName),
        "rejected" => new SpoCommitRejectedException([new SpoRejection(null!, clrName, new SpoKeyValue(1L), "no", "not reported", "Name")]), // the mapping reads no entity
        _ => new SpoReferencedObjectException(clrName, new SpoKeyValue(1L), "not reported"),
    };

    [Theory]
    [MemberData(nameof(ClassBranches))]
    public void AnEntityIdTravelsOnlyForAnExposedClassOnEveryBranch(string branch)
    {
        var exposed = Envelope(Failure(branch, MtFolder.SpoMetadata.ClrName, FolderId));
        var hidden = Envelope(Failure(branch, MtPage.SpoMetadata.ClrName, PageId));

        Assert.Equal(FolderId, exposed.Entity);
        Assert.Null(hidden.Entity);
        Assert.Null(hidden.Field);
        Assert.Null(hidden.SubjectEntity);
        Assert.DoesNotContain(PageId.ToString(), Body(hidden), StringComparison.OrdinalIgnoreCase);
    }
}
