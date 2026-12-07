using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

/// <summary>The model-wide checks of the retention descriptions (card P1.F17.1, SPO1470 to SPO1473): activation is the authority across assemblies.</summary>
public sealed class RetentionActivationTests
{
    private static readonly IReadOnlySet<SpoCapability> Atomic = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };

    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities => Atomic;
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
    }

    private static PropertyMetadata Created => new(1000002, "CreatedAt", typeof(DateTime), false);

    private static PropertyMetadata Protected(int number, string name, ProtectionMetadata protection) =>
        new(number, name, typeof(string), true) { Protection = protection };

    private static EntityMetadata Entity(int n, params PropertyMetadata[] properties) =>
        new(new EntityId(Guid.Parse($"7a1c5e18-0000-4000-8000-0000000000{n:d2}")), "App.E" + n, properties) { IsDataSubject = true };

    private static void Compile(params EntityMetadata[] entities) => CompiledModel.Build(entities, new StubProvider(), Atomic);

    [Fact]
    public void ConsistentDescriptionsActivate() =>
        Compile(
            Entity(1, Created, new(2, "Billed", typeof(DateOnly), true), Protected(3, "A", new(true, purpose: "Billing", retention: "P10Y", retentionFrom: "Billed", retentionFromField: 2))),
            Entity(2, Created, Protected(3, "B", new(true, purpose: "Billing", retention: "P10Y")), Protected(4, "C", new(true, purpose: "Billing", retention: "P10Y", retentionFrom: "CreatedAt", retentionFromField: 1000002))));

    [Theory]
    [InlineData("P10Y", "P12Y", SpoLegalBasis.Contract, SpoLegalBasis.Contract)]
    [InlineData("P10Y", "P10Y", SpoLegalBasis.Contract, SpoLegalBasis.Consent)]
    [InlineData("P10Y", null, SpoLegalBasis.Contract, SpoLegalBasis.Contract)]
    [InlineData("P1Y", "P12M", SpoLegalBasis.Contract, SpoLegalBasis.Contract)]
    public void OnePurposeWithTwoRetentionsOrLegalBasesIsRefused(string? first, string? second, SpoLegalBasis firstBasis, SpoLegalBasis secondBasis)
    {
        var refusal = Assert.Throws<SpoModelException>(() => Compile(
            Entity(1, Created, Protected(3, "A", new(true, purpose: "Billing", retention: first, legalBasis: firstBasis))),
            Entity(2, Created, Protected(3, "B", new(true, purpose: "Billing", retention: second, legalBasis: secondBasis)))));

        Assert.Equal("SPO1470", refusal.Code);
        Assert.Contains("Billing", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("App.E1.A", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("App.E2.B", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoPurposesThatDifferOnlyByCaseAreRefused()
    {
        var refusal = Assert.Throws<SpoModelException>(() => Compile(
            Entity(1, Created, Protected(3, "A", new(true, purpose: "Billing"))),
            Entity(2, Created, Protected(3, "B", new(true, purpose: "billing")))));

        Assert.Equal("SPO1471", refusal.Code);
    }

    [Theory]
    [InlineData("Missing", null)]
    [InlineData("Name", null)]
    [InlineData("Ref", null)]
    [InlineData("Secret", null)]
    [InlineData("Billed", 9)]
    public void ARetentionSourceThatIsNotAStoredDateFieldIsRefused(string source, int? number)
    {
        var billed = new PropertyMetadata(2, "Billed", typeof(DateOnly), true);
        var secret = new PropertyMetadata(5, "Secret", typeof(DateTime), false) { Protection = new ProtectionMetadata(false) };
        var reference = new PropertyMetadata(6, "Ref", typeof(Guid), true) { ReferencedType = typeof(object) };

        var refusal = Assert.Throws<SpoModelException>(() => Compile(
            Entity(1, Created, billed, new(4, "Name", typeof(string), false), secret, reference,
                Protected(3, "A", new(true, purpose: "Billing", retentionFrom: source, retentionFromField: number)))));

        Assert.Equal("SPO1472", refusal.Code);
        Assert.Contains("App.E1.A", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFieldWithAPurposeNeedsACreationTimeOrASource()
    {
        var refusal = Assert.Throws<SpoModelException>(() => Compile(Entity(1, Protected(3, "A", new(true, purpose: "Billing")))));

        Assert.Equal("SPO1473", refusal.Code);

        // A field with no purpose and no retention needs no date, and a named source replaces the creation time.
        Compile(Entity(2, Protected(3, "A", new(true))));
        Compile(Entity(3, new PropertyMetadata(2, "Billed", typeof(DateTimeOffset), false), Protected(3, "A", new(true, purpose: "Billing", retentionFrom: "Billed"))));
    }
}
