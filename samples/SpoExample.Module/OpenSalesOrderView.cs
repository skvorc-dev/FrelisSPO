using System.Diagnostics.CodeAnalysis;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace SpoExample.Module;

/// <summary>Demonstrates a view declaration and its generated metadata.</summary>
[SpoView("0ab56019-4a43-40a2-bd7a-19e94f8d3b26")]
public partial class OpenSalesOrderView : SPOBaseView, ISpoView<OpenSalesOrderView>
{
    /// <summary>The open order's total.</summary>
    public partial decimal Total { get; init; }

    /// <inheritdoc/>
    [DynamicDependency(nameof(Id), typeof(SPOBaseView<Guid>))]
    [DynamicDependency(nameof(Total), typeof(OpenSalesOrderView))]
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "The object initializer binds the Id and Total properties preserved above.")]
    public static IQueryable<OpenSalesOrderView> Define(ISpoViewSource source) =>
        source.Query<SalesOrder>()
            .Where(order => order.Status == "Open")
            .Select(order => new OpenSalesOrderView { Id = order.Id, Total = order.Total });
}
