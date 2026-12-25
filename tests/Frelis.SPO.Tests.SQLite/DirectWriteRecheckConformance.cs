using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The re-check of the writes that do not go through a commit (card P1.F14.5).
public sealed class DirectWriteRecheckTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.DirectWriteRecheckTests(fixture), IClassFixture<SqliteFixture>;
