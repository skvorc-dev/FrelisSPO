using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

[SpoEntity("7a1c5e10-0000-4000-8000-000000000001"), SpoDataSubject]
public partial class ProtectedCustomer : SPOBaseObject
{
    [SpoField(1), SpoGdpr(Searchable = true)] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
}

[SpoEntity("7a1c5e10-0000-4000-8000-000000000002")]
public partial class ProtectedInvoice : SPOBaseObject
{
    [SpoField(1), SpoAssociation("ProtectedCustomer-Invoices")] public partial ProtectedCustomer? Customer { get; set; }
    [SpoField(2), SpoGdpr(Retain = true)] public string CustomerName { get => field; set => SetPropertyValue(nameof(CustomerName), ref field, value); } = "";
}

[SpoEntity("7a1c5e10-0000-4000-8000-000000000003")]
public partial class ProtectedLine : SPOBaseObject
{
    [SpoField(4), SpoAssociation("ProtectedInvoice-Lines")] public partial ProtectedInvoice? Invoice { get; set; }
    [SpoField(5), SpoGdpr] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
}

[SpoEntity("7a1c5e10-0000-4000-8000-000000000004")]
public partial class SalaryRow : SPOBaseObject
{
    [SpoField(1), SpoPrivacy] public decimal Salary { get => field; set => SetPropertyValue(nameof(Salary), ref field, value); }
}

