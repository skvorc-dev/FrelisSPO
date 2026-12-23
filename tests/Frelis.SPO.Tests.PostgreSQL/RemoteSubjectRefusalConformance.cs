using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Remote;

public sealed class RemoteSubjectRefusalTests(PostgreSqlRemoteFixture fixture) : global::Frelis.SPO.Tests.Remote.RemoteSubjectRefusalTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;
