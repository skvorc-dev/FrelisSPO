using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class ExistingViewTests(SqlServerFixture fixture)
    : Conformance.ExistingViewTests(fixture), IClassFixture<SqlServerFixture>
{
    protected override string GuidType => "uniqueidentifier";

    protected override bool SupportsNamedViews => true;

    protected override string DefaultViewAddress => $"[{((SqlServerDatabase)Db).Schema}].[v_external_items]";
}
