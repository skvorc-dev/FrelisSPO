using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// The collection of the test classes that change a schema and read the catalog in one transaction: a migration run (the
/// statements, then the check against the model before the commit), a replay, an adoption. xUnit runs a collection with
/// parallelization disabled on its own, after the classes that run in parallel.
/// </summary>
/// <remarks>
/// <para>Why: every test has a schema of its own, but all schemas are in one database and share its system tables. A migration
/// holds the locks of what it created and then reads the catalog for every table of the model, which waits for rows another test
/// has created and not committed yet; when that test in turn waits for a row of the migration, SQL Server ends one of the two
/// (error 1205). In the full parallel run this happened in about two runs of three, and the victim was often a test that only
/// created its tables.</para>
/// <para>The classes that stay parallel create their tables in one transaction that reads the catalog before its first
/// statement and not again, and their checks read without holding a lock of their own, so they cannot close such a circle.
/// A test is not run again after error 1205: that would hide the next cause. Only the fixture's <c>CREATE SCHEMA</c> is repeated
/// (P1.F10.16), because its schema name is new. A class that runs migrations belongs here, the migration suites of tenant and
/// company mode included.</para>
/// <para>The application's connection (P1.F9.14): an open on the application's transaction reads the catalog inside it, the first time a
/// model sees that database in that schema mode. SQL Server rolls the whole transaction of a deadlock victim back, so FrankenSPO cannot
/// repeat that read (<c>SqlServerSchemaInitializer</c> reports <c>SpoDeadlockException</c> at once) and a higher retry budget does not help.
/// <c>ApplicationConnectionTests</c>, which does this on purpose, is therefore in this collection; a test elsewhere that only needs an
/// ObjectSpace on a transaction first runs the check without one (<c>CheckSchemaOnApplicationConnection</c>).</para>
/// <para>Test DDL beside catalog reads (P1.F9.17): <c>QueryAndSchemaInjectionTests</c> (direct and remote) creates a table by hand
/// and reads the catalog around a schema check. It was ended as a deadlock victim in a parallel run, so both wrappers are here.</para>
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SchemaChangeCollection
{
    public const string Name = "Schema changes (not parallel)";
}
