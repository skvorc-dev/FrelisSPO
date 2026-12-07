using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The security re-check inside the commit on PostgreSQL (card P1.F14.5).
public sealed class PermissionRefreshTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.PermissionRefreshTests(fixture), IClassFixture<PostgreSqlFixture>;
