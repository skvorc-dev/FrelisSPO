using Xunit;

namespace Frelis.SPO.Tests.SQLite.Remote;

public sealed class RegisteredChildAggregateTests(SqliteRemoteFixture fixture) : Conformance.RegisteredChildAggregateTests(fixture), IClassFixture<SqliteRemoteFixture>;
