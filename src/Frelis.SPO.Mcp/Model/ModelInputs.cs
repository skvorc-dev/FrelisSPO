using System.Reflection;
using System.Runtime.Loader;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Mcp.Model;

internal sealed record ModelInputs(string? AssemblyPath, string? Factory, string? RegistryPath,
    string? LinqQuery, string? MigrationSnapshot, string? DevelopmentDatabase)
{
    internal static ModelInputs? Parse(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < args.Length; index += 2)
        {
            var name = args[index];
            if (name is not ("--model-assembly" or "--model-factory" or "--id-registry" or "--linq-query"
                or "--migration-snapshot" or "--development-sqlite")
                || index + 1 == args.Length || string.IsNullOrWhiteSpace(args[index + 1])
                || !options.TryAdd(name, args[index + 1]))
                return null;
        }

        options.TryGetValue("--model-assembly", out var assembly);
        options.TryGetValue("--model-factory", out var factory);
        options.TryGetValue("--id-registry", out var registry);
        if ((assembly is null) != (factory is null))
            return null;

        var query = options.GetValueOrDefault("--linq-query");
        if (!IsMethodName(factory) || !IsMethodName(query))
            return null;
        return new ModelInputs(assembly, factory, registry, query, options.GetValueOrDefault("--migration-snapshot"),
            options.GetValueOrDefault("--development-sqlite"));
    }

    private static bool IsMethodName(string? name)
    {
        if (name is null)
            return true;
        var separator = name.IndexOf("::", StringComparison.Ordinal);
        return separator > 0 && separator + 2 < name.Length && name.IndexOf("::", separator + 2, StringComparison.Ordinal) < 0;
    }

    internal static MethodInfo? FindMethod(Assembly assembly, string name, Type[] parameters)
    {
        var separator = name.IndexOf("::", StringComparison.Ordinal);
        // Only a method without type arguments can be invoked here; asking for one also keeps a generic overload from being ambiguous.
        return assembly.GetType(name[..separator])?.GetMethod(name[(separator + 2)..], genericParameterCount: 0,
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly, binder: null, parameters, modifiers: null);
    }

    internal LoadedModel Load()
    {
        if (AssemblyPath is not { } path || Factory is not { } factory)
            throw new ModelToolException("Set --model-assembly and --model-factory when launching the tool.");

        var stderr = Console.Error;
        Console.SetError(TextWriter.Null);
        try
        {
            var fullPath = Path.GetFullPath(path);
            var context = new ModelLoadContext(fullPath);
            var assembly = context.LoadFromAssemblyPath(fullPath);
            var method = FindMethod(assembly, factory, []);
            if (method is null || method.ReturnType != typeof(SpoModelDefinition))
                throw new ModelToolException("Choose a public static parameterless factory that returns SpoModelDefinition.");

            if (method.Invoke(null, null) is not SpoModelDefinition definition)
                throw new ModelToolException("The configured factory returned no model definition.");
            return new LoadedModel(definition, context, assembly);
        }
        catch (TargetInvocationException error) when (error.InnerException is SpoModelException model)
        {
            throw new ModelToolException("The configured model failed FrankenSPO validation.", model.Code);
        }
        catch (Exception error) when (error is not ModelToolException)
        {
            throw new ModelToolException("The configured model factory could not be loaded or invoked.");
        }
        finally
        {
            Console.SetError(stderr);
        }
    }

    internal sealed record LoadedModel(SpoModelDefinition Definition, AssemblyLoadContext Context, Assembly Assembly)
    {
        internal Type? FindType(string clrName)
        {
            var assemblies = Context.Assemblies.Append(typeof(EntityMetadata).Assembly).Append(typeof(SpoModelDefinition).Assembly).ToArray();
            var name = clrName;
            while (true)
            {
                var matches = assemblies.Select(assembly => assembly.GetType(name)).OfType<Type>().Take(2).ToArray();
                if (matches.Length > 0)
                    return matches.Length == 1 ? matches[0] : null;
                int dot = name.LastIndexOf('.');
                if (dot < 0)
                    return null;
                name = name[..dot] + "+" + name[(dot + 1)..];
            }
        }
    }

    private sealed class ModelLoadContext(string assemblyPath) : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver resolver = new(assemblyPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var core = typeof(SpoModelDefinition).Assembly;
            var abstractions = typeof(EntityMetadata).Assembly;
            if (assemblyName.Name == core.GetName().Name)
                return core;
            if (assemblyName.Name == abstractions.GetName().Name)
                return abstractions;
            return resolver.ResolveAssemblyToPath(assemblyName) is { } path ? LoadFromAssemblyPath(path) : null;
        }
    }
}
