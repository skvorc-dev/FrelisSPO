using System.Diagnostics;
using System.Globalization;
using Npgsql;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.PostgreSQL.Schema;
using Frelis.SPO.Tests.Conformance;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.PostgreSQL;

// The opt-in schema change counter (D-117 (3)): the administrator's script, the fallback to the fingerprint whenever the counter cannot
// be trusted, and the same outside changes found by all three ways of checking at open. Every test has its own database.
public sealed class PostgreSqlSchemaChangeCounterTests(ITestOutputHelper output) : IDisposable
{
    private const string AccountDdl = "CREATE TABLE \"Account\" (\"Id\" uuid NOT NULL, \"Name\" text NOT NULL, PRIMARY KEY (\"Id\"))";
    private const string DisableBoth = "ALTER EVENT TRIGGER frankenspo_schema_change_end DISABLE; ALTER EVENT TRIGGER frankenspo_schema_change_drop DISABLE";
    private const string EnableBoth = "ALTER EVENT TRIGGER frankenspo_schema_change_end ENABLE ALWAYS; ALTER EVENT TRIGGER frankenspo_schema_change_drop ENABLE ALWAYS";

    private PostgreSqlCounterDatabase? _db;

    private PostgreSqlCounterDatabase Db => _db ??= new PostgreSqlCounterDatabase();

    public void Dispose() => _db?.Dispose();

    // The three ways are the ways of the per-open check (D-122). The counter asks for it by itself; the other two need the model's opt-in.
    private SpoModel Model(PostgreSqlSchemaCheck check, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck)
    {
        var builder = new SpoModelBuilder().AddModule<AccountModule>().UseSchemaMode(mode);
        if (check != PostgreSqlSchemaCheck.Counter)
            builder = builder.CheckSchemaOnEveryOpen();
        return builder.Build(new PostgreSqlProvider(Db.DataSource) { SchemaCheck = check });
    }

