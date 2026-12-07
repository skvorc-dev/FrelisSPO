using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace SpoExample.Module;

/// <summary>Demonstrates a view declaration and its generated metadata.</summary>
/// <remarks>Database querying for views is planned.</remarks>
[SpoView("0ab56019-4a43-40a2-bd7a-19e94f8d3b26")]
public partial class OpenSalesOrderView : SPOBaseView, ISpoView<OpenSalesOrderView>
{
    /// <summary>The open order's total.</summary>
    public partial decimal Total { get; init; }

    /// <inheritdoc/>
    public static IQueryable<OpenSalesOrderView> Define(ISpoViewSource source) =>
        source.Query<SalesOrder>()
            .Where(order => order.Status == "Open")
            .Select(order => new OpenSalesOrderView { Id = order.Id, Total = order.Total });
}
