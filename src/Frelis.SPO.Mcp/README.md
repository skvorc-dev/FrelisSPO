# Frelis SPO MCP tool

Use the bundled guide via a local standard-stream MCP server. Development pre-release for .NET 10.
[Read the guide](https://spo.frelis.dev/mcp.html).

Install from your local feed with `dotnet tool install Frelis.SPO.Mcp --version {version} --tool-path ./tools --add-source ./feed`.
Point your client at `./tools/frelis-spo-mcp` and call `search_docs` with `{"query":"migrations"}`.

The local tool gives an MCP client access to the public Frelis SPO documentation bundled with its installed version.
The client starts the tool as a subprocess and communicates over standard input and output.
The tool supports MCP 2026-07-28 discovery and the 2025-11-25 handshake over
[standard streams](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/stdio).
The 2026-07-28 request must declare its protocol version and client capabilities; it may omit client identity.
Discovery and tool listing carry `ttlMs: 0` and `cacheScope: "private"`. A known tool with invalid input values returns
`isError: true` and text feedback. Malformed RPC requests and unknown tools use JSON-RPC errors.

## Install from a local build

From the repository root, build a NuGet package and install it into a local tool directory. Use the version printed
by the pack command.

```bash
dotnet pack src/Frelis.SPO.Mcp -c Release -o artifacts/mcp
dotnet tool install Frelis.SPO.Mcp --version {version} --tool-path artifacts/mcp-tools --add-source artifacts/mcp
```

For documentation alone, configure your MCP client to launch `frelis-spo-mcp` without arguments. Give the client an absolute
command path when it cannot find the tool on PATH. Use `frelis-spo-mcp.exe` on Windows for a tool installed this way.

```json
{
  "mcpServers": {
    "frelis-spo": {
      "command": "/absolute/path/to/frelis-spo-mcp",
      "args": []
    }
  }
}
```

## Documentation tools

- `search_docs` takes `query` and returns matching page titles, IDs, canonical URLs and excerpts. Try
  `non-persistent classes` or `migration status`.
- `fetch_doc` takes `page`, an ID from the search results such as `migrations`. It returns the canonical URL followed by
  the page's Markdown.

Search and fetch run offline against the embedded pages. The [live docs site](https://spo.frelis.dev/) may have changes
published after your installed package was built.

## Model tools

At launch, point the client at a compiled project and a public static parameterless method that returns its
`SpoModelDefinition`. Use a provider-free factory you trust from your own project. For a build of the console sample, set the
client's `args` to the following values and replace the assembly path.

```json
[
  "--model-assembly", "/absolute/path/to/SpoExample.Console.dll",
  "--model-factory", "SpoExample.ConsoleApp.Program::DefineDocumentationModel"
]
```

When the project uses an ID registry, append `"--id-registry", "/absolute/path/to/spo-ids.json"` to the launch arguments.
The tool reads that registry on each allocation. Restart it after rebuilding the configured model.

- `list_model` lists generated entities, views and fields.
- `validate_model` runs FrankenSPO's provider-free validation and includes the diagnostic code when validation fails.
- `next_field_number` takes an `entity` name from `list_model`. It accounts for the compiled hierarchy and the configured
  registry, including retired numbers. A configured registry must be readable and valid before suggesting a number.
  If several loaded entities have the same CLR name, the tool reports ambiguity.
- `new_entity_id` returns a new UUIDv7 and checks it against the configured model and registry.

Both allocation tools return suggestions. Apply them to your model and registry through your usual development workflow.

## SQLite development tools

- `query_sql` shows the SQLite SQL and parameter names and types for a compiled LINQ query. Add `--linq-query` with a public
  static method in the same assembly as the model factory. It takes an `ISpoObjectSpace` and returns the composed
  `IQueryable`. The command renders the query without opening a connection. Try
  `SpoExample.ConsoleApp.Program::PreviewDocumentationQuery` with the console sample.
- `migration_preview` compares the configured model with a committed snapshot and returns SQLite SQL and refused changes.
  Add `--migration-snapshot` with the snapshot's absolute path. With no snapshot, the preview starts from an empty schema.
  Review the result as a preview. The tool does not write migration files or apply changes.
- `read_only_query` runs one `SELECT` on an existing local file you designate as a development database with
  `--development-sqlite /absolute/path/to/development.db`. The tool opens the file read-only. SQLite authorizes reads of
  mapped, non-protected model columns and standard read functions. Scoped or access-controlled models, views, generated columns and
  internal or unmapped tables are refused. Results are limited to 100 rows.

Send values in the `parameters` object using SQLite names that start with `@`.

```json
{
  "sql": "SELECT Name FROM Customer WHERE Name = @name",
  "parameters": {"@name": "Ada Lovelace"}
}
```
