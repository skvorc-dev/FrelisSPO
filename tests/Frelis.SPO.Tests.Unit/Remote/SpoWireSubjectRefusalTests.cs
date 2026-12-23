using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Remote;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

/// <summary>The client's reading of a write refused for a restricted or erased data subject (D-94, SPO1482 and SPO1481).</summary>
public sealed class SpoWireSubjectRefusalTests
{
    private static readonly SpoModel Model = new SpoModelBuilder().AddModule<CcModule>().Define().BindRemote();

    private static readonly Guid PostId = Model.FindEntity(typeof(CcPost))!.Metadata.Id.Value;

    private static readonly string PostName = Model.FindEntity(typeof(CcPost))!.Metadata.ClrName;

    [Fact]
    public void ARestrictionNamesBothClassesAndTheOperationFromTheModel()
    {
        var error = Assert.IsType<SpoSubjectRestrictedException>(SpoWireErrorReader.ToException(
            new SpoWireError { Code = "SPO1482", Entity = PostId, SubjectEntity = PostId, Operation = (int)SpoWriteOperation.Delete }, Model));

        Assert.Equal(("SPO1482", PostName, SpoWriteOperation.Delete, PostName), (error.Code, error.Entity, error.Operation, error.SubjectEntity));
    }

    [Fact]
    public void AnErasureNamesTheClassesAndTheFieldFromTheModel()
    {
        var number = Model.FindEntity(typeof(CcPost))!.Metadata.Properties.First(p => p.ClrName == nameof(CcPost.Title)).Number;

        var error = Assert.IsType<SpoSubjectErasedException>(SpoWireErrorReader.ToException(
            new SpoWireError { Code = "SPO1481", Entity = PostId, SubjectEntity = PostId, Field = number }, Model));

        Assert.Equal(("SPO1481", PostName, nameof(CcPost.Title), PostName), (error.Code, error.Entity, error.Field, error.SubjectEntity));
    }

    [Theory]
    [InlineData("SPO1481")]
    [InlineData("SPO1482")]
    public void WhatTheServerDidNotSendIsThePlaceholder(string code)
    {
        var error = SpoWireErrorReader.ToException(new SpoWireError { Code = code, Association = "NotOfThisModel" }, Model);

        var names = error switch
        {
            SpoSubjectErasedException erased => new[] { erased.Entity, erased.Field, erased.SubjectEntity },
            SpoSubjectRestrictedException restricted => [restricted.Entity, restricted.SubjectEntity],
            _ => [],
        };
        Assert.NotEmpty(names);
        Assert.All(names, static n => Assert.Equal(SpoWireErrorReader.UnknownName, n));
    }
}
