using System.Globalization;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Data survives a schema change (#557): release 1 is installed by its scaffolded migration and filled with edge values, the change to
/// release 2 is scaffolded and applied with the rows there, and every value that stays is compared as the database stores it. On SQLite
/// the upgraded database also has the tables, keys, indexes, foreign keys and views of a new one.
/// </summary>
public abstract class MigrationDataTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly ProviderFixture databases = fixture;
    private static readonly Guid Tenant = Guid.Parse("0199aaaa-0000-7000-8000-000000000001");

    private bool IsSqlite => NewProvider().Name == "SQLite";

    // ---- Releases ----

    /// <param name="Before">Release 1.</param>
    /// <param name="After">Release 2.</param>
    private sealed record Change(MdRelease Before, MdRelease After)
    {
        public Dictionary<string, string> Tables { get; init; } = [];
        public Dictionary<(string, string), string> Columns { get; init; } = [];
        public HashSet<(string, string)> Dropped { get; init; } = [];

        /// <summary>The value every row that was there has in a column the change adds, as <see cref="Show"/> writes it.</summary>
        public Dictionary<(string, string), string> Added { get; init; } = [];

        /// <summary>The values filled in for the placeholder of a required column.</summary>
        public object? Fill { get; init; }
    }

    private static MdRelease Full => MdRelease.Full;

    private static MdRelease Row(Func<PropertyMetadata, PropertyMetadata?> change, string? table = null, Func<IndexMetadata, bool>? index = null) =>
        Full.WithRow(m => MdRelease.Entity(m, change, table, index));

    private static MdRelease Without(int number) => Row(p => p.Number == number ? null : p);

    private static SpoColumnDefaultExpressions Default(string value) => new(value, value, value);

    private static MdRelease WithDefault(int number, string value) => Row(p => p.Number == number ? MdRelease.Copy(p, columnDefault: Default(value)) : p);

    // The unique index and the rows are in the column's collation, which a rebuild has to write again.
    private static MdRelease Collated(MdRelease release) => release.WithRow(m => MdRelease.Entity(m, p => p.Number == 2
        ? new PropertyMetadata(p.Number, p.ClrName, p.ClrType, p.IsNullable, p.EnumUnderlyingType, p.GetValue, p.SetValue, p.EnumMembers, p.ColumnName)
        {
            MaxLength = p.MaxLength,
            Collation = "en-US",
        }
        : p));

    private static MdRelease Derived => Full with { Entities = [.. Full.Entities, MdSpecial.SpoMetadata] };

    private const string Table = "MdRow";

    private static Change Of(string name) => name switch
    {
        "add-nullable" => new(Without(1), Full) { Added = { [(Table, "Text")] = "null" } },
        "add-required" => new(Without(3), Full) { Fill = 7L, Added = { [(Table, "Big")] = "7" } },
        "add-with-default" => new(Without(4), WithDefault(4, "5")) { Added = { [(Table, "Num")] = "5" } },
        "add-default-to-column" => new(Full, WithDefault(3, "5")),
        "change-default" => new(WithDefault(3, "1"), WithDefault(3, "2")),
        "remove-default" => new(WithDefault(3, "1"), Full),
        "drop-column" => new(Full, Without(1)) { Dropped = { (Table, "Text") } },
        "drop-indexed-column" => new(Full, Without(3)) { Dropped = { (Table, "Big") } },
        "rename-columns" => new(Full, Row(p => p.Number is 1 or 2 or 3 ? MdRelease.Copy(p, column: p.ClrName + "Renamed") : p))
        {
            Columns = { [(Table, "Text")] = "TextRenamed", [(Table, "Code")] = "CodeRenamed", [(Table, "Big")] = "BigRenamed" },
        },
        "rename-table" => new(Full, Row(static p => p, "MdRowRenamed")) { Tables = { [Table] = "MdRowRenamed" } },
        "rename-referenced-table" => new(Full, Full.With(MdCategory.SpoMetadata.Id, m => MdRelease.Entity(m, static p => p, "MdCategoryRenamed")))
        {
            Tables = { ["MdCategory"] = "MdCategoryRenamed" },
        },
        "widen-length" => new(Full, Row(p => p.Number == 2 ? MdRelease.Copy(p, maxLength: 80) : p)),
        // Without the unique index on Code: SQL Server cannot index a text without a length.
        "remove-length" => new(Row(static p => p, index: static i => !i.IsUnique),
            Row(p => p.Number == 2 ? MdRelease.Copy(p, noLength: true) : p, index: static i => !i.IsUnique)),
        "join-hierarchy" => new(Full, Derived),
        "rebuild-with-collation" => new(Collated(Full), Collated(WithDefault(3, "5"))),
        "new-indexes" => new(Row(static p => p, index: static _ => false), Full),
        "drop-indexes" => new(Full, Row(static p => p, index: static _ => false)),
        "add-reference" => new(Without(16), Full) { Added = { [(Table, "Category")] = "null" } },
        "several" => new(
            Row(p => p.Number switch
            {
                4 => null,
                2 => MdRelease.Copy(p, column: "OldCode", maxLength: 40),
                _ => p,
            }, "MdRowOld", static _ => false),
            Row(p => p.Number switch
            {
                1 => null,
                2 => MdRelease.Copy(p, maxLength: 80),
                4 => MdRelease.Copy(p, columnDefault: Default("5")),
                _ => p,
            }))
        {
            Tables = { ["MdRowOld"] = Table },
            Columns = { [("MdRowOld", "OldCode")] = "Code" },
            Dropped = { ("MdRowOld", "Text") },
            Added = { [("MdRowOld", "Num")] = "5" },
        },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    public static TheoryData<string, bool> Changes
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var name in new[]
            {
                "add-nullable", "add-required", "add-with-default", "add-default-to-column", "change-default", "remove-default", "drop-column",
                "drop-indexed-column", "rename-columns", "rename-table", "rename-referenced-table", "widen-length", "remove-length", "new-indexes",
                "drop-indexes", "add-reference", "several", "rebuild-with-collation", "join-hierarchy",
            })
            {
                data.Add(name, false);
                data.Add(name, true);
            }
            return data;
        }
    }

    // ---- Tests ----

    [ConformanceTheory]
    [MemberData(nameof(Changes))]
    public void EveryValueThatStaysSurvivesTheChange(string name, bool textFormats)
    {
        var change = Of(name);
        var release = Install(change.Before, textFormats);
        Seed(release.Model, textFormats);
        var before = Snapshot(release.Model);

        var next = Scaffold(change.After, textFormats, release.Result.Snapshot, 2);
        Assert.Empty(next.Refused);
        var model = Apply(change.After, textFormats, false, release.Registration, Registration(next, 2, change.Fill));

        Compare(before, model, change);
        Verify(change.After, textFormats, false, next.Snapshot);
        TheNumberSeriesContinues(model, false);
    }

    [ConformanceFact]
    public void TwoMigrationsInOneRunKeepEveryValue()
    {
        var first = Without(4);
        var release = Install(first, false);
        Seed(release.Model);
        var before = Snapshot(release.Model);

        var second = WithDefault(4, "5");
        var two = Scaffold(second, false, release.Result.Snapshot, 2);
        var third = Row(p => p.Number is 2 or 4 ? MdRelease.Copy(p, column: p.ClrName + "Renamed") : p, "MdRowRenamed");
        var three = Scaffold(third, false, two.Snapshot, 3);
        Assert.Empty(three.Refused);
        var model = Apply(third, false, false, release.Registration, Registration(two, 2), Registration(three, 3));

        Compare(before, model, new Change(first, third)
        {
            Tables = { [Table] = "MdRowRenamed" },
            Columns = { [(Table, "Code")] = "CodeRenamed" },
            // The rows that were there get the default of the added column.
            Added = { [(Table, "NumRenamed")] = "5" },
        });
        Verify(third, false, false, three.Snapshot);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TurningTenantModeOnAndOffAgainKeepsEveryValue(bool textFormats)
    {
        var release = Install(Full, textFormats);
        Seed(release.Model, textFormats);
        var before = Snapshot(release.Model);

        var on = Scaffold(Full, textFormats, release.Result.Snapshot, 2, tenantMode: true);
        Assert.Empty(on.Refused);
        var tenant = Apply(Full, textFormats, true, release.Registration, Registration(on, 2));
        Compare(before, tenant, new Change(Full, Full));
        Verify(Full, textFormats, true, on.Snapshot);

        var off = Scaffold(Full, textFormats, on.Snapshot, 3);
        Assert.Empty(off.Refused);
        var plain = Apply(Full, textFormats, false, release.Registration, Registration(on, 2), Registration(off, 3));
        Compare(before, plain, new Change(Full, Full));
        Verify(Full, textFormats, false, off.Snapshot);
        TheNumberSeriesContinues(plain, false);
    }

    [ConformanceFact]
    public void ATooLongTextStopsAShorterLengthAndNothingChanges()
    {
        var release = Install(Full, false);
        Seed(release.Model);
        var before = Snapshot(release.Model);
        var schema = IsSqlite ? Db.SchemaFingerprint() : null;

        // By hand, after a step that would succeed: the scaffolder refuses a shorter length.
        var short10 = new SpoMigrationColumn("Code", SpoStorageType.String, false) { MaxLength = 10 };
        var second = Hand(2, m => m.RenameColumn(Table, "Text", "Moved").ChangeMaxLength(Table, short10, 40));
        Assert.ThrowsAny<SpoMigrationRunException>(() => Apply(Full, false, false, release.Registration, second));

        Unchanged(before, release.Model, schema);
    }

    [ConformanceFact]
    public void ADuplicateStopsAUniqueIndexAndTheStepsBeforeItAreUndone()
    {
        var release = Install(Full, false);
        Seed(release.Model);
        var before = Snapshot(release.Model);
        var schema = IsSqlite ? Db.SchemaFingerprint() : null;

        // Two rows have the same Flag, so the last step fails; the rename and the rebuild before it are rolled back.
        var second = Hand(2, m => m
            .RenameColumn(Table, "Text", "Moved")
            .AddColumn(Table, new SpoMigrationColumn("Extra", SpoStorageType.Int32, false) { ColumnDefault = Default("3") })
            .CreateUniqueIndex(Table, "ux_md_flag", ["Flag"]));
        var error = Assert.ThrowsAny<SpoMigrationRunException>(() => Apply(Full, false, false, release.Registration, second));
        Assert.Contains("ux_md_flag", error.ToString(), StringComparison.Ordinal);

        Unchanged(before, release.Model, schema);
    }

    [ConformanceFact]
    public void ARequiredColumnWithoutAValueCannotBeDeclared()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            new SpoMigrationBuilder().AddColumn(Table, new SpoMigrationColumn("Must", SpoStorageType.Int32, false)));
        Assert.Contains("default", error.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void MakingAColumnNullableKeepsEveryValueOnAServerAndIsRefusedOnSqlite()
    {
        var release = Install(Full, false);
        Seed(release.Model);
        var before = Snapshot(release.Model);
        var nullable = Row(p => p.Number == 2
            ? new PropertyMetadata(p.Number, p.ClrName, p.ClrType, true, p.EnumUnderlyingType, p.GetValue, p.SetValue, p.EnumMembers, p.ColumnName) { MaxLength = p.MaxLength }
            : p);
        var next = Scaffold(nullable, false, release.Result.Snapshot, 2);
        if (IsSqlite)
        {
            Assert.Equal(SpoScaffoldRefusalKind.NotSupportedByProvider, Assert.Single(next.Refused).Kind);
            return;
        }
        Assert.Empty(next.Refused);
        var model = Apply(nullable, false, false, release.Registration, Registration(next, 2));
        Compare(before, model, new Change(Full, nullable));
        Verify(nullable, false, false, next.Snapshot);
    }

    [ConformanceFact]
    public void AnIndexOfTheApplicationsOwnSurvivesARebuildOnSqliteAndOneThatCannotBeWrittenAgainStopsIt()
    {
        if (!IsSqlite)
            return;
        var release = Install(Full, false);
        Seed(release.Model);
        Db.Execute("CREATE INDEX \"app_own\" ON \"MdRow\" (\"Text\", \"Flag\") WHERE \"Flag\" = 1");
        var own = Db.IndexDescription("MdRow", "app_own");

        var second = WithDefault(3, "5");
        var two = Scaffold(second, false, release.Result.Snapshot, 2);
        var model = Apply(second, false, false, release.Registration, Registration(two, 2));
        var rebuilt = Db.IndexDescription("MdRow", "app_own")!;
        Assert.Equal(own!.Columns, rebuilt.Columns);
        Assert.Equal(own.Condition, rebuilt.Condition);

        // A descending column would come back ascending: the rebuild is refused instead.
        Db.Execute("CREATE INDEX \"app_desc\" ON \"MdRow\" (\"Big\" DESC)");
        var before = Snapshot(model);
        var schema = Db.SchemaFingerprint();
        var third = WithDefault(3, "6");
        var three = Scaffold(third, false, two.Snapshot, 3);
        Assert.ThrowsAny<SpoMigrationRunException>(() => Apply(third, false, false, release.Registration, Registration(two, 2), Registration(three, 3)));
        Assert.Equal(before.SelectMany(static t => t.Rows).SelectMany(static r => r), Snapshot(model).SelectMany(static t => t.Rows).SelectMany(static r => r));
        Assert.Equal(schema, Db.SchemaFingerprint());
    }

    [ConformanceFact]
    public void AnOrphanRowStopsATableRebuildOnSqliteAndNothingChanges()
    {
        if (!IsSqlite)
            return;
        var release = Install(Full, false);
        Seed(release.Model);
        Db.ExecuteWithoutForeignKeys("MdLine", "UPDATE \"MdLine\" SET \"Row\" = 999 WHERE \"Id\" = 1");
        var before = Snapshot(release.Model);
        var schema = Db.SchemaFingerprint();

        var next = Scaffold(WithDefault(3, "5"), false, release.Result.Snapshot, 2);
        Assert.ThrowsAny<SpoMigrationRunException>(() => Apply(WithDefault(3, "5"), false, false, release.Registration, Registration(next, 2)));

        Unchanged(before, release.Model, schema);
    }

    [ConformanceFact]
    public void ARebuildOfATableWithATriggerIsRefusedOnSqliteAndNothingChanges()
    {
        if (!IsSqlite)
            return;
        var release = Install(Full, false);
        Seed(release.Model);
        Db.Execute("CREATE TRIGGER \"md_keep\" AFTER UPDATE ON \"MdRow\" BEGIN SELECT 1; END");
        var before = Snapshot(release.Model);
        var schema = Db.SchemaFingerprint();

        var next = Scaffold(WithDefault(3, "5"), false, release.Result.Snapshot, 2);
        Assert.ThrowsAny<SpoMigrationRunException>(() => Apply(WithDefault(3, "5"), false, false, release.Registration, Registration(next, 2)));

        Unchanged(before, release.Model, schema);
    }

    [ConformanceFact]
    public void ChangesThatCouldAlterValuesAreRefusedAndWriteNothing()
    {
        var first = Scaffold(Full, false, null, 1);

        void Refused(MdRelease release, SpoScaffoldRefusalKind kind, SpoStorageFormats? formats = null)
        {
            var result = Scaffold(release, false, first.Snapshot, 2, formats: formats);
            Assert.Contains(result.Refused, r => r.Kind == kind);
            Assert.False(result.HasChanges);
            Assert.Equal((string.Empty, string.Empty, string.Empty), (result.MigrationCode, result.Script, result.Snapshot));
        }

        MdRelease Property(int number, Func<PropertyMetadata, PropertyMetadata> change) => Row(p => p.Number == number ? change(p) : p);
        PropertyMetadata With(PropertyMetadata p, Type? type = null, bool? nullable = null, int? precision = null, int? scale = null,
            string? collation = null, int? maxLength = null) =>
            new(p.Number, p.ClrName, type ?? p.ClrType, nullable ?? p.IsNullable, p.EnumUnderlyingType, p.GetValue, p.SetValue, p.EnumMembers, p.ColumnName)
            {
                Precision = precision ?? p.Precision,
                Scale = scale ?? p.Scale,
                MaxLength = maxLength ?? p.MaxLength,
                Collation = collation,
                Sequential = p.Sequential,
                EnumFormat = p.EnumFormat,
                ReferencedType = p.ReferencedType,
            };

        Refused(Property(3, p => With(p, type: typeof(int))), SpoScaffoldRefusalKind.TypeChange);
        Refused(Property(5, p => With(p, type: typeof(long))), SpoScaffoldRefusalKind.TypeChange);
        Refused(Property(6, p => With(p, scale: 2)), SpoScaffoldRefusalKind.TypeChange);
        Refused(Property(6, p => With(p, precision: 12)), SpoScaffoldRefusalKind.TypeChange);
        Refused(Property(1, p => With(p, nullable: false)), SpoScaffoldRefusalKind.NullabilityNarrowed);
        Refused(Property(2, p => With(p, maxLength: 10)), SpoScaffoldRefusalKind.LengthNarrowed);
        Refused(Property(1, p => With(p, maxLength: 100)), SpoScaffoldRefusalKind.LengthNarrowed);
        Refused(Property(2, p => With(p, collation: "en-US")), SpoScaffoldRefusalKind.CollationChange);
        Refused(Row(p => p.Number == 14
            ? new PropertyMetadata(p.Number, p.ClrName, p.ClrType, p.IsNullable, p.EnumUnderlyingType, p.GetValue, p.SetValue, [.. p.EnumMembers!.Skip(1)], p.ColumnName)
            {
                EnumFormat = p.EnumFormat,
            }
            : p), SpoScaffoldRefusalKind.EnumMembersChange);
        Refused(Without(16), SpoScaffoldRefusalKind.ForeignKeyChange);
        Refused(Without(18), SpoScaffoldRefusalKind.SequentialChange);
        foreach (var formats in new[]
        {
            new SpoStorageFormats { Guid = SpoGuidFormat.TextLower },
            new SpoStorageFormats { DateTime = SpoDateTimeFormat.TextUtc },
            new SpoStorageFormats { DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc },
            new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger },
        })
        {
            // A server stores some of these formats its own way, so there is nothing to migrate and nothing to refuse.
            if (IsSqlite)
                Refused(Full, SpoScaffoldRefusalKind.TypeChange, formats);
        }
    }

    [ConformanceTheory]
    [InlineData(nameof(MdRow.Kind), false)]
    [InlineData(nameof(MdRow.Mood), true)]
    public void RenamingAnEnumMemberOnlyRequiresADataMigrationForTextStorage(string property, bool storedAsText)
    {
        var before = Scaffold(Full, false, null, 1);
        Assert.Empty(before.Refused);
        var renamed = Row(p => p.ClrName == property
            ? new PropertyMetadata(p.Number, p.ClrName, p.ClrType, p.IsNullable, p.EnumUnderlyingType, p.GetValue, p.SetValue,
                [.. p.EnumMembers!.Select(member => member.Name == nameof(MdKind.Minus) ? member with { Name = "BelowZero" } : member)], p.ColumnName)
            {
                EnumFormat = p.EnumFormat,
            }
            : p);

        var result = Scaffold(renamed, false, before.Snapshot, 2);

        Assert.False(result.HasChanges);
        Assert.Empty(result.Operations);
        if (storedAsText)
        {
            var refusal = Assert.Single(result.Refused);
            Assert.Equal((SpoScaffoldRefusalKind.EnumMembersChange, property, Table, property),
                (refusal.Kind, refusal.Property, refusal.Table, refusal.Column));
        }
        else
            Assert.Empty(result.Refused);
    }

    [ConformanceFact]
    public void TakingOneOfTwoDerivedClassesOutDropsItsColumnAndKeepsTheOtherValues()
    {
        var both = Derived with { Entities = [.. Derived.Entities, MdRetired.SpoMetadata] };
        var release = Install(both, false);
        Seed(release.Model);
        using (var space = Open(release.Model))
        {
            var special = space.CreateObject<MdSpecial>(Guid.Parse("0199aaaa-0000-7000-8000-000000000005"));
            (special.Name, special.Weight) = ("special", 5);
            var retired = space.CreateObject<MdRetired>(Guid.Parse("0199aaaa-0000-7000-8000-000000000006"));
            (retired.Name, retired.Grade) = ("retired", 6);
            space.CommitChanges();
        }
        var before = Snapshot(release.Model);

        var next = Scaffold(Derived, false, release.Result.Snapshot, 2);
        Assert.Empty(next.Refused);
        Assert.True(next.LosesData);
        var model = Apply(Derived, false, false, release.Registration, Registration(next, 2));
        Compare(before, model, new Change(both, Derived) { Dropped = { ("MdCategory", "Grade") } });
        Verify(Derived, false, false, next.Snapshot);
        // The row of the class that went stays, and is never loaded as another class.
        using var after = Open(model);
        var error = Assert.Throws<SpoObjectSpaceException>(() => after.Query<MdCategory>().ToList());
        Assert.Equal("SPO1188", error.Code);
    }

    [ConformanceFact]
    public void AHierarchyThatLosesItsLastDerivedClassUpgradesAndCanGainOneAgain()
    {
        var release = Install(Derived, false);
        Seed(release.Model);
        var before = Snapshot(release.Model);

        var next = Scaffold(Full, false, release.Result.Snapshot, 2);
        Assert.Empty(next.Refused);
        var second = Registration(next, 2);
        var model = Apply(Full, false, false, release.Registration, second);
        // The type table stays in the database and leaves the model.
        Compare([.. before.Where(static t => t.Name != "spo_types")], model,
            new Change(Derived, Full) { Dropped = { ("MdCategory", "Weight"), ("MdCategory", "spo_type") } });
        Verify(Full, false, false, next.Snapshot);
        foreach (var mode in new[] { SpoSchemaMode.CheckOnly, SpoSchemaMode.RequireCurrent })
            Db.OpenObjectSpace(Builder(Full, false, false).UseSchemaMode(mode).UseMigrations([release.Registration, second]).Build(NewProvider()),
                Context(false)).Dispose();
        // An application that is older than its database is still refused.
        var older = Assert.Throws<SpoMigrationStateException>(() => Apply(Full, false, false, release.Registration));
        Assert.Equal(SpoMigrationStateKind.Newer, older.Kind);

        var again = Scaffold(Derived, false, next.Snapshot, 3);
        Assert.Empty(again.Refused);
        var derived = Apply(Derived, false, false, release.Registration, second, Registration(again, 3));
        Verify(Derived, false, false, again.Snapshot);
        using var space = Open(derived);
        var special = space.CreateObject<MdSpecial>(Guid.Parse("0199aaaa-0000-7000-8000-000000000005"));
        (special.Name, special.Weight) = ("special", 5);
        space.CommitChanges();
        Assert.Single(space.Query<MdCategory>().ToList(), static c => c is MdSpecial);
    }

    // ---- Harness ----

    private static SpoStorageFormats Formats(bool text) => text
        ? new SpoStorageFormats
        {
            Guid = SpoGuidFormat.TextLower,
            DateTime = SpoDateTimeFormat.TextUtc,
            DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc,
            Decimal = SpoDecimalFormat.ScaledInteger,
        }
        : new SpoStorageFormats();

    private static SpoModelBuilder Builder(MdRelease release, bool textFormats, bool tenantMode, SpoStorageFormats? formats = null)
    {
        MdModule.Next.Value = release;
        var builder = new SpoModelBuilder().AddModule<MdModule>().UseStorageFormats(formats ?? Formats(textFormats));
        return tenantMode ? builder.UseTenantMode() : builder;
    }

    private SpoMigrationScaffoldResult Scaffold(MdRelease release, bool textFormats, string? previous, long version, bool tenantMode = false,
        SpoStorageFormats? formats = null) =>
        SpoMigrationScaffolder.Scaffold(Builder(release, textFormats, tenantMode, formats).Define(), NewProvider(), previous,
            new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });

    private (SpoMigrationScaffoldResult Result, SpoMigrationRegistration Registration, SpoModel Model) Install(MdRelease release, bool textFormats)
    {
        var first = Scaffold(release, textFormats, null, 1);
        Assert.Empty(first.Refused);
        var registration = Registration(first, 1);
        return (first, registration, Apply(release, textFormats, false, registration));
    }

    private SpoModel Apply(MdRelease release, bool textFormats, bool tenantMode, params SpoMigrationRegistration[] migrations)
    {
        var model = Builder(release, textFormats, tenantMode).UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(NewProvider());
        Db.ApplyMigrations(model);
        return model;
    }

    private static SpoMigrationRegistration Registration(SpoMigrationScaffoldResult result, long version, object? fill = null) =>
        new("app", version, "M" + version, new Replay(result.Operations, fill), null, result.LosesData);

    private static SpoMigrationRegistration Hand(long version, Action<SpoMigrationBuilder> steps)
    {
        var builder = new SpoMigrationBuilder();
        steps(builder);
        return new("app", version, "M" + version, new Replay(builder.Operations, null), null, true);
    }

    /// <summary>Replays operations through the public builder, as the scaffolded class does, with the values a developer fills in.</summary>
    internal sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations, object? fill) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                var column = o.Column is { DefaultValue: SpoMigrationDefaultPlaceholder } placeholder ? placeholder with { DefaultValue = fill } : o.Column;
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns, o.KeyColumns, o.ForeignKeys, o.UniqueKeys.Count == 0 ? null : o.UniqueKeys),
                    SpoMigrationOperationKind.DropTable => m.DropTable(o.Table),
                    SpoMigrationOperationKind.RenameTable => m.RenameTable(o.Table, o.NewName!),
                    SpoMigrationOperationKind.AddColumn when o.ForeignKeys.Count == 1 && o.ForeignKeys[0].Columns.Count == 1 =>
                        m.AddColumn(o.Table, column!, o.ForeignKeys[0].ReferencedTable, o.ForeignKeys[0].ReferencedColumns[0]),
                    SpoMigrationOperationKind.AddColumn when o.ForeignKeys.Count == 1 => m.AddColumn(o.Table, column!, o.ForeignKeys[0]),
                    SpoMigrationOperationKind.AddColumn => m.AddColumn(o.Table, column!),
                    SpoMigrationOperationKind.DropColumn => m.DropColumn(o.Table, o.Name!),
                    SpoMigrationOperationKind.RenameColumn => m.RenameColumn(o.Table, o.Name!, o.NewName!),
                    SpoMigrationOperationKind.ChangeMaxLength => m.ChangeMaxLength(o.Table, column!, o.PreviousMaxLength),
                    SpoMigrationOperationKind.MakeNullable => m.MakeNullable(o.Table, column!),
                    SpoMigrationOperationKind.ChangeColumnDefault => m.ChangeColumnDefault(o.Table, column!),
                    SpoMigrationOperationKind.CreateIndex when o.Condition is { } c => m.CreateIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateIndex => m.CreateIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.CreateUniqueIndex when o.Condition is { } c => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateUniqueIndex => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.DropIndex => m.DropIndex(o.Table, o.Name!),
                    SpoMigrationOperationKind.CreateView => m.CreateView(o.Table, o.Sql!),
                    SpoMigrationOperationKind.DropView => m.DropView(o.Table),
                    SpoMigrationOperationKind.EnableTenantMode => m.EnableTenantMode(Tenant, o.Name!, o.Tables),
                    SpoMigrationOperationKind.DisableTenantMode => m.DisableTenantMode(o.Name!, o.Tables),
                    SpoMigrationOperationKind.MarkCompanyOwned => m.MarkCompanyOwned((Guid)fill!, o.Name!, o.Tables, o.Links, o.EntityIds),
                    SpoMigrationOperationKind.EnableCompanyMode => m.EnableCompanyMode(o.Name!),
                    SpoMigrationOperationKind.DisableCompanyMode => m.DisableCompanyMode(o.Name!),
                    SpoMigrationOperationKind.UnmarkCompanyOwned => m.UnmarkCompanyOwned(o.Name!, o.Tables, o.Links, o.EntityIds),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    private void Seed(SpoModel model, bool textFormats = false)
    {
        DateTime Utc(int y, int mo, int d, long ticks = 0) => new DateTime(y, mo, d, 0, 0, 0, DateTimeKind.Utc).AddTicks(ticks);
        // A server keeps microseconds; SQL Server and PostgreSQL take no NUL, or are not asked to here.
        // Text formats and a server keep microseconds.
        var finest = IsSqlite && !textFormats ? 9_999_999L : 9_999_990L;
        var nul = IsSqlite ? "\0" : "0";
        var longText = string.Concat(Enumerable.Repeat("abcčž😀 \t\r\n'\"\\%_;--", 5_000)) + nul + "tail ";

        using var space = Open(model);
        var category = space.CreateObject<MdCategory>(Guid.Parse("ffffffff-ffff-7fff-bfff-ffffffffffff"));
        category.Name = "root";
        var tagA = space.CreateObject<MdTag>(1);
        tagA.Name = "a";
        var tagB = space.CreateObject<MdTag>(int.MaxValue);
        tagB.Name = "";

        var low = space.CreateObject<MdRow>(1);
        low.Code = "";
        low.Big = long.MinValue;
        low.D = -double.MaxValue;
        low.M = -99_999_999_999_999.9999m;
        low.Blob = [];
        low.At = Utc(1, 1, 1);
        low.Off = new DateTimeOffset(Utc(1, 1, 1));
        low.Day = DateOnly.MinValue;
        low.Time = TimeOnly.MinValue;
        low.Kind = MdKind.Minus;
        low.Mood = MdKind.Zero;

        var high = space.CreateObject<MdRow>(int.MaxValue);
        high.Text = "";
        high.Code = new string('š', 40);
        high.Big = long.MaxValue;
        high.Num = int.MaxValue;
        high.D = double.Epsilon;
        high.M = 99_999_999_999_999.9999m;
        high.Blob = [0, 0, 1, 0, 255, 0];
        high.At = Utc(9999, 12, 31, 86_399L * TimeSpan.TicksPerSecond + finest);
        high.Off = new DateTimeOffset(Utc(9999, 12, 31, 86_399L * TimeSpan.TicksPerSecond + finest));
        high.Day = DateOnly.MaxValue;
        high.Time = new TimeOnly(86_399L * TimeSpan.TicksPerSecond + 9_999_990L);
        high.Key = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
        high.Kind = MdKind.Huge;
        high.Mood = MdKind.Huge;
        high.Flag = true;
        high.Category = category;
        high.Parent = low;

        var middle = space.CreateObject<MdRow>(2);
        middle.Text = longText;
        middle.Code = NewProvider().Name == "SQL Server" ? " a" : " a "; // SQL Server refuses a trailing space in a unique key
        middle.Big = -1;
        middle.Num = int.MinValue;
        middle.D = 0.1;
        middle.M = -0.0001m;
        middle.Blob = [.. Enumerable.Range(0, 70_000).Select(static i => (byte)(i % 3))];
        middle.At = Utc(2024, 2, 29, 10);
        middle.Off = new DateTimeOffset(Utc(2026, 6, 30));
        middle.Day = new DateOnly(2024, 2, 29);
        middle.Time = new TimeOnly(12, 0);
        middle.Kind = MdKind.One;
        middle.Mood = MdKind.Minus;
        middle.Parent = middle;

        high.Tags.Add(tagA);
        high.Tags.Add(tagB);
        middle.Tags.Add(tagA);
        var line = space.CreateObject<MdLine>(1);
        line.Amount = 12.3456m;
        high.Lines.Add(line);
        space.CommitChanges();

        // A second version of one row, and a soft-deleted one.
        middle.Flag = true;
        var gone = space.CreateObject<MdRow>(3);
        gone.Code = "gone";
        gone.At = Utc(2000, 1, 1);
        gone.Off = new DateTimeOffset(gone.At);
        gone.Day = new DateOnly(2000, 1, 1);
        gone.Parent = high;
        space.CommitChanges();
        space.Delete(gone);
        space.CommitChanges();
    }

    private void TheNumberSeriesContinues(SpoModel model, bool tenantMode)
    {
        if (tenantMode)
            return;
        var column = model.Schema.Tables.Single(t => t.Name is "MdRow" or "MdRowRenamed" or "MdRowOld").Name;
        var highest = Convert.ToInt64(Db.Scalar($"SELECT MAX(\"Number\") FROM \"{column}\""), CultureInfo.InvariantCulture);
        using var space = Open(model);
        var row = space.CreateObject<MdRow>(500);
        row.Code = "next";
        row.At = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        row.Off = new DateTimeOffset(row.At);
        row.Day = new DateOnly(2026, 1, 1);
        space.CommitChanges();
        Assert.Equal(highest + 1, row.Number);
    }

    // The value with its type as the driver reads it, so a changed storage class is a difference.
    private static string Show(object? value) => value switch
    {
        null or DBNull => "null",
        byte[] bytes => "bytes:" + Convert.ToHexString(bytes),
        DateTime d => d.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("O", CultureInfo.InvariantCulture),
        double d => "double:" + d.ToString("R", CultureInfo.InvariantCulture),
        string s => "text:" + s,
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)!,
    };

    private sealed record TableRows(string Name, IReadOnlyList<string> Columns, IReadOnlyList<string> Key, IReadOnlyList<IReadOnlyList<string>> Rows);

    private IReadOnlyList<TableRows> Snapshot(SpoModel model) =>
    [
        .. model.Schema.Tables.Select(t =>
        {
            string[] columns = [.. t.Columns.Select(static c => c.Name)];
            return new TableRows(t.Name, columns, t.PrimaryKey, Read(t.Name, columns, t.PrimaryKey));
        }),
    ];

    private IReadOnlyList<IReadOnlyList<string>> Read(string table, IEnumerable<string> columns, IEnumerable<string> key)
    {
        static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(static n => "\"" + n + "\""));
        return [.. Db.Rows($"SELECT {Quoted(columns)} FROM \"{table}\" ORDER BY {Quoted(key)}").Select(static r => (IReadOnlyList<string>)[.. r.Select(Show)])];
    }

    private void Compare(IReadOnlyList<TableRows> before, SpoModel after, Change change)
    {
        Assert.Contains(before, static t => t.Rows.Count > 1);
        foreach (var table in before)
        {
            var name = change.Tables.GetValueOrDefault(table.Name, table.Name);
            string Renamed(string column) => change.Columns.GetValueOrDefault((table.Name, column), column);
            var kept = Enumerable.Range(0, table.Columns.Count).Where(i => !change.Dropped.Contains((table.Name, table.Columns[i]))).ToList();
            var rows = Read(name, kept.Select(i => Renamed(table.Columns[i])), table.Key.Select(Renamed));
            Assert.Equal(table.Rows.Count, rows.Count);
            for (var r = 0; r < rows.Count; r++)
                for (var c = 0; c < kept.Count; c++)
                    Assert.True(table.Rows[r][kept[c]] == rows[r][c],
                        $"{name}.{table.Columns[kept[c]]} of row {r}: {Short(table.Rows[r][kept[c]])} became {Short(rows[r][c])}");

            var key = after.Schema.Tables.Single(t => t.Name == name).PrimaryKey;
            foreach (var ((owner, column), value) in change.Added)
                if (owner == table.Name)
                    Assert.All(Read(name, [column], key), row => Assert.Equal(value, row[0]));
        }
    }

    private static string Short(string value) => value.Length <= 120 ? value : value[..120] + "… (" + value.Length + ")";

    private void Unchanged(IReadOnlyList<TableRows> before, SpoModel model, string? schema)
    {
        var now = Snapshot(model);
        Assert.Equal(before.Count, now.Count);
        for (var i = 0; i < before.Count; i++)
            Assert.Equal(before[i].Rows.SelectMany(static r => r), now[i].Rows.SelectMany(static r => r));
        if (schema is not null)
            Assert.Equal(schema, Db.SchemaFingerprint());
        Open(Builder(Full, false, false).UseSchemaMode(SpoSchemaMode.CheckOnly).UseMigrations([Registration(Scaffold(Full, false, null, 1), 1)]).Build(NewProvider())).Dispose();
    }

    // CheckOnly accepts the database, a new scaffold finds nothing, and on SQLite the upgraded database has the structure of a new one.
    private void Verify(MdRelease release, bool textFormats, bool tenantMode, string snapshot)
    {
        var again = Scaffold(release, textFormats, snapshot, 9, tenantMode);
        Assert.Empty(again.Refused);
        Assert.False(again.HasChanges, again.Script);

        if (!IsSqlite)
        {
            Db.OpenObjectSpace(Builder(release, textFormats, tenantMode).UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider()),
                Context(tenantMode)).Dispose();
            return;
        }
        Assert.Empty(Db.Rows("PRAGMA foreign_key_check"));
        // A raw connection does not have a declared collation, which the check of a collated index needs.
        if (release.Entities.All(static e => e.Properties.All(static p => p.Collation is null)))
            Assert.Equal("ok", Db.Scalar("PRAGMA integrity_check"));
        using var fresh = databases.CreateDatabase();
        fresh.OpenObjectSpace(Builder(release, textFormats, tenantMode).Build(fresh.CreateProvider()), Context(tenantMode)).Dispose();
        Assert.Equal(Structure(fresh), Structure(Db));
    }

    private static Frelis.SPO.Abstractions.ObjectSpace.ISpoExecutionContext Context(bool tenantMode) =>
        Frelis.SPO.Abstractions.ObjectSpace.SpoExecutionContext.Create(b => b.TenantId = tenantMode ? Tenant : null);

    // Tables, columns, keys, indexes, foreign keys, views and triggers of a SQLite database. Column order and defaults are left out: a
    // column added later stands last and may keep the default that filled the rows.
    private static List<string> Structure(ProviderDatabase database)
    {
        var lines = new List<string>();
        foreach (var table in database.TableNames().Where(static t => !t.StartsWith("spo_", StringComparison.Ordinal) && !t.StartsWith("__", StringComparison.Ordinal)))
        {
            lines.Add("table " + table);
            lines.AddRange(database.Rows($"SELECT name, type, \"notnull\", pk FROM pragma_table_info('{table}')")
                .Select(r => $"{table} column {r[0]} {r[1]} {r[2]} {r[3]}"));
            lines.AddRange(database.Rows($"SELECT \"from\", \"table\", \"to\" FROM pragma_foreign_key_list('{table}')")
                .Select(r => $"{table} references {r[0]} -> {r[1]}.{r[2]}"));
            foreach (var index in database.Rows($"SELECT name, \"unique\", partial, origin FROM pragma_index_list('{table}')"))
            {
                var columns = string.Join(",", database.Rows($"SELECT name, coll, \"desc\" FROM pragma_index_xinfo('{index[0]}') WHERE key = 1 ORDER BY seqno")
                    .Select(static r => $"{r[0]} {r[1]} {r[2]}"));
                var name = (string)index[3]! == "c" ? (string)index[0]! : "(constraint)";
                var sql = database.Scalar($"SELECT sql FROM sqlite_master WHERE type = 'index' AND name = '{index[0]}'") as string ?? "";
                var where = sql.IndexOf(" WHERE ", StringComparison.Ordinal);
                lines.Add($"{table} index {name} {index[1]} {index[2]} ({columns}){(where < 0 ? "" : sql[where..])}");
            }
        }
        lines.AddRange(database.Rows("SELECT type, name, sql FROM sqlite_master WHERE type IN ('view', 'trigger')").Select(static r => $"{r[0]} {r[1]} {r[2]}"));
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }
}
