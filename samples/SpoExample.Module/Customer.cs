using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace SpoExample.Module;

/// <summary>
/// A customer. The plain fields are written by hand: a backing field and <c>SetPropertyValue</c>, which stores the value and
/// tells the ObjectSpace that it changed. The collection of the association is get-only, written with <c>GetCollection</c>.
/// </summary>
[SpoEntity("3c0a1f7e-5b2d-4e8a-9f61-7d2c4b8e0a15")]
public partial class Customer : SPOBaseObject
{
    private string name = "";
    private decimal credit;
    private CustomerTier tier;
    private DateTime? lastOrderAt;

    [SpoField(1)]
    public string Name
    {
        get => name;
        set => SetPropertyValue(nameof(Name), ref name, value);
    }

    [SpoField(2), SpoPrecision(12, 2)]
    public decimal Credit
    {
        get => credit;
        set => SetPropertyValue(nameof(Credit), ref credit, value);
    }

    [SpoField(3)]
    public CustomerTier Tier
    {
        get => tier;
        set => SetPropertyValue(nameof(Tier), ref tier, value);
    }

    /// <summary>When the customer last ordered, in UTC, or null.</summary>
    [SpoField(4)]
    public DateTime? LastOrderAt
    {
        get => lastOrderAt;
        set => SetPropertyValue(nameof(LastOrderAt), ref lastOrderAt, value);
    }

    /// <summary>
    /// The customer's orders: the one side of <see cref="Order.Customer"/>. Loaded on first access; <c>Include</c>, <c>Load</c> and
    /// <c>LoadAsync</c> load it ahead (one statement for many customers, or where a host cannot block, such as a browser).
    /// </summary>
    [SpoAssociation("Order-Customer")] public SpoCollection<Order> Orders => GetCollection<Order>(nameof(Orders));

    [SpoAlias] public string DisplayLabel => Name.Trim() + " (customer)";
}
