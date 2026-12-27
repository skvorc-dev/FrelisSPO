using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace SpoExample.Module;

/// <summary>Exposed with read, write and opt-in substring search. The number is set by the server, in the commit's transaction.</summary>
[SpoEntity("01a9c000-5e00-7a10-8b00-0000000000a2")]
public partial class SalesOrder : SPOBaseObject
{
    private string customer = "";
    private decimal total;
    private string status = "Open";
    private long number;

    [SpoField(1)]
    public string Customer
    {
        get => customer;
        set => SetPropertyValue(nameof(Customer), ref customer, value);
    }

    [SpoField(2), SpoPrecision(12, 2)]
    public decimal Total
    {
        get => total;
        set => SetPropertyValue(nameof(Total), ref total, value);
    }

    [SpoField(3)]
    public string Status
    {
        get => status;
        set => SetPropertyValue(nameof(Status), ref status, value);
    }

    [SpoField(4), SpoSequential]
    public long Number
    {
        get => number;
        set => SetPropertyValue(nameof(Number), ref number, value);
    }
}
