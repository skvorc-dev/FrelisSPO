using System.Collections.Immutable;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Model;

/// <summary>Registers modules and activates the model against a provider (D-36, D-43).</summary>
/// <remarks>
/// Activation runs <see cref="CompiledModel"/> checks and throws <see cref="SpoCapabilityMissingException"/>
/// (SPO1001) or <see cref="SpoModelException"/> (SPO1002, SPO1003, SPO1005, SPO1006: the schema is built here too; SPO1044 to SPO1049 for migrations). The builder is not thread-safe.
/// </remarks>
public sealed class SpoModelBuilder
{
    private readonly List<ISpoModule> modules = [];
    private ImmutableDictionary<string, Query.SpoQueryFunctionRegistration> queryFunctions =
        Query.SpoQueryFunctionRegistration.Empty;
    private Frelis.SPO.Core.Files.SpoFileStorageBuilder? fileStorage;
    private readonly HashSet<Type> registered = [];
    private TimeProvider timeProvider = TimeProvider.System;
    private SpoSchemaMode schemaMode = SpoSchemaMode.CreateOrCheck;
    private SpoNamingConvention namingConvention = SpoNamingConvention.None;
    private SpoStorageFormats storageFormats = new();
    private (string Name, bool IgnoreCase)? defaultCollation;
    private SpoBaseObjectOptions baseObjectOptions = new();
    private readonly List<SpoMigrationRegistration> migrations = [];
    private readonly List<SpoBaselineRegistration> baselines = [];
    private readonly Dictionary<string, long> squashPoints = new(StringComparer.Ordinal);
    private string? tablePrefix;
    private bool requireTablePrefix;
    private string? databaseSchema;
    private bool checkSchemaOnEveryOpen;
    private bool explicitLoading;
    private bool tenantMode;
    private bool companyMode;
    private ISpoTrace? trace;
    private TimeSpan lockWait = SpoModel.DefaultLockWait;
    private int maxPageSize = SpoModel.DefaultMaxPageSize;
    private int repeatedStatementThreshold = SpoTraceSink.DefaultRepeatedStatementThreshold;
    private SpoStatementSpans statementSpans;
    private TimeSpan slowStatementThreshold = SpoTraceSink.DefaultSlowStatementThreshold;
    private TimeProvider? clock;
    private Query.CursorKeyRing? cursorKeys;

    /// <summary>Registers a module. Registering the same module type again has no effect.</summary>
    /// <typeparam name="TModule">The module type; it must have a public parameterless constructor.</typeparam>
    /// <returns>This builder, for chaining.</returns>
    public SpoModelBuilder AddModule<TModule>() where TModule : ISpoModule, new()
    {
        if (registered.Add(typeof(TModule)))
            modules.Add(new TModule());
        return this;
    }

    /// <summary>Registers a typed scalar query function for this model.</summary>
    /// <param name="registration">The immutable function registration.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="registration"/> is null.</exception>
    /// <exception cref="ArgumentException">The logical name is already registered.</exception>
    public SpoModelBuilder RegisterQueryFunction(Query.SpoQueryFunctionRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        queryFunctions = queryFunctions.Add(registration.Name, registration);
        return this;
    }

    /// <summary>Declares the oldest version of a stream that the application still supports: its squash point (migrations.md, MG-08).</summary>
    /// <param name="stream">The stream, such as <c>app</c>.</param>
    /// <param name="oldestVersion">The lowest version a database may be at. Migrations below it are not applied; 1 means no squash point.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is empty or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="oldestVersion"/> is less than 1.</exception>
    /// <remarks>
    /// Experimental (D-64). A database below the version fails closed with SPO1066 in <c>Migrate</c>, <c>RequireCurrent</c>, adoption and
    /// <c>GetMigrationStatus</c>, and nothing is written. <see cref="Build"/> checks that the stream exists and that the version is not
    /// above its latest migration.
    /// </remarks>
    public SpoModelBuilder UseSquashPoint(string stream, long oldestVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        ArgumentOutOfRangeException.ThrowIfLessThan(oldestVersion, 1L);
        squashPoints[stream] = oldestVersion;
        return this;
    }

    /// <summary>Registers migrations, usually the list the source generator emitted for an assembly (D-68, MG-04).</summary>
    /// <param name="registrations">The migrations; each belongs to the application's stream <c>app</c> or a registered module's stream.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// Experimental (D-64). Model binding validates the registered migrations. <see cref="SpoSchemaMode.Migrate"/> applies pending
    /// migrations at activation. <see cref="SpoSchemaMode.CreateOrCheck"/> and <see cref="SpoSchemaMode.CheckOnly"/> ignore migration history.
    /// </remarks>
    public SpoModelBuilder UseMigrations(IEnumerable<SpoMigrationRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        foreach (var registration in registrations)
        {
            ArgumentNullException.ThrowIfNull(registration);
            migrations.Add(registration);
        }
        return this;
    }

