using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The re-check of the writes that do not go through a commit (card P1.F14.5).
public sealed class DirectWriteRecheckTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.DirectWriteRecheckTests(fixture), IClassFixture<PostgreSqlFixture>;