[SpoEntity("7a1c5e10-0000-4000-8000-000000000005"), SpoDataSubject]
public partial class PersonWithoutProtectedFields : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>Activation of a model with protected fields (card P1.F16.1, D-93): subject paths, generated keys and the refusal without a tenant key provider.</summary>
public sealed class ProtectionActivationTests
{
    private static readonly IReadOnlySet<SpoCapability> Atomic = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };

    // A capability stub, not a database mock: Core only reads the declared set.
    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
    }

    private sealed class InvoiceModule : ISpoModule
    {
        public string Stream => "protected";
        public IEnumerable<EntityMetadata> Entities => [ProtectedCustomer.SpoMetadata, ProtectedInvoice.SpoMetadata];
    }

    private sealed class SalaryModule : ISpoModule
    {
        public string Stream => "salary";
        public IEnumerable<EntityMetadata> Entities => [SalaryRow.SpoMetadata];
    }

    private sealed class PersonModule : ISpoModule
    {
        public string Stream => "person";
        public IEnumerable<EntityMetadata> Entities => [PersonWithoutProtectedFields.SpoMetadata];
    }

    private static CompiledModel Compile(params EntityMetadata[] entities) => CompiledModel.Build(entities, new StubProvider(), Atomic);

    // Card P1.F16.3c: fail closed. A protected field without a provider of the tenants' root keys is an activation error naming it;
    // with one, or without a protected field, there is nothing to refuse.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProtectedFieldWithoutATenantKeyProviderIsRefusedAtActivation(bool confidential)
    {
        var compiled = confidential ? Compile(SalaryRow.SpoMetadata) : Compile(ProtectedCustomer.SpoMetadata);

        var refusal = Assert.Throws<SpoModelException>(() => compiled.RejectMissingTenantKeys(hasProvider: false));

        Assert.Equal("SPO1333", refusal.Code);
        Assert.Contains(confidential ? "SalaryRow" : "ProtectedCustomer", refusal.Message, StringComparison.Ordinal);
        compiled.RejectMissingTenantKeys(hasProvider: true);
        Compile(PersonWithoutProtectedFields.SpoMetadata).RejectMissingTenantKeys(hasProvider: false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AModelWithAProtectedFieldIsRefusedWithoutATenantKeyProvider(bool confidential)
    {
        var builder = confidential ? new SpoModelBuilder().AddModule<SalaryModule>() : new SpoModelBuilder().AddModule<InvoiceModule>();

        var error = Assert.Throws<SpoModelException>(() => builder.Build(new StubProvider()));

        Assert.Equal(SpoModelException.TenantKeysMissing, error.Code);
        Assert.Equal("SPO1333", error.Code);
        Assert.Contains(confidential ? "SalaryRow.Salary" : "ProtectedCustomer.Email", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AProtectedMemberOfAHandWrittenValueTypeIsRefusedToo()
    {
        var city = new PropertyMetadata(1, "City", typeof(string), false) { Protection = new ProtectionMetadata(isPersonalData: false) };
        var home = new PropertyMetadata(1, "Home", typeof(object), false) { ValueType = new ValueTypeMetadata(typeof(object), [city]) };
        var model = Compile(new EntityMetadata(new EntityId(Guid.NewGuid()), "App.Place", [home]));

        var error = Assert.Throws<SpoModelException>(() => model.RejectMissingTenantKeys(hasProvider: false));

        Assert.Equal("SPO1333", error.Code);
        Assert.Contains("App.Place.Home.City", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADataSubjectWithoutAProtectedFieldChangesNothing() =>
        Assert.NotNull(new SpoModelBuilder().AddModule<PersonModule>().Build(new StubProvider()));

    [Fact]
    public void ActivationResolvesTheSubjectPathOfEveryPersonalDataField()
    {
        var model = Compile(ProtectedCustomer.SpoMetadata, ProtectedInvoice.SpoMetadata, ProtectedLine.SpoMetadata, SalaryRow.SpoMetadata);

        Assert.Equal(3, model.SubjectPaths.Count);
        Assert.Equal([], model.SubjectPaths[(ProtectedCustomer.SpoMetadata.Id, 1)]);
        Assert.Equal([1], model.SubjectPaths[(ProtectedInvoice.SpoMetadata.Id, 2)]);
        Assert.Equal([4, 1], model.SubjectPaths[(ProtectedLine.SpoMetadata.Id, 5)]);
    }

    [Fact]
    public void APathThroughAClassThatIsNotInTheModelIsAnErrorThatNamesTheClasses()
    {
        var error = Assert.Throws<SpoModelException>(() => Compile(ProtectedCustomer.SpoMetadata, ProtectedLine.SpoMetadata));

        Assert.Equal("SPO1312", error.Code);
        Assert.Contains(typeof(ProtectedLine).FullName + ".Text", error.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(ProtectedInvoice).FullName!, error.Message, StringComparison.Ordinal);
    }

    // Hand-written metadata, as a path the build could not resolve leaves it: classes of two assemblies met in one model.
    private static EntityMetadata Person(int number) =>
        new(new EntityId(new Guid(number, 0, 0, new byte[8])), "App.Person" + number, [new PropertyMetadata(1, "Name", typeof(string), false)]) { IsDataSubject = true };

    private static AssociationMetadata Reference(string name, int number, EntityMetadata target) =>
        new(name, "A-" + name, AssociationKind.Reference, target.Id, typeof(object), [number], static _ => null, static (_, _) => { },
            static _ => true, static (_, _) => { });

    private static EntityMetadata Note(string? via, params AssociationMetadata[] references) =>
        new(new EntityId(new Guid(100, 0, 0, new byte[8])), "App.Note",
            [
                .. references.Select(r => new PropertyMetadata(r.ForeignKeyFieldNumbers[0], r.Name, typeof(Guid), true) { ReferencedType = typeof(object) }),
                new PropertyMetadata(9, "Text", typeof(string), true) { Protection = new ProtectionMetadata(isPersonalData: true, subjectVia: via) },
            ])
        { Associations = references };

    [Theory]
    [InlineData(null, "App.Note.First -> System.Object; App.Note.Second -> System.Object")]
    [InlineData("Third", "'Third'")]
    public void SeveralPathsAndAnUnknownSubjectViaAreActivationErrors(string? via, string expected)
    {
        var (one, two) = (Person(1), Person(2));
        var note = Note(via, Reference("First", 1, one), Reference("Second", 2, two));

        var error = Assert.Throws<SpoModelException>(() => Compile(one, two, note));

        Assert.Equal(SpoModelException.SubjectPathBroken, error.Code);
        Assert.Contains("App.Note.Text", error.Message, StringComparison.Ordinal);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SubjectViaPicksThePathAtActivation()
    {
        var (one, two) = (Person(1), Person(2));
        var note = Note("Second", Reference("First", 1, one), Reference("Second", 2, two));

        Assert.Equal([2], Compile(one, two, note).SubjectPaths[(note.Id, 9)]);
    }

    [Fact]
    public void SubjectViaOnADataSubjectIsAnActivationError()
    {
        var subject = new EntityMetadata(new EntityId(Guid.NewGuid()), "App.Employee",
            [new PropertyMetadata(1, "Note", typeof(string), true) { Protection = new ProtectionMetadata(true, subjectVia: "Manager") }])
        { IsDataSubject = true };

        Assert.Equal("SPO1312", Assert.Throws<SpoModelException>(() => Compile(subject)).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProtectedFieldOnAClassWithADatabaseGeneratedKeyIsAnActivationError(bool personal)
    {
        var entity = new EntityMetadata(new EntityId(Guid.NewGuid()), "App.Legacy",
            [new PropertyMetadata(1, "Note", typeof(string), true) { Protection = new ProtectionMetadata(personal) }])
        { IsDataSubject = true, KeyGeneratedByDatabase = true };

        var error = Assert.Throws<SpoModelException>(() => Compile(entity));

        Assert.Equal("SPO1313", error.Code);
        Assert.Contains("App.Legacy", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADatabaseGeneratedKeyWithoutAProtectedFieldIsNotRefusedByThisRule()
    {
        var entity = new EntityMetadata(new EntityId(Guid.NewGuid()), "App.Legacy", [new PropertyMetadata(1, "Note", typeof(string), true)])
        { KeyGeneratedByDatabase = true };

        Assert.Single(Compile(entity).Entities);
    }

    [Fact]
    public void ASubjectIsRequiredUnlessTheModelSaysOtherwise()
    {
        Assert.True(new SpoModelBuilder().Define().Options.SubjectRequired);
        Assert.False(new SpoModelBuilder().UsePersonalData(o => o.SubjectRequired(false)).Define().Options.SubjectRequired);
        Assert.True(new SpoModelBuilder().UsePersonalData(o => o.SubjectRequired(false)).UsePersonalData(o => o.SubjectRequired(true)).Define().Options.SubjectRequired);
        Assert.Throws<ArgumentNullException>(() => new SpoModelBuilder().UsePersonalData(null!));
    }

    [Fact]
    public void ProtectionMetadataRefusesImpossibleCombinations()
    {
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(false, retain: true));
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(false, subjectVia: "Customer"));
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(false, subjectPath: []));
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(true, subjectPath: [1, 2, 3, 4]));
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(true, subjectPath: [0]));
        Assert.Throws<ArgumentException>(() => new ProtectionMetadata(true, normalize: (SpoNormalize)7));
        Assert.False(new PropertyMetadata(1, "Name", typeof(string), false).IsProtected);
    }
}
