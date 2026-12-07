using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The tenant key providers, the key chain, its cache and invalidation on SQLite (card P1.F16.3c).
public sealed class KeyProviderTests(SqliteFixture fixture) : Conformance.KeyProviderTests(fixture), IClassFixture<SqliteFixture>;
