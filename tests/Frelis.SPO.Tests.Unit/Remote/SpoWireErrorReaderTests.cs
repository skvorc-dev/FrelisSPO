using System.Reflection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Remote;

/// <summary>The client's reading of the server's error envelope (card P1.F26.10): each code becomes the exception type a local ObjectSpace throws.</summary>
public sealed class SpoWireErrorReaderTests
{
    private static readonly SpoModel Model = new SpoModelBuilder().AddModule<CcModule>().Define().BindRemote();

    private static readonly Guid PostId = Model.FindEntity(typeof(CcPost))!.Metadata.Id.Value;

    // The model's CLR name of the class, as Core's own exceptions name it.
    private static readonly string PostName = Model.FindEntity(typeof(CcPost))!.Metadata.ClrName;

    private static readonly int TitleNumber = Model.FindEntity(typeof(CcPost))!.Metadata.Properties.First(p => p.ClrName == nameof(CcPost.Title)).Number;

    private static readonly Guid UnknownEntity = Guid.Parse("7a1c0f00-5d11-4c3e-9a01-0e5f6b7c8eff");

    private static Exception? Read(string code, Guid? entity = null, int? field = null, int? index = null, SpoWireValue? key = null) =>
        SpoWireErrorReader.ToException(new SpoWireError { Code = code, Entity = entity, Field = field, Index = index, Key = key }, Model);

    [Fact]
    public void FieldNotGrantedNamesEntityAndPropertyFromTheModel()
    {
        var error = Assert.IsType<SpoFieldNotGrantedException>(Read(SpoFieldNotGrantedException.ErrorCode, PostId, TitleNumber));

        Assert.Equal("SPO1169", error.Code);
        Assert.Equal(PostName, error.Entity);
        Assert.Equal(nameof(CcPost.Title), error.Property);
    }

    // Card P1.F26.21: a value type member travels by its packed number, and the client names it as its column's property does.
    [Fact]
    public void AValueTypeMemberIsNamedByItsPackedNumber()
    {
        var model = new SpoModelBuilder().AddModule<TrackedOrderModule>().Define().BindRemote();
        var info = model.FindEntity(typeof(Frelis.SPO.Tests.Unit.Entities.TrackedOrder))!;
        var city = info.ColumnProperties.First(p => p.ClrName == "ShipTo.City").Number;

        var error = Assert.IsType<SpoFieldNotGrantedException>(
            SpoWireErrorReader.ToException(new SpoWireError { Code = SpoFieldNotGrantedException.ErrorCode, Entity = info.Metadata.Id.Value, Field = city }, model));

        Assert.Equal(Frelis.SPO.Core.Schema.ValueMemberNumbers.Of(2, 2), city);
        Assert.Equal("ShipTo.City", error.Property);
    }

    [Fact]
    public void FieldNotGrantedWithUnknownEntityOrFieldUsesPlaceholder()
    {
        var unknownEntity = Assert.IsType<SpoFieldNotGrantedException>(Read(SpoFieldNotGrantedException.ErrorCode, UnknownEntity, TitleNumber));
        var unknownField = Assert.IsType<SpoFieldNotGrantedException>(Read(SpoFieldNotGrantedException.ErrorCode, PostId, 999));
        var nothing = Assert.IsType<SpoFieldNotGrantedException>(Read(SpoFieldNotGrantedException.ErrorCode));

        Assert.Equal((SpoWireErrorReader.UnknownName, SpoWireErrorReader.UnknownName), (unknownEntity.Entity, unknownEntity.Property));
        Assert.Equal((PostName, SpoWireErrorReader.UnknownName), (unknownField.Entity, unknownField.Property));
        Assert.Equal((SpoWireErrorReader.UnknownName, SpoWireErrorReader.UnknownName), (nothing.Entity, nothing.Property));
    }

    [Fact]
    public void QueryNotSupportedBecomesTheLocalType()
    {
        var error = Assert.IsType<SpoQueryNotSupportedException>(Read("SPO1013"));

        Assert.Equal(SpoQueryNotSupportedException.ErrorCode, error.Code);
        Assert.Equal(SpoWireErrorReader.OperatorNotReported, error.Operator);
    }

