using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The key table spo_keys and its store on SQLite (card P1.F16.3a): created, checked, written, raced and destroyed.
public sealed class KeyStoreTests(SqliteFixture fixture) : Conformance.KeyStoreTests(fixture), IClassFixture<SqliteFixture>;
