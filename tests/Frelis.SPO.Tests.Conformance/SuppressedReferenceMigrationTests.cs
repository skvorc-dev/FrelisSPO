using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The class a reference of <see cref="SrSource"/> points at.</summary>
[SpoEntity("8d2f1b40-4c6e-4a81-b2d3-5e7f9a0b1c01")]
public partial class SrTarget : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(20)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>A class with a reference whose foreign key and index each release declares or leaves out.</summary>
[SpoEntity("8d2f1b40-4c6e-4a81-b2d3-5e7f9a0b1c02")]
public partial class SrSource : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(20)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("SrSource-Target")] public partial SrTarget? Target { get; set; }
}

/// <summary>One release: whether the source and its reference exist, the two flags of the reference and which classes a company owns.</summary>
public sealed record SrRelease(bool ForeignKey = true, bool Index = true, bool Source = true, bool Reference = true,
    bool SourceOwned = false, bool TargetOwned = false);

/// <summary>The module of the release set in <see cref="Next"/> when the builder creates it.</summary>
public sealed class SrModule : ISpoModule
{
    internal static readonly AsyncLocal<SrRelease?> Next = new();
    private readonly SrRelease release = Next.Value ?? new SrRelease();

    public IEnumerable<EntityMetadata> Entities => release.Source
        ? [Entity(SrTarget.SpoMetadata, release.TargetOwned), Entity(SrSource.SpoMetadata, release.SourceOwned)]
        : [Entity(SrTarget.SpoMetadata, release.TargetOwned)];

    private EntityMetadata Entity(EntityMetadata m, bool owned) =>
        new(m.Id, m.ClrName, [.. m.Properties.Where(p => release.Reference || p.ClrName != nameof(SrSource.Target))], m.CreateInstance,
            m.TableName, m.BaseObject, m.TablePrefix)
        {
            Associations = [.. m.Associations.Where(_ => release.Reference).Select(a => new AssociationMetadata(a.Name, a.AssociationName, a.Kind,
                a.TargetEntityId, a.TargetClrType, a.ForeignKeyFieldNumbers, a.GetValue, a.SetValue, a.GetIsLoaded, a.SetIsLoaded)
            {
                HasForeignKeyConstraint = release.ForeignKey,
                HasIndex = release.Index,
            })],
            Indexes = m.Indexes,
            CompanyOwned = owned,
        };
}

