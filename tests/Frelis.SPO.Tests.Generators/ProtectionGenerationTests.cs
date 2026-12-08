using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// Personal and confidential fields (card P1.F16.1, D-93): the metadata of <c>[SpoGdpr]</c>, <c>[SpoPrivacy]</c> and
/// <c>[SpoDataSubject]</c>, and the path to the data subject the build records.
/// </summary>
public sealed class ProtectionGenerationTests
{
    private const string Usings = """
        using System;
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;

        """;

    private static string Id(int n) => $"3f2504e0-4f89-11d3-9a0c-0305e82c39{n:d2}";

    // A class with a data subject at zero, one, two and three references.
    private static readonly string Chain = $$"""
        [SpoEntity("{{Id(1)}}"), SpoDataSubject]
        public partial class Customer : SPOBaseObject
        {
            [SpoField(1), SpoGdpr(Searchable = true, Normalize = SpoNormalize.TrimCaseFold)] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = "";
            [SpoField(2), SpoPrivacy(Searchable = true, Normalize = SpoNormalize.Trim)] public string? Rating { get => field; set => SetPropertyValue(nameof(Rating), ref field, value); }
            [SpoField(3)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
        }
        [SpoEntity("{{Id(2)}}")]
        public partial class Invoice : SPOBaseObject
        {
            [SpoField(1), SpoAssociation("Customer-Invoices")] public partial Customer? Customer { get; set; }
            [SpoField(5), SpoGdpr(Retain = true)] public string CustomerName { get => field; set => SetPropertyValue(nameof(CustomerName), ref field, value); } = "";
            [SpoField(6), SpoGdpr] public string? DeliveryNote { get => field; set => SetPropertyValue(nameof(DeliveryNote), ref field, value); }
        }
        [SpoEntity("{{Id(3)}}")]
        public partial class Line : SPOBaseObject
        {
            [SpoField(2), SpoAssociation("Invoice-Lines")] public partial Invoice? Invoice { get; set; }
            [SpoField(3), SpoGdpr] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
        }
        [SpoEntity("{{Id(4)}}")]
        public partial class Remark : SPOBaseObject
        {
            [SpoField(7), SpoAssociation("Line-Remarks")] public partial Line? Line { get; set; }
            [SpoField(8), SpoGdpr] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
        }
        public static class Probe
        {
            public static EntityMetadata[] All() => [Customer.SpoMetadata, Invoice.SpoMetadata, Line.SpoMetadata, Remark.SpoMetadata];
        }
        """;

    private static GeneratorRun Clean(string source)
    {
        var run = GeneratorHarness.Run(Usings + source);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        return run;
    }

