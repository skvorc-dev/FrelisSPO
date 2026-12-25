using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Cards P1.F5b.1 to P1.F5b.3: the nested ObjectSpace on this provider.

public sealed class NestedCommitTests(SqliteFixture fixture) : Conformance.NestedCommitTests(fixture), IClassFixture<SqliteFixture>;
public sealed class NestedCollectionHandlerTests(SqliteFixture fixture) : Conformance.NestedCollectionHandlerTests(fixture), IClassFixture<SqliteFixture>;
public sealed class NestedLifecycleTests(SqliteFixture fixture) : Conformance.NestedLifecycleTests(fixture), IClassFixture<SqliteFixture>;
public sealed class NestedObjectSpaceTests(SqliteFixture fixture) : Conformance.NestedObjectSpaceTests(fixture), IClassFixture<SqliteFixture>;
public sealed class NestedWiringTests(SqliteFixture fixture) : Conformance.NestedWiringTests(fixture), IClassFixture<SqliteFixture>;
public sealed class NonPersistentObjectTests(SqliteFixture fixture) : Conformance.NonPersistentObjectTests(fixture), IClassFixture<SqliteFixture>;
public sealed class NonPersistentSpaceTests(SqliteFixture fixture) : Conformance.NonPersistentSpaceTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ObjectSpaceModelTests(SqliteFixture fixture) : Conformance.ObjectSpaceModelTests(fixture), IClassFixture<SqliteFixture>;
