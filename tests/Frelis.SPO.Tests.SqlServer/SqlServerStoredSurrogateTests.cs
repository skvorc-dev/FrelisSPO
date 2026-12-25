using System.Text;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>Surrogates without a pair that another program stored (SPO refuses to write one): how they are read and how they are found.</summary>
public sealed class SqlServerStoredSurrogateTests(SqlServerFixture fixture) : ConformanceTests(fixture), IClassFixture<SqlServerFixture>
{
    private const string Page = "shipping-sqlite-apps.md";

    // The text as SQL writes it, the text it is, and whether it holds a surrogate without its pair.
    private static readonly (string Sql, string Text, bool Lone)[] Rows =
    [
        ("N'plain'", "plain", false),
        ("N''", "", false),
        ("N'a' + NCHAR(65533) + N'b'", "a\ufffdb", false),
        ("N'a' + NCHAR(55357) + NCHAR(56832) + N'b'", "a\ud83d\ude00b", false),
        ("NCHAR(55357) + NCHAR(56832)", "\ud83d\ude00", false),
        ("N'a' + NCHAR(55296) + N'b'", "a\ud800b", true),
        ("N'a' + NCHAR(56319)", "a\udbff", true),
        ("NCHAR(56320) + N'b'", "\udc00b", true),
        ("N'a' + NCHAR(57343) + N'b'", "a\udfffb", true),
        ("NCHAR(55296) + NCHAR(55357) + NCHAR(56832)", "\ud800\ud83d\ude00", true),
        ("NCHAR(55357) + NCHAR(56832) + NCHAR(56832)", "\ud83d\ude00\ude00", true),
    ];

    [ConformanceFact]
    public void ALoneSurrogateStoredByAnotherProgramIsFoundByTheStatementOfTheDocs()
    {
        var model = new SpoModelBuilder().AddModule<ValueRoundTripForeignModule>().Build(NewProvider());
        using (var space = Open(model))
        {
            for (var i = 0; i < Rows.Length; i++)
                space.CreateObject<VrtForeign>().Number = i;
            space.CommitChanges();
        }

        var database = (SqlServerDatabase)Db;
        for (var i = 0; i < Rows.Length; i++)
            SqlServerDatabase.Execute(database.ConnectionString,
                $"UPDATE [{database.Schema}].[VrtForeign] SET [Short] = {Rows[i].Sql}, [Long] = {Rows[i].Sql} WHERE [Number] = {i}");

        var lone = Enumerable.Range(0, Rows.Length).Where(i => Rows[i].Lone).ToList();
        Assert.Equal(lone, Found(database, "Short"));
        Assert.Equal(lone, Found(database, "Long"));

        using var check = Open(model);
        var read = check.Query<VrtForeign>().OrderBy(x => x.Number).ToList();
        for (var i = 0; i < Rows.Length; i++)
        {
            Assert.Equal(Rows[i].Text, read[i].Long);
            // The driver's decoder, not SPO: a bounded column arrives with U+FFFD for each surrogate without its pair.
            Assert.Equal(Encoding.Unicode.GetString(Encoding.Unicode.GetBytes(Rows[i].Text)), read[i].Short);
        }
    }

    // The statement is taken from the documentation page, so what the page says is what was proved.
    private static List<int> Found(SqlServerDatabase database, string column)
    {
        var page = File.ReadAllText(Path.Combine(RepositoryRoot(), "site", Page)).ReplaceLineEndings("\n");
        var start = page.IndexOf("```sql\nDECLARE @high", StringComparison.Ordinal) + "```sql\n".Length;
        var statement = page[start..page.IndexOf("\n```", start, StringComparison.Ordinal)]
            .Replace("SELECT *", "SELECT [Number]", StringComparison.Ordinal)
            .Replace("[YourSchema].[YourTable]", $"[{database.Schema}].[VrtForeign]", StringComparison.Ordinal)
            .Replace("[YourColumn]", $"[{column}]", StringComparison.Ordinal);
        using var connection = new SqlConnection(database.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = statement;
        using var reader = command.ExecuteReader();
        var found = new List<int>();
        while (reader.Read())
            found.Add(reader.GetInt32(0));
        found.Sort();
        return found;
    }

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "FrankenSPO.slnx")))
            folder = folder.Parent;
        return folder!.FullName; // Safe: the tests run from a build folder inside the repository.
    }
}
