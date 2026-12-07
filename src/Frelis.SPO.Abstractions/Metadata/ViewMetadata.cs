using System.ComponentModel;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Generated metadata for a read-only view declaration.</summary>
/// <remarks>Experimental metadata for model validation. Database view querying is planned.</remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ViewMetadata
{
    /// <summary>Creates the metadata for a view declaration.</summary>
    /// <param name="id">The stable ID shared with the entity ID space.</param>
    /// <param name="clrName">The fully qualified CLR name of the view.</param>
    /// <param name="properties">The projected properties in reader slot order, starting at zero with Id.</param>
    /// <param name="define">The delegate that builds the defining LINQ expression.</param>
    /// <param name="read">The delegate that reads the projected columns.</param>
    /// <param name="name">The explicit database name, or null to use the naming convention.</param>
    /// <param name="viewPrefix">The literal prefix for the convention-based name.</param>
    /// <param name="defaultProperty">The <c>[DefaultProperty]</c> name for lookup lists, or null.</param>
    /// <param name="filters">The <c>[SpoViewFilter]</c> row filters declared on the view, or null.</param>
    /// <param name="unrestrictedReason">The <c>[SpoViewUnrestricted]</c> reason if the view opts out of row/field rules, or null.</param>
    public ViewMetadata(EntityId id, string clrName, IReadOnlyList<(string Name, Type ClrType, bool IsNullable)> properties,
        Func<ISpoViewSource, IQueryable> define, Func<ISpoRowReader, object> read, string? name = null, string? viewPrefix = null,
        string? defaultProperty = null, IReadOnlyList<GlobalFilterMetadata>? filters = null, string? unrestrictedReason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clrName);
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(define);
        ArgumentNullException.ThrowIfNull(read);
        Id = id;
        ClrName = clrName;
        Properties = Array.AsReadOnly(properties.ToArray());
        Define = define;
        Read = read;
        Name = name;
        ViewPrefix = viewPrefix;
        DefaultProperty = defaultProperty;
        Filters = filters is null ? [] : Array.AsReadOnly(filters.ToArray());
        UnrestrictedReason = unrestrictedReason;
    }

    /// <summary>The stable identifier of the view.</summary>
    public EntityId Id { get; }

    /// <summary>The fully qualified CLR name of the view.</summary>
    public string ClrName { get; }

    /// <summary>The projected properties in reader slot order, starting at zero with Id.</summary>
    public IReadOnlyList<(string Name, Type ClrType, bool IsNullable)> Properties { get; }

    /// <summary>The delegate that builds the defining LINQ expression.</summary>
    public Func<ISpoViewSource, IQueryable> Define { get; }

    /// <summary>The delegate that materializes a row from the view's projected columns.</summary>
    public Func<ISpoRowReader, object> Read { get; }

    /// <summary>The explicit database name, or null to use the naming convention.</summary>
    public string? Name { get; }

    /// <summary>The literal prefix for the convention-based name.</summary>
    public string? ViewPrefix { get; }

    /// <summary>The <c>[DefaultProperty]</c> name for lookup lists, or null.</summary>
    public string? DefaultProperty { get; }

    /// <summary>The <c>[SpoViewFilter]</c> row filters declared on the view.</summary>
    public IReadOnlyList<GlobalFilterMetadata> Filters { get; }

    /// <summary>The <c>[SpoViewUnrestricted]</c> reason if the view opts out of row and field rules, or null.</summary>
    public string? UnrestrictedReason { get; }
}
