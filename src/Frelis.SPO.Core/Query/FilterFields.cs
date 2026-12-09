using System.Reflection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// A stored field a text or JSON filter names (card P1.F18.5): the node's field name, the type values take, and the property it reads.
/// </summary>
/// <param name="Name">The field name of the filter node: the property's name; for <c>Customer.Id</c> the reference's own name (D-83).</param>
/// <param name="Type">The type a value must have, without the nullable wrapper; for a reference, the key type of its target.</param>
/// <param name="IsReference">Whether the name is a reference itself (only equality and null checks), not its <c>Id</c>.</param>
/// <param name="Property">The property that declares the stored field (the reference for <c>Customer.Id</c>).</param>
internal sealed record FilterField(string Name, Type Type, bool IsReference, PropertyInfo? Property)
{
    /// <summary>The declared precision and scale of a <see cref="decimal"/> field, or null.</summary>
    public SpoPrecisionAttribute? Precision { get; } = Property?.GetCustomAttribute<SpoPrecisionAttribute>(true);

    /// <summary>Whether the field is an enum stored as text by its own attribute (order comparisons are refused; a model default is checked at render).</summary>
    public bool IsTextEnum { get; } = Property?.GetCustomAttribute<SpoEnumFormatAttribute>(true) is { } format && format.Format.IsText();
}

/// <summary>
/// Resolves the names of a text filter, a JSON filter and a text sort against the stored members of an entity class (card P1.F18.5, D-91):
/// exact, ordinal spelling, a stored field being a property with <see cref="SpoFieldAttribute"/> or <see cref="SpoKeyOfAttribute"/> (the
/// attributes the source generator reads, as for a filter lambda). Errors give the position of the failing segment, never the name.
/// </summary>
internal static class FilterFields
{
    /// <summary>The filter field <paramref name="path"/> names: a stored field, a reference, or a reference's <c>Id</c>.</summary>
    public static FilterField Resolve(Type entity, string path, int position)
    {
        var segments = path.Split('.');
        if (segments.Length == 1 && IsAnyAlias(entity, segments[0]) && Find(entity, segments[0]) is { } aliasProp)
            return new FilterField(aliasProp.Name, Underlying(aliasProp.PropertyType), false, aliasProp);
        // D-93, card P1.F16.5: a searchable protected field may be named on its own (the renderer takes ==, != and in; any other use is SPO1013).
        var property = Member(entity, segments[0], position, allowSearchable: segments.Length == 1, allowCollection: segments.Length > 1);
        if (segments.Length == 1)
        {
            return IsEntity(property.PropertyType)
                ? new FilterField(property.Name, KeyType(property.PropertyType), true, property)
                : new FilterField(property.Name, Underlying(property.PropertyType), false, property);
        }

        // Card P1.F18.2: Customer.Country.Name reads through up to three references; Customer.Id (and A.B.Id) is the reference's own
        // column, which stores the target's key, so it needs no join for its last step (D-83).
        var next = position + segments[0].Length + 1;
        for (var i = 1; i < segments.Length; i++)
        {
            // ShipTo.City (card P1.F2b.12): a member of a complex value type is the owner's own column, one level deep.
            if (i == 1 && segments.Length == 2 && QueryTranslator.IsValueType(property.PropertyType))
            {
                var valueMember = Find(Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType, segments[1])
                    ?? throw new SpoFilterSyntaxException(next, SpoFilterTokenKind.Name, SpoFilterSyntaxError.UnknownName);
                return Stored(valueMember) && !IsEntity(valueMember.PropertyType) && !IsCollection(valueMember.PropertyType)
                    ? new FilterField(path, Underlying(valueMember.PropertyType), false, valueMember)
                    : throw new SpoFilterSyntaxException(next, SpoFilterTokenKind.Name, SpoFilterSyntaxError.NotFilterable);
            }
            // x.Title.Length and the like: a member of a value is not a field.
            var collectionChild = CollectionChildType(property.PropertyType);
            if (collectionChild is null && !IsEntity(property.PropertyType))
                throw new SpoFilterSyntaxException(next, SpoFilterTokenKind.Name, SpoFilterSyntaxError.NotFilterable);
            var target = Find(collectionChild ?? property.PropertyType, segments[i])
                ?? throw new SpoFilterSyntaxException(next, SpoFilterTokenKind.Name, SpoFilterSyntaxError.UnknownName);
            if (collectionChild is null && i == segments.Length - 1 && target.Name == "Id")
                return i - 1 > ReferencePaths.MaxDepth
                    ? throw new SpoFilterSyntaxException(next, SpoFilterTokenKind.Name, SpoFilterSyntaxError.NotFilterable)
                    : new FilterField(string.Join('.', segments[..i]), Underlying(target.PropertyType), false, property);
            if (IsCollection(target.PropertyType) && i == segments.Length - 1)
                throw new SpoFilterSyntaxException(next, SpoFilterTokenKind.Name, SpoFilterSyntaxError.CollectionPath);
            if ((!IsCollection(target.PropertyType) && !Stored(target)) || i > ReferencePaths.MaxDepth)
                throw new SpoFilterSyntaxException(next, SpoFilterTokenKind.Name, SpoFilterSyntaxError.NotFilterable);
            RefuseProtected(target);
            property = target;
            next += segments[i].Length + 1;
        }
        return IsEntity(property.PropertyType)
            ? new FilterField(path, KeyType(property.PropertyType), true, property)
            : new FilterField(path, Underlying(property.PropertyType), false, property);
    }

