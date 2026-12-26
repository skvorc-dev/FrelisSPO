using System.Collections.Concurrent;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Query;

/// <summary>Builds a <see cref="SpoFilter"/> from a lambda (card P1.F10.6a), a text filter or its JSON tree (card P1.F18.5): <c>SpoFilter.FromLambda&lt;Invoice&gt;(x =&gt; …)</c>, <c>SpoFilter.Parse&lt;Invoice&gt;("Total gt 100")</c>.</summary>
/// <remarks>The builders need Core's expression walk and parsers, so the factories live here as a static extension of <see cref="SpoFilter"/>. Experimental (D-64).</remarks>
public static class SpoFilterExtensions
{
    extension(SpoFilter)
    {
        /// <summary>Builds a filter over the stored fields of <typeparamref name="T"/> from a predicate lambda.</summary>
        /// <typeparam name="T">The entity class.</typeparam>
        /// <param name="predicate">
        /// The condition: comparisons of a stored field, a reference or a reference key (<c>x.Customer.Id</c>) with a constant or a
        /// <see cref="SpoFilterContext"/> value; null checks; <c>&amp;&amp;</c>, <c>||</c>, <c>!</c>; ordinal <c>StartsWith</c>,
        /// <c>EndsWith</c>, <c>Contains</c> on text; membership of a <see cref="Guid"/>, text, <see cref="int"/>, <see cref="long"/>,
        /// <see cref="bool"/>, <see cref="decimal"/>, <see cref="double"/>, date, time or enum field in a constant set, and of a
        /// <see cref="Guid"/> or text field in a context set.
        /// </param>
        /// <returns>The filter; captured values are read now, context values when the filter is used.</returns>
        /// <exception cref="SpoQueryNotSupportedException">
        /// SPO1013, now rather than at the first query: an operator or method outside the subset, a field of a referenced object, a property
        /// that is not stored, an ordering comparison of a <see cref="Guid"/> or a reference, a <c>byte[]</c> field, a
        /// <see cref="DateTime"/> of kind <see cref="DateTimeKind.Unspecified"/>, or a context value of another type than the field.
        /// </exception>
        /// <remarks>
        /// Rules that depend on the model and the provider (a <c>decimal</c> stored as text on SQLite, an enum stored as text compared by
        /// order) fail with SPO1013 when the filter is rendered for that provider.
        /// </remarks>
        public static SpoFilter FromLambda<T>(Expression<Func<T, bool>> predicate)
            where T : class
        {
            CheckEntity(typeof(T));
            try
            {
                return FilterBuilder.Build(predicate);
            }
            catch (SpoQueryNotSupportedException refused) when (refused.Unsupported)
            {
                throw SpoQueryNotSupportedException.ForSavedFilter(refused.Operator);
            }
        }

        /// <summary>
        /// Reads a text filter over <typeparamref name="T"/> (card P1.F18.5): the tree the equivalent lambda builds, so the same SQL.
        /// </summary>
        /// <typeparam name="T">The entity class.</typeparam>
        /// <param name="text">
        /// The filter, for example <c>Total gt 100 and Customer.Id eq ? and Note contains 'x'</c>: stored fields and reference keys by
        /// their exact names; <c>eq ne gt ge lt le</c>, <c>contains startswith endswith</c>, <c>in (…)</c>, <c>eq null</c>/<c>ne null</c>,
        /// <c>and or not</c> and parentheses (keywords case-insensitive); literals typed by the field. Every value becomes a parameter.
        /// </param>
        /// <returns>The filter.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
        /// <exception cref="SpoFilterSyntaxException">
        /// SPO1230: the text breaks the grammar or a limit of <see cref="SpoFilterOptions.Default"/>, names an unknown or unusable member, a
        /// literal does not fit its field, or the text has a <c>?</c> placeholder. The error gives the position and token kind, never the text.
        /// </exception>
        /// <remarks>
        /// Literals are for a filter that comes from a user as a whole; values the code holds in variables go in as arguments
        /// (<see cref="Parse{T}(string, IReadOnlyList{object?})"/>). Rules that depend on the model and the provider fail with SPO1013 when
        /// the filter is rendered, as for a lambda. A registered call such as <c>StripText(Name, '-') eq 'A12'</c> keeps its logical name
        /// and operands until the model binds the filter. Experimental (D-64).
        /// </remarks>
        public static SpoFilter Parse<T>(string text)
            where T : class => Parse(typeof(T), text, null, null);

