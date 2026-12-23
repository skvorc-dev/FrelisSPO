using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Operations;
using Frelis.SPO.MiddleTier.Pipeline;
using Xunit;
using static Frelis.SPO.Tests.MiddleTier.MiddleTierModel;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>
/// The server's mapping of erased content, the commit's file and personal-subject refusals and the security package's codes: the code alone, and
/// nothing for every other code, so it stays the generic failure.
/// </summary>
public sealed class ServerRefusalMappingTests
{
    private static readonly SpoModelDefinition Definition = new SpoModelBuilder().AddModule<MiddleTierCascadeModule>().Define();

    // Every class of the failures below is exposed, so a class id or name would show if it travelled.
    private static readonly RemoteAllowlist Allowlist = new(new Dictionary<Guid, SpoRemoteAccess> { [FolderId] = SpoRemoteAccess.Read });

    private sealed class SecurityFailure(string code) : Exception("SECRET-TEXT"), ISpoWireSecurityFailure
    {
        public string Code => code;
    }

    private static string Body(SpoWireError error) => Encoding.UTF8.GetString(SpoWireJson.Write(error, SpoWireJsonContext.Default.SpoWireError));

    private static void TravelsByItsCodeOnly(Exception failure, int status, string code)
    {
        var mapped = ReadErrors.Map(failure, Definition, Allowlist, null)!;

        Assert.Equal(status, mapped.Status);
        Assert.Equal(new SpoWireError { Code = code }, mapped.Envelope);
        Assert.Equal($"{{\"code\":\"{code}\"}}", Body(mapped.Envelope));
    }

    [Fact]
    public void ErasedContentIsItsCodeWithoutTheFileId() =>
        TravelsByItsCodeOnly(new SpoContentErasedException(Guid.CreateVersion7()), 404, "SPO1422");

    [Theory]
    [InlineData(SpoObjectSpaceException.FileAlreadyOwned)]
    [InlineData(SpoObjectSpaceException.FileWithoutOwner)]
    [InlineData(SpoObjectSpaceException.FileWithoutContent)]
    [InlineData(SpoObjectSpaceException.SubjectMissing)]
    public void ARefusedFileOrSubjectIsItsCodeOnly(string code) =>
        TravelsByItsCodeOnly(new SpoObjectSpaceException(code, $"{MtFolder.SpoMetadata.ClrName} SECRET-TEXT", new(Guid.CreateVersion7())), 422, code);

    [Theory]
    [InlineData("SPO1311", 401)]
    [InlineData("SPO1306", 403)]
    [InlineData("SPO1307", 403)]
    public void AListedSecurityCodeTravelsAlone(string code, int status) => TravelsByItsCodeOnly(new SecurityFailure(code), status, code);

    // Sign-in, account, password and set-up codes of the security package tell more than a caller may learn, or are the server's own fault.
    [Theory]
    [InlineData("SPO1298")]
    [InlineData("SPO1299")]
    [InlineData("SPO1371")]
    [InlineData("SPO1373")]
    [InlineData("SPO1374")]
    [InlineData("SPO1375")]
    [InlineData("SPO1376")]
    public void AnyOtherSecurityCodeStaysTheGenericFailure(string code) => Assert.Null(ReadErrors.Map(new SecurityFailure(code), Definition, Allowlist, null));

    public static TheoryData<Exception> ServerFaults() =>
    [
        new SpoCiphertextInvalidException(MtFolder.SpoMetadata.ClrName, "Name"),
        new SpoTenantKeyUnavailableException(Guid.CreateVersion7(), null),
        new SpoTenantKeyMismatchException(Guid.CreateVersion7()),
        new SpoKeyUnknownException(Guid.CreateVersion7()),
        new SpoObjectSpaceException(SpoObjectSpaceException.FileIdTaken, "SECRET-TEXT"),
    ];

    [Theory]
    [MemberData(nameof(ServerFaults), DisableDiscoveryEnumeration = true)]
    public void KeyCiphertextAndTakenIdFailuresStayTheGenericFailure(Exception failure) =>
        Assert.Null(ReadErrors.Map(failure, Definition, Allowlist, null));

    private static SpoCommitRejectedException Rejected(params string[] codes) => new(
        [.. codes.Select(code => new SpoRejection(null!, MtFolder.SpoMetadata.ClrName, new SpoKeyValue(1L), code, "SECRET-TEXT"))]); // the mapping reads no entity

    [Theory]
    [InlineData("SPO1304")]
    [InlineData("SPO1305")]
    [InlineData("SPO1306")]
    [InlineData("SPO1307")]
    [InlineData("SPO1308")]
    [InlineData("SPO1309")]
    public void AListedRejectionCodeTravelsAsTheReasonWithoutItsText(string code)
    {
        var mapped = ReadErrors.Map(Rejected(code), Definition, Allowlist, null)!;

        Assert.Equal(422, mapped.Status);
        Assert.Equal(new SpoWireError { Code = SpoCommitRejectedException.ErrorCode, Entity = FolderId, Reason = code }, mapped.Envelope);
        Assert.DoesNotContain("SECRET-TEXT", Body(mapped.Envelope), StringComparison.Ordinal);
    }

    // An application's own code, even one that carries a value, and the security codes that tell of stored data: none travels.
    [Theory]
    [InlineData("PERIOD")]
    [InlineData("invoice 2026-17 is closed")]
    [InlineData("SPO13060")]
    [InlineData("spo1306")]
    [InlineData("SPO1301")]
    [InlineData("SPO1302")]
    [InlineData("SPO1303")]
    [InlineData("SPO1310")]
    [InlineData("SPO1346")]
    [InlineData("SPO1376")]
    public void AnyOtherRejectionCodeStaysOnTheServer(string code) =>
        Assert.Null(ReadErrors.Map(Rejected(code), Definition, Allowlist, null)!.Envelope.Reason);

    [Fact]
    public void OnlyTheFirstRejectionsCodeIsConsidered() =>
        Assert.Null(ReadErrors.Map(Rejected("PERIOD", "SPO1306"), Definition, Allowlist, null)!.Envelope.Reason);

    // A security class is never exposed: its rejection still tells why, and names no class.
    [Fact]
    public void AListedCodeOfAClassTheCallerMayNotSeeNamesNoClass()
    {
        var mapped = ReadErrors.Map(Rejected("SPO1306"), Definition, new(new Dictionary<Guid, SpoRemoteAccess>()), null)!;

        Assert.Equal(new SpoWireError { Code = SpoCommitRejectedException.ErrorCode, Reason = "SPO1306" }, mapped.Envelope);
    }
}
