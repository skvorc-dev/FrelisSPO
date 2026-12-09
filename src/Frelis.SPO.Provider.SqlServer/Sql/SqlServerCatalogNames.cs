using System.Data;
using Microsoft.Data.SqlClient;

namespace Frelis.SPO.Provider.SqlServer.Sql;

/// <summary>Reads bound object names with the same width as the SQL Server catalog's sysname columns.</summary>
internal static class SqlServerCatalogNames
{
    // The default OPENJSON schema exposes [value] as nvarchar(max). Passing that through a catalog join or sort can inflate the grant.
    public static string Read(string marker) => $"SELECT [value] FROM OPENJSON({marker}) WITH ([value] nvarchar({SqlServerDialect.IdentifierLimit}) '$')";

    public static SqlParameter Bind(string marker, string json) => new(marker, SqlDbType.NVarChar, json.Length <= 4_000 ? 4_000 : -1)
    {
        Value = json,
    };
}
