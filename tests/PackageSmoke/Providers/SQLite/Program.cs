using Frelis.SPO.Provider.SQLite;
using Microsoft.Data.Sqlite;
using PackageProviders;

var path = Path.Combine(Path.GetTempPath(), $"spo-package-{Guid.NewGuid():N}.db");
try
{
    var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
    await ProviderSmoke.VerifyAsync(new SqliteProvider(), connectionString, verifyTranslations: true);
}
finally
{
    File.Delete(path);
}
