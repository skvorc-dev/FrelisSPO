using System.Reflection;
using System.Text.Json;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Mcp.Development;
using Frelis.SPO.Mcp.Model;

namespace Frelis.SPO.Mcp;

internal sealed class McpServer(DocumentationCatalog catalog, ModelCatalog models, DevelopmentPreviews previews,
    DevelopmentRead reads, TextReader input, TextWriter output)
{
    private const string ModernVersion = "2026-07-28";
    private const string LegacyVersion = "2025-11-25";
    private const string MetaPrefix = "io.modelcontextprotocol/";
    private const string SearchTool = "search_docs";
    private const string FetchTool = "fetch_doc";
    private const string ListModelTool = "list_model";
    private const string NextFieldTool = "next_field_number";
    private const string NewEntityIdTool = "new_entity_id";
    private const string ValidateModelTool = "validate_model";
    private const string QuerySqlTool = "query_sql";
    private const string MigrationPreviewTool = "migration_preview";
    private const string ReadOnlyQueryTool = "read_only_query";
    private const int MaximumEntityNameLength = 500;

    private static readonly object ServerInfo = new
    {
        name = "Frelis.SPO.Mcp",
        version = typeof(McpServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0] ?? "0.1.0",
    };

    private static readonly object Capabilities = new { tools = new { } };

    private static readonly object[] Tools =
    [
        DescribeTool(SearchTool, "Search the embedded Frelis SPO documentation for words or a topic.",
            "query", "Words to find in the documentation.", DocumentationCatalog.MaximumQueryLength),
        DescribeTool(FetchTool, "Read an embedded Frelis SPO documentation page returned by search_docs.",
            "page", "The page ID from search_docs, without a file extension.", DocumentationCatalog.MaximumPageIdLength),
        DescribeTool(ListModelTool, "List entities, views and fields in the configured FrankenSPO model."),
        DescribeTool(NextFieldTool, "Suggest an unused field number in the configured model and ID registry.",
            "entity", "The entity name returned by list_model.", MaximumEntityNameLength),
        DescribeTool(NewEntityIdTool, "Suggest a new UUIDv7 entity ID.", idempotent: false),
        DescribeTool(ValidateModelTool, "Validate the configured model with FrankenSPO."),
        DescribeTool(QuerySqlTool, "Preview the SQLite SQL and parameter types of the configured LINQ query."),
        DescribeTool(MigrationPreviewTool, "Preview SQLite migration SQL from the configured model and optional snapshot."),
        DescribeTool(ReadOnlyQueryTool, "Run a SELECT against the configured read-only development SQLite database.",
            new Dictionary<string, object>
            {
                ["sql"] = new { type = "string", minLength = 1, maxLength = DevelopmentRead.MaximumSqlLength },
                ["parameters"] = new { type = "object", description = "Scalar JSON values by SQLite @name parameter." },
            }, ["sql"], idempotent: true),
    ];

    private bool legacyInitializing;
    private bool legacyReady;

    internal async Task RunAsync()
    {
        while (await input.ReadLineAsync() is { } line)
        {
            if (Handle(line) is not { } response)
                continue;
            await output.WriteLineAsync(JsonSerializer.Serialize(response));
            await output.FlushAsync();
        }
    }

    private object? Handle(string line)
    {
        JsonDocument request;
        try
        {
            request = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return Error(null, -32700, "Invalid JSON.");
        }

        using (request)
        {
            try
            {
                return Respond(request.RootElement);
            }
            catch (InvalidOperationException)
            {
                // JSON accepts an unpaired surrogate escape, but reading such text throws.
                return Error(RequestId(request.RootElement), -32600, "Request text must be valid Unicode.");
            }
        }
    }

    // The id of a request whose text cannot be read, so the client can match the error; null when the id itself is that text or is not valid.
    private static JsonElement? RequestId(JsonElement root)
    {
        try
        {
            var id = Property(root, "id");
            if (id.ValueKind == JsonValueKind.String)
                _ = id.GetString();
            else if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out _))
                return null;
            return id.Clone();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private object? Respond(JsonElement root)
    {
        var id = Property(root, "id");
        bool hasId = id.ValueKind != JsonValueKind.Undefined;
        bool validId = id.ValueKind == JsonValueKind.String || id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out _);
        var name = StringProperty(root, "method");
        if (StringProperty(root, "jsonrpc") != "2.0" || string.IsNullOrEmpty(name) || hasId && !validId)
            return Error(validId ? id.Clone() : null, -32600, "Invalid JSON-RPC request.");

        var parameters = Property(root, "params");
        if (!hasId)
        {
            if (legacyInitializing && name == "notifications/initialized")
            {
                legacyReady = true;
                legacyInitializing = false;
            }
            return null;
        }

        var responseId = id.Clone();
        return parameters.ValueKind is JsonValueKind.Undefined or JsonValueKind.Object
            ? Dispatch(responseId, name, parameters)
            : Error(responseId, -32602, "Request parameters must be an object.");
    }

    private object Dispatch(JsonElement id, string name, JsonElement parameters)
    {
        var meta = Property(parameters, "_meta");
        var version = Property(meta, MetaPrefix + "protocolVersion");
        if (name == "server/discover" || version.ValueKind != JsonValueKind.Undefined)
        {
            var requestedVersion = version.ValueKind == JsonValueKind.String ? version.GetString() : null;
            if (requestedVersion != ModernVersion)
                return Error(id, -32022, "Unsupported protocol version.",
                    new { supported = new[] { ModernVersion, LegacyVersion }, requested = requestedVersion });
            var clientInfo = Property(meta, MetaPrefix + "clientInfo");
            if ((clientInfo.ValueKind != JsonValueKind.Undefined && !IsClientInfo(clientInfo))
                || Property(meta, MetaPrefix + "clientCapabilities").ValueKind != JsonValueKind.Object)
                return Error(id, -32602, "Supply client capabilities in request metadata and valid client identity if provided.");
            return DispatchTools(id, name, parameters, modern: true);
        }

        if (name == "initialize")
            return Initialize(id, parameters);

        if (!legacyReady && name != "ping")
            return Error(id, -32600, "Initialize the MCP connection before requesting tools.");

        return DispatchTools(id, name, parameters, modern: false);
    }

    private object Initialize(JsonElement id, JsonElement parameters)
    {
        if (legacyInitializing || legacyReady)
            return Error(id, -32600, "The MCP connection has already been initialized.");

        if (string.IsNullOrEmpty(StringProperty(parameters, "protocolVersion"))
            || !IsClientInfo(Property(parameters, "clientInfo"))
            || Property(parameters, "capabilities").ValueKind != JsonValueKind.Object)
            return Error(id, -32602, "Supply a protocol version, client identity and capabilities.");

        legacyInitializing = true;
        return Complete(id, modern: false, ("protocolVersion", LegacyVersion), ("capabilities", Capabilities), ("serverInfo", ServerInfo));
    }

    private object DispatchTools(JsonElement id, string name, JsonElement parameters, bool modern) =>
        name switch
        {
            "ping" => Complete(id, modern),
            "server/discover" when modern => CacheableComplete(id, modern,
                ("supportedVersions", new[] { ModernVersion }),
                ("capabilities", Capabilities),
                ("_meta", new Dictionary<string, object> { [MetaPrefix + "serverInfo"] = ServerInfo })),
            "tools/list" => CacheableComplete(id, modern, ("tools", Tools)),
            "tools/call" => CallTool(id, parameters, modern),
            _ => Error(id, -32601, "Method not found."),
        };

    private object CallTool(JsonElement id, JsonElement parameters, bool modern)
    {
        var name = StringProperty(parameters, "name");
        var arguments = Property(parameters, "arguments");
        if (modern && arguments.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))
            return Error(id, -32602, "Tool arguments must be an object.");
        switch (name)
        {
            case SearchTool:
                return ReadArgument(arguments, "query", DocumentationCatalog.MaximumQueryLength) is { } query
                    ? ToolResult(id, modern, catalog.Search(query))
                    : ToolInputError(id, modern, $"Supply a nonempty search query of at most {DocumentationCatalog.MaximumQueryLength} characters.");
            case FetchTool:
                if (ReadArgument(arguments, "page", DocumentationCatalog.MaximumPageIdLength) is not { } page)
                    return ToolInputError(id, modern, $"Supply a page ID of at most {DocumentationCatalog.MaximumPageIdLength} characters.");
                return catalog.Fetch(page) is { } content
                    ? ToolResult(id, modern, content)
                    : ToolResult(id, modern, "Document not found. Use search_docs to find an embedded page ID.", isError: true);
            case ListModelTool:
                return CallWithoutArguments(id, modern, arguments, models.List);
            case ValidateModelTool:
                return CallWithoutArguments(id, modern, arguments, models.Validate);
            case NewEntityIdTool:
                return CallWithoutArguments(id, modern, arguments, models.NewEntityId);
            case QuerySqlTool:
                return CallWithoutArguments(id, modern, arguments, previews.QuerySql);
            case MigrationPreviewTool:
                return CallWithoutArguments(id, modern, arguments, previews.MigrationPreview);
            case ReadOnlyQueryTool:
                return CallReadOnlyQuery(id, modern, arguments);
            case NextFieldTool:
                return ReadArgument(arguments, "entity", MaximumEntityNameLength) is { } entity
                    ? ModelResult(id, modern, () => models.NextFieldNumber(entity))
                    : ToolInputError(id, modern, "Supply the entity name returned by list_model.");
            default:
                return Error(id, -32602, "Tool not found.");
        }
    }

    private object CallReadOnlyQuery(JsonElement id, bool modern, JsonElement arguments)
    {
        var sql = StringProperty(arguments, "sql");
        var parameters = Property(arguments, "parameters");
        if (string.IsNullOrWhiteSpace(sql) || sql.Length > DevelopmentRead.MaximumSqlLength
            || parameters.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object)
            || arguments.EnumerateObject().Count() != (parameters.ValueKind == JsonValueKind.Object ? 2 : 1))
            return ToolInputError(id, modern, "Supply sql and optional parameters for a read-only query.");
        return ModelResult(id, modern, () => reads.Query(sql, parameters));
    }

    private static object CallWithoutArguments(JsonElement id, bool modern, JsonElement arguments, Func<object> invoke) =>
        arguments.ValueKind == JsonValueKind.Undefined
            || arguments.ValueKind == JsonValueKind.Object && !arguments.EnumerateObject().Any()
            ? ModelResult(id, modern, invoke)
            : ToolInputError(id, modern, "This tool takes no arguments.");

    private static object ModelResult(JsonElement id, bool modern, Func<object> invoke)
    {
        try
        {
            return ToolResult(id, modern, JsonSerializer.Serialize(invoke(), JsonSerializerOptions.Web));
        }
        catch (ModelToolException error)
        {
            return ToolResult(id, modern, JsonSerializer.Serialize(new { code = error.Code, message = error.Message }), isError: true);
        }
        catch (Exception error) when (error is FileNotFoundException or FileLoadException or TypeLoadException or ReflectionTypeLoadException)
        {
            return ToolResult(id, modern, "A required type from the configured model could not be loaded.", isError: true);
        }
        catch (SpoCapabilityMissingException error)
        {
            return ToolResult(id, modern, JsonSerializer.Serialize(new { code = error.Code, message = "The configured model needs a capability that SQLite does not provide." }), isError: true);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Application code and the library run inside a tool call: no failure there may end the connection. The message is
            // fixed, because exception text can carry paths, connection strings or values.
            return ToolResult(id, modern, "The tool could not complete the request with the configured model.", isError: true);
        }
    }

    private static string? ReadArgument(JsonElement arguments, string name, int maximumLength)
    {
        var value = StringProperty(arguments, name);
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximumLength)
            return null;

        return arguments.EnumerateObject().Count() == 1 ? value : null;
    }

    private static object DescribeTool(string name, string description, string? argument = null, string? argumentDescription = null,
        int length = 0, bool idempotent = true)
    {
        var properties = new Dictionary<string, object>();
        if (argument is not null)
            properties.Add(argument, new { type = "string", description = argumentDescription, minLength = 1, maxLength = length });
        return DescribeTool(name, description, properties, properties.Keys.ToArray(), idempotent);
    }

    private static object DescribeTool(string name, string description, Dictionary<string, object> properties, string[] required, bool idempotent) =>
        new
        {
            name,
            description,
            inputSchema = new
            {
                type = "object",
                properties,
                required,
                additionalProperties = false,
            },
            annotations = new { readOnlyHint = true, destructiveHint = false, idempotentHint = idempotent, openWorldHint = false },
        };

    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) ? property : default;

    private static string? StringProperty(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.String } property ? property.GetString() : null;

    private static bool IsClientInfo(JsonElement value) =>
        !string.IsNullOrEmpty(StringProperty(value, "name")) && !string.IsNullOrEmpty(StringProperty(value, "version"));

    private static object ToolResult(JsonElement id, bool modern, string text, bool isError = false) =>
        Complete(id, modern, ("content", new[] { new { type = "text", text } }), ("isError", isError));

    private static object ToolInputError(JsonElement id, bool modern, string message) =>
        modern ? ToolResult(id, modern, message, isError: true) : Error(id, -32602, message);

    private static object CacheableComplete(JsonElement id, bool modern, params (string Name, object Value)[] fields) =>
        Complete(id, modern, modern ? [.. fields, ("ttlMs", 0), ("cacheScope", "private")] : fields);

    private static object Complete(JsonElement id, bool modern, params (string Name, object Value)[] fields)
    {
        var result = fields.ToDictionary(field => field.Name, field => field.Value, StringComparer.Ordinal);
        if (modern)
            result.Add("resultType", "complete");
        return new { jsonrpc = "2.0", id, result };
    }

    private static object Error(JsonElement? id, int code, string message, object? data = null) =>
        data is null
            ? new { jsonrpc = "2.0", id, error = new { code, message } }
            : new { jsonrpc = "2.0", id, error = new { code, message, data } };
}
