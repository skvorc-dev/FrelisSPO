using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The permission snapshot provider on PostgreSQL (card P1.F14.16).
public sealed class PermissionSnapshotProviderTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.PermissionSnapshotProviderTests(fixture), IClassFixture<PostgreSqlFixture>;