/// <summary>
/// Scaffolded migrations of a reference without a foreign key, without an index, or without both: what a release declares is what the
/// migration leaves, so a new scaffold finds nothing to change.
/// </summary>
public abstract class SuppressedReferenceMigrationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid Company = new("0199aaaa-0000-7000-8000-0000000000c1");

    [ConformanceTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ANewTableWithTheReferenceMatchesTheModel(bool foreignKey, bool index)
    {
        var release = new SrRelease(foreignKey, index);
        Run(company: false, release with { Source = false }, release);
    }

    [ConformanceTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AReferenceAddedToATableMatchesTheModel(bool foreignKey, bool index)
    {
        var release = new SrRelease(foreignKey, index);
        Run(company: false, release with { Reference = false }, release);
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheIndexIsDroppedAndCreatedAgain(bool foreignKey)
    {
        var release = new SrRelease(foreignKey);
        Run(company: false, release, release with { Index = false }, release);
    }

    [ConformanceTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void TurningTheForeignKeyOnOrOffIsRefused(bool foreignKey, bool index)
    {
        var first = Scaffold(false, new SrRelease(foreignKey, index), null, 1);
        var result = Scaffold(false, new SrRelease(!foreignKey, index), first.Snapshot, 2);
        Assert.Contains(result.Refused, static r => r.Kind == SpoScaffoldRefusalKind.ForeignKeyChange);
        Assert.False(result.HasChanges);
    }

    // The reference is added by the migration that marks its class; the class it points at stays shared.
    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReferenceToASharedClassAddedWhileItsClassIsMarkedHasThePlainIndex(bool foreignKey) =>
        Run(company: true, new SrRelease(foreignKey, Reference: false), new SrRelease(foreignKey, SourceOwned: true));

    // Between two company-owned classes the reference keeps its foreign key (SPO1647), and the switch gives the index its company column.
    [ConformanceTheory]
    [InlineData("a new table")]
    [InlineData("a new reference while both classes are marked")]
    [InlineData("a new reference while its target is marked")]
    public void AReferenceBetweenOwnedClassesHasTheCompanyIndex(string what)
    {
        var owned = new SrRelease(SourceOwned: true, TargetOwned: true);
        Run(company: true, what switch
        {
            "a new table" => new SrRelease(Source: false),
            "a new reference while both classes are marked" => new SrRelease(Reference: false),
            _ => new SrRelease(Reference: false, SourceOwned: true),
        }, owned);
    }

    // The index is turned on by the migration that marks the class.
    [ConformanceTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void AnIndexTurnedOnWhileTheClassIsMarkedMatchesTheModel(bool foreignKey, bool targetToo) =>
        Run(company: true, new SrRelease(foreignKey, Index: false), new SrRelease(foreignKey, SourceOwned: true, TargetOwned: targetToo));

    private static SpoModelBuilder Builder(bool company, SrRelease release)
    {
        SrModule.Next.Value = release;
        var builder = new SpoModelBuilder().AddModule<SrModule>();
        return company ? builder.UseCompanyMode() : builder;
    }

    private SpoMigrationScaffoldResult Scaffold(bool company, SrRelease release, string? previous, long version) =>
        SpoMigrationScaffolder.Scaffold(Builder(company, release).Define(), NewProvider(), previous,
            new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });

    // Each release is scaffolded from the one before and applied; then the database is checked and a new scaffold finds nothing.
    private void Run(bool company, params SrRelease[] releases)
    {
        var migrations = new List<SpoMigrationRegistration>();
        string? snapshot = null;
        foreach (var release in releases)
        {
            var version = migrations.Count + 1;
            var result = Scaffold(company, release, snapshot, version);
            Assert.Empty(result.Refused);
            Assert.True(result.HasChanges);
            snapshot = result.Snapshot;
            migrations.Add(new("app", version, "M" + version, new MigrationDataTests.Replay(result.Operations, Company), null, result.LosesData));
            Db.ApplyMigrations(Builder(company, release).UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([.. migrations]).Build(NewProvider()));
            using (var connection = OpenConnection())
                connection.EnsureSchema(Builder(company, release).Build(NewProvider()).Schema, SpoSchemaMode.CheckOnly);
            var again = Scaffold(company, release, snapshot, version + 1);
            Assert.Empty(again.Refused);
            Assert.False(again.HasChanges, again.Script);

            // The indexes of the source table are those of the model, column for column.
            foreach (var table in Builder(company, release).Build(NewProvider()).Schema.Tables)
                foreach (var index in table.Indexes)
                    Assert.Equal(index.Columns, Db.IndexDescription(table.Name, index.Name)?.Columns);
            // The foreign keys in the database are those of the model, and a reference declared without one has none.
            foreach (var table in Builder(company, release).Build(NewProvider()).Schema.Tables)
                Assert.Equal(table.ForeignKeys.Select(static k => string.Join(",", k.Columns)).Order(StringComparer.Ordinal),
                    Db.ForeignKeyDescriptions(table.Name).Order(StringComparer.Ordinal));
            if (release is { Source: true, Reference: true })
                Assert.Equal(release.ForeignKey,
                    Db.ForeignKeyDescriptions(nameof(SrSource)).Any(k => k.Split(',').Contains(nameof(SrSource.Target), StringComparer.Ordinal)));
            // An index the model would have with the switch on, and does not have now, is not in the database either.
            var schema = Builder(company, release).Build(NewProvider()).Schema;
            foreach (var table in Builder(company, release with { Index = true }).Build(NewProvider()).Schema.Tables)
                foreach (var index in table.Indexes)
                    if (!schema.Tables.Single(t => t.Name == table.Name).Indexes.Any(i => i.Name == index.Name))
                        Assert.Null(Db.IndexDescription(table.Name, index.Name));
        }
    }
}
