# MCP server

<!-- spo-feature: mcp_documentation_tool, mcp_model_tools, mcp_development_sql_tools -->
Available since `0.1.0-alpha.7`. Current pre-release: `0.1.0-alpha.10`.

`Frelis.SPO.Mcp` is a small local tool for development. It gives any program that speaks the
[Model Context Protocol](https://modelcontextprotocol.io/) (an MCP client, for example an editor or a chat program with tools) correct information about
Frelis SPO and about your own model, so that it does not have to guess the API or a field number.

It runs on your computer as a subprocess of the client, talks over standard input and output and opens no network port. It is not part of your
application and not meant for production data.

## Install

The package `Frelis.SPO.Mcp` is attached to each [release](https://github.com/skvorc-dev/FrelisSPO/releases). Download it to a folder and install it from there,
with the version of the Frelis SPO packages your project uses:

```bash
dotnet tool install Frelis.SPO.Mcp --version 0.1.0-alpha.10 --tool-path ./tools --add-source ./packages
```

Then tell your client to start it. Most clients take a file like this one; give an absolute path when the tool is not found on PATH
(on Windows `frelis-spo-mcp.exe`):

```json
{
  "mcpServers": {
    "frelis-spo": {
      "command": "/absolute/path/to/tools/frelis-spo-mcp",
      "args": []
    }
  }
}
```

## Documentation

These two tools work without any arguments and offline. The pages are inside the package, so they match the installed version.

| Tool | What it does |
|---|---|
| `search_docs` | finds pages by words, for example `non-persistent classes`, and returns titles, ids, links and excerpts |
| `fetch_doc` | returns one page as Markdown, by its id |

## Your model

Name a compiled project and a public static method without parameters that returns its `SpoModelDefinition`. The method needs no database.

```json
"args": [
  "--model-assembly", "/absolute/path/to/Shop.dll",
  "--model-factory", "Shop.ShopModel::Define",
  "--id-registry", "/absolute/path/to/spo-ids.json"
]
```

`--id-registry` is only for projects with an [id registry](tooling.md). Start the tool again after you build the model.

| Tool | What it does |
|---|---|
| `list_model` | lists the classes, views and fields |
| `validate_model` | checks the model without a database and returns the error code when it is not valid |
| `next_field_number` | suggests the next free `[SpoField]` number of a class, with its base classes and the retired numbers in mind |
| `new_entity_id` | suggests a new class id and checks it against the model and the registry |

The last two only suggest; nothing is written to your project.

**The tool loads and runs your assembly.** Point it only at a project you trust.

## SQL for development (SQLite)

| Tool | Argument at start | What it does |
|---|---|---|
| `query_sql` | `--linq-query`, a static method that takes an `ISpoObjectSpace` and returns the query | shows the SQL and the parameters, without a connection |
| `migration_preview` | `--migration-snapshot`, a committed snapshot | shows the SQL of the next [migration](migrations.md) and what is refused; writes nothing |
| `read_only_query` | `--development-sqlite`, an existing database file | runs one `SELECT`, at most 100 rows |

`read_only_query` opens the file read-only and reads only mapped columns that are not protected. Models with tenants, companies or access rules, views,
generated columns and internal tables are refused. Use a development database: **what the tool reads is given to the client, and the client may send it
to a service on the internet.**

## Limits

- The SQL tools know SQLite only; there is no counterpart for PostgreSQL and SQL Server yet.
- There is no MCP server for a running application.
