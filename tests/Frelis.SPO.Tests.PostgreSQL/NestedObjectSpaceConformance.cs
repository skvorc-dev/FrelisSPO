using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Cards P1.F5b.1 to P1.F5b.3: the nested ObjectSpace on this provider.

public sealed class NestedCommitTests(PostgreSqlFixture fixture) : Conformance.NestedCommitTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class NestedCollectionHandlerTests(PostgreSqlFixture fixture) : Conformance.NestedCollectionHandlerTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class NestedLifecycleTests(PostgreSqlFixture fixture) : Conformance.NestedLifecycleTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class NestedObjectSpaceTests(PostgreSqlFixture fixture) : Conformance.NestedObjectSpaceTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class NestedWiringTests(PostgreSqlFixture fixture) : Conformance.NestedWiringTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class NonPersistentObjectTests(PostgreSqlFixture fixture) : Conformance.NonPersistentObjectTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class NonPersistentSpaceTests(PostgreSqlFixture fixture) : Conformance.NonPersistentSpaceTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ObjectSpaceModelTests(PostgreSqlFixture fixture) : Conformance.ObjectSpaceModelTests(fixture), IClassFixture<PostgreSqlFixture>;