    /// <summary>
    /// Whether <paramref name="name"/> is a boolean alias property (<c>[SpoAlias]</c>, card P1.F5e.5) of <paramref name="entity"/>: a name of its own, not a path. A text
    /// or JSON filter takes it as a condition; a sort passes it on, and the translator refuses it as a LINQ sort is refused.
    /// </summary>
    public static bool IsAlias(Type entity, string name) =>
        !name.Contains('.', StringComparison.Ordinal) && Find(entity, name) is { } property && property.PropertyType == typeof(bool)
        && Attribute.IsDefined(property, typeof(SpoAliasAttribute), false);

    /// <summary>Whether <paramref name="name"/> is any <c>[SpoAlias]</c> property (boolean or value) of <paramref name="entity"/> (card P1.F5e.2b).</summary>
    public static bool IsAnyAlias(Type entity, string name) =>
        !name.Contains('.', StringComparison.Ordinal) && Find(entity, name) is { } property
        && Attribute.IsDefined(property, typeof(SpoAliasAttribute), false);

    /// <summary>The properties of a sort path, from the entity to the sorted member; the query translator decides which paths it takes.</summary>
    public static IReadOnlyList<PropertyInfo> ResolveSort(Type entity, string path, int position)
    {
        var properties = new List<PropertyInfo>();
        var type = entity;
        var offset = position;
        var segments = path.Split('.');
        foreach (var segment in segments)
        {
            if (properties.Count > 0 && !IsEntity(type) && !(properties.Count == 1 && QueryTranslator.IsValueType(type)))
                throw new SpoFilterSyntaxException(offset, SpoFilterTokenKind.Name, SpoFilterSyntaxError.NotFilterable);
            var property = SortMember(Nullable.GetUnderlyingType(type) is { } valueUnder && QueryTranslator.IsValueType(type) ? valueUnder : type, segment, offset, properties.Count < segments.Length - 1);
            properties.Add(property);
            type = CollectionChildType(property.PropertyType) ?? property.PropertyType;
            offset += segment.Length + 1;
        }
        return properties;
    }

