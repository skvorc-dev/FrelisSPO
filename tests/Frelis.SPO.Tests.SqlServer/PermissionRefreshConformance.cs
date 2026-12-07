using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The security re-check inside the commit on SqlServer (card P1.F14.5).
[Collection(SchemaChangeCollection.Name)]
public sealed class PermissionRefreshTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Security.PermissionRefreshTests(fixture), IClassFixture<SqlServerFixture>;
