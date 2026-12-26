using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.ObjectSpace;

// ToSqlString (card P1.F18.8, D-105 (3)): the statement a query would run, rendered by the provider's own renderer through the same
// translation and scope as execution. It opens no connection and runs nothing, and no value goes into the result: only the text and
// the names and types of the parameters, and redacted values only where the layer switched them on (card P1.F23.4).
internal sealed partial class SpoObjectSpace
{
    internal SpoSqlText SqlTextOf(Type entityType, Expression expression, bool includeValues = false)
    {
        RefuseRemote("ToSqlString");
        // Card P1.F23.4: the layer's switch is the one place that allows values.
        if (includeValues && model.Redaction is null)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.ParameterValuesNotEnabled, CoreMessages.ObjectSpaceParameterValuesNotEnabled);
        var nested = Enter(CallKind.Read, "ToSqlString");
        try
        {
            if (model.Dialect is not { } dialect || model.Renderers is not { } renderers)
                throw SpoQueryNotSupportedException.ForOperator("ToSqlString");
            var info = InfoFor(entityType);
            (var query, _, var projection, var project, _, _, _, _, var ignored, info) =
                QueryTranslator.Translate(expression, info, dialect, InfoFor, this, model.FindEntity, model.OrderingCollations);
            IgnoreFilters(info, ignored);
            CheckReadGranted(info); // D-178 (1): no statement text for a class the context may not read, as for running the query
            CheckJoinedReadGranted(projection);

            // The statement a load sends: typed row access reads every stored column, the boxed way a view's own columns. A projection and a
            // grouping always take the second.
            var typed = info.ProtectedFileNameColumn < 0 && projection is null && project is null && query.Columns is null && query.Grouping is null
                && ((info.Levels is not null && info.HasHierarchyRows && model.HasHierarchyRows && !rowScope.Filters(info)
                        && (rowScope.Grants is not { } hierarchyGrants || !model.ClassesOf(info).Any(hierarchyGrants.Withholds)))
                    || info.HasRowAccess);
            var statement = renderers.Renderer.Select(typed ? rowScope.Rows(query) : rowScope.Query(query));
            var parameters = new SpoSqlTextParameter[statement.Parameters.Count];
            var redaction = includeValues ? model.Redaction : null;
            for (var i = 0; i < parameters.Length; i++)
            {
                var stored = statement.Parameters[i];
                parameters[i] = new SpoSqlTextParameter(dialect.ParameterMarker(i), renderers.ParameterType(stored))
                {
                    Value = redaction?.ShowParameter(stored is IBoundValue bound ? bound.Value : stored, statement.FieldAt(i)),
                };
            }
            return new SpoSqlText(statement.Text, parameters);
        }
        finally
        {
            ignoringScope = null;
            Leave(nested);
        }
    }
}