    // Card P1.F26.23: a refused column, named by entity id and field number, is rebuilt with the local translator's message from the client's model.
    [Fact]
    public void QueryNotSupportedWithAFieldNamesTheColumnFromTheModel()
    {
        var error = Assert.IsType<SpoQueryNotSupportedException>(Read("SPO1013", PostId, TitleNumber));

        Assert.StartsWith(nameof(CcPost.Title) + " (", error.Operator, StringComparison.Ordinal);
        Assert.Equal(SpoWireErrorReader.OperatorNotReported, Assert.IsType<SpoQueryNotSupportedException>(Read("SPO1013", UnknownEntity, TitleNumber)).Operator);
    }

    [Fact]
    public void AccessDeniedCarriesNeutralOperationAndReason()
    {
        var error = Assert.IsType<SpoAccessDeniedException>(Read("SPO1168"));

        Assert.Equal(SpoAccessDeniedException.ErrorCode, error.Code);
        Assert.Equal(SpoWireErrorReader.UnknownName, error.Entity);
        Assert.Equal(SpoWireErrorReader.DeniedOperation, error.Operation);
        Assert.Equal(SpoWireErrorReader.NotReported, error.ReasonCode);
    }

    [Fact]
    public void ConcurrencyNamesEntityAndUsesTheKeyWhenSent()
    {
        var key = Guid.Parse("019a8f3c-6a00-7d2e-8b11-2f6a0c9e4d11");

        var withKey = Assert.IsType<SpoConcurrencyException>(Read(SpoConcurrencyException.ErrorCode, PostId, key: SpoWireValue.From(key)));
        var withoutKey = Assert.IsType<SpoConcurrencyException>(Read(SpoConcurrencyException.ErrorCode, PostId));
        var badKey = Assert.IsType<SpoConcurrencyException>(Read(SpoConcurrencyException.ErrorCode, PostId, key: SpoWireValue.From("not a guid")));
        var unknown = Assert.IsType<SpoConcurrencyException>(Read(SpoConcurrencyException.ErrorCode, UnknownEntity, key: SpoWireValue.From(key)));

        var omittedKey = SpoKeyValue.FromGuid(Guid.Empty);
        Assert.Equal(("SPO1017", PostName, SpoKeyValue.FromGuid(key)), (withKey.Code, withKey.Entity, withKey.Key));
        Assert.Equal(omittedKey, withoutKey.Key);
        Assert.Equal(omittedKey, badKey.Key);
        Assert.Equal((SpoWireErrorReader.UnknownName, omittedKey), (unknown.Entity, unknown.Key));
        Assert.Null(withKey.Object);
    }

    [Fact]
    public void RowMissingIsAnObjectSpaceExceptionWithItsCode()
    {
        var error = Assert.IsType<SpoObjectSpaceException>(Read(SpoObjectSpaceException.RowMissing));

        Assert.Equal("SPO1021", error.Code);
        Assert.Null(error.Key);
    }

    [Fact]
    public void CommitRejectedBuildsOneRejectionFromEntityAndField()
    {
        var error = Assert.IsType<SpoCommitRejectedException>(Read(SpoCommitRejectedException.ErrorCode, PostId, TitleNumber));

        Assert.Equal("SPO1081", error.Code);
        var rejection = Assert.Single(error.Rejections);
        Assert.Equal(PostName, rejection.EntityName);
        Assert.Equal(nameof(CcPost.Title), rejection.PropertyName);
        Assert.IsType<CcPost>(rejection.Entity);
        Assert.Equal(SpoWireErrorReader.NotReported, rejection.Code);
        Assert.Equal(string.Empty, rejection.Message);
    }

    [Fact]
    public void CommitRejectedWithUnknownEntityHasNoLocalException()
    {
        Assert.Null(Read(SpoCommitRejectedException.ErrorCode, UnknownEntity, TitleNumber));
        Assert.Null(Read(SpoCommitRejectedException.ErrorCode));
    }

