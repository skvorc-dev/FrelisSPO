using System.Collections;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// Turns the definition of every view of a model into one SELECT, when the model is activated (card P1.F19.2, P1.F19.4, D-100, D-49).
/// </summary>
/// <remarks>
/// <para>
/// Each <c>Define</c> is run once against a recording source, which only builds the expression: nothing is read. The expression is
/// translated by the query translator that serves every other query, so a definition can contain what a query can and nothing else; the
/// generator checks the shape of the definition, this type what it means. The provider's own dialect then renders the one SELECT, with every
/// constant written as a literal from its typed value: a view has no parameters, and no value from outside ever reaches the text.
/// </para>
/// <para>
/// In tenant mode the view carries a hidden tenant column from its main source and every join requires tenant equality. In company mode
/// the view carries one hidden company column per company-owned source (main and joined); a grouped view over a company-owned entity must
/// include <see cref="SpoFilterContext.RowCompany"/> in its group key and <c>Id</c> (SPO1391). A source with global or query filters
/// requires a view rule (<c>[SpoViewFilter]</c>, a query-filter rule for the view, or <c>[SpoViewUnrestricted]</c>), failing closed
/// otherwise (SPO1339).
/// </para>
/// </remarks>
internal sealed class ViewDefinitionCompiler
{
    private readonly SpoModel model;
    private readonly ISqlDialect dialect;
    private readonly SqlRenderer renderer;
    private readonly SpoNamingConvention convention;
    private readonly SpoBaseObjectOptions baseObject;
    private readonly SpoStorageFormats storageFormats;
    private readonly string? tablePrefix;
    private readonly int maxLength;
    private readonly Dictionary<string, ViewMetadata> byClrName;
    private readonly Func<string, string>? tokenizedBareName;

    // The grouping whose condition (HAVING) is being read for its dependencies: it resolves a computed key's name to its expression.
    private SpoGrouping? havingGrouping;
    private readonly Dictionary<string, Compiled> done = new(StringComparer.Ordinal);
    private readonly HashSet<string> active = new(StringComparer.Ordinal);
    private readonly List<SchemaView> ordered = [];
    private readonly List<EntityInfo> orderedInfos = [];

    private sealed record Compiled(SchemaView View, EntityInfo Info);

    private ViewDefinitionCompiler(SpoModel model, ISqlDialect dialect, SqlRenderer renderer, IReadOnlyList<ViewMetadata> views, SpoNamingConvention convention,
        SpoBaseObjectOptions baseObject, SpoStorageFormats storageFormats, string? tablePrefix, int maxLength, bool tokenizeTablePrefix)
    {
        this.model = model;
        this.dialect = dialect;
        this.renderer = renderer;
        this.convention = convention;
        this.baseObject = baseObject;
        this.storageFormats = storageFormats;
        this.tablePrefix = tablePrefix;
        this.maxLength = maxLength;
        byClrName = views.ToDictionary(static view => view.ClrName, StringComparer.Ordinal);
        if (tokenizeTablePrefix && !string.IsNullOrEmpty(tablePrefix))
        {
            // Existing views alone are bound to physical names outside the application's prefix rule.
            var existingNames = views.Where(static view => view.IsExisting)
                .Select(view => SchemaBuilder.ViewName(view, convention, maxLength, tablePrefix)).ToHashSet(StringComparer.Ordinal);
            tokenizedBareName = name => !existingNames.Contains(name) && QualifiedName.Bare(name).StartsWith(tablePrefix, StringComparison.Ordinal)
                ? Migrations.ViewSqlPrefix.Token + QualifiedName.Bare(name)[tablePrefix.Length..]
                : QualifiedName.Bare(name);
        }
    }

    /// <summary>
    /// The views of <paramref name="views"/> as schema views, each after the views it reads from.
    /// </summary>
    public static IReadOnlyList<SchemaView> Compile(SpoModel model, IReadOnlyList<ViewMetadata> views, SpoNamingConvention convention, SpoBaseObjectOptions baseObject,
        SpoStorageFormats storageFormats, string? tablePrefix, int maxLength, bool tokenizeTablePrefix = false)
    {
        if (views.Count == 0 || model.IsRemote)
            return [];
        if (model.Dialect is not { } dialect || model.Renderers is not { } renderers)
            throw new SpoModelException(SpoModelException.ViewProviderCannotRender, CoreMessages.ViewProviderCannotRender(views[0].ClrName, model.Provider.Name));
        var compiler = new ViewDefinitionCompiler(model, dialect, renderers.Renderer, views, convention, baseObject, storageFormats, tablePrefix, maxLength, tokenizeTablePrefix);
        foreach (var view in views)
            compiler.Compile(view);
        model.RegisterViews(compiler.orderedInfos);
        return compiler.ordered;
    }

    private Compiled Compile(ViewMetadata view)
    {
        if (done.TryGetValue(view.ClrName, out var known))
            return known;
        if (!active.Add(view.ClrName))
            throw new SpoModelException(SpoModelException.ViewCycle, CoreMessages.ViewCycle(view.ClrName));
        try
        {
            var built = Build(view);
            done.Add(view.ClrName, built);
            ordered.Add(built.View);
            orderedInfos.Add(built.Info);
            return built;
        }
        finally
        {
            active.Remove(view.ClrName);
        }
    }