    /// <summary>Registers a baseline at which an existing database is taken over by migrations (D-68, MG-12).</summary>
    /// <param name="baseline">The baseline; at most one per stream.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>Experimental (D-64). Checked when the model is built (SPO1045 unknown stream, SPO1061 invalid baseline). <see cref="SpoSchemaMode.Migrate"/> adopts a database that has tables but no history.</remarks>
    public SpoModelBuilder UseBaseline(SpoBaselineRegistration baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        baselines.Add(baseline);
        return this;
    }

    /// <summary>Sets the clock used for new keys and the audit timestamps; the default is <see cref="TimeProvider.System"/>.</summary>
    /// <param name="timeProvider">The clock.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoModelBuilder UseTimeProvider(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        this.timeProvider = timeProvider;
        return this;
    }

    /// <summary>Sets how long a transaction waits for a lock another connection holds; the default is 10 seconds (D-86).</summary>
    /// <param name="lockWait">The longest wait; zero means no wait.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// Experimental (D-64). On PostgreSQL and SQL Server it bounds every statement of a block of <c>ExecuteInTransaction</c> (the
    /// block may set its own wait, <see cref="Frelis.SPO.Abstractions.ObjectSpace.SpoTransactionOptions.LockWait"/>) and every
    /// <c>GetForUpdate</c> that names no wait; a plain <c>CommitChanges</c> outside a block waits as the database session does.
    /// On SQLite it is the wait for the database write lock, which every transaction takes when it starts, a plain
    /// <c>CommitChanges</c> too; its shortest wait there is one second.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="lockWait"/> is <see cref="Timeout.InfiniteTimeSpan"/> or another negative time, or longer than <see cref="int.MaxValue"/> milliseconds: a wait is always bounded.</exception>
    public SpoModelBuilder UseLockWait(TimeSpan lockWait)
    {
        Frelis.SPO.Abstractions.ObjectSpace.SpoTransactionOptions.ThrowIfUnbounded(lockWait, nameof(lockWait));
        this.lockWait = lockWait;
        return this;
    }

    /// <summary>Sets the largest page size <c>ToPage</c> accepts; the default is 1000 (card P1.F18.3).</summary>
    /// <param name="maxPageSize">The largest page size, at least 1.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>Experimental (D-64). A larger page size is an <see cref="ArgumentOutOfRangeException"/> at the call, never silently cut.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxPageSize"/> is less than 1.</exception>
    public SpoModelBuilder UseMaxPageSize(int maxPageSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPageSize, 1);
        this.maxPageSize = maxPageSize;
        return this;
    }

    /// <summary>Sets how often one ObjectSpace may run the same reading statement before the trace warns about it once; the default is 10, 0 switches the warning off (card P1.F5e.3).</summary>
    /// <param name="threshold">The number of runs a statement may have without a warning; at least 0.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>Experimental (D-64). Without a trace (<see cref="UseTrace"/>) nothing is counted. See <see cref="SpoTraceEvent.RepeatedStatement"/>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="threshold"/> is less than 0.</exception>
    public SpoModelBuilder UseRepeatedStatementThreshold(int threshold)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(threshold);
        repeatedStatementThreshold = threshold;
        return this;
    }

    /// <summary>Sets whether each statement gets its own span under the operation's span (card P1.F23.2); the default is <see cref="SpoStatementSpans.Auto"/>.</summary>
    /// <param name="spans">On, off, or automatic: on for SQLite, off for PostgreSQL and SQL Server.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>Experimental (D-64). Operation spans are always emitted while a listener samples the <see cref="SpoActivities"/> source.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="spans"/> is not a defined value.</exception>
    public SpoModelBuilder UseStatementSpans(SpoStatementSpans spans)
    {
        if (!Enum.IsDefined(spans))
            throw new ArgumentOutOfRangeException(nameof(spans));
        statementSpans = spans;
        return this;
    }

    /// <summary>Sets how long a statement may take before the trace warns about it; the default is 1 second, zero switches the warning off (card P1.F23.3).</summary>
    /// <param name="threshold">The limit; at least zero.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>Experimental (D-64). See <see cref="SpoTraceEvent.SlowStatement"/>. Without a trace (<see cref="UseTrace"/>) nothing is timed.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="threshold"/> is less than zero.</exception>
    public SpoModelBuilder UseSlowStatementThreshold(TimeSpan threshold)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threshold, TimeSpan.Zero);
        slowStatementThreshold = threshold;
        return this;
    }

    // The clock the statements are timed with, for the tests of the slow-statement warning.
    internal SpoModelBuilder UseClock(TimeProvider timeProvider)
    {
        clock = timeProvider;
        return this;
    }

    /// <summary>Sets the keys that sign the cursors of <c>ToPageAfter</c>; the first signs, every one verifies, so keys can be rotated (card P1.F18.4).</summary>
    /// <param name="keys">One to 8 secrets of 32 to 1 024 bytes each, no two the same; copied. Keep them as secret as a password: whoever has one can make cursors.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// Experimental (D-64). Without this call a random key is made once per process: cursors then stop working after a restart and between several app servers,
    /// and are refused as SPO1283 (Expired), never silently. Production and multi-server hosts must configure keys. Keys are secrets: keep them in configuration or a
    /// secret store, never in code. To retire a key, put the new one first and keep the old one until its cursors are gone; a
    /// cursor of a key that is no longer listed is refused as expired. The cursor is signed, not encrypted. A later call replaces the keys.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is null.</exception>
    /// <exception cref="ArgumentException">There are no keys, more than 8, a key shorter than 32 or longer than 1 024 bytes, or two equal keys; the message never shows a key.</exception>
    public SpoModelBuilder UseCursorKeys(IEnumerable<ReadOnlyMemory<byte>> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        cursorKeys = Query.CursorKeyRing.TryCreate(keys) ?? throw new ArgumentException(CoreMessages.CursorKeysInvalid, nameof(keys));
        return this;
    }

    /// <summary>Sends what the model's ObjectSpaces do on the database to a trace (D-105): statements with names and types, never values.</summary>
    /// <param name="trace">The trace. It serves every ObjectSpace of the model, so it must be safe to call from several threads.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// Experimental. Without a trace, or while <see cref="ISpoTrace.IsActive"/> is false, a statement costs one check and allocates nothing
    /// for it. An exception thrown by the trace never changes the result of a database call (see <see cref="ISpoTrace"/>). A later call
    /// replaces the trace set before.
    /// </remarks>
    public SpoModelBuilder UseTrace(ISpoTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        this.trace = trace;
        return this;
    }

    /// <summary>Sets how an existing database is treated when an ObjectSpace opens; the default is <see cref="SpoSchemaMode.CreateOrCheck"/>.</summary>
    /// <param name="mode">The schema mode.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> is not a defined value.</exception>
    public SpoModelBuilder UseSchemaMode(SpoSchemaMode mode)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        schemaMode = mode;
        return this;
    }

    /// <summary>Checks the schema at every open of an ObjectSpace, not only at the first open of a database (D-122).</summary>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// <para>
    /// Experimental (D-64). By default the model runs the full schema check, in its schema mode, at the first open of each database and
    /// then trusts that database: later opens run no schema statement. A schema changed while the application runs is then found by the
    /// first statement that touches the change, as a database error, and a restart checks again. A database without a stable identity
    /// (SQLite in memory or temporary) is checked at every open either way.
    /// </para>
    /// <para>
    /// With this option every open asks the provider whether the checked schema is unchanged, as cheaply as the database allows
    /// and runs the configured check after a change. File-backed SQLite uses the schema version and relevant catalog entries.
    /// PostgreSQL uses a catalog fingerprint or a configured schema change counter. SQL Server uses a catalog fingerprint.
    /// <see cref="SpoSchemaMode.RequireCurrent"/> still uses migration history as its contract.
    /// </para>
    /// </remarks>
    public SpoModelBuilder CheckSchemaOnEveryOpen()
    {
        checkSchemaOnEveryOpen = true;
        return this;
    }

    /// <summary>Turns lazy loading off for the model: a reference or collection that is not loaded is never loaded by reading it (D-83, D-58).</summary>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// <para>
    /// Experimental (D-64). By default reading an unloaded reference or collection of an object that belongs to an ObjectSpace loads
    /// it: one keyed query, a sync database call. With this option such a read throws <c>SpoNavigationNotLoadedException</c>
    /// (SPO1033) instead, so no statement ever runs that the code did not ask for: load with <c>Include</c>, <c>ThenInclude</c>,
    /// <c>Load</c> or <c>LoadAsync</c>, which all still work.
    /// </para>
    /// <para>The loads Frelis SPO runs itself are not affected by it.</para>
    /// </remarks>
    public SpoModelBuilder UseExplicitLoading()
    {
        explicitLoading = true;
        return this;
    }

    /// <summary>Sets the naming convention for table and column names; the default is <see cref="SpoNamingConvention.None"/> (D-48).</summary>
    /// <param name="convention">The naming convention.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="convention"/> is not a defined value.</exception>
    public SpoModelBuilder UseNamingConvention(SpoNamingConvention convention)
    {
        if (!Enum.IsDefined(convention))
            throw new ArgumentOutOfRangeException(nameof(convention));
        namingConvention = convention;
        return this;
    }

    /// <summary>Sets the stored formats of the model (D-50); the default is the D-44 formats.</summary>
    /// <param name="formats">The formats.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="formats"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="formats"/> names an undefined format.</exception>
    public SpoModelBuilder UseStorageFormats(SpoStorageFormats formats)
    {
        ArgumentNullException.ThrowIfNull(formats);
        if (!Enum.IsDefined(formats.Guid) || !Enum.IsDefined(formats.DateTimeOffset) || !Enum.IsDefined(formats.DateTime) || !Enum.IsDefined(formats.Enum))
            throw new ArgumentOutOfRangeException(nameof(formats));
        storageFormats = formats;
        return this;
    }

    /// <summary>Sets the default collation for stored string properties that have no declared collation.</summary>
    /// <param name="name">A culture name or <c>unicode</c>.</param>
    /// <param name="ignoreCase">Whether the default collation ignores case.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or whitespace.</exception>
    /// <remarks>An explicit property collation wins. Provider and culture support are checked when the model binds to a local provider. Experimental (D-64).</remarks>
    public SpoModelBuilder UseDefaultCollation(string name, bool ignoreCase = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        defaultCollation = (name, ignoreCase);
        return this;
    }

    /// <summary>Switches soft delete on or off for every entity of the model that has it (D-77); on by default.</summary>
    /// <param name="enabled">False makes <c>Delete</c> a real DELETE, removes <c>IsDeleted</c> and <c>DeletedAt</c> from the schema and the deleted filter from queries.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>An entity's own <c>[SpoSoftDelete]</c> wins over this setting. A switch flipped on an existing database is not migrated; <c>CheckOnly</c> names the extra or missing columns.</remarks>
    public SpoModelBuilder UseSoftDelete(bool enabled)
    {
        baseObjectOptions.SoftDelete = enabled;
        return this;
    }

    /// <summary>
    /// Maps system properties of every entity of the full base level onto legacy columns of an existing database (D-118 (1), D-135):
    /// with <paramref name="softDeleteMarker"/> soft delete is a nullable integer column of that name instead of the standard columns, and
    /// with <paramref name="lockCounter"/> the version is a nullable integer column of that name.
    /// </summary>
    /// <param name="softDeleteMarker">The marker column, used as written; null to leave soft delete as it is. It is checked as an identifier when the model is activated (SPO1003).</param>
    /// <param name="lockCounter">The lock counter column, used as written; null to leave versioning as it is. Checked the same way.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// A class's own <c>[SpoLegacyColumns]</c> wins, name by name. A class with soft delete switched off has no marker, and one with versioning
    /// switched off no counter. A name given in an earlier call stays unless this call gives another. The rules of the columns are those of
    /// <see cref="Frelis.SPO.Abstractions.Metadata.SpoLegacyColumnsAttribute"/>. Experimental (D-64).
    /// </remarks>
    public SpoModelBuilder UseLegacyColumns(string? softDeleteMarker = null, string? lockCounter = null)
    {
        if (softDeleteMarker is null && lockCounter is null)
            throw new ArgumentNullException(nameof(softDeleteMarker));
        if (softDeleteMarker is not null)
        {
            ArgumentException.ThrowIfNullOrEmpty(softDeleteMarker);
            baseObjectOptions.SoftDeleteMarker = softDeleteMarker;
        }
        if (lockCounter is not null)
        {
            ArgumentException.ThrowIfNullOrEmpty(lockCounter);
            baseObjectOptions.LockCounter = lockCounter;
        }
        return this;
    }

    /// <summary>Switches versioning on or off for every entity of the model that has it (D-77); on by default.</summary>
    /// <param name="enabled">False removes the version column and the version check on update and delete (a row that is gone still fails the save).</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>An entity's own <c>[SpoVersioning]</c> wins over this setting. A switch flipped on an existing database is not migrated; <c>CheckOnly</c> names the extra or missing columns.</remarks>
    public SpoModelBuilder UseVersioning(bool enabled)
    {
        baseObjectOptions.Versioning = enabled;
        return this;
    }

    /// <summary>Sets column names and the audit-time behavior of the base classes for every entity of the model (D-52).</summary>
    /// <param name="configure">Calls <c>KeepSuppliedAuditTimes()</c> and/or <c>Column(...)</c> on the options.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>An entity's own <c>[SpoBaseObject]</c> column name wins over this setting. Calling it again replaces the earlier options; <see cref="UseSoftDelete"/> and <see cref="UseVersioning"/> are kept.</remarks>
    public SpoModelBuilder UseBaseObject(Action<SpoBaseObjectOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new SpoBaseObjectOptions
        {
            SoftDelete = baseObjectOptions.SoftDelete, Versioning = baseObjectOptions.Versioning, ActorIds = baseObjectOptions.ActorIds,
            SoftDeleteMarker = baseObjectOptions.SoftDeleteMarker, LockCounter = baseObjectOptions.LockCounter,
        };
        configure(options);
        baseObjectOptions = options;
        return this;
    }

    /// <summary>Sets an application table prefix prepended to all table names in this model (D-56).</summary>
    /// <param name="prefix">The prefix; prepended as a literal without applying the naming convention.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoModelBuilder UseTablePrefix(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        tablePrefix = prefix;
        return this;
    }

    /// <summary>Puts the tables of every class that names no schema, and the link tables, into <paramref name="schema"/> (D-135).</summary>
    /// <param name="schema">The schema name, used as written. It is checked as an identifier when the model is activated (SPO1003).</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// A class's <c>[SpoEntity(Schema = …)]</c> wins. A provider without schemas (SQLite) refuses the model (SPO1001). Frelis SPO's own
    /// system tables and views stay in the provider's default schema. Experimental (D-64).
    /// </remarks>
    public SpoModelBuilder UseSchema(string schema)
    {
        ArgumentException.ThrowIfNullOrEmpty(schema);
        databaseSchema = schema;
        return this;
    }

    /// <summary>Requires every entity in the model to declare an explicit <c>TablePrefix</c> or <c>Table</c> (D-56).</summary>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>An entity without either fails activation with <see cref="SpoModelException.TablePrefixRequired"/> (SPO1025).</remarks>
    public SpoModelBuilder RequireTablePrefix()
    {
        requireTablePrefix = true;
        return this;
    }

    /// <summary>Turns tenant mode on (D-88): every row belongs to one tenant, and an ObjectSpace reads and writes only the rows of the
    /// tenant of its execution context.</summary>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// <para>Experimental (D-64). Every table of application rows (entity tables, many-to-many link tables, the counter table of the
    /// sequential numbers) gets the hidden tenant column, a non-null <see cref="Guid"/> that is never a property; keys, foreign keys
    /// and indexes lead with it, so two tenants may hold the same <c>Id</c> and the database refuses a reference across tenants.</para>
    /// <para>An ObjectSpace needs <c>TenantId</c> in its execution context (SPO1144). A new row is stamped with it, and every
    /// statement carries it as a typed parameter: queries, counts and aggregates, loads by key and of references and collections,
    /// updates, deletes, link rows and the counters of sequential numbers, so each tenant has its own series.</para>
    /// <para>What it does not do: it shares nothing between tenants (reference data lives per tenant, the application seeds it);
    /// a system ObjectSpace has no tenant and cannot read tenant tables yet (SPO1153); the raw <c>ISpoConnection</c> API is a trust
    /// boundary and refuses an unscoped query on a tenant table (SPO1153). It is part of the definition (its columns), not of a data
    /// layer. Migrations switch it with <c>EnableTenantMode</c> and <c>DisableTenantMode</c>; a module stream with migrations is
    /// refused in tenant mode (SPO1148). Company mode is not part of it.</para>
    /// </remarks>
    public SpoModelBuilder UseTenantMode()
    {
        tenantMode = true;
        return this;
    }

    /// <summary>Turns company mode on (D-88, D-156): every row of a company-owned class belongs to one company of its tenant, and an
    /// ObjectSpace reads and writes only the rows of the active companies of its execution context.</summary>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// <para>Experimental (D-64). The table of a class with <c>[SpoCompanyOwned]</c> gets the hidden company column, a non-null
    /// <see cref="Guid"/> that is never a property, behind the tenant column; its primary key stays ([tenant,] <c>Id</c>), so an
    /// <c>Id</c> belongs to one company, a unique key ([tenant,] company, <c>Id</c>) is the target of references, so the database
    /// refuses a reference across companies, and every other index leads with ([tenant,] company). It works with or without tenant mode.</para>
    /// <para>An ObjectSpace needs <c>CurrentCompanyId</c> among <c>ActiveCompanyIds</c> in its execution context (SPO1145, SPO1146).
    /// Every statement on a company-owned table carries the active companies as typed parameters, keyed reads, updates, deletes and
    /// locks by <c>Id</c> included, so a row of a company that is not active is not found. A new top-level row is stamped with the
    /// current company, or with the one <c>SetCompanyOf</c> gave it before its first save; an owned row (an aggregated child, a link
    /// row) with its owner's company.</para>
    /// <para>What it does not do: a shared class must not reference an owned one (SPO1156), a many-to-many must not join an owned and a
    /// shared class (SPO1157), and <c>[SpoCompanyOwned]</c> without this mode is refused (SPO1158). Migrations of the application
    /// create and drop company-owned tables (in the company shape, with the counter table's company column), mark and
    /// unmark classes that have rows (<c>MarkCompanyOwned</c>, <c>UnmarkCompanyOwned</c>) and switch the counter table's company column
    /// (<c>EnableCompanyMode</c>, <c>DisableCompanyMode</c>) on providers that support those switches. The application's baseline
    /// describes the company shape. Module migrations can create or drop company-owned tables. A module stream baseline or a module
    /// migration that switches company ownership is refused (SPO1159). A saved row keeps its company (SPO1162).</para>
    /// </remarks>
    public SpoModelBuilder UseCompanyMode()
    {
        companyMode = true;
        return this;
    }

    /// <summary>Sets the model-wide settings of personal data (D-93), such as whether every value needs a data subject.</summary>
    /// <param name="configure">Changes the settings; a later call changes the same settings again.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// Experimental (D-64). A model with a field marked <c>[SpoGdpr]</c> or <c>[SpoPrivacy]</c> also needs <c>UseTenantKeys</c> (SPO1333).
    /// </remarks>
    public SpoModelBuilder UsePersonalData(Action<SpoPersonalDataOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(personalData);
        return this;
    }

    private readonly SpoPersonalDataOptions personalData = new();

    /// <summary>Sets the model-wide audit level and audit trail options (D-92, card P1.F15.1).</summary>
    /// <param name="level">The default audit level for persistent entities without a class-level <c>[SpoAudit]</c> attribute.</param>
    /// <param name="configure">Optional configuration of failure mode, read key cap, seal lag, and client info capture.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// The model-wide default is <see cref="Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Basic"/>. A class can override it with
    /// <c>[SpoAudit]</c>. When the model has audit tables it needs tenant keys or an explicit <c>NoSeals()</c> decision (SPO1387).
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="level"/> is not a defined audit level.</exception>
    public SpoModelBuilder UseAudit(Frelis.SPO.Abstractions.Audit.SpoAuditLevel level, Action<Frelis.SPO.Abstractions.Audit.SpoAuditOptions>? configure = null)
    {
        if (!Enum.IsDefined(level))
            throw new ArgumentOutOfRangeException(nameof(level));
        auditLevel = level;
        configure?.Invoke(auditOptions);
        return this;
    }

    private Frelis.SPO.Abstractions.Audit.SpoAuditLevel auditLevel = Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Basic;
    private readonly Frelis.SPO.Abstractions.Audit.SpoAuditOptions auditOptions = new();

    // Card P1.F10.7: the query filters of the one data layer Build makes, for the tests; applications add them per data layer with
    // SpoDataLayerOptions.UseQueryFilter, since enforcement belongs to a layer, not to the definition (D-113).
    internal SpoModelBuilder UseQueryFilter(Frelis.SPO.Abstractions.ObjectSpace.ISpoQueryFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        queryFilters.Add(filter);
        return this;
    }

    private readonly List<Frelis.SPO.Abstractions.ObjectSpace.ISpoQueryFilter> queryFilters = [];

    // Card P1.F10.8: the write gates of the one data layer Build makes, for the tests; applications add them per data layer with
    // SpoDataLayerOptions.UseWriteGate.
    internal SpoModelBuilder UseWriteGate(Frelis.SPO.Abstractions.ObjectSpace.ISpoWriteGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        writeGates.Add(gate);
        return this;
    }

    private readonly List<Frelis.SPO.Abstractions.ObjectSpace.ISpoWriteGate> writeGates = [];

    // Card P1.F10.9: the field accesses of the one data layer Build makes, for the tests; applications add them per data layer with
    // SpoDataLayerOptions.UseFieldAccess.
    internal SpoModelBuilder UseFieldAccess(Frelis.SPO.Abstractions.ObjectSpace.ISpoFieldAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        fieldAccess.Add(access);
        return this;
    }

    private readonly List<Frelis.SPO.Abstractions.ObjectSpace.ISpoFieldAccess> fieldAccess = [];

    // Card P1.F11.2a: the server-change sinks of the one data layer Build makes, for the tests; applications use SpoDataLayerOptions.UseServerChangeSink.
    internal SpoModelBuilder UseServerChangeSink(Frelis.SPO.Abstractions.ObjectSpace.ISpoServerChangeSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        serverChangeSinks.Add(sink);
        return this;
    }

    private readonly List<Frelis.SPO.Abstractions.ObjectSpace.ISpoServerChangeSink> serverChangeSinks = [];

    // Card P1.F14.5: the security package's sink drops the permissions it cached when security data changes; registered by UseSecurity for every data layer
    // of the definition (an application's own sinks are added per layer with SpoDataLayerOptions.UseSecurityChangeSink).
    internal SpoModelBuilder UseSecurityChangeSink(Frelis.SPO.Abstractions.ObjectSpace.ISpoSecurityChangeSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        securityChangeSinks.Add(sink);
        return this;
    }

    private readonly List<Frelis.SPO.Abstractions.ObjectSpace.ISpoSecurityChangeSink> securityChangeSinks = [];

    // Card P1.F26.9: the middle tier's request log (system table spo_requests, stream spo.middletier). Internal: the middle-tier package's public
    // UseMiddleTierRequestLog calls it, so Core gets no public member for a table only a server needs.
    internal SpoModelBuilder UseRemoteRequestLog()
    {
        remoteRequestLog = true;
        return this;
    }

    private bool remoteRequestLog;

    // Card P1.F16.3a: the key table of a model without protected fields, so the key store is tested without a protected field.
    internal SpoModelBuilder UseKeyTable()
    {
        keyTable = true;
        return this;
    }

    private bool keyTable;

    // Card P1.F16.3c: the provider of tenant root keys of a model built without a data layer, for the tests of the key chain.
    internal SpoModelBuilder UseTenantKeys(ISpoTenantKeyProvider provider, TimeSpan? cacheTime = null, TimeSpan? checkInterval = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        tenantKeyProvider = provider;
        tenantKeyCacheTime = cacheTime;
        tenantKeyCheckInterval = checkInterval;
        return this;
    }

    private ISpoTenantKeyProvider? tenantKeyProvider;
    private TimeSpan? tenantKeyCacheTime;
    private TimeSpan? tenantKeyCheckInterval;

    // Card P1.F14.2 (D-88, D-177): built-in security gives every full base class the Guid id columns next to the "by" columns. Internal: the
    // security package's UseSecurity calls it, so Core gets no public member for a column only a model with users has.
    internal SpoModelBuilder UseActorIds()
    {
        baseObjectOptions.ActorIds = true;
        return this;
    }

    // Card P1.F14.2 (D-177): with security on, an ObjectSpace takes only a context its security service sealed. The admission is the one object of
    // the UseSecurity call, so a context sealed for another model is refused too. A builder has one.
    internal SpoModelBuilder UseContextAdmission(ISpoContextAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        contextAdmission = admission;
        return this;
    }

    private ISpoContextAdmission? contextAdmission;

    private bool runUpdateScripts = true;
    private string? applicationVersion;
    private Func<string?, IReadOnlyList<Frelis.SPO.Abstractions.Updates.SpoUpdateUnit>>? updateScopes;

    /// <summary>Tells the update which tenants or companies exist, so scripts and seeders of a model in tenant or company mode run once for each (D-187).</summary>
    /// <param name="scopes">Called with the target key of a database resolved at run time, or null; returns the units of that database. Frelis SPO keeps no catalog of tenants: the application owns it.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>Experimental (D-64). Without it, a model in tenant or company mode that has update scripts or seeders fails closed (SPO1363).</remarks>
    public SpoModelBuilder UseUpdateScopes(Func<string?, IReadOnlyList<Frelis.SPO.Abstractions.Updates.SpoUpdateUnit>> scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        updateScopes = scopes;
        return this;
    }

    /// <summary>Sets the application version written into the run record of each update script (D-187); the default is the entry assembly's version.</summary>
    /// <param name="version">The version text, at most 100 characters.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoModelBuilder UseApplicationVersion(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(version.Length, 100);
        applicationVersion = version;
        return this;
    }

    /// <summary>Switches the update scripts and seeders off or on again; they are on by default (D-187).</summary>
    /// <param name="run">False skips them in <c>Migrate</c>, for a debugging session; the schema migrations still run and nothing is recorded.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>A database updated with scripts off has scripts pending: <c>RequireCurrent</c> with scripts on fails closed (SPO1364) until the next real update.</remarks>
    public SpoModelBuilder RunUpdateScripts(bool run)
    {
        runUpdateScripts = run;
        return this;
    }

    /// <summary>Adds the file and image classes, <c>SpoFile</c> and <c>SpoImage</c>, with their tables <c>spo_file</c> and <c>spo_image</c> (D-90, card P1.F5d.1a).</summary>
    /// <typeparam name="TStore">The application's enum of the places content can be stored in.</typeparam>
    /// <param name="configure">The stores, the limits and the switches per file type, or null for no store and the model's switches.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// Experimental (D-64). Without a store the file tables exist and no content can be taken in. Without this call a model has no file
    /// table. Calling it again replaces the settings.
    /// </remarks>
    public SpoModelBuilder UseFileStorage<TStore>(Action<Frelis.SPO.Core.Files.SpoFileStorageBuilder>? configure = null) where TStore : struct, Enum
    {
        var settings = new Frelis.SPO.Core.Files.SpoFileStorageBuilder(typeof(TStore));
        configure?.Invoke(settings);
        fileStorage = settings;
        return this;
    }

    /// <summary>The names of the file stores the application's enum has, or null when the model has no file storage (card P1.F5d.13).</summary>
    internal IReadOnlyList<string>? FileStoreNames => fileStorage is null ? null : [.. fileStorage.StoreNames];

    /// <summary>Applies the configuration section <c>Spo:Files</c> under what the code of <c>UseFileStorage</c> set (card P1.F5d.13).</summary>
    internal void UseFileConfiguration(Frelis.SPO.Core.Files.FileConfiguration configuration) =>
        (fileStorage ?? throw new InvalidOperationException("The model has no file storage.")).ApplyConfiguration(configuration);

    // The built-in file module comes first, so an application's subclass of a file class is planned after its root. Resolved here: the
    // model-wide switch may be set after UseFileStorage.
    private IEnumerable<ISpoModule> Modules() =>
        fileStorage is null ? modules
            : [new Frelis.SPO.Core.Files.FilesModule(fileStorage, baseObjectOptions.SoftDelete, remoteRequestLog,
                companyOwned: companyMode && Frelis.SPO.Core.Files.FileOwners.HasCompanyOwnedOwner([.. modules.SelectMany(static m => m.Entities)])), .. modules];

    /// <summary>
    /// Registers the source of one <c>[SpoNonPersistent]</c> class (card P1.F5b.11, D-184): <c>Query&lt;T&gt;()</c>, <c>FindObject</c> and
    /// <c>GetObjectByKey</c> ask it for the objects.
    /// </summary>
    /// <typeparam name="T">A non-persistent class of the model's modules.</typeparam>
    /// <typeparam name="TKey">Its key type.</typeparam>
    /// <param name="source">One instance for every ObjectSpace of the model; it must be safe to call from several threads.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="ArgumentException">The class has a source already.</exception>
    /// <remarks>
    /// <see cref="Define"/> refuses a class that is not a non-persistent class of the modules (<c>SPO1322</c>) and one that declares a
    /// restriction the library cannot apply to a source's objects: a global filter, company ownership, a protected property or a data
    /// subject (<c>SPO1325</c>). A source serves the process
    /// whose model registered it: a middle-tier client that queries a class only the server has a source for gets <c>SPO1318</c>, and
    /// nothing about the class goes over the wire. Experimental (D-64).
    /// </remarks>
    public SpoModelBuilder AddNonPersistentSource<T, TKey>(Abstractions.ObjectSpace.ISpoNonPersistentSource<T, TKey> source)
        where T : Abstractions.Entities.SPOLiteObject, Abstractions.Entities.ISpoObject<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(source);
        var name = NameOf(typeof(T));
        if (!nonPersistentSources.TryAdd(name, new ObjectSpace.NonPersistentSource<T, TKey>(source)))
            throw new ArgumentException(Resources.CoreMessages.ModelNonPersistentSourceTwice(name), nameof(source));
        return this;
    }

    private readonly Dictionary<string, ObjectSpace.NonPersistentSource> nonPersistentSources = new(StringComparer.Ordinal);

    // The name metadata carries for a class: nested classes dot-separated.
    private static string NameOf(Type type) => (type.FullName ?? type.Name).Replace('+', '.');

    private IReadOnlyDictionary<string, ObjectSpace.NonPersistentSource> CheckedSources()
    {
        if (nonPersistentSources.Count == 0)
            return SpoModelDefinition.Settings.NoNonPersistentSources;
        var known = new Dictionary<string, Abstractions.Metadata.EntityMetadata>(StringComparer.Ordinal);
        foreach (var entity in modules.SelectMany(static module => module.Entities).Where(static e => !e.IsPersistent))
            known[entity.ClrName] = entity;
        foreach (var name in nonPersistentSources.Keys)
        {
            if (!known.TryGetValue(name, out var declared))
                throw new SpoModelException(SpoModelException.SourceNotNonPersistent, Resources.CoreMessages.ModelSourceNotNonPersistent(name));
            // Fail closed: nothing of these can be enforced on objects the library does not read itself.
            if (declared.GlobalFilters.Count > 0 || declared.CompanyOwned || declared.IsDataSubject || declared.Properties.Any(static p => p.IsProtected))
                throw new SpoModelException(SpoModelException.SourceRestricted, Resources.CoreMessages.ModelSourceRestricted(name));
        }
        return new Dictionary<string, ObjectSpace.NonPersistentSource>(nonPersistentSources, StringComparer.Ordinal);
    }

    /// <summary>Defines the model without a provider: the checked entities of the registered modules and every option set so far (D-85, D-113).</summary>
    /// <returns>An immutable definition; a later change to this builder does not reach it.</returns>
    /// <remarks>
    /// Experimental (D-64). Opens nothing and needs no provider. It checks duplicate entity IDs (SPO1002), association pairs (SPO1107) and
    /// cycles of required references (SPO1038); provider limits are checked when a data layer binds the definition to a provider.
    /// Defining twice from the same builder gives equal definitions.
    /// </remarks>
    /// <exception cref="SpoModelException">A check above fails.</exception>
    public SpoModelDefinition Define() => new(
        Modules(), migrations, baselines, squashPoints,
        new SpoModelDefinition.Settings(namingConvention, tablePrefix, requireTablePrefix, explicitLoading, schemaMode, checkSchemaOnEveryOpen, lockWait, timeProvider, trace)
        {
            DefaultCollation = defaultCollation,
            QueryFunctions = queryFunctions,
            NonPersistentSources = CheckedSources(),
            TenantMode = tenantMode,
            CompanyMode = companyMode,
            Schema = databaseSchema,
            SubjectRequired = personalData.IsSubjectRequired,
            AuditLevel = auditLevel,
            AuditOptions = SpoModelDefinition.AuditSettings.From(auditOptions),
            RemoteRequestLog = remoteRequestLog,
            WithKeyTable = keyTable,
            TenantKeyProvider = tenantKeyProvider,
            TenantKeyCacheTime = tenantKeyCacheTime,
            TenantKeyCheckInterval = tenantKeyCheckInterval,
            ContextAdmission = contextAdmission,
            RunUpdateScripts = runUpdateScripts,
            ApplicationVersion = applicationVersion,
            UpdateScopes = updateScopes,
            MaxPageSize = maxPageSize,
            RepeatedStatementThreshold = repeatedStatementThreshold,
            StatementSpans = statementSpans,
            SlowStatementThreshold = slowStatementThreshold,
            Clock = clock,
            CursorKeys = cursorKeys,
            QueryFilters = queryFilters.Count == 0 ? SpoModelDefinition.Settings.NoQueryFilters : [.. queryFilters],
            WriteGates = writeGates.Count == 0 ? SpoModelDefinition.Settings.NoWriteGates : [.. writeGates],
            FieldAccess = fieldAccess.Count == 0 ? SpoModelDefinition.Settings.NoFieldAccess : [.. fieldAccess],
            ServerChangeSinks = serverChangeSinks.Count == 0 ? SpoModelDefinition.Settings.NoServerChangeSinks : [.. serverChangeSinks],
            SecurityChangeSinks = securityChangeSinks.Count == 0 ? SpoModelDefinition.Settings.NoSecurityChangeSinks : [.. securityChangeSinks],
        },
        storageFormats, baseObjectOptions, includesApplicationStream: true);

    /// <summary>Binds the model definition to <paramref name="provider"/> without opening a database.</summary>
    /// <param name="provider">The provider that must enforce the required capabilities.</param>
    /// <returns>The activated model.</returns>
    /// <remarks><see cref="Define"/> bound to one data layer on <paramref name="provider"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="provider"/> is null.</exception>
    /// <exception cref="SpoCapabilityMissingException">The provider lacks a required capability (SPO1001).</exception>
    /// <exception cref="SpoModelException">Definition or binding failed, for example because two entities share an ID (SPO1002) or a name is an invalid identifier (SPO1003).</exception>
    public SpoModel Build(ISpoProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return Define().Bind(provider);
    }
}
