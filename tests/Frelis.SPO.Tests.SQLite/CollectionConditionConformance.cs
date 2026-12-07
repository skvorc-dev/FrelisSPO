using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.11: conditions over child collections on this provider.

public sealed class CollectionConditionTests(SqliteFixture fixture) : Conformance.CollectionConditionTests(fixture), IClassFixture<SqliteFixture>;
