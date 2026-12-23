using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Security;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

/// <summary>The client's side of erased content, the commit's file and subject refusals, and the security codes without a type the client can build.</summary>
public sealed class SpoWireServerRefusalTests
{
    private static readonly SpoModel Model = new SpoModelBuilder().Define().BindRemote();

    [Theory]
    [InlineData(SpoObjectSpaceException.FileAlreadyOwned)]
    [InlineData(SpoObjectSpaceException.FileWithoutOwner)]
    [InlineData(SpoObjectSpaceException.FileWithoutContent)]
    [InlineData(SpoObjectSpaceException.SubjectMissing)]
    public void ARefusedFileOrSubjectBecomesTheLocalException(string code)
    {
        var rebuilt = Assert.IsType<SpoObjectSpaceException>(SpoWireErrorReader.ToException(new SpoWireError { Code = code }, Model));

        Assert.Equal(code, rebuilt.Code);
        Assert.Contains(SpoWireErrorReader.UnknownName, rebuilt.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ErasedContentWithoutAFileOfTheClientHasNoId()
    {
        var rebuilt = Assert.IsType<SpoContentErasedException>(
            SpoWireErrorReader.ToException(new SpoWireError { Code = SpoContentErasedException.ErrorCode }, Model));

        Assert.Equal(Guid.Empty, rebuilt.FileId);
    }

    [Theory]
    [InlineData(SpoSecurityContextExpiredException.ErrorCode)]
    [InlineData(SpoSecurityException.SecurityDataDenied)]
    [InlineData(SpoSecurityException.AdministratorRequired)]
    public void ASecurityCodeHasNoTypeCoreCanBuild(string code) => Assert.Null(SpoWireErrorReader.ToException(new SpoWireError { Code = code }, Model));

    // The server maps these through an internal interface of Core: a type that lost it would answer the generic error again.
    [Theory]
    [InlineData(typeof(SpoSecurityException))]
    [InlineData(typeof(SpoSecurityContextExpiredException))]
    public void TheSecurityExceptionsAreSeenByTheServer(Type type) => Assert.True(typeof(ISpoWireSecurityFailure).IsAssignableFrom(type));

    private static readonly SpoModel PostModel = new SpoModelBuilder().AddModule<CcModule>().Define().BindRemote();

    private static SpoWireError Rejected(string? reason, Guid? entity = null) =>
        new() { Code = SpoCommitRejectedException.ErrorCode, Reason = reason, Entity = entity };

    [Theory]
    [InlineData("SPO1305", "SPO1305")]
    [InlineData("SPO1306", "SPO1306")]
    [InlineData(null, SpoWireErrorReader.NotReported)]
    [InlineData("", SpoWireErrorReader.NotReported)]
    [InlineData("PERIOD", SpoWireErrorReader.NotReported)]
    [InlineData("SPO1302", SpoWireErrorReader.NotReported)]
    [InlineData("SPO1306\nSECRET", SpoWireErrorReader.NotReported)]
    public void ARejectionKeepsOnlyACodeTheServerMaySend(string? reason, string expected)
    {
        var post = PostModel.FindEntity(typeof(CcPost))!.Metadata.Id.Value;

        var rebuilt = Assert.IsType<SpoCommitRejectedException>(SpoWireErrorReader.ToException(Rejected(reason, post), PostModel));

        var rejection = Assert.Single(rebuilt.Rejections);
        Assert.Equal((expected, string.Empty), (rejection.Code, rejection.Message));
    }

    // Without a class there is no object to reject: the client's own exception then carries the listed code, else the commit's.
    [Theory]
    [InlineData("SPO1306", "SPO1306")]
    [InlineData("PERIOD", SpoCommitRejectedException.ErrorCode)]
    [InlineData(null, SpoCommitRejectedException.ErrorCode)]
    public void ARejectionWithoutAClassHasTheListedCodeOrTheCommitsCode(string? reason, string expected)
    {
        var error = Rejected(reason);

        Assert.Null(SpoWireErrorReader.ToException(error, Model));
        Assert.Equal(expected, SpoWireErrorReader.UntypedCode(error));
    }

    [Fact]
    public void AnotherErrorsReasonDoesNotReplaceItsCode() =>
        Assert.Equal("SPO1225", SpoWireErrorReader.UntypedCode(new SpoWireError { Code = "SPO1225", Reason = "SPO1306" }));
}
