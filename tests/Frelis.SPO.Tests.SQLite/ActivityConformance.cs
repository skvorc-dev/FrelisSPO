using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The spans of FrankenSPO on SQLite (card P1.F23.2).
[Collection(ProcessListenerCollection.Name)]
public sealed class ActivityTests(SqliteFixture fixture) : Conformance.ActivityTests(fixture), IClassFixture<SqliteFixture>;
