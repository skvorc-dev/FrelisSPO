using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The security package where features meet, on SQLite (card DOCS.PROOF3).
public sealed class SecurityMeetingPointTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityMeetingPointTests(fixture), IClassFixture<SqliteFixture>;
