using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Protection;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

/// <summary>Which key is meant and where it hangs (card P1.F16.3a, D-93): the owner text and the parent of a key.</summary>
public sealed class KeySlotTests
{
    private static readonly Guid Company = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    private static readonly EntityId Customer = new(new Guid("7a1c5e10-0000-4000-8000-000000000001"));

    [Fact]
    public void ACompanyKeyHangsUnderTheRoot()
    {
        var slot = KeyStore.Slot.Company(Company);

        Assert.Equal((KeyKind.Company, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", null), (slot.Kind, slot.Owner, slot.ParentCompany));
        Assert.Throws<ArgumentException>(() => KeyStore.Slot.Company(Guid.Empty));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void APurposeKeyHangsUnderItsCompanyOrTheRoot(int kind)
    {
        var tenant = KeyStore.Slot.Purpose((KeyKind)kind, Guid.Empty);
        var company = KeyStore.Slot.Purpose((KeyKind)kind, Company);

        Assert.Equal((string.Empty, null), (tenant.Owner, tenant.ParentCompany));
        Assert.Equal((Company.ToString("D"), (Guid?)Company), (company.Owner, company.ParentCompany));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(0)]
    public void ACompanyOrPersonKindIsNoPurposeKey(int kind) =>
        Assert.Throws<ArgumentException>(() => KeyStore.Slot.Purpose((KeyKind)kind, Company));

    [Theory]
    [InlineData("0190f7c2-2222-7abc-8def-0123456789ab")]
    public void APersonIsOwnedByClassAndRowKey(string row)
    {
        var free = KeyStore.Slot.Person(Customer, new Guid(row), Guid.Empty);
        var owned = KeyStore.Slot.Person(Customer, new Guid(row), Company);

        Assert.Equal((KeyKind.Person, "7a1c5e10-0000-4000-8000-000000000001:" + row, null), (free.Kind, free.Owner, free.ParentCompany));
        // The company decides the parent, not the owner: a person has one key, whichever company it is under.
        Assert.Equal((free.Owner, (Guid?)Company), (owned.Owner, owned.ParentCompany));
        Assert.Equal("7a1c5e10-0000-4000-8000-000000000001:-42", KeyStore.Slot.Person(Customer, -42L, Guid.Empty).Owner);
        Assert.Equal("7a1c5e10-0000-4000-8000-000000000001:a:B ", KeyStore.Slot.Person(Customer, "a:B ", Guid.Empty).Owner);
        Assert.Throws<ArgumentException>(() => KeyStore.Slot.Person(Customer, 1.5m, Guid.Empty));
    }
}
