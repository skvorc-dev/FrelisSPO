using System.Globalization;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// The shipped application of card P1.F9.10 on one computer: a database file in its own temporary folder, a data layer per start with
/// <c>RequireCurrent</c>, the explicit migrate step, and what its users wrote, kept beside it to compare with after every update.
/// </summary>
internal sealed class AlApplication : IDisposable
{
    public static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000010a1");
    public static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000010b2");

    /// <summary>Two tenants with two companies each.</summary>
    public static readonly IReadOnlyList<SpoUpdateUnit> Units =
    [
        new(TenantA, new("0195f3a0-0000-7000-8000-0000000010c1")),
        new(TenantA, new("0195f3a0-0000-7000-8000-0000000010c2")),
        new(TenantB, new("0195f3a0-0000-7000-8000-0000000010c3")),
        new(TenantB, new("0195f3a0-0000-7000-8000-0000000010c4")),
    ];

    private static readonly Lazy<IReadOnlyList<SpoMigrationRegistration>> Migrations = new(Scaffold);

    private readonly string folder = Directory.CreateTempSubdirectory("spo-app-").FullName;

    private List<Customer> customers = [];
    private List<Invoice> invoices = [];
    private List<Payment> payments = [];

    public string DatabasePath => Path.Combine(folder, "app.db");

    public string ConnectionString => "Data Source=" + DatabasePath;

    // The builder of one release, without its migrations.
    private static SpoModelBuilder Builder(int release)
    {
        var builder = new SpoModelBuilder();
        _ = release switch
        {
            1 => builder.AddModule<AlRelease1Module>(),
            2 => builder.AddModule<AlRelease2Module>(),
            3 => builder.AddModule<AlRelease3Module>(),
            4 => builder.AddModule<AlRelease4Module>(),
            5 => builder.AddModule<AlRelease5Module>(),
            6 => builder.AddModule<AlRelease6Module>(),
            7 => builder.AddModule<AlRelease7Module>(),
            _ => throw new ArgumentOutOfRangeException(nameof(release)),
        };
        return builder.UseTenantMode().UseCompanyMode().UseUpdateScopes(_ => Units)
            .UseApplicationVersion(release.ToString(CultureInfo.InvariantCulture) + ".0");
    }

    public static IReadOnlyList<SpoMigrationRegistration> MigrationsOf(int release) => [.. Migrations.Value.Take((int)AlRelease.Version(release))];

    /// <summary>The model one release builds, for the verify helpers.</summary>
    public static SpoModel Model(int release, SpoSchemaMode mode = SpoSchemaMode.RequireCurrent) =>
        Builder(release).UseMigrations(MigrationsOf(release)).UseSchemaMode(mode).Build(new SqliteProvider());

    /// <summary>The start of a release: its data layer on this database, checking with <c>RequireCurrent</c>.</summary>
    public ISpoObjectSpaceFactory Start(int release, Action<SqliteProviderOptions>? provider = null, IReadOnlyList<SpoUpdateUnit>? units = null)
    {
        var definition = Builder(release).UseMigrations(MigrationsOf(release)).Define();
        return SpoDataLayers.Create(d => d.Default(definition, o =>
        {
            o.UseSqlite(ConnectionString, provider);
            o.SchemaMode = SpoSchemaMode.RequireCurrent;
            if (units is not null)
                o.UseUpdateScopes(_ => units);
        }));
    }

    /// <summary>The end of the process: no pooled connection stays on the file.</summary>
    public void Exit(ISpoObjectSpaceFactory factory)
    {
        factory.Dispose();
        using var pool = new SqliteConnection(ConnectionString);
        SqliteConnection.ClearPool(pool);
    }