        /// <summary>
        /// Reads a text filter over <typeparamref name="T"/> whose <c>?</c> placeholders take <paramref name="args"/> in order:
        /// <c>SpoFilter.Parse&lt;Invoice&gt;("Total gt ? and Note contains ?", [100m, name])</c>.
        /// </summary>
        /// <typeparam name="T">The entity class.</typeparam>
        /// <param name="text">The filter; see <see cref="Parse{T}(string)"/>.</param>
        /// <param name="args">
        /// The values of the placeholders: each is checked and typed by the field it is compared with, exactly like a literal, and is always a
        /// parameter. A value of another type than the field's (an enum of the field's enum type; for a reference, its key or a target
        /// object) is refused. Registered-call operands are checked when the filter binds to a query model.
        /// </param>
        /// <returns>The filter.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="args"/> is null.</exception>
        /// <exception cref="SpoFilterSyntaxException">
        /// SPO1230, as for <see cref="Parse{T}(string)"/>, and when placeholders and arguments differ in number or an argument does not fit
        /// its field.
        /// </exception>
        public static SpoFilter Parse<T>(string text, IReadOnlyList<object?> args)
            where T : class
        {
            ArgumentNullException.ThrowIfNull(args);
            return Parse(typeof(T), text, null, args);
        }

        /// <summary>Reads a text filter over the entity class <paramref name="entityType"/>, with limits and arguments; see <see cref="Parse{T}(string, IReadOnlyList{object?})"/>.</summary>
        /// <param name="entityType">The entity class: a class that derives from <see cref="SPOLiteObject"/>.</param>
        /// <param name="text">The filter.</param>
        /// <param name="options">The limits; null for <see cref="SpoFilterOptions.Default"/>.</param>
        /// <param name="args">The values of the <c>?</c> placeholders, in order; null for none.</param>
        /// <returns>The filter.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="entityType"/> or <paramref name="text"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="entityType"/> is not an entity class.</exception>
        /// <exception cref="SpoFilterSyntaxException">SPO1230, as for <see cref="Parse{T}(string, IReadOnlyList{object?})"/>.</exception>
        public static SpoFilter Parse(Type entityType, string text, SpoFilterOptions? options, IReadOnlyList<object?>? args)
        {
            CheckEntity(entityType);
            ArgumentNullException.ThrowIfNull(text);
            return FilterParser.Parse(entityType, text, options ?? SpoFilterOptions.Default, args ?? []);
        }

        /// <summary>
        /// Reads the JSON tree form of a filter over <typeparamref name="T"/> (card P1.F18.5): conditions
        /// <c>{ "field", "op", "value" }</c> and groups <c>{ "logic", "filters": [] }</c>, with the names, operators and literal typing of
        /// the text grammar.
        /// </summary>
        /// <typeparam name="T">The entity class.</typeparam>
        /// <param name="json">The JSON text.</param>
        /// <returns>The filter.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
        /// <exception cref="SpoFilterSyntaxException">
        /// SPO1230: malformed JSON, an unknown or duplicate property, an unknown operator, a name, value or limit as for the text form, or
        /// a context value without <see cref="SpoFilterOptions.AllowContextValues"/>. The position is a UTF-8 byte offset.
        /// </exception>
        /// <exception cref="SpoStoredFilterException">
        /// SPO1238, for the versioned form only: a newer version than this library reads, or a field the entity no longer has as a usable
        /// stored field (the message names it).
        /// </exception>
        /// <remarks>
        /// Reads the bare tree and the versioned form <see cref="SpoFilterExtensions.ToJson(SpoFilter)"/> writes (<c>{ "version": 1, "filter": { … } }</c>, card P1.F18.5b):
        /// a root object whose first member is <c>version</c> is the versioned form. A stored filter is validated again against today's model.
        /// Context values are read only with <see cref="SpoFilterOptions.AllowContextValues"/>. Experimental (D-64).
        /// </remarks>
        public static SpoFilter FromJson<T>(string json)
            where T : class => FromJson(typeof(T), json, SpoFilterOptions.Default);