    private Compiled Build(ViewMetadata view)
    {
        if (view.IsExisting)
            return BuildExisting(view);
        var recorder = new Recorder(this, view);
        EntityInfo root;
        EntityInfo source; // the class the definition reads: the root, or the class an OfType<T>() narrowed it to
        SpoQuery rawQuery;
        SpoQuery scoped;
        IReadOnlyDictionary<string, IReadOnlyList<int>> members;
        string select;
        List<SchemaColumn> columns;
        string? tenantColumn;
        string? companyColumn;
        List<string> joinedCompanyColumns;
        try
        {
            var expression = view.Define(recorder).Expression;
            CheckSpine(view, expression);
            if (RootOf(expression) is not { } foundRoot)
                throw Unsupported(view, nameof(ViewMetadata.Define));
            root = foundRoot;
            var (query, narrowed, translatedMembers) = QueryTranslator.TranslateView(expression, root, dialect, InfoFor, recorder, FindSource, model.OrderingCollations);
            rawQuery = query;
            source = narrowed;
            members = translatedMembers;

            // Card P1.F19.4: a grouped view over a company-owned source must include RowCompany in its group key and Id.
            CheckGroupedCompany(view, root, rawQuery, members);

            // Card P1.F19.4: scope the defining SELECT with all-tenants and all-companies so reference/collection joins enforce tenant equality
            // and stored tables are resolved without per-request filters.
            scoped = RowScope.ForViewDefinition(model).Query(rawQuery);
            var (selectColumns, viewColumns) = ViewColumns(view, members, SqlRenderer.SelectedColumns(scoped));
            (scoped, tenantColumn, companyColumn, joinedCompanyColumns) = AppendHiddenColumns(scoped, selectColumns, viewColumns);
            columns = viewColumns;
            select = renderer.SelectView(scoped, selectColumns, tokenizedBareName);
        }
        catch (SpoQueryNotSupportedException ex)
        {
            throw new SpoModelException(SpoModelException.ViewDefinitionNotSupported, CoreMessages.ViewDefinitionNotSupported(view.ClrName, ex.Operator), ex);
        }
        catch (Frelis.SPO.Core.Data.SpoValueException)
        {
            throw Unsupported(view, "constant");
        }
        catch (ArgumentException ex)
        {
            throw new SpoModelException(SpoModelException.ViewDefinitionNotSupported, CoreMessages.ViewDefinitionNotSupported(view.ClrName, ex.ParamName ?? nameof(ViewMetadata.Define)), ex);
        }

        var name = SchemaBuilder.ViewName(view, convention, maxLength, tablePrefix);
        var unprefixedName = SchemaBuilder.ViewName(view, convention, maxLength, null);
        var primaryKey = tenantColumn is not null ? new[] { tenantColumn, columns[0].Name } : new[] { columns[0].Name };
        var storedTable = new SchemaTable(name, columns, primaryKey)
        {
            TenantColumn = tenantColumn,
            CompanyColumn = companyColumn,
            JoinedCompanyColumns = joinedCompanyColumns.Count > 0 ? joinedCompanyColumns : null,
            CompanyMode = model.CompanyMode,
        };
        var viewTable = RowScope.View(storedTable);
        var allSources = CollectSourceEntities(recorder, rawQuery);
        List<IReadOnlyList<(EntityInfo, PropertyMetadata)>> colDeps;
        List<(EntityInfo, PropertyMetadata)> filterDeps;
        try
        {
            // The fields are those of the class the rows are read as: after OfType<T>(), T's own columns, not a same-named one of a sibling.
            (colDeps, filterDeps) = CollectFieldDependencies(view, source, rawQuery, members);
        }
        catch (SpoQueryNotSupportedException ex)
        {
            // A column or condition whose source fields cannot be named could carry a field the reader may not read: refused at activation.
            throw new SpoModelException(SpoModelException.ViewDefinitionNotSupported, CoreMessages.ViewDefinitionNotSupported(view.ClrName, ex.Operator), ex);
        }
        var info = InfoOf(view, viewTable, viewTable.Columns, allSources, colDeps, filterDeps);
        CheckRestrictions(view, info, allSources);
        var definitionHash = Migrations.ViewDefinitionHash.Compute(view, root, rawQuery, members, viewTable.Columns, model);
        var prefixLen = tablePrefix?.Length ?? 0;
        var sourceTables = allSources
            .Select(s => prefixLen > 0 && s.Table.Name.StartsWith(tablePrefix!, StringComparison.Ordinal) ? s.Table.Name[prefixLen..] : s.Table.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static n => n, StringComparer.Ordinal)
            .ToArray();
        var unprefixedDependsOn = recorder.Views.Select(static s => s.View.UnprefixedName).Distinct(StringComparer.Ordinal).OrderBy(static n => n, StringComparer.Ordinal).ToArray();
        var schemaView = new SchemaView(view.ClrName, name, storedTable, select, recorder.Views.Select(static source => source.View.Name).Distinct(StringComparer.Ordinal))
        {
            Id = view.Id,
            DefinitionHash = definitionHash,
            UnprefixedName = unprefixedName,
            SourceTables = sourceTables,
            UnprefixedDependsOn = unprefixedDependsOn,
        };
        return new Compiled(schemaView, info);
    }

