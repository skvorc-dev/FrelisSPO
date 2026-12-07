using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>Raw wire requests and checks for the remote isolation, hostile and allowlist tests (card P1.F26.12b).</summary>
internal static class RemoteWire
{
    /// <summary>Text that no error body may contain: SQL keywords, the request log's table, and the names of the test models' classes and members.</summary>
    private static readonly string[] Forbidden =
    [
        "SELECT", "INSERT", "UPDATE ", "DELETE ", " FROM ", " WHERE ", "spo_requests", "constraint", "Exception", "   at ",
        "IxDoc", "IxTag", "IxNote", "RcFolder", "RcPage", "RcFile", "RcImage", "RcTag", "RcSecret", "HwDocument", "\"Name\"", "\"Amount\"",
    ];

    public static int Field(EntityMetadata entity, string member) => entity.Properties.First(p => p.ClrName == member).Number;

    public static string Read(SpoRemoteRead read) => Encoding.UTF8.GetString(SpoWireJson.Write(read, SpoWireJsonContext.Default.SpoRemoteRead));

    public static string Query(SpoRemoteQuery query) => Read(new SpoRemoteQueryRead { Query = query });

    public static string Scalar(SpoRemoteQuery query) => Encoding.UTF8.GetString(SpoWireJson.Write(new SpoRemoteScalar { Query = query }, SpoWireJsonContext.Default.SpoRemoteScalar));

    public static string Commit(params SpoRemoteChange[] entries) => Commit(Guid.CreateVersion7(), entries);

    public static string Commit(Guid requestId, params SpoRemoteChange[] entries) =>
        Encoding.UTF8.GetString(SpoWireJson.Write(new SpoChangeSet { RequestId = requestId, Entries = entries }, SpoWireJsonContext.Default.SpoChangeSet));

    public static JsonElement Filter(SpoFilter filter)
    {
        using var document = JsonDocument.Parse(filter.ToJson());
        return document.RootElement.Clone();
    }

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static SpoRemoteRows Rows(string body) => SpoWireJson.Read(Encoding.UTF8.GetBytes(body), SpoWireJsonContext.Default.SpoRemoteRows);

    public static object? ScalarValue(string body, Type type) =>
        SpoWireJson.Read(Encoding.UTF8.GetBytes(body), SpoWireJsonContext.Default.SpoRemoteScalarAnswer).Value.ToClr(SpoWireType.Of(type));

    public static object? Value(SpoRemoteRow row, int field, Type type) => row.Fields.Where(f => f.Number == field).Select(f => f.Value.ToClr(SpoWireType.Of(type))).FirstOrDefault();

    /// <summary>Sends a commit with its request id in the header as a client does.</summary>
    public static Task<(int Status, SpoWireError? Error, string Body)> SendCommitAsync(RemoteServer server, ISpoExecutionContext? context, params SpoRemoteChange[] entries)
    {
        var id = Guid.CreateVersion7();
        return server.SendAsync(SpoWireProtocol.CommitRoute, Commit(id, entries), context, id);
    }

    /// <summary>A successful answer: status 200, and nothing of another tenant or company in it.</summary>
    public static string Ok((int Status, SpoWireError? Error, string Body) answer, Action<string> noLeak)
    {
        Assert.True(answer.Status == 200, $"{answer.Status} {answer.Error?.Code} {answer.Body}");
        noLeak(answer.Body);
        return answer.Body;
    }

    /// <summary>
    /// A typed refusal: a client error status, one of the expected codes, an envelope without SQL, table, class or member names, and nothing of another
    /// tenant or company.
    /// </summary>
    public static SpoWireError Refused((int Status, SpoWireError? Error, string Body) answer, Action<string>? noLeak, params string[] codes) =>
        RefusedAt("", answer, noLeak, codes);

    /// <summary>As <see cref="Refused"/>, naming the case in a failure.</summary>
    public static SpoWireError RefusedAt(string where, (int Status, SpoWireError? Error, string Body) answer, Action<string>? noLeak, params string[] codes)
    {
        Assert.True(answer.Status is >= 400 and < 500, $"{where}: expected a refusal ({string.Join('|', codes)}), got {answer.Status} {answer.Body}");
        Assert.NotNull(answer.Error);
        Assert.True(codes.Contains(answer.Error!.Code), $"{where}: expected {string.Join('|', codes)}, got {answer.Status} {answer.Body}");
        foreach (var text in Forbidden)
            Assert.DoesNotContain(text, answer.Body, StringComparison.OrdinalIgnoreCase);
        noLeak?.Invoke(answer.Body);
        return answer.Error;
    }
}
