using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.7a: the server-mode collection on this provider.

public sealed class ServerCollectionTests(SqliteFixture fixture) : Conformance.ServerCollectionTests(fixture), IClassFixture<SqliteFixture>;