        /// <summary>Reads the JSON tree form of a filter over <typeparamref name="T"/> with other limits; see <see cref="FromJson{T}(string)"/>.</summary>
        /// <typeparam name="T">The entity or view class.</typeparam>
        /// <param name="json">The JSON text.</param>
        /// <param name="options">The limits and whether context values are allowed; null for <see cref="SpoFilterOptions.Default"/>.</param>
        /// <returns>The filter.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
        /// <exception cref="SpoFilterSyntaxException">SPO1230, as for <see cref="FromJson{T}(string)"/>.</exception>
        public static SpoFilter FromJson<T>(string json, SpoFilterOptions? options)
            where T : class => FromJson(typeof(T), json, options);

        /// <summary>Reads the JSON tree form of a filter over the entity class <paramref name="entityType"/>; see <see cref="FromJson{T}(string)"/>.</summary>
        /// <param name="entityType">The entity class: a class that derives from <see cref="SPOLiteObject"/>.</param>
        /// <param name="json">The JSON text.</param>
        /// <param name="options">The limits; null for <see cref="SpoFilterOptions.Default"/>.</param>
        /// <returns>The filter.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="entityType"/> or <paramref name="json"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="entityType"/> is not an entity class.</exception>
        /// <exception cref="SpoFilterSyntaxException">SPO1230, as for <see cref="FromJson{T}(string)"/>.</exception>
        public static SpoFilter FromJson(Type entityType, string json, SpoFilterOptions? options)
        {
            CheckEntity(entityType);
            ArgumentNullException.ThrowIfNull(json);
            return FilterJsonReader.Read(entityType, json, options ?? SpoFilterOptions.Default);
        }
    }

    /// <summary>
    /// Writes the versioned JSON form of <paramref name="filter"/> (card P1.F18.5b): <c>{ "version": 1, "filter": { … } }</c> around the JSON
    /// tree of <c>SpoFilter.FromJson</c>, which reads it back into an equal filter.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <returns>The JSON text, compact, UTF-16.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="filter"/> is null.</exception>
    /// <exception cref="SpoQueryNotSupportedException">
    /// SPO1013: a node the form cannot express: a null check of a context item (<c>SpoFilterContext.Item&lt;T&gt;(key) == null</c>), a value
    /// of a type the JSON form does not read (for example a <see cref="float"/>), or an enum value that is no member of its enum.
    /// </exception>
    /// <remarks>
    /// Values are written in the canonical forms of the JSON tree (UTC times with <c>Z</c>, a <see cref="Guid"/> in the "D" form, enums by
    /// member name, decimals as strings); context values by name, never by their current value. Store the text to keep a filter (a saved
    /// view, a row rule) and read it with <c>SpoFilter.FromJson</c>. Experimental (D-64).
    /// </remarks>
    public static string ToJson(this SpoFilter filter)
    {
        try
        {
            return FilterJsonWriter.Write(filter);
        }
        catch (SpoQueryNotSupportedException refused) when (refused.Unsupported)
        {
            throw SpoQueryNotSupportedException.ForSavedFilter(refused.Operator);
        }
    }

