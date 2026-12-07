using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>Card P1.F19.2 on SQL Server: a view lives in the layer's schema, as its tables do, and a constant with no exact form is an activation error.</summary>
public sealed class SqlServerViewSchemaTests
{
    private static Frelis.SPO.Provider.SqlServer.SqlServerProvider InSchema(string schema) =>
        new("Server=127.0.0.1,1;Connect Timeout=1", options => options.UseSchema(schema));

    [Fact]
    public void ViewsAreCreatedDroppedAndReadInTheSchemaOfTheTables()
    {
        var provider = InSchema("spo_test");
        var create = ViewGolden.Render(provider);
        Assert.Contains("CREATE VIEW [spo_test].[v_VdOpenView] AS", create, StringComparison.Ordinal);
        Assert.Contains("FROM [spo_test].[VdInvoice]", create, StringComparison.Ordinal);
        // An outer view reads the inner view by its qualified name as well.
        Assert.Contains("CREATE VIEW [spo_test].[v_VdBigOpenView] AS", create, StringComparison.Ordinal);
        Assert.Contains("FROM [spo_test].[v_VdOpenView]", create, StringComparison.Ordinal);
        Assert.DoesNotContain("[dbo]", create, StringComparison.Ordinal);
        var drops = ViewGolden.RenderDrops(provider);
        Assert.Contains("DROP VIEW [spo_test].[v_VdOpenView];", drops, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP VIEW [v_", drops, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x0000)]
    [InlineData(0xD800)]
    [InlineData(0xDC00)]
    public void ATextThatHasNoExactFormIsAnActivationErrorWithoutTheValue(int code)
    {
        var text = "marker-" + (char)code + "-end";
        VdHandModule.Next = [ViewDefinitionTests.Hand("24", "Bad", s => s.Query<VdInvoice>().Where(i => i.Number == text).Select(i => new VdRow { Id = i.Id, Number = i.Number }))];
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<VdHandModule>().Build(InSchema("dbo")));
        Assert.Equal(SpoModelException.ViewDefinitionNotSupported, error.Code);
        Assert.Contains("Bad", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("marker", error.Message, StringComparison.Ordinal);
    }
}
