using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// A delayed field that is also protected or searchable, and a delayed field of a shared base class, on SqlServer (card P1.F5e.8).
public sealed class DelayedProtectedTests(SqlServerFixture fixture) : Conformance.DelayedProtectedTests(fixture), IClassFixture<SqlServerFixture>;