    [Fact]
    public void FieldRefusedKeepsIndexEntityAndField()
    {
        var error = Assert.IsType<SpoFieldRefusedException>(Read(SpoFieldRefusedException.ErrorCode, PostId, TitleNumber, 3));
        var unknown = Assert.IsType<SpoFieldRefusedException>(Read(SpoFieldRefusedException.ErrorCode, UnknownEntity, 999, 0));

        Assert.Equal(("SPO1218", 3, PostId, TitleNumber), (error.Code, error.Index, error.Entity, error.Field));
        Assert.Equal((UnknownEntity, 999), (unknown.Entity, unknown.Field));
        Assert.Null(Read(SpoFieldRefusedException.ErrorCode, PostId, TitleNumber));
    }

    [Fact]
    public void ReferencedObjectNamesTheDeletedClassAndNoReferringClass()
    {
        var error = Assert.IsType<SpoReferencedObjectException>(Read(SpoReferencedObjectException.ErrorCode, PostId));
        var unknown = Assert.IsType<SpoReferencedObjectException>(Read(SpoReferencedObjectException.ErrorCode));

        Assert.Equal(("SPO1110", PostName), (error.Code, error.Entity));
        Assert.Empty(error.Referrers);
        Assert.Null(error.Object);
        Assert.Contains(SpoWireErrorReader.UnknownName, error.Message, StringComparison.Ordinal);
        Assert.Equal(SpoWireErrorReader.UnknownName, unknown.Entity);
    }

    [Theory]
    [InlineData("SPO1113", typeof(SpoLockTimeoutException))]
    [InlineData("SPO1114", typeof(SpoDeadlockException))]
    [InlineData("SPO1115", typeof(SpoSerializationException))]
    public void TransientLockCodesBecomeTheirSubclass(string code, Type expected)
    {
        var error = Read(code);

        Assert.IsType(expected, error);
        Assert.Equal(code, Assert.IsAssignableFrom<SpoTransientLockException>(error).Code);
        Assert.Null(error!.InnerException);
    }

    [Fact]
    public void LockConflictBecomesTheLocalType()
    {
        var error = Assert.IsType<SpoLockConflictException>(Read("SPO1116"));

        Assert.Equal(SpoLockConflictException.ErrorCode, error.Code);
    }

    [Theory]
    [InlineData("SPO1028", typeof(SpoUniqueViolationException))]
    [InlineData("SPO1029", typeof(SpoForeignKeyViolationException))]
    [InlineData("SPO1030", typeof(SpoNotNullViolationException))]
    [InlineData("SPO1031", typeof(SpoCheckViolationException))]
    public void ConstraintCodesBecomeTheirSubclassWithEntityOnly(string code, Type expected)
    {
        var known = Read(code, PostId);
        var unknown = Read(code, UnknownEntity);

        Assert.IsType(expected, known);
        var violation = Assert.IsAssignableFrom<SpoConstraintViolationException>(known);
        Assert.Equal((code, PostName), (violation.Code, violation.Entity));
        Assert.Null(violation.Table);
        Assert.Null(violation.Constraint);
        Assert.Empty(violation.Columns);
        Assert.Null(Assert.IsAssignableFrom<SpoConstraintViolationException>(unknown).Entity);
    }

    [Theory]
    [InlineData("SPO1027")]
    [InlineData("SPO1200")]
    [InlineData("SPO9999")]
    [InlineData("")]
    public void CodeWithoutLocalTypeReturnsNull(string code) =>
        Assert.Null(Read(code, PostId, TitleNumber));

    /// <summary>Every code of <see cref="Frelis.SPO.Core.Data.SpoValueException"/>.</summary>
    private static readonly string[] AllValueCodes =
    [
        "SPO1007", "SPO1018", "SPO1019", "SPO1022", "SPO1026", "SPO1036", "SPO1037", "SPO1039", "SPO1075", "SPO1077", "SPO1084", "SPO1105", "SPO1123",
        "SPO1187", "SPO1231", "SPO1261", "SPO1262", "SPO1317", "SPO1506",
    ];

    public static TheoryData<string> ValueCodes() => new(AllValueCodes);

