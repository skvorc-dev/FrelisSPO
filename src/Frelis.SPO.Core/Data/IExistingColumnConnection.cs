using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.Data;

/// <summary>A built-in connection that uses the physical types resolved during a successful schema check.</summary>
internal interface IExistingColumnConnection
{
    ExistingColumnMap? ExistingColumns { get; set; }
}
