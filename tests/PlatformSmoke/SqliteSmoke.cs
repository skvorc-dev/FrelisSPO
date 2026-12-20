using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Tests.PlatformSmoke;

internal static class SqliteSmoke
{
    internal static async Task<string> RunAsync(string databasePath)
    {
        var step = "create schema";
        try
        {
            var connection = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
            var model = new SpoModelBuilder().AddModule<SmokeModule>()
                .UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(new SqliteProvider());
            await using (var writer = model.OpenObjectSpace(connection))
            {
                step = "save rows";
                var alpha = writer.CreateObject<SmokeRow>(1);
                (alpha.Name, alpha.Score) = ("alpha", 10);
                var beta = writer.CreateObject<SmokeRow>(2);
                (beta.Name, beta.Score) = ("beta", 20);
                var gamma = writer.CreateObject<SmokeRow>(3);
                (gamma.Name, gamma.Score) = ("gamma", 30);
                await writer.CommitChangesAsync();
            }

            IReadOnlyList<SmokeProjection> projection;
            int pageScore;
            await using (var reader = model.OpenObjectSpace(connection))
            {
                var ordered = reader.Query<SmokeRow>().Where(row => row.Score >= 20).OrderBy(row => row.Score);
                step = "LINQ projection";
                projection = await ordered.Select(row => new SmokeProjection(row.Name, row.Score)).ToListAsync();
                Require(projection is [{ Name: "beta", Score: 20 }, { Name: "gamma", Score: 30 }]);

                step = "second page";
                var page = await ordered.ToPageAsync(page: 2, size: 1);
                Require(page.TotalCount == 2 && page.Items is [{ Id: 3 }]);
                pageScore = page.Items[0].Score;

                step = "update and delete";
                var beta = await reader.GetObjectByKeyAsync<SmokeRow>(2) ?? throw new InvalidOperationException("Missing row 2.");
                var alpha = await reader.GetObjectByKeyAsync<SmokeRow>(1) ?? throw new InvalidOperationException("Missing row 1.");
                beta.Score = 25;
                reader.Delete(alpha);
                await reader.CommitChangesAsync();
            }

            step = "read committed changes";
            await using var verify = model.OpenObjectSpace(connection);
            var remaining = await verify.Query<SmokeRow>().OrderBy(row => row.Id).ToListAsync();
            Require(remaining is [{ Id: 2, Score: 25 }, { Id: 3, Score: 30 }]);
            var snapshot = string.Create(CultureInfo.InvariantCulture,
                $"{projection[0].Name}:{projection[0].Score}|{projection[1].Name}:{projection[1].Score}|{pageScore}|{remaining[0].Id}:{remaining[0].Score}|{remaining[1].Id}:{remaining[1].Score}");
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot)));
        }
        catch (Exception failure)
        {
            throw new InvalidOperationException($"SQLite smoke failed at {step}: {failure.Message}", failure);
        }
    }

    private static void Require(bool matches)
    {
        if (!matches)
            throw new InvalidOperationException("The committed data did not match the fixture.");
    }
}