    [ConformanceFact]
    public void TheCounterOptionAloneChecksAtEveryOpen()
    {
        Db.InstallCounter();
        var model = new SpoModelBuilder().AddModule<AccountModule>().Build(new PostgreSqlProvider(Db.DataSource, options => options.UseSchemaChangeCounter = true));
        OpenAndClose(model);
        OpenAndClose(model);

        Db.Execute("ALTER TABLE \"Account\" DROP COLUMN \"Name\"");

        var error = Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace());
        Assert.Contains(error.Differences, d => d.Kind == SpoSchemaMismatchKind.MissingColumn);
    }

    [ConformanceFact]
    public void WithoutTheCounterOptionOrTheOptInAChangeOutsideIsNotLookedFor()
    {
        Db.InstallCounter();
        var model = new SpoModelBuilder().AddModule<AccountModule>().Build(new PostgreSqlProvider(Db.DataSource));
        OpenAndClose(model);

        Db.Execute("ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer");

        OpenAndClose(model);
        Assert.Equal(1, model.CheckedSchemaCount);
    }

    private static void OpenAndClose(SpoModel model)
    {
        using (model.OpenObjectSpace()) { }
    }

    private string? Counter(SchemaModel schema, out bool fromCounter, string? setup = null)
    {
        using var connection = Db.DataSource.OpenConnection();
        if (setup is not null)
        {
            using var command = connection.CreateCommand();
            command.CommandText = setup;
            command.ExecuteNonQuery();
        }

        return PostgreSqlSchemaChangeCounter.Read(connection, null, schema, SpoSchemaMode.CheckOnly, out fromCounter);
    }

    private string? Fingerprint(SchemaModel schema, string? setup = null)
    {
        using var connection = Db.DataSource.OpenConnection();
        if (setup is not null)
        {
            using var command = connection.CreateCommand();
            command.CommandText = setup;
            command.ExecuteNonQuery();
        }

        return PostgreSqlSchemaFingerprint.Read(connection, null, schema, SpoSchemaMode.CheckOnly);
    }

    private long Changes() => (long)Db.Scalar("SELECT changes FROM frankenspo.schema_change_counter")!;

    // The three ways of checking at open, with the same cases (card P1.F6a.8).

    [ConformanceTheory]
    [InlineData("Full", "ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer NOT NULL DEFAULT 0", SpoSchemaMismatchKind.ExtraColumn)]
    [InlineData("Full", "ALTER TABLE \"Account\" DROP COLUMN \"Name\"", SpoSchemaMismatchKind.MissingColumn)]
    [InlineData("Full", "ALTER TABLE \"Account\" ALTER COLUMN \"Name\" TYPE varchar(20)", SpoSchemaMismatchKind.ColumnDiffers)]
    [InlineData("Fingerprint", "ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer NOT NULL DEFAULT 0", SpoSchemaMismatchKind.ExtraColumn)]
    [InlineData("Fingerprint", "ALTER TABLE \"Account\" DROP COLUMN \"Name\"", SpoSchemaMismatchKind.MissingColumn)]
    [InlineData("Fingerprint", "ALTER TABLE \"Account\" ALTER COLUMN \"Name\" TYPE varchar(20)", SpoSchemaMismatchKind.ColumnDiffers)]
    [InlineData("Counter", "ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer NOT NULL DEFAULT 0", SpoSchemaMismatchKind.ExtraColumn)]
    [InlineData("Counter", "ALTER TABLE \"Account\" DROP COLUMN \"Name\"", SpoSchemaMismatchKind.MissingColumn)]
    [InlineData("Counter", "ALTER TABLE \"Account\" ALTER COLUMN \"Name\" TYPE varchar(20)", SpoSchemaMismatchKind.ColumnDiffers)]
    public void EveryModeFindsAnOutsideChangeAtTheNextOpen(string check, string ddl, SpoSchemaMismatchKind expected)
    {
        Db.InstallCounter();
        var model = Model(Enum.Parse<PostgreSqlSchemaCheck>(check));
        OpenAndClose(model);
        OpenAndClose(model);
        OpenAndClose(model);

        Db.Execute(ddl);

        var error = Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace());
        Assert.Contains(error.Differences, d => d.Kind == expected);
    }

    [ConformanceTheory]
    [InlineData("Full", 0)]
    [InlineData("Fingerprint", 1)]
    [InlineData("Counter", 1)]
    public void EveryModeAcceptsAnUnrelatedTableChange(string check, int checkedSchemas)
    {
        Db.InstallCounter();
        var model = Model(Enum.Parse<PostgreSqlSchemaCheck>(check));
        OpenAndClose(model);
        OpenAndClose(model);

        Db.Execute("CREATE TABLE \"Other\" (\"X\" integer); ALTER TABLE \"Other\" ADD COLUMN \"Y\" text; CREATE INDEX ix_other ON \"Other\" (\"X\")");

        OpenAndClose(model);
        OpenAndClose(model);
        // The full check keeps no record; the other two still stand on the one schema they checked.
        Assert.Equal(checkedSchemas, model.CheckedSchemaCount);
    }

    // The counter path.

    [ConformanceFact]
    public void UnchangedCounterSkipsTheFingerprint()
    {
        Db.InstallCounter();
        Db.Execute(AccountDdl);
        var schema = Model(PostgreSqlSchemaCheck.Counter).Schema;

        var first = Counter(schema, out var firstFromCounter);
        var second = Counter(schema, out var secondFromCounter);

        Assert.False(firstFromCounter);
        Assert.True(secondFromCounter);
        Assert.NotNull(first);
        Assert.Equal(first, second);
        Assert.Equal(Fingerprint(schema), second);
    }

    [ConformanceFact]
    public void SchemaChangeRaisesTheCounterAndTheFingerprintIsReadAgain()
    {
        Db.InstallCounter();
        Db.Execute(AccountDdl);
        var schema = Model(PostgreSqlSchemaCheck.Counter).Schema;
        var before = Counter(schema, out _);
        var changes = Changes();

        Db.Execute("ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer");

        Assert.True(Changes() > changes);
        var after = Counter(schema, out var fromCounter);
        Assert.False(fromCounter);
        Assert.NotEqual(before, after);
        Assert.Equal(Fingerprint(schema), after);
        Assert.Equal(after, Counter(schema, out fromCounter));
        Assert.True(fromCounter);
    }

    [ConformanceFact]
    public void ModelOpensOnTheCounterAfterOneCheck()
    {
        Db.InstallCounter();
        var model = new SpoModelBuilder().AddModule<AccountModule>().Build(new PostgreSqlProvider(Db.DataSource, o => o.UseSchemaChangeCounter = true));
        for (var i = 0; i < 3; i++)
        {
            using var space = model.OpenObjectSpace();
            space.CreateObject<Account>().Name = $"a{i}";
            space.CommitChanges();
        }

        Assert.Equal(1, model.CheckedSchemaCount);
        Counter(model.Schema, out var fromCounter);
        Assert.True(fromCounter);
    }

    [ConformanceFact]
    public async Task OpenOnTheApplicationsTransactionUsesTheCounter()
    {
        Db.InstallCounter();
        Db.Execute(AccountDdl);
        var model = Model(PostgreSqlSchemaCheck.Counter, SpoSchemaMode.CheckOnly);
        await using var connection = await Db.DataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        for (var i = 0; i < 2; i++)
        {
            using var space = model.OpenObjectSpace(connection, transaction);
            space.CreateObject<Account>().Name = $"t{i}";
            await space.CommitChangesAsync(CancellationToken.None);
        }

        await transaction.CommitAsync();
        Assert.Equal(1, model.CheckedSchemaCount);
        Assert.Equal(2L, Db.Scalar("SELECT count(*) FROM \"Account\""));
    }

    [ConformanceFact]
    public void HistoryModesHaveNoToken()
    {
        Db.InstallCounter();
        Db.Execute(AccountDdl);
        var schema = Model(PostgreSqlSchemaCheck.Counter).Schema;
        using var connection = Db.DataSource.OpenConnection();

        Assert.Null(PostgreSqlSchemaChangeCounter.Read(connection, null, schema, SpoSchemaMode.RequireCurrent, out _));
        Assert.Null(PostgreSqlSchemaChangeCounter.Read(connection, null, schema, SpoSchemaMode.Migrate, out _));
    }

    [ConformanceFact]
    public void MissingModelTableHasNoTokenAndIsNotRemembered()
    {
        Db.InstallCounter();
        var schema = Model(PostgreSqlSchemaCheck.Counter).Schema;

        Assert.Null(Counter(schema, out var fromCounter));
        Assert.False(fromCounter);
        Assert.Null(Counter(schema, out fromCounter));
        Assert.False(fromCounter);
    }

    [ConformanceFact]
    public void RememberedFingerprintBelongsToOneSchema()
    {
        Db.InstallCounter();
        Db.Execute("CREATE SCHEMA one; CREATE SCHEMA two; SET search_path = one; " + AccountDdl + "; SET search_path = two; " + AccountDdl);
        var schema = Model(PostgreSqlSchemaCheck.Counter).Schema;

        var one = Counter(schema, out _, "SET search_path = one");
        var two = Counter(schema, out var fromCounter, "SET search_path = two");

        // The same counter state, but another schema: its fingerprint is read, never taken from the first schema.
        Assert.False(fromCounter);
        Assert.NotEqual(one, two);
        Assert.Equal(Fingerprint(schema, "SET search_path = two"), two);
        Assert.Equal(one, Counter(schema, out fromCounter, "SET search_path = one"));
        Assert.True(fromCounter);
        Assert.Equal(two, Counter(schema, out fromCounter, "SET search_path = two"));
        Assert.True(fromCounter);
    }

    // Fail closed: whenever the counter cannot be trusted, the fingerprint is read.

    public static TheoryData<string> Untrusted => new()
    {
        "DROP EVENT TRIGGER frankenspo_schema_change_end",
        "DROP EVENT TRIGGER frankenspo_schema_change_drop",
        "ALTER EVENT TRIGGER frankenspo_schema_change_end DISABLE",
        "ALTER EVENT TRIGGER frankenspo_schema_change_drop DISABLE",
        // Enabled, but not ALWAYS: a session with session_replication_role = replica would change the schema uncounted.
        "ALTER EVENT TRIGGER frankenspo_schema_change_drop ENABLE",
        "ALTER EVENT TRIGGER frankenspo_schema_change_end ENABLE REPLICA",
        // A tag filter: only some commands would be counted.
        "DROP EVENT TRIGGER frankenspo_schema_change_end; CREATE EVENT TRIGGER frankenspo_schema_change_end ON ddl_command_end " +
        "WHEN TAG IN ('CREATE TABLE') EXECUTE FUNCTION frankenspo.count_schema_change(); ALTER EVENT TRIGGER frankenspo_schema_change_end ENABLE ALWAYS",
        // The right name on another function.
        "CREATE FUNCTION public.count_nothing() RETURNS event_trigger LANGUAGE plpgsql AS $$ BEGIN END $$; " +
        "DROP EVENT TRIGGER frankenspo_schema_change_end; CREATE EVENT TRIGGER frankenspo_schema_change_end ON ddl_command_end " +
        "EXECUTE FUNCTION public.count_nothing(); ALTER EVENT TRIGGER frankenspo_schema_change_end ENABLE ALWAYS",
        // The right name on the wrong event.
        "DROP EVENT TRIGGER frankenspo_schema_change_drop; CREATE EVENT TRIGGER frankenspo_schema_change_drop ON ddl_command_start " +
        "EXECUTE FUNCTION frankenspo.count_schema_change(); ALTER EVENT TRIGGER frankenspo_schema_change_drop ENABLE ALWAYS",
        "DELETE FROM frankenspo.schema_change_counter",
        DisableBoth + "; DROP TABLE frankenspo.schema_change_counter; " + EnableBoth,
        DisableBoth + "; ALTER TABLE frankenspo.schema_change_counter RENAME COLUMN changes TO n; " + EnableBoth,
        DisableBoth + "; DROP TABLE frankenspo.schema_change_counter; CREATE VIEW frankenspo.schema_change_counter AS SELECT true AS id, 1::bigint AS changes; " + EnableBoth,
        // The function of the right name with another body, even with the script's attributes: it would count nothing.
        "CREATE OR REPLACE FUNCTION frankenspo.count_schema_change() RETURNS event_trigger LANGUAGE plpgsql SECURITY DEFINER " +
        "SET search_path = pg_catalog, pg_temp AS $$ BEGIN END $$",
        // The script's function without its attributes.
        "ALTER FUNCTION frankenspo.count_schema_change() SECURITY INVOKER",
        "ALTER FUNCTION frankenspo.count_schema_change() RESET search_path",
        // Not one owner for the whole counter ({role} is a role the test creates).
        "ALTER TABLE frankenspo.schema_change_counter OWNER TO {role}",
        "GRANT USAGE ON SCHEMA frankenspo TO {role}; GRANT SELECT, UPDATE ON frankenspo.schema_change_counter TO {role}; " +
        "ALTER FUNCTION frankenspo.count_schema_change() OWNER TO {role}",
        "ALTER SCHEMA frankenspo OWNER TO {role}",
        // Something on the table that could run code, swallow the update or hide the row.
        "CREATE FUNCTION frankenspo.keep() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$; " +
        "CREATE TRIGGER keep BEFORE UPDATE ON frankenspo.schema_change_counter FOR EACH ROW EXECUTE FUNCTION frankenspo.keep()",
        "CREATE RULE quiet AS ON UPDATE TO frankenspo.schema_change_counter DO INSTEAD NOTHING",
        "ALTER TABLE frankenspo.schema_change_counter ENABLE ROW LEVEL SECURITY",
    };

    // A role for one test; roles belong to the whole server, so the name is unique and the role is removed again.
    private string CreateRole()
    {
        var role = "spo_other_" + Guid.NewGuid().ToString("N");
        Db.Execute($"CREATE ROLE \"{role}\" NOLOGIN");
        return role;
    }

    // The event triggers go first: with them in place nothing of the counter can be dropped.
    private void DropRole(string role) =>
        Db.Execute("DROP EVENT TRIGGER IF EXISTS frankenspo_schema_change_end; DROP EVENT TRIGGER IF EXISTS frankenspo_schema_change_drop; " +
                   $"DROP OWNED BY \"{role}\" CASCADE; DROP ROLE \"{role}\"");

    [ConformanceTheory]
    [MemberData(nameof(Untrusted))]
    public void UntrustedCounterFallsBackToTheFingerprint(string broken)
    {
        Db.InstallCounter();
        Db.Execute(AccountDdl);
        var schema = Model(PostgreSqlSchemaCheck.Counter).Schema;
        Counter(schema, out _);
        Counter(schema, out var fromCounter);
        Assert.True(fromCounter);
        var role = broken.Contains("{role}", StringComparison.Ordinal) ? CreateRole() : null;
        try
        {
            Db.Execute(role is null ? broken : broken.Replace("{role}", "\"" + role + "\"", StringComparison.Ordinal));

            for (var i = 0; i < 2; i++)
            {
                var token = Counter(schema, out fromCounter);
                Assert.False(fromCounter);
                Assert.NotNull(token);
                Assert.Equal(Fingerprint(schema), token);
            }
        }
        finally
        {
            if (role is not null)
                DropRole(role);
        }
    }

    [ConformanceFact]
    public void AReplacedFunctionIsNotTrustedAtAnyLaterOpen()
    {
        Db.InstallCounter();
        Db.Execute(AccountDdl);
        var model = Model(PostgreSqlSchemaCheck.Counter, SpoSchemaMode.CheckOnly);
        OpenAndClose(model);
        OpenAndClose(model);
        Db.Execute("CREATE OR REPLACE FUNCTION frankenspo.count_schema_change() RETURNS event_trigger LANGUAGE plpgsql AS $$ BEGIN END $$");
        // Opens behind the replacement must not settle on a counter that no longer counts.
        OpenAndClose(model);
        OpenAndClose(model);

        Db.Execute("ALTER TABLE \"Account\" DROP COLUMN \"Name\"");

        Assert.Throws<SpoSchemaMismatchException>(() => OpenAndClose(model));
    }

    [ConformanceFact]
    public void ScriptAndTheFunctionHashInTheProviderStayInStep()
    {
        // The body between the dollar quotes of the script, as the server stores it, without carriage returns.
        var script = PostgreSqlCounterDatabase.Script;
        const string open = "AS $function$";
        var start = script.IndexOf(open, StringComparison.Ordinal) + open.Length;
        var body = script[start..script.IndexOf("$function$;", start, StringComparison.Ordinal)].Replace("\r", string.Empty, StringComparison.Ordinal);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(body)));
        Assert.Equal(PostgreSqlSchemaChangeCounter.FunctionBodyHash, hash);

        Db.InstallCounter();
        Assert.Equal(PostgreSqlSchemaChangeCounter.FunctionBodyHash,
            Db.Scalar("SELECT md5(replace(prosrc, chr(13), '')) FROM pg_proc WHERE proname = 'count_schema_change'"));
        Assert.Equal(PostgreSqlSchemaChangeCounter.FunctionSettings,
            Db.Scalar("SELECT array_to_string(proconfig, ',') FROM pg_proc WHERE proname = 'count_schema_change'"));
    }

    [ConformanceTheory]
    [InlineData("DROP EVENT TRIGGER frankenspo_schema_change_end", "")]
    [InlineData("DROP EVENT TRIGGER frankenspo_schema_change_end; DROP EVENT TRIGGER frankenspo_schema_change_drop", "")]
    [InlineData(DisableBoth, "")]
    // Switched off for the change and on again: the counter never moved, the triggers did.
    [InlineData(DisableBoth, EnableBoth)]
    [InlineData("DELETE FROM frankenspo.schema_change_counter", "")]
    [InlineData("DELETE FROM frankenspo.schema_change_counter", "INSERT INTO frankenspo.schema_change_counter (id, changes) VALUES (true, {0})")]
    // The change is counted, then the counter is set back by hand.
    [InlineData("", "UPDATE frankenspo.schema_change_counter SET changes = {0}")]
    // The function is replaced by one that counts nothing: the replacement itself is seen.
    [InlineData("CREATE OR REPLACE FUNCTION frankenspo.count_schema_change() RETURNS event_trigger LANGUAGE plpgsql AS $$ BEGIN END $$", "")]
    public void ChangeMadeWhileTheCounterIsOffOrTamperedWithIsFound(string before, string after)
    {
        Db.InstallCounter();
        var model = Model(PostgreSqlSchemaCheck.Counter);
        OpenAndClose(model);
        OpenAndClose(model);
        OpenAndClose(model);
        Assert.Equal(1, model.CheckedSchemaCount);
        var changes = Changes();

        if (before.Length > 0)
            Db.Execute(before);
        Db.Execute("ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer NOT NULL DEFAULT 0");
        if (after.Length > 0)
            Db.Execute(string.Format(CultureInfo.InvariantCulture, after, changes));

        var error = Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace());
        Assert.Contains(error.Differences, d => d.Kind == SpoSchemaMismatchKind.ExtraColumn);
    }

    [ConformanceFact]
    public void WithoutTheScriptTheCounterModeIsTheFingerprint()
    {
        var model = Model(PostgreSqlSchemaCheck.Counter);
        OpenAndClose(model);
        OpenAndClose(model);
        OpenAndClose(model);
        Assert.Equal(1, model.CheckedSchemaCount);
        Assert.Equal(Fingerprint(model.Schema), Counter(model.Schema, out var fromCounter));
        Assert.False(fromCounter);
        // The library creates nothing.
        Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM pg_namespace WHERE nspname = 'frankenspo'"));
        Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM pg_event_trigger"));

        Db.Execute("ALTER TABLE \"Account\" DROP COLUMN \"Name\"");

        Assert.Throws<SpoSchemaMismatchException>(() => model.OpenObjectSpace());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrUnreadableCounterRaisesNoErrorInTheApplicationsTransaction(bool installed)
    {
        var role = "spo_reader_" + Guid.NewGuid().ToString("N");
        if (installed)
        {
            Db.InstallCounter();
            Db.Execute("REVOKE SELECT ON frankenspo.schema_change_counter FROM PUBLIC");
        }

        Db.Execute(AccountDdl);
        Db.Execute($"CREATE ROLE \"{role}\" NOLOGIN; GRANT SELECT, INSERT ON \"Account\" TO \"{role}\"");
        try
        {
            var model = Model(PostgreSqlSchemaCheck.Counter, SpoSchemaMode.CheckOnly);
            using var connection = Db.DataSource.OpenConnection();
            using var transaction = connection.BeginTransaction();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = $"SET LOCAL ROLE \"{role}\"";
                command.ExecuteNonQuery();
            }

            for (var i = 0; i < 2; i++)
            {
                var token = PostgreSqlSchemaChangeCounter.Read(connection, transaction, model.Schema, SpoSchemaMode.CheckOnly, out var fromCounter);
                Assert.False(fromCounter);
                Assert.NotNull(token);
                using var space = model.OpenObjectSpace(connection, transaction);
                space.CreateObject<Account>().Name = $"r{i}";
                space.CommitChanges();
            }

            // A failed statement would have aborted the transaction.
            transaction.Commit();
            Assert.Equal(2L, Db.Scalar("SELECT count(*) FROM \"Account\""));
        }
        finally
        {
            Db.Execute($"DROP OWNED BY \"{role}\"; DROP ROLE \"{role}\"");
        }
    }

    [ConformanceFact]
    public void RememberedFingerprintBelongsToOneRole()
    {
        var role = "spo_blind_" + Guid.NewGuid().ToString("N");
        Db.InstallCounter();
        Db.Execute(AccountDdl);
        Db.Execute($"CREATE ROLE \"{role}\" NOLOGIN");
        try
        {
            var schema = Model(PostgreSqlSchemaCheck.Counter).Schema;
            Counter(schema, out _);
            Assert.NotNull(Counter(schema, out var fromCounter));
            Assert.True(fromCounter);

            // A role that cannot see the table gets no token, as with the fingerprint: never the one another role read.
            Assert.Null(Counter(schema, out fromCounter, $"SET ROLE \"{role}\""));
            Assert.False(fromCounter);
        }
        finally
        {
            Db.Execute($"DROP ROLE \"{role}\"");
        }
    }

    // The option.

    [ConformanceFact]
    public void CounterIsUsedOnlyWithTheOption()
    {
        Assert.Equal(PostgreSqlSchemaCheck.Fingerprint, new PostgreSqlProvider(Db.DataSource).SchemaCheck);
        Assert.Equal(PostgreSqlSchemaCheck.Fingerprint, new PostgreSqlProvider(Db.DataSource, _ => { }).SchemaCheck);
        Assert.Equal(PostgreSqlSchemaCheck.Counter, new PostgreSqlProvider(Db.DataSource, o => o.UseSchemaChangeCounter = true).SchemaCheck);
        Assert.Throws<ArgumentNullException>(() => new PostgreSqlProvider(Db.DataSource, null!));
    }

    [ConformanceFact]
    public void WithoutTheOptionAnInstalledCounterIsNotRead()
    {
        Db.InstallCounter();
        var model = new SpoModelBuilder().AddModule<AccountModule>().Build(new PostgreSqlProvider(Db.DataSource));
        OpenAndClose(model);
        OpenAndClose(model);
        OpenAndClose(model);

        // The counter path would have remembered a state for this model; the plain fingerprint path keeps none.
        Assert.Equal(1, model.CheckedSchemaCount);
        Counter(model.Schema, out var fromCounter);
        Assert.False(fromCounter);
    }

    // The administrator's script.

    [ConformanceTheory]
    [InlineData("CREATE SCHEMA frankenspo AUTHORIZATION {role}")]
    [InlineData("CREATE SCHEMA frankenspo; CREATE TABLE frankenspo.schema_change_counter (id boolean PRIMARY KEY, changes bigint); " +
                "ALTER TABLE frankenspo.schema_change_counter OWNER TO {role}")]
    [InlineData("CREATE SCHEMA frankenspo; CREATE FUNCTION frankenspo.count_schema_change() RETURNS event_trigger LANGUAGE plpgsql AS $$ BEGIN END $$; " +
                "ALTER FUNCTION frankenspo.count_schema_change() OWNER TO {role}")]
    [InlineData("CREATE SCHEMA frankenspo; CREATE VIEW frankenspo.schema_change_counter AS SELECT true AS id, 1::bigint AS changes")]
    public void ScriptStopsOnObjectsItDidNotMakeAndChangesNothing(string prepared)
    {
        var role = CreateRole();
        try
        {
            Db.Execute(prepared.Replace("{role}", "\"" + role + "\"", StringComparison.Ordinal));
            var before = Db.Scalar("SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'frankenspo'");

            var error = Assert.Throws<PostgresException>(Db.InstallCounter);

            Assert.Equal(PostgresErrorCodes.RaiseException, error.SqlState);
            Assert.Contains("nothing was changed", error.MessageText, StringComparison.Ordinal);
            Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM pg_event_trigger"));
            Assert.Equal(before, Db.Scalar("SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'frankenspo'"));

            // The counter option still checks: without a counter it can trust, every open reads the fingerprint.
            var model = Model(PostgreSqlSchemaCheck.Counter);
            OpenAndClose(model);
            OpenAndClose(model);
            Db.Execute("ALTER TABLE \"Account\" DROP COLUMN \"Name\"");
            Assert.Throws<SpoSchemaMismatchException>(() => OpenAndClose(model));
        }
        finally
        {
            DropRole(role);
        }
    }

    [ConformanceFact]
    public void ScriptCleansItsOwnTableAndRenewsAForeignEventTriggerOfItsName()
    {
        // The administrator's own leftovers: a table with a trigger, a rule and a row-level security policy, and an event trigger
        // of the script's name that calls something else.
        Db.Execute("CREATE SCHEMA frankenspo; " +
                   "CREATE TABLE frankenspo.schema_change_counter (id boolean PRIMARY KEY DEFAULT true CHECK (id), changes bigint NOT NULL DEFAULT 0); " +
                   "CREATE FUNCTION frankenspo.keep() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NULL; END $$; " +
                   "CREATE TRIGGER keep BEFORE UPDATE ON frankenspo.schema_change_counter FOR EACH ROW EXECUTE FUNCTION frankenspo.keep(); " +
                   "CREATE RULE quiet AS ON DELETE TO frankenspo.schema_change_counter DO INSTEAD NOTHING; " +
                   "ALTER TABLE frankenspo.schema_change_counter ENABLE ROW LEVEL SECURITY; ALTER TABLE frankenspo.schema_change_counter FORCE ROW LEVEL SECURITY; " +
                   "CREATE POLICY nobody ON frankenspo.schema_change_counter USING (false); " +
                   "CREATE FUNCTION public.count_nothing() RETURNS event_trigger LANGUAGE plpgsql AS $$ BEGIN END $$; " +
                   "CREATE EVENT TRIGGER frankenspo_schema_change_end ON ddl_command_end EXECUTE FUNCTION public.count_nothing()");

        Db.InstallCounter();

        Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM pg_trigger WHERE tgrelid = 'frankenspo.schema_change_counter'::regclass"));
        Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM pg_rewrite WHERE ev_class = 'frankenspo.schema_change_counter'::regclass"));
        Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM pg_policy WHERE polrelid = 'frankenspo.schema_change_counter'::regclass"));
        Assert.Equal(false, Db.Scalar("SELECT relrowsecurity OR relforcerowsecurity FROM pg_class WHERE oid = 'frankenspo.schema_change_counter'::regclass"));
        Db.Execute(AccountDdl);
        var schema = Model(PostgreSqlSchemaCheck.Counter).Schema;
        var changes = Changes();
        Counter(schema, out _);
        Counter(schema, out var fromCounter);
        Assert.True(fromCounter);
        Db.Execute("ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer");
        Assert.True(Changes() > changes);
    }

    [ConformanceFact]
    public void ScriptRunsTwiceAndItsRemovalSectionRemovesEverything()
    {
        Db.InstallCounter();
        Db.InstallCounter();
        Assert.Equal(1L, Db.Scalar("SELECT count(*) FROM frankenspo.schema_change_counter"));
        Assert.Equal(2L, Db.Scalar("SELECT count(*) FROM pg_event_trigger WHERE evtenabled = 'A'"));

        var lines = PostgreSqlCounterDatabase.Script.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var removal = lines.Skip(lines.FindIndex(l => l.StartsWith("-- Removal", StringComparison.Ordinal)))
            .Where(l => l.StartsWith("--   DROP ", StringComparison.Ordinal)).Select(l => l[2..].Trim()).ToList();
        Assert.Equal(5, removal.Count);
        foreach (var statement in removal)
            Db.Execute(statement);

        Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM pg_event_trigger"));
        Assert.Equal(0L, Db.Scalar("SELECT count(*) FROM pg_namespace WHERE nspname = 'frankenspo'"));
        // And schema changes work again without it.
        Db.Execute(AccountDdl);
    }

    [ConformanceTheory]
    [InlineData("ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer", true)]
    [InlineData("ALTER TABLE \"Account\" DROP COLUMN \"Name\"", true)]
    [InlineData("ALTER TABLE \"Account\" ALTER COLUMN \"Name\" TYPE varchar(20)", true)]
    [InlineData("CREATE INDEX ix_account_name ON \"Account\" (\"Name\")", true)]
    [InlineData("CREATE TABLE \"Other\" (\"X\" integer)", true)]
    [InlineData("DROP TABLE \"Account\"", true)]
    [InlineData("SET session_replication_role = replica; ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer", true)]
    [InlineData("CREATE TEMPORARY TABLE scratch (x integer); ALTER TABLE scratch ADD COLUMN y text; DROP TABLE scratch", false)]
    [InlineData("BEGIN; ALTER TABLE \"Account\" ADD COLUMN \"Extra\" integer; ROLLBACK", false)]
    [InlineData("INSERT INTO \"Account\" (\"Id\", \"Name\") VALUES (gen_random_uuid(), 'x')", false)]
    public void ScriptCountsCommittedSchemaChangesOnly(string sql, bool counted)
    {
        Db.InstallCounter();
        Db.Execute(AccountDdl);
        var changes = Changes();

        Db.Execute(sql);

        Assert.Equal(counted, Changes() > changes);
    }

    [ConformanceFact]
    public void RoleWithoutRightsOnTheCounterCanStillChangeTheSchemaAndIsCounted()
    {
        var role = "spo_ddl_" + Guid.NewGuid().ToString("N");
        Db.InstallCounter();
        Db.Execute($"CREATE ROLE \"{role}\" NOLOGIN; GRANT CREATE ON SCHEMA public TO \"{role}\"");
        try
        {
            var changes = Changes();

            Db.Execute($"SET ROLE \"{role}\"; CREATE TABLE \"Mine\" (\"X\" integer)");

            Assert.True(Changes() > changes);
        }
        finally
        {
            Db.Execute($"DROP OWNED BY \"{role}\"; DROP ROLE \"{role}\"");
        }
    }

    // Open time of the three ways, side by side: FRANKENSPO_PG_TIMING=1 prints the table of site/postgresql.md. Not an assertion on
    // speed (machines differ); without the variable it only checks that the three ways agree on an unchanged schema.
    [ConformanceTheory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(200)]
    public void ThreeModesAgreeOnAnUnchangedSchema(int tables)
    {
        Db.InstallCounter();
        var schema = new SchemaModel(Enumerable.Range(1, tables).Select(t => new SchemaTable("T" + t.ToString(CultureInfo.InvariantCulture),
            new[] { new SchemaColumn("Id", SpoStorageType.Guid, false) }.Concat(Enumerable.Range(1, 19).Select(c =>
                new SchemaColumn("C" + c.ToString(CultureInfo.InvariantCulture), SpoStorageType.String, false))), ["Id"])));
        using var connection = Db.DataSource.OpenConnection();
        PostgreSqlSchemaInitializer.EnsureSchema(connection, schema, SpoSchemaMode.CreateOrCheck, null);
        var rounds = Environment.GetEnvironmentVariable("FRANKENSPO_PG_TIMING") is { Length: > 0 } ? 200 : 2;

        string? fingerprint = null, counter = null;
        var fromCounter = false;
        var full = Time(rounds, () => PostgreSqlSchemaInitializer.EnsureSchema(connection, schema, SpoSchemaMode.CheckOnly, null));
        var byFingerprint = Time(rounds, () => fingerprint = PostgreSqlSchemaFingerprint.Read(connection, null, schema, SpoSchemaMode.CheckOnly));
        var byCounter = Time(rounds, () => counter = PostgreSqlSchemaChangeCounter.Read(connection, null, schema, SpoSchemaMode.CheckOnly, out fromCounter));

        Assert.NotNull(fingerprint);
        Assert.Equal(fingerprint, counter);
        Assert.True(fromCounter);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"TIMING tables={tables} rounds={rounds} full={full:F3} ms fingerprint={byFingerprint:F3} ms counter={byCounter:F3} ms (median per open)"));
    }

    // The median of the rounds after one warm-up call, in milliseconds.
    private static double Time(int rounds, Action action)
    {
        action();
        var times = new double[rounds];
        for (var i = 0; i < rounds; i++)
        {
            var start = Stopwatch.GetTimestamp();
            action();
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        Array.Sort(times);
        return times[rounds / 2];
    }
}