    // ---- The migrations the application ships: scaffolded from each release's snapshot, as its developer would ----

    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns, o.KeyColumns, o.ForeignKeys, o.UniqueKeys),
                    SpoMigrationOperationKind.CreateIndex when o.Condition is { } c => m.CreateIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateIndex => m.CreateIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.CreateUniqueIndex when o.Condition is { } c => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateUniqueIndex => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.AddColumn when o.ForeignKeys.Count == 1 => m.AddColumn(o.Table, o.Column!, o.ForeignKeys[0]),
                    SpoMigrationOperationKind.AddColumn => m.AddColumn(o.Table, o.Column!),
                    SpoMigrationOperationKind.RenameColumn => m.RenameColumn(o.Table, o.Name!, o.NewName!),
                    SpoMigrationOperationKind.ChangeMaxLength => m.ChangeMaxLength(o.Table, o.Column!, o.PreviousMaxLength),
                    SpoMigrationOperationKind.DropIndex => m.DropIndex(o.Table, o.Name!),
                    SpoMigrationOperationKind.EnableTenantMode => m.EnableTenantMode(TenantA, o.Name!, o.Tables),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    private sealed class AddRating : SpoMigration
    {
        // A column with a default for the rows that are there: written by hand, as the model has no default of its own.
        protected override void Up(SpoMigrationBuilder m) =>
            m.AddColumn("AlCustomer", new SpoMigrationColumn("Rating", SpoStorageType.Int32, false) { DefaultValue = 3 });
    }

    private static List<SpoMigrationRegistration> Scaffold()
    {
        var provider = new SqliteProvider();
        var migrations = new List<SpoMigrationRegistration>();
        string? snapshot = null;
        for (var release = 1; release <= 6; release++)
        {
            if (release == 2)
            {
                migrations.Add(new("app", release, "AddRating", new AddRating()));
                snapshot = Builder(release).Build(provider).ExportSchemaSnapshot();
                continue;
            }
            var result = SpoMigrationScaffolder.Scaffold(Builder(release).Define(), provider, snapshot,
                new SpoMigrationScaffoldOptions { Version = release, Name = "Release" + release.ToString(CultureInfo.InvariantCulture) });
            Assert.Empty(result.Refused);
            Assert.True(result.HasChanges);
            migrations.Add(new("app", release, "Release" + release.ToString(CultureInfo.InvariantCulture), new Replay(result.Operations), null, result.LosesData));
            snapshot = result.Snapshot;
        }
        return migrations;
    }

    // ---- What the users of the application write, and the check that it is all there ----

    private sealed record Customer(SpoUpdateUnit Unit, Guid Id, string Code, string Name, decimal CreditLimit, int Rating, string? SearchName);

    private sealed record Invoice(SpoUpdateUnit Unit, Guid Id, Guid Customer, int Year, long Number, decimal Total);

    private sealed record Payment(SpoUpdateUnit Unit, Guid Id, Guid Invoice, decimal Amount, string Method);

    public static ISpoObjectSpace Open(ISpoObjectSpaceFactory factory, SpoUpdateUnit unit) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = Context(unit) });

    public static ISpoExecutionContext Context(SpoUpdateUnit unit) => SpoExecutionContext.Create(b =>
    {
        b.TenantId = unit.TenantId;
        b.CurrentCompanyId = unit.CompanyId;
        b.ActiveCompanyIds.Add(unit.CompanyId!.Value);
    });

    /// <summary>Each company writes a customer, two invoices of two years and, from release 3, a payment.</summary>
    public void Work(ISpoObjectSpaceFactory factory, int release, int more = 0)
    {
        for (var u = 0; u < Units.Count; u++)
        {
            var unit = Units[u];
            using var space = Open(factory, unit);
            var country = space.GetObjectByKey<AlCountry>(1);
            if (country is null)
            {
                country = space.CreateObject<AlCountry>(1);
                country.Name = "Slovenia";
            }

            // The same code in every company: unique per company. Names arrive untrimmed until release 5 trims them.
            var customer = space.CreateObject<AlCustomer>();
            customer.Code = "C" + release.ToString(CultureInfo.InvariantCulture);
            var name = "Name " + release.ToString(CultureInfo.InvariantCulture) + "-" + u.ToString(CultureInfo.InvariantCulture);
            customer.Name = release < 5 ? "  " + name + "  " : name;
            customer.CreditLimit = 1000.10m + release + u / 100m;
            customer.Country = country;
            if (release >= 2)
                customer.Rating = release;
            if (release >= 6)
                customer.SearchName = name.ToUpperInvariant();

            var written = new List<AlInvoice>();
            foreach (var year in new[] { 2026, 2027 })
            {
                var invoice = space.CreateObject<AlInvoice>();
                (invoice.Customer, invoice.Year, invoice.Total) = (customer, year, 99.99m + release);
                written.Add(invoice);
            }

            AlPayment? payment = null;
            if (release >= 3)
            {
                payment = space.CreateObject<AlPayment>();
                (payment.Invoice, payment.Amount, payment.Method) = (written[0], 10.05m + release, "cash");
            }

            // More customers, so that an update has more pages to write than a small cache holds.
            var others = Enumerable.Range(0, more).Select(n =>
            {
                var other = space.CreateObject<AlCustomer>();
                other.Code = customer.Code + "-" + n.ToString(CultureInfo.InvariantCulture);
                other.Name = new string('n', 60);
                other.Country = country;
                other.Rating = release >= 2 ? release : 0;
                other.SearchName = release >= 6 ? new string('N', 60) : null;
                return other;
            }).ToList();

            space.CommitChanges();
            customers.AddRange(others.Select(c => new Customer(unit, c.Id, c.Code, c.Name, c.CreditLimit, c.Rating, c.SearchName)));

            // Before release 2 there is no rating; its migration gives the rows that are there the default.
            customers.Add(new(unit, customer.Id, customer.Code, customer.Name, customer.CreditLimit, release >= 2 ? release : 0, customer.SearchName));
            invoices.AddRange(written.Select(i => new Invoice(unit, i.Id, customer.Id, i.Year, i.Number, i.Total)));
            if (payment is not null)
                payments.Add(new(unit, payment.Id, written[0].Id, payment.Amount, payment.Method));
        }
    }

    /// <summary>What an update to <paramref name="release"/> does to the data that is there.</summary>
    public void Updated(int release)
    {
        customers = release switch
        {
            2 => [.. customers.Select(c => c with { Rating = 3 })],
            5 => [.. customers.Select(c => c with { Name = c.Name.Trim() })],
            6 => [.. customers.Select(c => c with { SearchName = c.Name.ToUpperInvariant() })],
            7 => [.. customers.Select(c => c with { CreditLimit = c.CreditLimit + 1.00m })],
            _ => customers,
        };
    }

    /// <summary>What the script before the schema of release 5 does to the names.</summary>
    public void TrimExpectedNames() => customers = [.. customers.Select(c => c with { Name = c.Name.Trim() })];

    /// <summary>Takes the expectations of another application on a copy of its database.</summary>
    public void CopyExpectations(AlApplication other) => (customers, invoices, payments) = ([.. other.customers], [.. other.invoices], [.. other.payments]);

    /// <summary>Every company reads exactly its own rows, and its invoice numbers of each year are 1, 2, 3 and so on.</summary>
    public void Verify(ISpoObjectSpaceFactory factory, int release)
    {
        foreach (var unit in Units)
        {
            using var space = Open(factory, unit);
            Assert.Equal(
                customers.Where(c => c.Unit == unit).OrderBy(c => c.Code, StringComparer.Ordinal)
                    .Select(c => (c.Id, c.Code, c.Name, c.CreditLimit, Rating: release >= 2 ? c.Rating : 0, SearchName: release >= 6 ? c.SearchName : null, Country: "Slovenia")),
                space.Query<AlCustomer>().ToList().OrderBy(c => c.Code, StringComparer.Ordinal)
                    .Select(c => (c.Id, c.Code, c.Name, c.CreditLimit, c.Rating, c.SearchName, Country: c.Country!.Name)));

            var stored = space.Query<AlInvoice>().ToList();
            Assert.Equal(
                invoices.Where(i => i.Unit == unit).OrderBy(i => i.Id).Select(i => (i.Id, i.Customer, i.Year, i.Number, i.Total)),
                stored.OrderBy(i => i.Id).Select(i => (i.Id, i.Customer!.Id, i.Year, i.Number, i.Total)));
            foreach (var year in stored.GroupBy(i => i.Year))
                Assert.Equal(Enumerable.Range(1, year.Count()).Select(n => (long)n), year.Select(i => i.Number).Order());

            if (release >= 3)
                Assert.Equal(
                    payments.Where(p => p.Unit == unit).OrderBy(p => p.Id).Select(p => (p.Id, p.Invoice, p.Amount, p.Method)),
                    space.Query<AlPayment>().ToList().OrderBy(p => p.Id).Select(p => (p.Id, p.Invoice!.Id, p.Amount, p.Method)));

            // A row of another company, of the same tenant or another, is not found by its key.
            foreach (var foreign in customers.Where(c => c.Unit != unit))
                Assert.Null(space.GetObjectByKey<AlCustomer>(foreign.Id));
        }
    }

    /// <summary>The unique index still refuses a second code in a company, and the failed save takes no invoice number.</summary>
    public void RefusesADuplicateAndKeepsTheNumbers(ISpoObjectSpaceFactory factory)
    {
        var existing = customers.First(c => c.Unit == Units[0]);
        using var space = Open(factory, existing.Unit);
        var twice = space.CreateObject<AlCustomer>();
        (twice.Code, twice.Name) = (existing.Code, "Twice");
        var invoice = space.CreateObject<AlInvoice>();
        (invoice.Customer, invoice.Year) = (twice, 2026);

        Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
        Assert.Equal(0L, invoice.Number);
    }

    // ---- Raw reads of the file ----

    public IReadOnlyList<IReadOnlyList<object?>> Rows(string sql)
    {
        using var connection = new SqliteConnection(ConnectionString + ";Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<IReadOnlyList<object?>>();
        while (reader.Read())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    public long Count(string sql) => Convert.ToInt64(Rows(sql)[0][0], CultureInfo.InvariantCulture);

    /// <summary>The history without its times: stream, version, kind and checksum of each row.</summary>
    public IReadOnlyList<string> History() =>
        [.. Rows("SELECT stream, version, kind, checksum FROM spo_migrations ORDER BY stream, version").Select(r => string.Join("|", r))];

    /// <summary>The run records of one script: the company and the outcome (1 applied, otherwise recorded as skipped).</summary>
    public long Records(string script, int? outcome = null) => Count(
        $"SELECT count(*) FROM spo_update_script WHERE script_id = '{script}'" + (outcome is { } o ? " AND outcome = " + o.ToString(CultureInfo.InvariantCulture) : string.Empty));

    /// <summary>Copies the database as it lies on disk, with whatever journal files are beside it.</summary>
    public void CopyFilesTo(AlApplication target)
    {
        foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
        {
            var source = DatabasePath + suffix;
            if (!File.Exists(source))
                continue;
            using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var to = new FileStream(target.DatabasePath + suffix, FileMode.Create, FileAccess.Write, FileShare.None);
            from.CopyTo(to);
        }
    }

    /// <summary>
    /// The schema as SQLite reports it, free of the order columns were added in and of the SQL text: per table its columns (type, nullability,
    /// key position, default), indexes with their columns and condition, and foreign keys.
    /// </summary>
    public IReadOnlyList<string> Schema()
    {
        var schema = new List<string>();
        foreach (var table in Rows("SELECT name FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name").Select(r => (string)r[0]!))
        {
            schema.AddRange(Rows($"SELECT name, type, \"notnull\", pk, dflt_value FROM pragma_table_info('{table}') ORDER BY name")
                .Select(r => $"{table} column {r[0]} {r[1]} notnull={r[2]} pk={r[3]} default={r[4]}"));
            foreach (var index in Rows($"SELECT l.name, l.\"unique\", s.sql FROM pragma_index_list('{table}') l LEFT JOIN sqlite_schema s ON s.name = l.name ORDER BY l.name"))
            {
                var name = (string)index[0]!;
                var columns = string.Join(",", Rows($"SELECT name FROM pragma_index_info('{name}') ORDER BY seqno").Select(r => r[0]));
                var sql = index[2] as string;
                var condition = sql is not null && sql.IndexOf(" WHERE ", StringComparison.Ordinal) is >= 0 and var at ? sql[at..] : string.Empty;
                // The automatic index of a constraint is numbered by the order of the constraints in the table text, so it is named by what it is.
                var shown = name.StartsWith("sqlite_autoindex_", StringComparison.Ordinal) ? "(constraint)" : name;
                schema.Add($"{table} index {shown} unique={index[1]} ({columns}){condition}");
            }
            schema.AddRange(Rows($"SELECT id, seq, \"table\", \"from\", \"to\", on_delete FROM pragma_foreign_key_list('{table}') ORDER BY id, seq")
                .GroupBy(r => r[0])
                .Select(k => $"{table} key ({string.Join(",", k.Select(r => r[3]))}) -> {k.First()[2]} ({string.Join(",", k.Select(r => r[4]))}) on delete {k.First()[5]}"));
        }
        schema.Sort(StringComparer.Ordinal);
        return schema;
    }

    public void Dispose()
    {
        using (var pool = new SqliteConnection(ConnectionString))
            SqliteConnection.ClearPool(pool);
        Directory.Delete(folder, recursive: true);
    }
}
