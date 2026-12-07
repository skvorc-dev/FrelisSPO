using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The permission snapshot provider on SQL Server (card P1.F14.16).
public sealed class PermissionSnapshotProviderTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.PermissionSnapshotProviderTests(fixture), IClassFixture<SqlServerFixture>;
