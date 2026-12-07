using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier.Pipeline;

/// <summary>
/// A named server action as <c>MapAction</c> registered it (card P1.F26.11): its name, its authorization policy, and how its arguments are read and its
/// result written, by the JSON context the application supplied, held to the rules of the wire.
/// </summary>
/// <remarks>
/// Arguments are read with a fixed depth (<see cref="MaxDepth"/>), no duplicate member and no unknown member, whatever the context's own options say: a
/// type that opts out of the unknown-member rule with an attribute is held to it too. The type graph of the arguments and the result is walked once,
/// at registration, through the context's source-generated metadata (no reflection over members, so it stays trimming- and AOT-safe); an entity class
/// anywhere in it is refused.
/// </remarks>
internal abstract class ServerAction
{
    /// <summary>The deepest nesting of objects and arrays in an action's arguments.</summary>
    internal const int MaxDepth = 32;

    /// <summary>The longest action name; also the length of the request log's action name column.</summary>
    internal const int MaxNameLength = 64;

    protected ServerAction(string name, string policy)
    {
        Name = name;
        Policy = policy;
    }

    public string Name { get; }

    public string Policy { get; }

    /// <summary>Reads the arguments; every failure is the wire's typed error (SPO1200), and null arguments are refused.</summary>
    public abstract object Read(byte[] body);

    /// <summary>Runs the handler and returns its result as UTF-8 JSON.</summary>
    public abstract Task<byte[]> RunAsync(SpoActionContext context, object arguments, CancellationToken cancellationToken);

    /// <summary>Whether a name matches <c>^[A-Za-z][A-Za-z0-9_.-]{0,63}$</c>; ASCII only, so no look-alike letters reach a route or the log.</summary>
    public static bool IsValidName([NotNullWhen(true)] string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength || !char.IsAsciiLetter(name[0]))
            return false;
        for (var i = 1; i < name.Length; i++)
            if (!char.IsAsciiLetterOrDigit(name[i]) && name[i] is not ('_' or '.' or '-'))
                return false;
        return true;
    }

    /// <summary>The options an action reads and writes with: the context's own, held to the wire's rules.</summary>
    protected static JsonSerializerOptions Options(JsonSerializerContext context)
    {
        var options = new JsonSerializerOptions(context.Options)
        {
            MaxDepth = MaxDepth,
            AllowDuplicateProperties = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            // A type's own [JsonUnmappedMemberHandling(Skip)] would win over the options; the modifier holds every object type to the rule.
            TypeInfoResolver = ((IJsonTypeInfoResolver)context).WithAddedModifier(static info =>
            {
                if (info.Kind == JsonTypeInfoKind.Object)
                    info.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            }),
        };
        options.MakeReadOnly();
        return options;
    }

    /// <summary>Walks the type graph of <paramref name="root"/> through the context's metadata and refuses an entity class or a type the context lacks.</summary>
    protected static void RequireDataTransferType(string action, Type root, JsonSerializerOptions options)
    {
        var seen = new HashSet<Type>();
        var pending = new Stack<Type>();
        pending.Push(root);
        while (pending.TryPop(out var type))
        {
            if (!seen.Add(type))
                continue;
            if (typeof(SPOLiteObject).IsAssignableFrom(type) || type.IsDefined(typeof(SpoEntityAttribute), inherit: false))
                throw SpoMiddleTierException.ActionTypeIsEntity(action, TypeName(type));
            if (Nullable.GetUnderlyingType(type) is { } underlying)
            {
                pending.Push(underlying);
                continue;
            }
            JsonTypeInfo info;
            try
            {
                info = options.GetTypeInfo(type);
            }
            catch (NotSupportedException)
            {
                throw SpoMiddleTierException.ActionTypeUnknown(action, TypeName(type));
            }
            foreach (var property in info.Properties)
                pending.Push(property.PropertyType);
            if (info.ElementType is { } element)
                pending.Push(element);
            if (info.KeyType is { } key)
                pending.Push(key);
            if (info.PolymorphismOptions is { } polymorphism)
                foreach (var derived in polymorphism.DerivedTypes)
                    pending.Push(derived.DerivedType);
        }
    }

    private static string TypeName(Type type) => (type.FullName ?? type.Name).Replace('+', '.');
}

/// <summary>A named server action with typed arguments and result.</summary>
internal sealed class ServerAction<TArgs, TResult> : ServerAction
{
    private readonly Func<SpoActionContext, TArgs, CancellationToken, Task<TResult>> handler;
    private readonly JsonTypeInfo<TArgs> arguments;
    private readonly JsonTypeInfo<TResult> result;

    public ServerAction(string name, string policy, Func<SpoActionContext, TArgs, CancellationToken, Task<TResult>> handler, JsonSerializerContext context)
        : base(name, policy)
    {
        this.handler = handler;
        var options = Options(context);
        RequireDataTransferType(name, typeof(TArgs), options);
        RequireDataTransferType(name, typeof(TResult), options);
        arguments = (JsonTypeInfo<TArgs>)options.GetTypeInfo(typeof(TArgs));
        result = (JsonTypeInfo<TResult>)options.GetTypeInfo(typeof(TResult));
    }

    public override object Read(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize(body, arguments) ?? throw SpoWireException.MessageInvalid();
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            throw SpoWireException.MessageInvalid(e);
        }
    }

    public override async Task<byte[]> RunAsync(SpoActionContext context, object arguments, CancellationToken cancellationToken)
    {
        var answer = await handler(context, (TArgs)arguments, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.SerializeToUtf8Bytes(answer, result);
    }
}

/// <summary>The parsed body of an action request: the action the route named and its arguments.</summary>
internal sealed record ActionCall(ServerAction Action, object Arguments);
