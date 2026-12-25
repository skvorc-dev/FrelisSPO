using System.ComponentModel;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Generated metadata for a read-only view declaration.</summary>
/// <remarks>Experimental metadata for model validation and read-only querying.</remarks>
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

    /// <summary>Creates generated metadata for an existing database view.</summary>
    /// <param name="id">The stable ID shared with the entity ID space.</param>
    /// <param name="clrName">The fully qualified CLR name of the view.</param>
    /// <param name="properties">The projected properties in reader order, starting with Id.</param>
    /// <param name="read">The delegate that reads the projected columns.</param>
    /// <param name="name">The database view name, or null to use the naming convention.</param>
    /// <param name="schema">The database schema, or null for the provider's default.</param>
    /// <param name="idColumn">The unique, non-null ID column given by the application.</param>
    /// <param name="columnNames">Explicit property column names in reader order. A null element uses the naming convention.</param>
    /// <param name="defaultProperty">The default property name for lookup lists.</param>
    /// <param name="filters">The declared view filters.</param>
    /// <param name="unrestrictedReason">The declared reason for relaxing source rules.</param>
    /// <returns>The read-only metadata used to check and query the existing view.</returns>
    public static ViewMetadata ForExisting(EntityId id, string clrName, IReadOnlyList<(string Name, Type ClrType, bool IsNullable)> properties,
        Func<ISpoRowReader, object> read, string? name, string? schema, string idColumn, IReadOnlyList<string?> columnNames,
        string? defaultProperty, IReadOnlyList<GlobalFilterMetadata>? filters, string? unrestrictedReason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idColumn);
        ArgumentNullException.ThrowIfNull(columnNames);
        if (columnNames.Count != properties.Count)
            throw new ArgumentException("Supply a column name or null for each projected property.", nameof(columnNames));
        return new ViewMetadata(id, clrName, properties, static _ => throw new InvalidOperationException(), read, name, null,
            defaultProperty, filters, unrestrictedReason)
        {
            IdColumn = idColumn,
            Schema = schema,
            ColumnNames = Array.AsReadOnly(columnNames.ToArray()),
        };
    }

    /// <summary>Returns a copy of the metadata that names the CLR class of the view's rows. The generated metadata calls it.</summary>
    /// <param name="rowType">The view class.</param>
    /// <returns>The copy.</returns>
    public ViewMetadata WithRowType(Type rowType)
    {
        ArgumentNullException.ThrowIfNull(rowType);
        var copy = (ViewMetadata)MemberwiseClone();
        copy.RowType = rowType;
        return copy;
    }

    /// <summary>The view class, for what needs the type and must not reflect to find it (the stored criteria of a security rule); null for hand-written metadata.</summary>
    internal Type? RowType { get; private set; }

    internal bool IsExisting => IdColumn is not null;

    internal string? IdColumn { get; private init; }

    internal string? Schema { get; private init; }

    internal IReadOnlyList<string?> ColumnNames { get; private init; } = [];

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
