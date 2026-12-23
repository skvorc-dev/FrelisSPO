using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The security package where features meet (card DOCS.PROOF3).
public sealed class SecurityMeetingPointTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityMeetingPointTests(fixture), IClassFixture<PostgreSqlFixture>;
