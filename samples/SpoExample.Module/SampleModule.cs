using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;

namespace SpoExample.Module;

/// <summary>
/// The one module of the samples, and the one model assembly: every sample (console, migration, middle-tier server and clients,
/// the platform apps) references this project and works with these business objects. A remote client uses the same classes
/// through a remote ObjectSpace; there is no second set of types for the wire.
/// </summary>
public sealed class SampleModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
    [
        Customer.SpoMetadata, Order.SpoMetadata,
        Product.SpoMetadata, SalesOrder.SpoMetadata, InternalNote.SpoMetadata,
        PlatformTicket.SpoMetadata,
    ];

    /// <summary>Provides the sample view declaration for model validation.</summary>
    public IEnumerable<ViewMetadata> Views => [OpenSalesOrderView.SpoMetadata];
}