    private Compiled BuildExisting(ViewMetadata view)
    {
        if (view.Properties.Count == 0 || view.Properties[0].Name != nameof(SPOBaseView.Id) || view.Properties[0].IsNullable)
            throw Unsupported(view, nameof(SPOBaseView.Id));
        if (view.Schema is not null && !model.Provider.Capabilities.Contains(Abstractions.Providers.SpoCapability.Schemas)
            && model.Provider is not INamedExistingViewProvider)
            throw new Abstractions.Providers.SpoCapabilityMissingException(Abstractions.Providers.SpoCapability.Schemas, model.Provider.Name);
        var name = SchemaBuilder.ViewName(view, convention, maxLength, null);
        var columns = view.Properties.Select((property, i) => ExistingColumn(view, i, property)).ToList();
        var key = columns[0].Name;
        var tenant = model.Schema.TenantColumn;
        var company = model.Schema.CompanyColumn;
        if (tenant is not null)
            columns.Add(new SchemaColumn(tenant, SpoStorageType.Guid, false, storageFormats.Guid));
        if (company is not null)
            columns.Add(new SchemaColumn(company, SpoStorageType.Guid, false, storageFormats.Guid));
        if (columns.GroupBy(static c => c.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(static g => g.Count() > 1) is { } clash)
            throw new SpoModelException(SpoModelException.DuplicateColumnName, CoreMessages.ModelDuplicateColumnName(name, clash.Key));

        var stored = new SchemaTable(name, columns, tenant is null ? [key] : [tenant, key])
        {
            TenantColumn = tenant,
            CompanyColumn = company,
            CompanyMode = model.CompanyMode,
        };
        var table = RowScope.View(stored);
        var info = InfoOf(view, table, table.Columns, [], [.. table.Columns.Select(static _ => (IReadOnlyList<(EntityInfo, PropertyMetadata)>)[])], []);
        var schemaView = new SchemaView(view.ClrName, name, stored, null, []) { Id = view.Id, UnprefixedName = name };
        return new Compiled(schemaView, info);
    }

    private SchemaColumn ExistingColumn(ViewMetadata view, int slot, (string Name, Type ClrType, bool IsNullable) property)
    {
        var name = SchemaBuilder.ViewColumn(view, slot, convention, maxLength);
        var storage = QueryTranslator.StorageTypeOf(property.ClrType);
        // The view's properties carry no precision or scale, so a scaled integer could not be read back: refused here, not on the first read.
        if (storage == SpoStorageType.Decimal && storageFormats.Decimal == SpoDecimalFormat.ScaledInteger)
            throw new SpoModelException(SpoModelException.DecimalScaledIntegerNeedsPrecision,
                CoreMessages.ModelDecimalScaledIntegerNeedsPrecision(view.ClrName, property.Name));
        var enumFormat = property.ClrType.IsEnum ? storageFormats.Enum : SpoEnumFormat.Integer;
        IReadOnlyList<SpoEnumMember>? enumMembers = null;
        if (enumFormat.IsText())
        {
            var members = Enum.GetNames(property.ClrType).Select(member =>
                new SpoEnumMember(member, Convert.ToInt64(Enum.Parse(property.ClrType, member), System.Globalization.CultureInfo.InvariantCulture))).ToArray();
            enumMembers = SchemaBuilder.StoredEnumNames(new PropertyMetadata(slot + 1, property.Name, property.ClrType,
                property.IsNullable, Enum.GetUnderlyingType(property.ClrType), enumMembers: members), enumFormat);
        }
        return new SchemaColumn(name, storage, property.IsNullable, storageFormats.Guid, storageFormats.DateTimeOffset,
            storageFormats.DateTime, enumFormat, enumMembers)
        {
            DecimalFormat = storage == SpoStorageType.Decimal ? storageFormats.Decimal : SpoDecimalFormat.Text,
            NativeDecimal = storage == SpoStorageType.Decimal && storageFormats.NativeDecimals,
        };
    }

    // Card P1.F19.4: a grouped view over a company-owned source must have the company column in its group key and in its Id.
    private static void CheckGroupedCompany(ViewMetadata view, EntityInfo root, SpoQuery query, IReadOnlyDictionary<string, IReadOnlyList<int>> members)
    {
        if (query.Grouping is not { } grouping)
            return;
        var rootStored = root.Table.StoredTable ?? root.Table;
        if (rootStored.CompanyColumn is not { } rootCompany)
            return;
        var inGroupKey = grouping.Keys.Contains(rootCompany, StringComparer.Ordinal);
        var inId = members.TryGetValue(nameof(SPOBaseView.Id), out var idSources)
            && idSources.Any(idx => idx >= 0 && idx < grouping.Outputs.Count
                && grouping.Outputs[idx].Function == SpoGroupFunction.Key
                && string.Equals(grouping.Outputs[idx].Column, rootCompany, StringComparison.Ordinal));
        if (!inGroupKey || !inId)
            throw new SpoModelException(SpoModelException.ViewGroupedCompanyMissing, CoreMessages.ViewGroupedCompanyMissing(view.ClrName, root.Metadata.ClrName));
    }

    // Card P1.F19.4: appends hidden tenant, main company, inherited joined company, and reference-join company columns to the view SELECT and schema.
    private static (SpoQuery Scoped, string? TenantColumn, string? CompanyColumn, List<string> JoinedCompanyColumns) AppendHiddenColumns(
        SpoQuery scoped, List<ViewSelectColumn> selectColumns, List<SchemaColumn> viewColumns)
    {
        var rootStored = scoped.Table;
        var tenantColumn = rootStored.TenantColumn;
        var companyColumn = rootStored.CompanyColumn;
        var joinedCompanyColumns = new List<string>();

        void AddHidden(string sourceExpr, SchemaColumn schemaCol, string hiddenName)
        {
            if (scoped.Grouping is { } grp)
            {
                var keys = grp.Keys.Contains(sourceExpr, StringComparer.Ordinal) ? grp.Keys : [.. grp.Keys, sourceExpr];
                var outIdx = -1;
                for (var i = 0; i < grp.Outputs.Count; i++)
                {
                    if (grp.Outputs[i].Function == SpoGroupFunction.Key && string.Equals(grp.Outputs[i].Column, sourceExpr, StringComparison.Ordinal))
                    {
                        outIdx = i;
                        break;
                    }
                }
                var outputs = grp.Outputs;
                if (outIdx < 0)
                {
                    outIdx = grp.Outputs.Count;
                    outputs = [.. grp.Outputs, new SpoGroupOutput(SpoGroupFunction.Key, sourceExpr)];
                }
                scoped = scoped with { Grouping = grp with { Keys = keys, Outputs = outputs } };
                selectColumns.Add(new ViewSelectColumn(hiddenName, [outIdx]));
            }
            else
            {
                var cols = scoped.Columns is { } existing ? new List<string>(existing) : [.. scoped.Table.Columns.Select(static c => c.Name)];
                var colIdx = cols.Count;
                cols.Add(sourceExpr);
                scoped = scoped with { Columns = cols };
                selectColumns.Add(new ViewSelectColumn(hiddenName, [colIdx]));
            }
            viewColumns.Add(schemaCol with { Name = hiddenName });
        }

        if (tenantColumn is not null)
        {
            var tenantSchema = rootStored.Columns.First(c => string.Equals(c.Name, tenantColumn, StringComparison.Ordinal));
            AddHidden(tenantColumn, tenantSchema, tenantColumn);
        }
        if (companyColumn is not null)
        {
            var companySchema = rootStored.Columns.First(c => string.Equals(c.Name, companyColumn, StringComparison.Ordinal));
            AddHidden(companyColumn, companySchema, companyColumn);
        }
        if (rootStored.JoinedCompanyColumns is { Count: > 0 } inheritedJoined)
        {
            foreach (var jc in inheritedJoined)
            {
                var jcSchema = rootStored.Columns.First(c => string.Equals(c.Name, jc, StringComparison.Ordinal)) with { IsNullable = true };
                var hiddenName = UniqueHiddenName(jc, viewColumns);
                AddHidden(jc, jcSchema, hiddenName);
                joinedCompanyColumns.Add(hiddenName);
            }
        }
        if (scoped.References is { Count: > 0 } references)
        {
            for (var ri = 0; ri < references.Count; ri++)
            {
                var r = references[ri];
                if (r.Table.CompanyColumn is { } refCompany)
                {
                    var refSchema = r.Table.Columns.First(c => string.Equals(c.Name, refCompany, StringComparison.Ordinal)) with { IsNullable = true };
                    var hiddenName = UniqueHiddenName($"{refCompany}_r{ri + 1}", viewColumns);
                    AddHidden($"{r.Path}.{refCompany}", refSchema, hiddenName);
                    joinedCompanyColumns.Add(hiddenName);
                }
                if (r.Table.JoinedCompanyColumns is { Count: > 0 } refJoined)
                {
                    foreach (var rjc in refJoined)
                    {
                        var rjcSchema = r.Table.Columns.First(c => string.Equals(c.Name, rjc, StringComparison.Ordinal)) with { IsNullable = true };
                        var hiddenName = UniqueHiddenName($"{rjc}_r{ri + 1}", viewColumns);
                        AddHidden($"{r.Path}.{rjc}", rjcSchema, hiddenName);
                        joinedCompanyColumns.Add(hiddenName);
                    }
                }
            }
        }
        return (scoped, tenantColumn, companyColumn, joinedCompanyColumns);
    }

    private static string UniqueHiddenName(string preferred, List<SchemaColumn> existing)
    {
        var candidate = preferred;
        var suffix = 2;
        while (existing.Any(c => string.Equals(c.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            candidate = $"{preferred}_{suffix++}";
        return candidate;
    }

    // The view's columns in the order of its properties (Id first, the order the generated reader reads them): the select entry of each, and
    // its storage as the source column stores it, so the rows of a view are read like the rows of the table behind it.
    private (List<ViewSelectColumn> Select, List<SchemaColumn> Columns) ViewColumns(ViewMetadata view, IReadOnlyDictionary<string, IReadOnlyList<int>> members,
        IReadOnlyList<SchemaColumn> schemas)
    {
        var select = new List<ViewSelectColumn>(view.Properties.Count);
        var columns = new List<SchemaColumn>(view.Properties.Count);
        if (view.Properties.Count == 0 || view.Properties[0].Name != nameof(SPOBaseView.Id))
            throw Unsupported(view, nameof(SPOBaseView.Id));
        foreach (var property in view.Properties)
        {
            if (!members.TryGetValue(property.Name, out var sources))
                throw Unsupported(view, property.Name);
            var name = SchemaBuilder.ViewColumn(property.Name, convention, maxLength);
            select.Add(new ViewSelectColumn(name, sources));
            // A combined key is one text the dialect builds; it is never NULL (a missing part is written \N).
            var column = sources.Count > 1
                ? new SchemaColumn(name, SpoStorageType.String, false)
                : ProjectColumn(schemas[sources[0]], name, property.IsNullable);
            // Every row of a view has an Id: one that can be NULL (a key read through a reference, or a minimum) would break paging and keys.
            if (columns.Count == 0 && column.IsNullable)
                throw Unsupported(view, nameof(SPOBaseView.Id));
            columns.Add(column);
        }
        return (select, columns);
    }

    private static SchemaColumn ProjectColumn(SchemaColumn source, string name, bool nullable) =>
        ParameterField.Copy(source with { Name = name, IsNullable = source.IsNullable || nullable }, source, activating: true);

    // Collects every source entity read by this view: direct, joined via reference paths, collection conditions, and transitive through inner views.
    private List<EntityInfo> CollectSourceEntities(Recorder recorder, SpoQuery query)
    {
        var seen = new HashSet<EntityInfo>();
        var result = new List<EntityInfo>();
        void Add(EntityInfo? entity)
        {
            if (entity is null)
                return;
            // An existing view records no sources (the application owns its definition), so it is the end of the chain and stays a source itself.
            if (entity.IsView && entity.ViewSourceEntities is { Count: > 0 })
            {
                foreach (var inner in entity.ViewSourceEntities)
                    Add(inner);
                return;
            }
            if (seen.Add(entity))
                result.Add(entity);
        }
        foreach (var entity in recorder.Entities)
            Add(entity);
        foreach (var innerView in recorder.Views)
            Add(innerView.Info);
        foreach (var reference in query.References ?? [])
            Add(model.EntityOfTable(reference.Table));
        // Children are read wherever a condition or a value names them, also inside a value alias the view selects.
        var children = new HashSet<EntityInfo>();
        CollectChildren(query, children);
        foreach (var child in children)
            Add(child);
        return result;
    }

    private void CollectChildren(SpoQuery query, HashSet<EntityInfo> into)
    {
        CollectChildren(query.Where, into);
        foreach (var expression in (IEnumerable<SpoValueExpression?>)[query.AggregateExpression, .. query.SelectExpressions ?? [], .. query.OrderBy.Select(static o => o.Expression),
            .. query.Grouping?.KeyExpressions ?? [], .. query.Grouping?.Outputs.Select(static o => o.Expression) ?? []])
            CollectChildren(expression, into);
        CollectChildren(query.Grouping?.Having, into);
        foreach (var join in SqlRenderer.Joins(query))
            CollectChildren(join.Inner, into);
    }

    private void CollectChildren(SpoPredicate? predicate, HashSet<EntityInfo> into)
    {
        switch (predicate)
        {
            case SpoAndPredicate a:
                CollectChildren(a.Left, into);
                CollectChildren(a.Right, into);
                break;
            case SpoOrPredicate o:
                CollectChildren(o.Left, into);
                CollectChildren(o.Right, into);
                break;
            case SpoNotPredicate n:
                CollectChildren(n.Operand, into);
                break;
            case SpoCollectionPredicate c:
                if (model.EntityOfTable(c.Child) is { } child)
                    into.Add(child);
                CollectChildren(c.Condition, into);
                CollectChildren(c.RegisteredAggregate, into);
                break;
            case SpoExpressionComparisonPredicate e:
                CollectChildren(e.Left, into);
                CollectChildren(e.Right, into);
                break;
            case SpoExpressionNullCheckPredicate e:
                CollectChildren(e.Expression, into);
                break;
        }
    }

    private void CollectChildren(SpoValueExpression? expression, HashSet<EntityInfo> into)
    {
        switch (expression)
        {
            case SpoCollectionValueExpression total:
                CollectChildren(total.Binding, into);
                break;
            case SpoArithmeticValueExpression a:
                CollectChildren(a.Left, into);
                CollectChildren(a.Right, into);
                break;
            case SpoNegateValueExpression n:
                CollectChildren(n.Operand, into);
                break;
            case SpoFunctionValueExpression f:
                CollectChildren(f.Operand, into);
                break;
            case SpoCoalesceValueExpression c:
                CollectChildren(c.Left, into);
                CollectChildren(c.Right, into);
                break;
            case SpoConditionalValueExpression c:
                CollectChildren(c.Condition, into);
                CollectChildren(c.WhenTrue, into);
                CollectChildren(c.WhenFalse, into);
                break;
            case RegisteredQueryFunctionExpression f:
                foreach (var operand in f.Operands)
                    CollectChildren(operand, into);
                break;
        }
    }

    // Card P1.F19.4: resolves source (EntityInfo, PropertyMetadata) dependencies per visible view column and for the view's WHERE/HAVING.
    private (List<IReadOnlyList<(EntityInfo, PropertyMetadata)>> Columns, List<(EntityInfo, PropertyMetadata)> Filters) CollectFieldDependencies(
        ViewMetadata view, EntityInfo root, SpoQuery query, IReadOnlyDictionary<string, IReadOnlyList<int>> members)
    {
        var colDeps = new List<IReadOnlyList<(EntityInfo, PropertyMetadata)>>(view.Properties.Count);
        foreach (var property in view.Properties)
        {
            var deps = new List<(EntityInfo, PropertyMetadata)>();
            if (members.TryGetValue(property.Name, out var sources))
            {
                foreach (var idx in sources)
                {
                    if (query.Grouping is { } grp)
                    {
                        if (idx < 0 || idx >= grp.Outputs.Count)
                            continue;
                        var output = grp.Outputs[idx];
                        // A computed value (an aggregate over an expression, a computed key) depends on every field its expression reads.
                        var keyAt = output.Function == SpoGroupFunction.Key && output.Column is { } key ? IndexOf(grp.Keys, key) : -1;
                        if (output.Expression is { } computed)
                            CollectExpressionDeps(root, query.References, computed, deps);
                        else if (keyAt >= 0 && grp.KeyExpressions is { } keys && keyAt < keys.Count && keys[keyAt] is { } keyExpression)
                            CollectExpressionDeps(root, query.References, keyExpression, deps);
                        else if (output.Column is { } col)
                            ResolveColumnDeps(root, query.References, col, deps);
                    }
                    else if (query.Columns is { } cols && idx >= 0 && idx < cols.Count)
                    {
                        if (query.SelectExpressions is { } expressions && idx < expressions.Count && expressions[idx] is { } computed)
                            CollectExpressionDeps(root, query.References, computed, deps);
                        else
                            ResolveColumnDeps(root, query.References, cols[idx], deps);
                    }
                }
            }
            colDeps.Add(deps);
        }

        var filterDeps = new List<(EntityInfo, PropertyMetadata)>();
        if (root.IsView && root.ViewFilterDependencies is { Count: > 0 } inheritedFilterDeps)
            filterDeps.AddRange(inheritedFilterDeps);
        CollectPredicateDeps(root, query.References, query.Where, filterDeps);
        if (query.Grouping is { Having: { } having } grouping)
        {
            // A group condition names a computed key by its key name ("$function:ToLower"); its fields are those of the key's expression.
            havingGrouping = grouping;
            try
            {
                CollectPredicateDeps(root, query.References, having, filterDeps);
            }
            finally
            {
                havingGrouping = null;
            }
        }
        // Deduplicate filter dependencies.
        var uniqueFilters = filterDeps.Distinct().ToList();
        return (colDeps, uniqueFilters);
    }

    private void ResolveColumnDeps(EntityInfo root, IReadOnlyList<SpoReferenceJoin>? references, string columnName, List<(EntityInfo, PropertyMetadata)> deps)
    {
        // A group condition names an aggregate as "$Count" (no field) or "$Function:Column" (the column's field).
        if (GroupSchema.IsAggregate(columnName))
        {
            if (havingGrouping?.KeyExpressions is { } keyExpressions && IndexOf(havingGrouping.Keys, columnName) is var key and >= 0
                && key < keyExpressions.Count && keyExpressions[key] is { } keyExpression)
            {
                CollectExpressionDeps(root, references, keyExpression, deps);
                return;
            }
            if (columnName == "$Count")
                return;
            var colon = columnName.IndexOf(':', StringComparison.Ordinal);
            if (colon > 1 && !GroupSchema.IsAggregate(columnName[(colon + 1)..]))
                columnName = columnName[(colon + 1)..];
        }
        var dot = columnName.LastIndexOf('.');
        if (dot > 0 && references is not null)
        {
            var path = columnName[..dot];
            var leaf = columnName[(dot + 1)..];
            // Walk the reference chain to add each FK property on its owning entity plus the target leaf column.
            var currentPath = path;
            while (currentPath is not null)
            {
                var join = references.FirstOrDefault(r => string.Equals(r.Path, currentPath, StringComparison.Ordinal));
                if (join is null)
                    break;
                var parentEntity = join.Parent is null
                    ? root
                    : model.EntityOfTable(references.First(r => string.Equals(r.Path, join.Parent, StringComparison.Ordinal)).Table);
                if (parentEntity is not null)
                    AddSingleColumnDep(parentEntity, join.ParentColumn, deps);
                if (string.Equals(currentPath, path, StringComparison.Ordinal) && model.EntityOfTable(join.Table) is { } targetEntity)
                    AddSingleColumnDep(targetEntity, leaf, deps);
                currentPath = join.Parent;
            }
            return;
        }
        AddSingleColumnDep(root, columnName, deps);
    }

    private void AddSingleColumnDep(EntityInfo entity, string columnName, List<(EntityInfo, PropertyMetadata)> deps)
    {
        var idx = -1;
        for (var i = 0; i < entity.Table.Columns.Count; i++)
        {
            if (string.Equals(entity.Table.Columns[i].Name, columnName, StringComparison.Ordinal))
            {
                idx = i;
                break;
            }
        }
        // A name that is no column of the source (a computed value) has no grant to follow: never dropped silently.
        if (idx < 0)
        {
            // The row's tenant and company (RowCompany in a group key) are system columns of the stored table: always granted.
            var stored = entity.Table.StoredTable ?? entity.Table;
            if (columnName == stored.CompanyColumn || columnName == stored.TenantColumn
                || columnName == entity.Table.CompanyColumn || columnName == entity.Table.TenantColumn)
                return;
            // A view over a hierarchy (OfType) reads a column of a class below the source: that class's field.
            if (entity.Levels is not null)
                foreach (var below in model.ClassesOf(entity))
                    if (!ReferenceEquals(below, entity) && below.Table.Columns.Any(c => string.Equals(c.Name, columnName, StringComparison.Ordinal)))
                    {
                        AddSingleColumnDep(below, columnName, deps);
                        return;
                    }
            throw SpoQueryNotSupportedException.ForOperator(columnName);
        }
        if (entity.IsView)
        {
            if (entity.ViewColumnDependencies is { } inner && idx < inner.Count && inner[idx].Count > 0)
            {
                deps.AddRange(inner[idx]);
                return;
            }
            // A column without recorded dependencies (every column of an existing view) is the end of the chain: its own grant applies.
            if (entity.IsKeyColumn(idx) || Schema.BaseFieldNumbers.IsSystem(entity.ColumnProperties[idx].Number))
                return;
            if (!deps.Contains((entity, entity.ColumnProperties[idx])))
                deps.Add((entity, entity.ColumnProperties[idx]));
            return;
        }
        var prop = entity.ColumnProperties[idx];
        // System fields (Id, IsDeleted, Version, etc.) are always granted (SPO1170), so skip them as filter/field dependencies.
        if (Schema.BaseFieldNumbers.IsSystem(prop.Number) || entity.IsKeyColumn(idx))
            return;
        if (!deps.Contains((entity, prop)))
            deps.Add((entity, prop));
    }

    private void CollectPredicateDeps(EntityInfo owner, IReadOnlyList<SpoReferenceJoin>? references, SpoPredicate? predicate, List<(EntityInfo, PropertyMetadata)> deps)
    {
        switch (predicate)
        {
            case SpoAndPredicate a:
                CollectPredicateDeps(owner, references, a.Left, deps);
                CollectPredicateDeps(owner, references, a.Right, deps);
                break;
            case SpoOrPredicate o:
                CollectPredicateDeps(owner, references, o.Left, deps);
                CollectPredicateDeps(owner, references, o.Right, deps);
                break;
            case SpoNotPredicate n:
                CollectPredicateDeps(owner, references, n.Operand, deps);
                break;
            case SpoNullCheckPredicate n:
                ResolveColumnDeps(owner, references, n.Column, deps);
                break;
            case SpoComparisonPredicate c:
                ResolveColumnDeps(owner, references, c.Column, deps);
                break;
            case SpoColumnComparisonPredicate c:
                ResolveColumnDeps(owner, references, c.Column, deps);
                ResolveColumnDeps(owner, references, c.OtherColumn, deps);
                break;
            case SpoStringMatchPredicate s:
                ResolveColumnDeps(owner, references, s.Column, deps);
                break;
            case SpoKeyInPredicate k:
                foreach (var col in k.Columns)
                    ResolveColumnDeps(owner, references, col, deps);
                break;
            case SpoCollectionPredicate colPred:
                if (model.EntityOfTable(colPred.Child) is { } child)
                {
                    if (colPred.ChildColumn is { } link)
                        AddSingleColumnDep(child, link, deps);
                    if (colPred.AggregateColumn is { } total)
                        AddSingleColumnDep(child, total, deps);
                    CollectExpressionDeps(child, null, colPred.RegisteredAggregate, deps);
                    CollectPredicateDeps(child, null, colPred.Condition, deps);
                }
                break;
            case SpoExpressionComparisonPredicate e:
                CollectExpressionDeps(owner, references, e.Left, deps);
                CollectExpressionDeps(owner, references, e.Right, deps);
                break;
            case SpoExpressionNullCheckPredicate e:
                CollectExpressionDeps(owner, references, e.Expression, deps);
                break;
            case null or SpoConstantPredicate or SpoTypePredicate or SpoScopePredicate or SpoCompanyScopePredicate:
                break; // no field, or a system column
            default:
                throw SpoQueryNotSupportedException.ForOperator(predicate.GetType().Name);
        }
    }

    // The fields a computed value reads (card P1.F19.4): a column through its reference path, and every operand of an operator or function.
    private void CollectExpressionDeps(EntityInfo owner, IReadOnlyList<SpoReferenceJoin>? references, SpoValueExpression? expression, List<(EntityInfo, PropertyMetadata)> deps)
    {
        switch (expression)
        {
            case null or SpoConstantValueExpression:
                break;
            case SpoColumnValueExpression c:
                ResolveColumnDeps(owner, references, c.Column, deps);
                break;
            case SpoArithmeticValueExpression a:
                CollectExpressionDeps(owner, references, a.Left, deps);
                CollectExpressionDeps(owner, references, a.Right, deps);
                break;
            case SpoNegateValueExpression n:
                CollectExpressionDeps(owner, references, n.Operand, deps);
                break;
            case SpoFunctionValueExpression f:
                CollectExpressionDeps(owner, references, f.Operand, deps);
                break;
            case SpoCoalesceValueExpression c:
                CollectExpressionDeps(owner, references, c.Left, deps);
                CollectExpressionDeps(owner, references, c.Right, deps);
                break;
            case SpoConditionalValueExpression c:
                CollectPredicateDeps(owner, references, c.Condition, deps);
                CollectExpressionDeps(owner, references, c.WhenTrue, deps);
                CollectExpressionDeps(owner, references, c.WhenFalse, deps);
                break;
            case RegisteredQueryFunctionExpression f:
                foreach (var operand in f.Operands)
                    CollectExpressionDeps(owner, references, operand, deps);
                break;
            default:
                throw SpoQueryNotSupportedException.ForOperator(expression.GetType().Name);
        }
    }

    private static int IndexOf(IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
            if (string.Equals(names[i], name, StringComparison.Ordinal))
                return i;
        return -1;
    }

    // Card P1.F19.4: a view over a restricted source must declare its own rule ([SpoViewFilter] or query-filter rule) or opt out with
    // [SpoViewUnrestricted] (logged at activation; never lifts tenant or company isolation).
    private void CheckRestrictions(ViewMetadata view, EntityInfo info, List<EntityInfo> allSources)
    {
        if (view.UnrestrictedReason is not null)
        {
            model.Trace?.Message(Diagnostics.SpoTraceEvent.ViewUnrestricted, CoreMessages.TraceViewUnrestricted(view.ClrName, view.UnrestrictedReason));
            return;
        }
        if (view.Filters.Count > 0)
            return;
        // A filter on a class above or below a source restricts a read of that source, so it restricts the view too.
        var restricting = allSources.SelectMany(model.FilteredWith).Distinct().ToList();
        foreach (var source in restricting)
            if (source.GlobalFilters.Count > 0)
                throw new SpoModelException(SpoModelException.ViewSourceRestricted, CoreMessages.ViewSourceRestricted(view.ClrName, source.Metadata.ClrName));
        if (model.QueryFilters.Count == 0)
            return;
        // Probe non-space query filters at activation so a view over a seam-filtered entity without a view rule fails closed immediately.
        var probeId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var probe = SpoExecutionContext.Create(b =>
        {
            b.UserId = "__spo_view_activation__";
            if (model.TenantMode)
                b.TenantId = probeId;
            if (model.CompanyMode)
                b.CurrentCompanyId = probeId;
        });
        foreach (var qf in model.QueryFilters)
        {
            if (qf is ISpoSpaceQueryFilter)
                continue;
            if (qf.FilterFor(info.Metadata, SpoOperation.Read, probe) is not null)
                continue;
            foreach (var source in restricting)
                if (qf.FilterFor(source.Metadata, SpoOperation.Read, probe) is not null)
                    throw new SpoModelException(SpoModelException.ViewSourceRestricted, CoreMessages.ViewSourceRestricted(view.ClrName, source.Metadata.ClrName));
        }
    }

    // The view as a source of another view and for queries (card P1.F19.3, P1.F19.4): its columns are read like those of a table, by the names its properties give them.
    private EntityInfo InfoOf(ViewMetadata view, SchemaTable table, IReadOnlyList<SchemaColumn> columns,
        List<EntityInfo> allSources, List<IReadOnlyList<(EntityInfo, PropertyMetadata)>> colDeps, List<(EntityInfo, PropertyMetadata)> filterDeps)
    {
        var properties = new List<PropertyMetadata>(view.Properties.Count);
        for (var i = 0; i < view.Properties.Count; i++)
        {
            var (name, type, nullable) = view.Properties[i];
            properties.Add(new PropertyMetadata(i + 1, name, type, nullable, type.IsEnum ? Enum.GetUnderlyingType(type) : null,
                enumMembers: columns[i].EnumMembers, columnName: view.IsExisting ? columns[i].Name : null));
        }
        var metadata = new EntityMetadata(view.Id, view.ClrName, properties, tableName: table.Name)
        {
            DefaultProperty = view.DefaultProperty,
            GlobalFilters = view.Filters,
        };
        return new EntityInfo(metadata, table, baseObject, convention)
        {
            ViewRead = view.Read,
            ViewUnrestrictedReason = view.UnrestrictedReason,
            ViewSourceEntities = allSources,
            ViewColumnDependencies = colDeps,
            ViewFilterDependencies = filterDeps,
        };
    }

    private SpoModelException Unsupported(ViewMetadata view, string name) =>
        new(SpoModelException.ViewDefinitionNotSupported, CoreMessages.ViewDefinitionNotSupported(view.ClrName, name));

    // The definition is a chain of Where, Select, GroupBy and OfType over one source (IncludeDeleted per source): the spine of the expression.
    // Anything else on the spine is named here, before the translator would take it for a query that returns something else.
    private void CheckSpine(ViewMetadata view, Expression expression)
    {
        for (var at = expression; at is MethodCallExpression { Arguments.Count: > 0 } call; at = call.Arguments[0])
        {
            var method = call.Method;
            var allowed = (method.DeclaringType == typeof(Queryable)
                    && method.Name is nameof(Queryable.Where) or nameof(Queryable.Select) or nameof(Queryable.GroupBy) or nameof(Queryable.OfType))
                || (method.DeclaringType == typeof(SpoQueryableExtensions) && method.Name == nameof(SpoQueryableExtensions.IncludeDeleted));
            if (!allowed)
                throw Unsupported(view, method.Name);
        }
    }

    private EntityInfo? RootOf(Expression expression)
    {
        var at = expression;
        while (at is MethodCallExpression { Arguments.Count: > 0 } call)
            at = call.Arguments[0];
        return at is ConstantExpression { Value: ISpoQueryRoot root } ? FindSource(root.EntityType) : null;
    }

    // An entity of the model, or a view that is compiled first (so its columns are known); null for any other type.
    private EntityInfo? FindSource(Type type)
    {
        if (model.FindEntity(type) is { IsNonPersistent: false } entity)
            return entity;
        if (type.FullName is { } name && byClrName.TryGetValue(name.Replace('+', '.'), out var view))
            return Compile(view).Info;
        return null;
    }

    private EntityInfo InfoFor(Type type) => FindSource(type) ?? throw SpoQueryNotSupportedException.ForOperator(type.Name);

    /// <summary>The source a definition is run against: it records the expression a definition builds and the classes and views it reads, and runs nothing.</summary>
    private sealed class Recorder(ViewDefinitionCompiler compiler, ViewMetadata view) : ISpoViewSource
    {
        public List<EntityInfo> Entities { get; } = [];

        public List<Compiled> Views { get; } = [];

        public IQueryable<T> Query<T>() where T : class
        {
            var type = typeof(T);
            if (compiler.model.FindEntity(type) is { IsNonPersistent: false } entity)
            {
                if (!Entities.Contains(entity))
                    Entities.Add(entity);
            }
            else if (type.FullName is { } name && compiler.byClrName.TryGetValue(name.Replace('+', '.'), out var source))
            {
                var inner = compiler.Compile(source);
                if (!Views.Contains(inner))
                    Views.Add(inner);
            }
            else
            {
                throw new SpoModelException(SpoModelException.ViewSourceUnknown, CoreMessages.ViewSourceUnknown(view.ClrName, type.Name));
            }
            return new RecordedQuery<T>(this, type, null);
        }
    }

    /// <summary>The root of a definition and every query built from it: it keeps the expression and can never run it.</summary>
    private sealed class RecordedQuery<T> : IOrderedQueryable<T>, IQueryProvider, ISpoQueryRoot
    {
        private readonly Recorder recorder;
        private readonly Type entityType;

        public RecordedQuery(Recorder recorder, Type entityType, Expression? expression)
        {
            this.recorder = recorder;
            this.entityType = entityType;
            Expression = expression ?? Expression.Constant(this);
        }

        public Type ElementType => typeof(T);

        public Expression Expression { get; }

        public IQueryProvider Provider => this;

        object ISpoQueryRoot.Space => recorder;

        Type ISpoQueryRoot.EntityType => entityType;

        SpoPredicate? ISpoQueryRoot.Restriction => null;

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => new RecordedQuery<TElement>(recorder, entityType, expression);

        public IQueryable CreateQuery(Expression expression) =>
            expression.Type.IsAssignableTo(typeof(IQueryable<T>))
                ? new RecordedQuery<T>(recorder, entityType, expression)
                : throw SpoQueryNotSupportedException.ForOperator("Select");

        // A definition is translated, never run: a result at the end of one (First, Count, ToList, ...) is a terminal, named as the refused operator.
        public object Execute(Expression expression) => throw Terminal(expression);

        public TResult Execute<TResult>(Expression expression) => throw Terminal(expression);

        public IEnumerator<T> GetEnumerator() => throw SpoQueryNotSupportedException.ForOperator(nameof(Enumerable.ToList));

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private static SpoQueryNotSupportedException Terminal(Expression expression) =>
            SpoQueryNotSupportedException.ForOperator(expression is MethodCallExpression call ? call.Method.Name : expression.NodeType.ToString());
    }
}
