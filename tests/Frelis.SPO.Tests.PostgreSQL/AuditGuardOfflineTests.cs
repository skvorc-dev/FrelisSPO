using Npgsql;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>PostgreSQL audit guard rules that need no server, so they also run where none is available.</summary>
public sealed class AuditGuardOfflineTests
{
    [Theory]
    [InlineData("\n", "\r\n")]
    [InlineData("\r\n", "\n")]
    public void GuardBodyComparisonNormalizesBothSources(string compiledNewline, string catalogNewline)
    {
        var guard = new PostgreSqlAuditGuard.Trigger("guard", "guard_fn", "UPDATE", "ROW", 19, "BEGIN" + compiledNewline + "END;");
        Assert.True(guard.MatchesBody("\nBEGIN" + catalogNewline + "END;\r\n"));
        Assert.False(guard.MatchesBody("BEGIN" + catalogNewline + "OTHER;"));
    }

    [Fact]
    public void GuardRepairPermissionErrorPreservesTheDatabaseException()
    {
        var denied = new PostgresException("Permission denied", "ERROR", "ERROR", PostgresErrorCodes.InsufficientPrivilege);
        var mismatch = Assert.IsType<SpoSchemaMismatchException>(PostgreSqlAuditGuard.MapRepairPermissionError("spo_audit", denied));
        Assert.Equal(SpoSchemaMismatchKind.AuditGuardMissing, mismatch.Kind);
        Assert.Equal("spo_audit", mismatch.Table);
        Assert.Same(denied, mismatch.InnerException);
        Assert.Null(PostgreSqlAuditGuard.MapRepairPermissionError("spo_audit",
            new PostgresException("Other error", "ERROR", "ERROR", PostgresErrorCodes.SyntaxError)));
    }
}
