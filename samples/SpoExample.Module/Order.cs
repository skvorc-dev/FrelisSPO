using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace SpoExample.Module;

/// <summary>An order of a customer: the many side of a reference and of a collection (see <see cref="Customer.Orders"/>).</summary>
[SpoEntity("f7229482-a255-4f5c-a164-75ff483f8ed3")]
public partial class Order : SPOBaseObject
{
    private Customer customer = null!;
    private int number;
    private decimal total;

    /// <summary>
    /// The customer this order belongs to. The reference is the stored field: one column that holds the customer's <c>Id</c>.
    /// It is written with a backing field: the customer is filled when the order loads (one batched load for all orders of a
    /// query, none for customers already loaded). A model that calls <c>UseExplicitLoading()</c> leaves it null until
    /// <c>Include</c>, <c>Load</c> or <c>LoadAsync</c> loads it.
    /// </summary>
    [SpoField(1), SpoAssociation("Order-Customer")]
    public Customer Customer
    {
        get => customer;
        set => SetPropertyValue(nameof(Customer), ref customer, value);
    }

    /// <summary>The key the reference stores: readable without loading the customer; for queries and joins.</summary>
    [SpoKeyOf(nameof(Customer))] public partial Guid CustomerId { get; }

    [SpoField(2)]
    public int Number
    {
        get => number;
        set => SetPropertyValue(nameof(Number), ref number, value);
    }

    [SpoField(3), SpoPrecision(12, 2)]
    public decimal Total
    {
        get => total;
        set => SetPropertyValue(nameof(Total), ref total, value);
    }

    [SpoAlias] public int BatchIndex => Number / 3;
}