    private static EntityMetadata[] Load(GeneratorRun run, params (string Name, byte[] Image)[] libraries)
    {
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        // Its own load context, so two images of one test see each other.
        var context = new AssemblyLoadContext(null);
        foreach (var (_, image) in libraries)
            context.LoadFromStream(new MemoryStream(image));
        context.Resolving += (c, name) => c.Assemblies.FirstOrDefault(a => a.GetName().Name == name.Name);
        stream.Position = 0;
        var assembly = context.LoadFromStream(stream);
        return (EntityMetadata[])assembly.GetType("Shop.Model.Probe")!.GetMethod("All", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
    }

    private static EntityMetadata[] Metadata(string source) => Load(Clean(source));

    private static PropertyMetadata Property(EntityMetadata[] all, string entity, string name) =>
        all.Single(e => e.ClrName == "Shop.Model." + entity).Properties.Single(p => p.ClrName == name);

    [Fact]
    public void EachAttributeAndOptionIsRecorded()
    {
        var all = Metadata(Chain);

        var email = Property(all, "Customer", "Email").Protection!;
        Assert.Equal((true, false, true, SpoNormalize.TrimCaseFold, null), (email.IsPersonalData, email.Retain, email.Searchable, email.Normalize, email.SubjectVia));
        var rating = Property(all, "Customer", "Rating").Protection!;
        Assert.Equal((false, false, true, SpoNormalize.Trim), (rating.IsPersonalData, rating.Retain, rating.Searchable, rating.Normalize));
        Assert.Null(rating.SubjectPath);
        var name = Property(all, "Invoice", "CustomerName").Protection!;
        Assert.Equal((true, true, false, SpoNormalize.None), (name.IsPersonalData, name.Retain, name.Searchable, name.Normalize));
        Assert.True(Property(all, "Customer", "Email").IsProtected);
        Assert.True(Property(all, "Customer", "Rating").IsProtected);
        Assert.False(Property(all, "Customer", "Number").IsProtected);
        Assert.Null(Property(all, "Customer", "Number").Protection);
        Assert.True(all.Single(e => e.ClrName == "Shop.Model.Customer").IsDataSubject);
        Assert.False(all.Single(e => e.ClrName == "Shop.Model.Invoice").IsDataSubject);
    }

    [Theory]
    [InlineData("Customer", "Email", new int[0])]
    [InlineData("Invoice", "DeliveryNote", new[] { 1 })]
    [InlineData("Invoice", "CustomerName", new[] { 1 })]
    [InlineData("Line", "Text", new[] { 2, 1 })]
    [InlineData("Remark", "Text", new[] { 7, 2, 1 })]
    public void TheSubjectPathNamesTheReferencesByFieldNumber(string entity, string property, int[] path)
    {
        var all = Metadata(Chain);

        Assert.Equal(path, Property(all, entity, property).Protection!.SubjectPath);
        // Activation, which sees the whole model, finds the same path.
        var owner = all.Single(e => e.ClrName == "Shop.Model." + entity);
        Assert.Equal(path, SubjectPathResolver.Resolve(all)[(owner.Id, Property(all, entity, property).Number)]);
    }

    [Fact]
    public void SubjectViaPicksOneOfTwoPaths()
    {
        var all = Metadata($$"""
            [SpoEntity("{{Id(1)}}"), SpoDataSubject] public partial class Customer : SPOBaseObject { }
            [SpoEntity("{{Id(2)}}")]
            public partial class Order : SPOBaseObject
            {
                [SpoField(1), SpoAssociation("Buyer")] public partial Customer? Buyer { get; set; }
                [SpoField(2), SpoAssociation("Payer")] public partial Customer? Payer { get; set; }
                [SpoField(3), SpoGdpr(SubjectVia = nameof(Payer))] public string? BillingNote { get => field; set => SetPropertyValue(nameof(BillingNote), ref field, value); }
                [SpoField(4), SpoGdpr(SubjectVia = nameof(Buyer))] public string? Greeting { get => field; set => SetPropertyValue(nameof(Greeting), ref field, value); }
            }
            public static class Probe { public static EntityMetadata[] All() => [Customer.SpoMetadata, Order.SpoMetadata]; }
            """);

        Assert.Equal([2], Property(all, "Order", "BillingNote").Protection!.SubjectPath);
        Assert.Equal("Payer", Property(all, "Order", "BillingNote").Protection!.SubjectVia);
        Assert.Equal([1], Property(all, "Order", "Greeting").Protection!.SubjectPath);
        var order = all.Single(e => e.ClrName == "Shop.Model.Order");
        Assert.Equal([2], SubjectPathResolver.Resolve(all)[(order.Id, 3)]);
    }

    [Fact]
    public void APathVisitsNoClassTwiceAndEndsAtTheFirstSubject()
    {
        // Category.Parent leads back to Category and is no second path; Customer.Contact leads on to a second subject and is not followed.
        var all = Metadata($$"""
            [SpoEntity("{{Id(1)}}"), SpoDataSubject]
            public partial class Customer : SPOBaseObject { [SpoField(1), SpoAssociation("Contact")] public partial Person? Contact { get; set; } }
            [SpoEntity("{{Id(2)}}"), SpoDataSubject] public partial class Person : SPOBaseObject { }
            [SpoEntity("{{Id(3)}}")]
            public partial class Category : SPOBaseObject
            {
                [SpoField(1), SpoAssociation("Parent")] public partial Category? Parent { get; set; }
                [SpoField(2), SpoAssociation("Owner")] public partial Customer? Owner { get; set; }
                [SpoField(3), SpoGdpr] public string? Comment { get => field; set => SetPropertyValue(nameof(Comment), ref field, value); }
            }
            public static class Probe { public static EntityMetadata[] All() => [Customer.SpoMetadata, Person.SpoMetadata, Category.SpoMetadata]; }
            """);

        Assert.Equal([2], Property(all, "Category", "Comment").Protection!.SubjectPath);
        var category = all.Single(e => e.ClrName == "Shop.Model.Category");
        Assert.Equal([2], SubjectPathResolver.Resolve(all)[(category.Id, 3)]);
    }

    [Fact]
    public void AClassBelowADataSubjectIsOneAndSharedFieldsResolvePerClass()
    {
        var all = Metadata($$"""
            [SpoBaseClass] public abstract partial class Noted : SPOBaseObject { [SpoField(1), SpoGdpr] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } }
            [SpoEntity("{{Id(1)}}"), SpoDataSubject] public partial class Person : Noted { }
            [SpoEntity("{{Id(2)}}"), SpoMapInheritance(SpoInheritance.ParentTable)] public partial class Employee : Person { }
            [SpoEntity("{{Id(3)}}")] public partial class Visit : Noted { [SpoField(2), SpoAssociation("Visitor")] public partial Person? Visitor { get; set; } }
            public static class Probe { public static EntityMetadata[] All() => [Person.SpoMetadata, Employee.SpoMetadata, Visit.SpoMetadata]; }
            """);

        Assert.True(all.Single(e => e.ClrName == "Shop.Model.Employee").IsDataSubject);
        Assert.Equal([], Property(all, "Person", "Note").Protection!.SubjectPath);
        Assert.Equal([], Property(all, "Employee", "Note").Protection!.SubjectPath);
        Assert.Equal([2], Property(all, "Visit", "Note").Protection!.SubjectPath);
    }

    [Fact]
    public void AnAbstractClassMayLeaveThePathToItsDerivedClasses()
    {
        var all = Metadata($$"""
            [SpoEntity("{{Id(1)}}"), SpoDataSubject] public partial class Customer : SPOBaseObject { }
            [SpoEntity("{{Id(2)}}")] public abstract partial class Document : SPOBaseObject { [SpoField(1), SpoGdpr] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } }
            [SpoEntity("{{Id(3)}}"), SpoMapInheritance(SpoInheritance.ParentTable)]
            public partial class Invoice : Document { [SpoField(2), SpoAssociation("Of")] public partial Customer? Customer { get; set; } }
            public static class Probe { public static EntityMetadata[] All() => [Customer.SpoMetadata, Document.SpoMetadata, Invoice.SpoMetadata]; }
            """);

        Assert.Null(Property(all, "Document", "Note").Protection!.SubjectPath);
        Assert.Equal([2], Property(all, "Invoice", "Note").Protection!.SubjectPath);
        var invoice = all.Single(e => e.ClrName == "Shop.Model.Invoice");
        var paths = SubjectPathResolver.Resolve(all);
        Assert.Equal([2], paths[(invoice.Id, 1)]);
        Assert.Single(paths);
    }

    [Fact]
    public void ASearchableProtectedFieldMayBeIndexed()
    {
        var all = Metadata($$"""
            [SpoIndex(nameof(Customer.Email), Unique = true)]
            [SpoEntity("{{Id(1)}}"), SpoDataSubject]
            public partial class Customer : SPOBaseObject { [SpoField(1), SpoGdpr(Searchable = true)] public string Email { get => field; set => SetPropertyValue(nameof(Email), ref field, value); } = ""; }
            public static class Probe { public static EntityMetadata[] All() => [Customer.SpoMetadata]; }
            """);

        Assert.Equal([1], Assert.Single(all[0].Indexes).FieldNumbers);
    }

    [Fact]
    public void EveryEncryptableTypeMayBeProtected()
    {
        var all = Metadata($$"""
            public enum Level { Low, High }
            [SpoEntity("{{Id(1)}}")]
            public partial class Employee : SPOBaseObject
            {
                [SpoField(1), SpoPrivacy] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
                [SpoField(2), SpoPrivacy] public string? OptionalText { get => field; set => SetPropertyValue(nameof(OptionalText), ref field, value); }
                [SpoField(3), SpoPrivacy] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
                [SpoField(4), SpoPrivacy] public long? Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }
                [SpoField(5), SpoPrivacy] public decimal Salary { get => field; set => SetPropertyValue(nameof(Salary), ref field, value); }
                [SpoField(6), SpoPrivacy] public double? Score { get => field; set => SetPropertyValue(nameof(Score), ref field, value); }
                [SpoField(7), SpoPrivacy] public bool Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
                [SpoField(8), SpoPrivacy] public Guid? Token { get => field; set => SetPropertyValue(nameof(Token), ref field, value); }
                [SpoField(9), SpoPrivacy] public DateOnly Born { get => field; set => SetPropertyValue(nameof(Born), ref field, value); }
                [SpoField(10), SpoPrivacy] public DateTime? Seen { get => field; set => SetPropertyValue(nameof(Seen), ref field, value); }
                [SpoField(11), SpoPrivacy] public DateTimeOffset Joined { get => field; set => SetPropertyValue(nameof(Joined), ref field, value); }
                [SpoField(12), SpoPrivacy] public Level Level { get => field; set => SetPropertyValue(nameof(Level), ref field, value); }
                [SpoField(13), SpoPrivacy] public Level? OptionalLevel { get => field; set => SetPropertyValue(nameof(OptionalLevel), ref field, value); }
                [SpoField(14), SpoPrivacy] public byte[] Photo { get => field; set => SetPropertyValue(nameof(Photo), ref field, value); } = [];
                [SpoField(15), SpoPrivacy] public byte[]? Scan { get => field; set => SetPropertyValue(nameof(Scan), ref field, value); }
                [SpoField(16), SpoPrivacy(Searchable = true)] public int Badge { get => field; set => SetPropertyValue(nameof(Badge), ref field, value); }
            }
            public static class Probe { public static EntityMetadata[] All() => [Employee.SpoMetadata]; }
            """);

        Assert.All(all[0].Properties.Where(p => p.Number <= 16), p => Assert.True(p.IsProtected, p.ClrName));
        Assert.All(all[0].Properties.Where(p => p.Number > 16), p => Assert.False(p.IsProtected, p.ClrName));
    }

    private static readonly string People = $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.People;
        [SpoEntity("{{Id(1)}}"), SpoDataSubject] public partial class Customer : SPOBaseObject { }
        [SpoEntity("{{Id(2)}}")]
        public partial class Contact : SPOBaseObject { [SpoField(1), SpoAssociation("Contact-Of")] public partial Customer? Customer { get; set; } }
        [SpoEntity("{{Id(3)}}")] public partial class Place : SPOBaseObject { }
        """;

    private static (GeneratorRun Run, (string, byte[]) Library) Application(string source)
    {
        var built = GeneratorHarness.RunAs("Shop.People", [], People).Output;
        using var image = new MemoryStream();
        Assert.True(built.Emit(image).Success);
        var run = GeneratorHarness.RunAs("Shop.App", [MetadataReference.CreateFromImage(image.ToArray())], Usings.Replace("namespace Shop.Model;", "using Shop.People;\nnamespace Shop.Model;", StringComparison.Ordinal) + source);
        return (run, ("Shop.People", image.ToArray()));
    }

    [Theory]
    [InlineData("Contact", "new[] { Note.SpoMetadata, global::Shop.People.Customer.SpoMetadata, global::Shop.People.Contact.SpoMetadata }", new[] { 1, 1 })]
    [InlineData("Customer", "new[] { Note.SpoMetadata, global::Shop.People.Customer.SpoMetadata }", new[] { 1 })]
    public void APathAcrossAssembliesIsResolvedAtActivation(string target, string entities, int[] expected)
    {
        var (run, library) = Application($$"""
            [SpoEntity("{{Id(9)}}")]
            public partial class Note : SPOBaseObject
            {
                [SpoField(1), SpoAssociation("Note-Of")] public partial {{target}}? About { get; set; }
                [SpoField(2), SpoGdpr] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
            }
            public static class Probe { public static EntityMetadata[] All() => {{entities}}; }
            """);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var all = Load(run, library);

        Assert.Null(Property(all, "Note", "Text").Protection!.SubjectPath);
        Assert.Equal(expected, SubjectPathResolver.Resolve(all)[(all[0].Id, 2)]);
    }

    [Theory]
    // The referenced class leads nowhere.
    [InlineData("Place", "new[] { Note.SpoMetadata, global::Shop.People.Place.SpoMetadata }", "Shop.People.Place")]
    // The class on the way is not in the model.
    [InlineData("Contact", "new[] { Note.SpoMetadata, global::Shop.People.Customer.SpoMetadata }", "Shop.People.Contact")]
    public void ABrokenPathAcrossAssembliesIsAnActivationErrorThatNamesTheClasses(string target, string entities, string named)
    {
        var (run, library) = Application($$"""
            [SpoEntity("{{Id(9)}}")]
            public partial class Note : SPOBaseObject
            {
                [SpoField(1), SpoAssociation("Note-Of")] public partial {{target}}? About { get; set; }
                [SpoField(2), SpoGdpr] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
            }
            public static class Probe { public static EntityMetadata[] All() => {{entities}}; }
            """);
        Assert.Empty(run.GeneratorDiagnostics);
        var all = Load(run, library);

        var error = Assert.Throws<SpoModelException>(() => SubjectPathResolver.Resolve(all));

        Assert.Equal(SpoModelException.SubjectPathBroken, error.Code);
        Assert.Contains("Shop.Model.Note.Text", error.Message, StringComparison.Ordinal);
        Assert.Contains(named, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoPathsAcrossAssembliesAreAlreadyABuildError()
    {
        var (run, _) = Application($$"""
            [SpoEntity("{{Id(9)}}")]
            public partial class Note : SPOBaseObject
            {
                [SpoField(1), SpoAssociation("Note-A")] public partial Customer? First { get; set; }
                [SpoField(2), SpoAssociation("Note-B")] public partial Customer? Second { get; set; }
                [SpoField(3), SpoGdpr] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
            }
            """);

        Assert.Equal("SPO0119", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    // Card P1.F5d.11: a file property may carry the attributes; the file's content is encrypted, the reference's key stays a plain column.
    private static readonly string Files = $$"""
        [SpoEntity("{{Id(1)}}"), SpoDataSubject]
        public partial class Customer : SPOBaseObject
        {
            [SpoField(1), SpoAssociation("Customer-Photo"), SpoGdpr] public partial Frelis.SPO.Abstractions.Files.SpoImage? Photo { get; set; }
        }
        [SpoEntity("{{Id(2)}}")]
        public partial class Invoice : SPOBaseObject
        {
            [SpoField(1), SpoAssociation("Customer-Invoices")] public partial Customer? Customer { get; set; }
            [SpoField(2), SpoAssociation("Invoice-Scan"), SpoGdpr(Retain = true)] public partial Frelis.SPO.Abstractions.Files.SpoFile? Scan { get; set; }
            [SpoField(3), SpoAssociation("Invoice-Contract"), SpoPrivacy] public partial Frelis.SPO.Abstractions.Files.SpoFile? Contract { get; set; }
            [SpoField(4), SpoAssociation("Invoice-Open")] public partial Frelis.SPO.Abstractions.Files.SpoFile? Open { get; set; }
        }
        public static class Probe
        {
            public static EntityMetadata[] All() => [Customer.SpoMetadata, Invoice.SpoMetadata];
        }
        """;

    private static AssociationMetadata Association(EntityMetadata[] all, string entity, string name) =>
        all.Single(e => e.ClrName == "Shop.Model." + entity).Associations.Single(a => a.Name == name);

    [Fact]
    public void AFilePropertyRecordsTheProtectionOfItsContentAndItsKeyStaysPlain()
    {
        var all = Metadata(Files);

        var photo = Association(all, "Customer", "Photo").ContentProtection!;
        Assert.Equal((true, false), (photo.IsPersonalData, photo.Retain));
        Assert.Empty(photo.SubjectPath!);
        var scan = Association(all, "Invoice", "Scan").ContentProtection!;
        Assert.Equal((true, true), (scan.IsPersonalData, scan.Retain));
        Assert.Equal([1], scan.SubjectPath!);
        var contract = Association(all, "Invoice", "Contract").ContentProtection!;
        Assert.Equal((false, null), (contract.IsPersonalData, contract.SubjectPath));
        Assert.Null(Association(all, "Invoice", "Open").ContentProtection);
        // The key columns of the references are not protected fields.
        Assert.All(all.SelectMany(static e => e.Properties), static p => Assert.False(p.IsProtected));
        // Activation finds the same path, under the reference's field number.
        var invoice = all.Single(e => e.ClrName == "Shop.Model.Invoice");
        Assert.Equal([1], SubjectPathResolver.Resolve(all)[(invoice.Id, 2)]);
    }
}