    /// <summary>
    /// Compiles <paramref name="filter"/> into a check of one object in memory (card P1.F18.30, D-183): <c>true</c> when the SQL of the same
    /// filter would select the object's values.
    /// </summary>
    /// <typeparam name="T">The entity class, or a <c>[SpoNonPersistent]</c> class, of <paramref name="model"/>; the filter is for it or for a class it derives from.</typeparam>
    /// <param name="filter">The filter.</param>
    /// <param name="model">The model that knows the class: how its fields are stored decides how they compare.</param>
    /// <param name="context">The context whose values the filter reads: the one of the ObjectSpace the objects belong to.</param>
    /// <returns>The check. It may be kept and called from several threads; each object is checked on one thread at a time.</returns>
    /// <exception cref="ArgumentException">The filter was built for a class <typeparamref name="T"/> does not derive from.</exception>
    /// <exception cref="ObjectSpace.SpoObjectSpaceException">SPO1008: the class, or the class of a checked object, is not in the model.</exception>
    /// <exception cref="SpoQueryNotSupportedException">
    /// SPO1013, when the check is made: a condition over the children of a collection or on the row's company, which one object in memory
    /// cannot answer, a field the filter cannot read, or a comparison the SQL side refuses too. When an object is checked: a reference path
    /// whose target is not loaded, is read-only or belongs to another ObjectSpace, or a <see cref="DateTime"/> of kind <see cref="DateTimeKind.Unspecified"/>.
    /// </exception>
    /// <remarks>
    /// <para>This is a check the application calls on objects it holds, for example a source of a non-persistent class applying a query's
    /// filter. <b>No query is ever evaluated this way</b>: a query runs its SQL or fails. The check reads the current values, loads nothing
    /// and runs no statement. A value that was loaded without its read grant is <c>SPO1169</c>, a delayed value that was not read is the
    /// typed navigation error. It is the filter alone: soft delete, global filters, query filters, tenant and company rules are not applied.</para>
    /// <para>Text compares ordinally by code point, or by the column's collation, as in SQL (D-46, D-154); a <c>decimal</c> stored as text on
    /// SQLite compares exactly here, where SQL refuses it. Experimental (D-64).</para>
    /// </remarks>
    public static Func<T, bool> ToPredicate<T>(this SpoFilter filter, Model.SpoModel model, ISpoExecutionContext context)
        where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(context);
        ObjectSpace.SpoObjectSpace.CheckFilter<T>(filter);
        var evaluators = new ConcurrentDictionary<Type, FilterEvaluator>();
        FilterEvaluator For(Type type) => evaluators.GetOrAdd(type, static (wanted, state) =>
        {
            if (state.model.FindEntity(wanted) is not { IsReadable: true } info)
                throw new ObjectSpace.SpoObjectSpaceException(
                    ObjectSpace.SpoObjectSpaceException.EntityNotInModel, CoreMessages.ObjectSpaceEntityNotInModel(wanted.Name));
            var evaluator = FilterEvaluator.Create(state.filter, info, state.model.FindEntity);
            // One object does not know its children or the company of its row: refused, never decided on whatever happens to be loaded.
            if (evaluator.ReadsCollection)
                throw SpoQueryNotSupportedException.ForOperator(FilterEvaluator.CollectionOf(state.filter) ?? "collection");
            return evaluator.ReadsCompany ? throw SpoQueryNotSupportedException.ForOperator("Company") : evaluator;
        }, (filter, model));
        // The refusals of the class asked for come now, not with the first object. An abstract class without rows of its own has none.
        if (model.FindEntity(typeof(T)) is { IsReadable: true } || !typeof(T).IsAbstract)
            _ = For(typeof(T));
        return item =>
        {
            ArgumentNullException.ThrowIfNull(item);
            return For(item.GetType()).Matches(item, context);
        };
    }

    private static void CheckEntity(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        if (!typeof(SPOLiteObject).IsAssignableFrom(entityType) && !FilterFields.IsViewType(entityType))
            throw new ArgumentException(entityType.Name, nameof(entityType));
    }
}