    /// <summary>The collection <paramref name="name"/> of <paramref name="entity"/> and the class of its children (card P1.F18.11).</summary>
    public static (string Name, Type ChildType) ResolveCollection(Type entity, string name, int position)
    {
        var property = Find(entity, name) ?? throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.Name, SpoFilterSyntaxError.UnknownName);
        if (!IsCollection(property.PropertyType) || !property.PropertyType.IsGenericType)
            throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.Name, SpoFilterSyntaxError.NotFilterable);
        return (property.Name, property.PropertyType.GetGenericArguments()[0]);
    }

    /// <summary>
    /// The class a subtype condition names (card P1.F18.25): one of <paramref name="candidates"/> at or below <paramref name="entity"/>, by its model
    /// name (the full name, nested classes with a dot) or by its class name alone when exactly one candidate has it. No type is looked up anywhere
    /// else; an unknown, an ambiguous or an unrelated name is <see cref="SpoFilterSyntaxError.UnknownName"/>.
    /// </summary>
    public static Type ResolveSubtype(Type entity, string name, int position, IReadOnlyCollection<Type>? candidates)
    {
        Type? found = null;
        var byShortName = 0;
        Type? shortMatch = null;
        foreach (var candidate in candidates ?? [])
        {
            if (candidate is null || !entity.IsAssignableFrom(candidate) || !IsEntity(candidate) || candidate.ContainsGenericParameters)
                continue;
            var full = ModelName(candidate);
            if (string.Equals(full, name, StringComparison.Ordinal))
                found = candidate;
            else if (string.Equals(full[(full.LastIndexOf('.') + 1)..], name, StringComparison.Ordinal) && !ReferenceEquals(shortMatch, candidate))
            {
                byShortName++;
                shortMatch = candidate;
            }
        }
        return found ?? (byShortName == 1 ? shortMatch! : throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.Name, SpoFilterSyntaxError.UnknownName)); // Safe: one match counted
    }

    /// <summary>The model's name of an entity class: its full name with a dot for a nested class (what <c>EntityMetadata.ClrName</c> holds).</summary>
    public static string ModelName(Type type) => (type.FullName ?? type.Name).Replace('+', '.');

    private static PropertyInfo Member(Type type, string name, int position, bool allowSearchable = false, bool allowCollection = false)
    {
        var property = Find(type, name) ?? throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.Name, SpoFilterSyntaxError.UnknownName);
        if (IsCollection(property.PropertyType))
            return allowCollection ? property : throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.Name, SpoFilterSyntaxError.CollectionPath);
        if (!Stored(property))
            throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.Name, SpoFilterSyntaxError.NotFilterable);
        RefuseProtected(property, allowSearchable);
        return property;
    }

    // A sort key may name an alias (cards P1.F5e.5, P1.F5e.2b).
    private static PropertyInfo SortMember(Type type, string name, int position, bool allowCollection) =>
        Find(type, name) is { } property && IsAnyAlias(type, name) ? property : Member(type, name, position, allowCollection: allowCollection);

    // D-93, card P1.F16.4: a protected field is ciphertext in the database and is never compared, sorted or filtered; card P1.F16.5: except for
    // the exact search of a searchable one, which the renderer decides per operator.
    private static void RefuseProtected(PropertyInfo property, bool allowSearchable = false)
    {
        var gdpr = property.GetCustomAttribute<SpoGdprAttribute>(true);
        var privacy = property.GetCustomAttribute<SpoPrivacyAttribute>(true);
        if (gdpr is null && privacy is null)
            return;
        if (allowSearchable && (gdpr?.Searchable ?? privacy!.Searchable))
            return;
        throw SpoQueryNotSupportedException.ForProtected(property.Name);
    }

    /// <summary>Whether <paramref name="type"/> is a read-only view class deriving from <see cref="SPOBaseView{TKey}"/> (card P1.F19.3).</summary>
    internal static bool IsViewType(Type type)
    {
        for (var at = type; at is not null; at = at.BaseType)
            if (at.IsGenericType && at.GetGenericTypeDefinition() == typeof(SPOBaseView<>))
                return true;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="property"/> is a stored member: it carries <see cref="SpoFieldAttribute"/> or <see cref="SpoKeyOfAttribute"/>,
    /// is a view property on <see cref="SPOBaseView{TKey}"/>, or is the key, which is always a column (D-110), also where
    /// <c>SPOObject&lt;TKey&gt;</c> hides the attributed <c>Id</c>.
    /// </summary>
    public static bool Stored(PropertyInfo property) =>
        Attribute.IsDefined(property, typeof(SpoFieldAttribute), true) || Attribute.IsDefined(property, typeof(SpoKeyOfAttribute), true)
        || (property.Name == "Id" && property.DeclaringType is { IsGenericType: true } owner
            && (owner.GetGenericTypeDefinition() == typeof(SPOObject<>) || owner.GetGenericTypeDefinition() == typeof(SPOLiteObject<>)
                || owner.GetGenericTypeDefinition() == typeof(SPOBaseView<>)))
        || (property.DeclaringType is { } declaring && IsViewType(declaring) && property.GetMethod is { IsStatic: false } && property.SetMethod is not null);

    private static PropertyInfo? Find(Type type, string name) => EntityMembers.Find(type, name);

    private static Type KeyType(Type target) =>
        Find(target, "Id") is { } id ? Underlying(id.PropertyType) : throw new InvalidOperationException(target.Name); // every entity has an Id (D-110)

    private static bool IsEntity(Type type) => typeof(SPOLiteObject).IsAssignableFrom(type);

    internal static Type? CollectionChildType(Type type) =>
        IsCollection(type) && type.IsGenericType ? type.GetGenericArguments()[0] : null;

    private static bool IsCollection(Type type) => typeof(SpoCollection).IsAssignableFrom(type);

    private static Type Underlying(Type type) => Nullable.GetUnderlyingType(type) ?? type;
}
