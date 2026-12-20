using System.Linq.Expressions;
using System.Reflection;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Query;

/// <summary>Binds a validated projection to its constructor, assignments and column readers.</summary>
internal static class ProjectionMaterializer
{
    internal static Func<TRow, object?> Bind<TRow>(Expression body, Func<Expression, Func<TRow, object?>> read)
    {
        if (SpoGeneratedProjections.Find(body) is { } factory)
        {
            var readers = ReadsInConstructionOrder(body, read);
            return row =>
            {
                var values = new object?[readers.Length];
                for (var index = 0; index < values.Length; index++)
                    values[index] = readers[index](row);
                return factory(values);
            };
        }
        if (body is NewExpression creation)
            return BindConstructor(creation, read);
        if (body is not MemberInitExpression initializer)
            return read(body);

        var create = BindConstructor(initializer.NewExpression, read);
        var assignments = initializer.Bindings.Select(binding => BindAssignment(binding, read)).ToArray();
        return row =>
        {
            var result = create(row)!;
            foreach (var (assign, value) in assignments)
                assign(result, value(row));
            return result;
        };
    }

    private static Func<TRow, object?>[] ReadsInConstructionOrder<TRow>(Expression body, Func<Expression, Func<TRow, object?>> read) =>
        body is MemberInitExpression initializer
            ? [.. initializer.NewExpression.Arguments.Select(read), .. initializer.Bindings.Cast<MemberAssignment>().Select(assignment => read(assignment.Expression))]
            : [.. ((NewExpression)body).Arguments.Select(read)];

    private static Func<TRow, object?> BindConstructor<TRow>(NewExpression creation, Func<Expression, Func<TRow, object?>> read)
    {
        var constructor = ConstructorInvoker.Create(creation.Constructor
            ?? throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Select)));
        var arguments = creation.Arguments.Select(read).ToArray();
        return arguments switch
        {
            [] => _ => constructor.Invoke(),
            [var first] => row => constructor.Invoke(first(row)),
            [var first, var second] => row => constructor.Invoke(first(row), second(row)),
            [var first, var second, var third] => row => constructor.Invoke(first(row), second(row), third(row)),
            [var first, var second, var third, var fourth] => row => constructor.Invoke(first(row), second(row), third(row), fourth(row)),
            _ => row =>
            {
                var values = new object?[arguments.Length];
                for (var index = 0; index < arguments.Length; index++)
                    values[index] = arguments[index](row);
                return constructor.Invoke(values.AsSpan());
            },
        };
    }

    private static (Action<object, object?> Assign, Func<TRow, object?> Value) BindAssignment<TRow>(
        MemberBinding binding, Func<Expression, Func<TRow, object?>> read)
    {
        if (binding is not MemberAssignment assignment)
            throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Select));
        var setter = assignment.Member switch
        {
            FieldInfo field => (Action<object, object?>)field.SetValue,
            PropertyInfo { SetMethod: { } setterMethod } => BindSetter(setterMethod),
            _ => throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Select)),
        };
        return (setter, read(assignment.Expression));
    }

    private static Action<object, object?> BindSetter(MethodInfo method)
    {
        var setter = MethodInvoker.Create(method);
        return (instance, value) => setter.Invoke(instance, value);
    }

    internal static Func<object?[], object?> ReadSlot(int slot, Type type)
    {
        if (type == typeof(object))
            return values => values[slot];

        // Nullable<T> boxes as T. Check the original cast before reflection can coerce a mismatched argument.
        var underlying = Nullable.GetUnderlyingType(type);
        var target = underlying ?? type;
        var takesNull = underlying is not null || !type.IsValueType;
        return values =>
        {
            var value = values[slot];
            if (value is null)
                return takesNull ? null : throw new NullReferenceException();
            return target.IsInstanceOfType(value) ? value : throw new InvalidCastException();
        };
    }

    /// <summary>A complex value is null when it is nullable and all its columns are null.</summary>
    internal static Func<TRow, object?> ReadWholeValue<TRow>(
        Func<TRow, object?>[] readers, Func<object?[], object> create, bool nullable) => row =>
    {
        var values = new object?[readers.Length];
        var hasValue = false;
        for (var index = 0; index < readers.Length; index++)
        {
            var value = readers[index](row);
            values[index] = value;
            hasValue |= value is not null;
        }
        return nullable && !hasValue ? null : create(values);
    };
}