    // Card P1.F26.22: a value error is SpoValueException with the same code; the table and column are the client's own names of the field the server
    // named by entity id and number, and the message holds the code and those names only.
    [Theory]
    [MemberData(nameof(ValueCodes))]
    public void AValueCodeBecomesSpoValueExceptionWithTheClientsNamesOfTheField(string code)
    {
        var error = Assert.IsType<Frelis.SPO.Core.Data.SpoValueException>(Read(code, PostId, TitleNumber));

        Assert.Equal((code, "CcPost", "Title"), (error.Code, error.Table, error.Column));
        Assert.Contains(code, error.Message, StringComparison.Ordinal);
        Assert.Null(error.InnerException);
    }

    [Theory]
    [MemberData(nameof(ValueCodes))]
    public void AValueCodeWithoutAKnownFieldHasEmptyTableAndColumn(string code)
    {
        foreach (var error in new[] { Read(code), Read(code, PostId), Read(code, PostId, 999), Read(code, UnknownEntity, TitleNumber) })
        {
            var value = Assert.IsType<Frelis.SPO.Core.Data.SpoValueException>(error);
            Assert.Equal((code, "", ""), (value.Code, value.Table, value.Column));
            Assert.Contains(code, value.Message, StringComparison.Ordinal);
        }
    }

    // Every SpoValueException code constant is one the reader maps, including provider codes that have no public constant.
    [Fact]
    public void EveryValueCodeConstantIsMapped()
    {
        const BindingFlags codeFields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var constants = typeof(Frelis.SPO.Core.Data.SpoValueException).GetFields(codeFields)
            .Where(static field => field.IsLiteral).Select(static field => field.GetRawConstantValue()).OfType<string>().Order().ToList();

        Assert.Equal(constants, AllValueCodes.Order().ToList());
        Assert.All(constants, code => Assert.True(Frelis.SPO.Core.Data.SpoValueException.IsCode(code)));
    }

    [Fact]
    public void ScalarOverflowIsOverflowException()
    {
        Assert.IsType<OverflowException>(Read("SPO1226"));
        Assert.IsType<OverflowException>(Read(SpoWireErrorReader.ScalarOverflowCode, PostId, TitleNumber));
    }

    [Fact]
    public void FieldAccessRequiredNamesTheClassAndPropertyFromTheModel()
    {
        var error = Assert.IsType<SpoObjectSpaceException>(Read(SpoObjectSpaceException.FieldAccessRequired, PostId, TitleNumber));
        var unknown = Assert.IsType<SpoObjectSpaceException>(Read(SpoObjectSpaceException.FieldAccessRequired));

        Assert.Equal("SPO1170", error.Code);
        Assert.Contains(PostName, error.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(CcPost.Title), error.Message, StringComparison.Ordinal);
        Assert.Contains(SpoWireErrorReader.UnknownName, unknown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownStoredTypeNamesTheClientsTableAndNoKey()
    {
        var error = Assert.IsType<SpoObjectSpaceException>(Read(SpoObjectSpaceException.UnknownStoredType, PostId));

        Assert.Equal("SPO1188", error.Code);
        Assert.Contains("CcPost", error.Message, StringComparison.Ordinal);
        Assert.Null(error.Key);
        Assert.Equal("SPO1188", Assert.IsType<SpoObjectSpaceException>(Read(SpoObjectSpaceException.UnknownStoredType)).Code);
    }

    [Fact]
    public void QueryFilterEntityMismatchNamesOnlyTheQueriedClass()
    {
        var error = Assert.IsType<SpoObjectSpaceException>(Read(SpoObjectSpaceException.QueryFilterEntityMismatch, PostId));

        Assert.Equal("SPO1164", error.Code);
        Assert.Contains(PostName, error.Message, StringComparison.Ordinal);
        Assert.Contains(SpoWireErrorReader.UnknownName, error.Message, StringComparison.Ordinal);
    }
}

public sealed class TrackedOrderModule : Frelis.SPO.Abstractions.Modules.ISpoModule
{
    public IEnumerable<Frelis.SPO.Abstractions.Metadata.EntityMetadata> Entities => [Frelis.SPO.Tests.Unit.Entities.TrackedOrder.SpoMetadata];
}
