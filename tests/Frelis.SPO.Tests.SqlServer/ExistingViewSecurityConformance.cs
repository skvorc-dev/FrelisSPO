using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class ExistingViewSecurityTests(SqlServerFixture fixture)
    : Conformance.ExistingViewSecurityTests(fixture), IClassFixture<SqlServerFixture>
{
    protected override string ViewAddress => $"[{((SqlServerDatabase)Db).Schema}].[v_security_items]";
}
