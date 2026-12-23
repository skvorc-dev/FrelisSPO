using System.Reflection;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Mcp.Model;
using Frelis.SPO.Provider.SQLite;

namespace Frelis.SPO.Mcp.Development;

internal sealed class DevelopmentPreviews(ModelInputs inputs, ModelCatalog models)
{
    internal object QuerySql()
    {
        if (inputs.LinqQuery is not { } query)
            throw new ModelToolException("Set --linq-query to a compiled application query when launching the tool.");

        var model = models.Configured;
        var stderr = Console.Error;
        Console.SetError(TextWriter.Null);
        try
        {
            var method = ModelInputs.FindMethod(model.Assembly, query, [typeof(ISpoObjectSpace)]);
            if (method is null || method.IsGenericMethod || !typeof(IQueryable).IsAssignableFrom(method.ReturnType))
                throw new ModelToolException("Choose a public static method that takes ISpoObjectSpace and returns IQueryable.");

            var bound = model.Definition.Bind(new SqliteProvider());
            using var space = bound.CreateLazy(new PreviewConnection(), options: null);
            if (method.Invoke(null, [space]) is not IQueryable source
                || source.Provider is not ISpoQueryRoot root || !ReferenceEquals(root.Space, space)
                || space is not SpoObjectSpace objectSpace)
                throw new ModelToolException("Return a FrankenSPO LINQ query from the supplied ObjectSpace.");

            var description = objectSpace.SqlTextOf(root.EntityType, source.Expression);
            return new
            {
                sql = description.Text,
                parameters = description.Parameters.Select(static parameter => new { parameter.Name, type = parameter.Type?.FullName }).ToArray(),
            };
        }
        catch (TargetInvocationException error) when (error.InnerException is ModelToolException problem)
        {
            throw problem;
        }
        catch (TargetInvocationException)
        {
            throw new ModelToolException("The configured LINQ query could not be built.");
        }
        catch (SpoQueryNotSupportedException error)
        {
            throw new ModelToolException("FrankenSPO refused the configured LINQ query.", error.Code);
        }
        catch (SpoModelException error)
        {
            throw new ModelToolException("The configured model cannot be bound for SQL preview.", error.Code);
        }
        catch (SpoObjectSpaceException error)
        {
            throw new ModelToolException("FrankenSPO refused the configured SQL preview.", error.Code);
        }
        finally
        {
            Console.SetError(stderr);
        }
    }

    internal object MigrationPreview()
    {
        var model = models.Configured.Definition;
        string? snapshot = null;
        if (inputs.MigrationSnapshot is { } path)
        {
            try
            {
                snapshot = File.ReadAllText(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new ModelToolException("The configured migration snapshot could not be read.");
            }
        }

        try
        {
            var result = SpoMigrationScaffolder.Scaffold(model, new SqliteProvider(), snapshot, new SpoScaffoldOptions { Name = "Preview" });
            return new
            {
                sql = result.Script,
                changes = result.Changes.Select(static change => new { operation = change.Operation.ToString(), change.Table, change.Name, change.LosesData }).ToArray(),
                refused = result.Refused.Select(static refusal => new { kind = refusal.Kind.ToString(), refusal.Entity, refusal.Property, refusal.Table, refusal.Column }).ToArray(),
            };
        }
        catch (SpoModelException error)
        {
            throw new ModelToolException("FrankenSPO refused the migration preview.", error.Code);
        }
    }

    private sealed class PreviewConnection : ISpoConnectionOpener
    {
        public ISpoConnection Open() => throw new ModelToolException("SQL preview cannot open a database connection.");

        public ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken) => ValueTask.FromException<ISpoConnection>(
            new ModelToolException("SQL preview cannot open a database connection."));
    }
}
