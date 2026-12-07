using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// A delayed field that is also protected or searchable, and a delayed field of a shared base class, on SQLite (card P1.F5e.8).
public sealed class DelayedProtectedTests(SqliteFixture fixture) : Conformance.DelayedProtectedTests(fixture), IClassFixture<SqliteFixture>;
