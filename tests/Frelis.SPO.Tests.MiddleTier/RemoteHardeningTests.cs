using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.MiddleTier.Operations;
using Frelis.SPO.MiddleTier.Pipeline;
using Xunit;

namespace Frelis.SPO.Tests.MiddleTier;

/// <summary>A trace that keeps the SQL of every statement, for command counts and the shape of a statement.</summary>
internal sealed class StatementTrace : ISpoTrace
{
    private readonly ConcurrentQueue<string> statements = new();

    public bool IsActive => true;

    public IReadOnlyList<string> Statements => [.. statements];

    public int Selects => statements.Count(static s => s.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase));

    public void Clear() => statements.Clear();

    public void CommandStart(SpoTraceCommand command) => statements.Enqueue(command.Sql);

    public void FirstRow(SpoTraceCommand command)
    {
    }

    public void CommandFinish(SpoTraceCommand command)
    {
    }

    public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception)
    {
    }

    public void Message(SpoTraceEvent id, string message)
    {
    }
}

/// <summary>Keeps the log entries of the pipeline's category.</summary>
internal sealed class CollectingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(CollectingLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (category == RemotePipeline.LogCategory)
                provider.Entries.Enqueue((logLevel, exception, formatter(state, exception)));
        }
    }
}

/// <summary>
/// Card P1.F26.19, from the security review of 2026-11-24: the row budget of an answer, the error envelope for every failure, the edges of a request
/// (authentication on every path, wire values, change-set fields, filter literals, collection nesting, the look-ahead row) and the order of a remote
/// query. Each case is the hostile one.
/// </summary>
public sealed class RemoteHardeningTests
{
    private static readonly Guid CompanyA = Guid.Parse("01a9b6c0-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantA = Guid.Parse("01a9b6c0-0000-7000-8000-0000000000a2");

    // Text an answer must never carry: names the exceptions below hold, CLR and SQL words, a stack trace's frame.
    private static readonly string[] Leaks = ["secret_table", "secret_column", "secret value", "Exception", "Frelis.", "SELECT", " at ", "stack"];

    private static string Read(SpoRemoteRead read) => TestServerHost.Json(read, SpoWireJsonContext.Default.SpoRemoteRead);

    private static string Scalar(SpoRemoteQuery query) => TestServerHost.Json(new SpoRemoteScalar { Query = query }, SpoWireJsonContext.Default.SpoRemoteScalar);

    private static async Task<(Guid Big, Guid Small)> SeedSalesAsync(TestServerHost host)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpoObjectSpace>();
        var big = space.CreateObject<MtSale>();
        big.Name = "big";
        for (var i = 0; i < 20; i++)
            space.CreateObject<MtSaleLine>().Sale = big;
        var small = space.CreateObject<MtSale>();
        small.Name = "small";
        for (var i = 0; i < 4; i++)
            space.CreateObject<MtSaleLine>().Sale = small;
        await space.CommitChangesAsync();
        return (big.Id, small.Id);
    }

    // A log line names types and stack frames, so only the data is banned there.
    private static void AssertNoData(string logged)
    {
        foreach (var data in new[] { "secret_table", "secret_column", "secret value", "SELECT" })
            Assert.DoesNotContain(data, logged, StringComparison.Ordinal);
    }

    private static void AssertNoLeak(string body)
    {
        foreach (var leak in Leaks)
            Assert.DoesNotContain(leak, body, StringComparison.Ordinal);
    }

    // ---- One row budget per answer ----

    [Fact]
    public async Task ALoadOrIncludePastTheRowBudgetIsTheLimitErrorNeverAShortList()
    {
        var trace = new StatementTrace();
        await using var host = await TestServerHost.StartAsync(o =>
        {
            o.Expose<MtInvoice>().Expose<MtSale>().Expose<MtSaleLine>().MaxPageSize = 5;
        }, definition: MiddleTierModel.Definition(trace: trace));
        var (big, small) = await SeedSalesAsync(host);

        // 20 lines against a budget of 5: a load and an include are refused whole, and the lines are read with one row past the budget.
        trace.Clear();
        var load = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteLoad { Entity = MiddleTierModel.SaleId, Association = "Lines", OwnerKeys = [SpoWireValue.From(big)] })));
        Assert.Equal((400, "SPO1210", "MaxPageSize"), (load.Status, load.Error?.Code, load.Error?.Limit));
        Assert.Contains("LIMIT", Assert.Single(trace.Statements, s => s.Contains("MtSaleLine", StringComparison.Ordinal)), StringComparison.Ordinal);
        var bigName = FilterOf(SpoFilter.FromLambda<MtSale>(s => s.Name == "big"));
        var include = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead
        {
            Query = new SpoRemoteQuery { Entity = MiddleTierModel.SaleId, Filter = bigName, Include = [["Lines"]] },
        })));
        Assert.Equal((400, "SPO1210", "MaxPageSize"), (include.Status, include.Error?.Code, include.Error?.Limit));

        // Within the budget: the 4 lines of the small sale load whole, and its row plus its 4 lines are exactly 5.
        var smallLoad = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteLoad { Entity = MiddleTierModel.SaleId, Association = "Lines", OwnerKeys = [SpoWireValue.From(small)] })));
        Assert.Equal(200, smallLoad.Status);
        Assert.Equal(4, Rows(smallLoad.Body).Rows.Count);
        var smallName = FilterOf(SpoFilter.FromLambda<MtSale>(s => s.Name == "small"));
        var withLines = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead
        {
            Query = new SpoRemoteQuery { Entity = MiddleTierModel.SaleId, Filter = smallName, Include = [["Lines"]] },
        })));
        Assert.Equal(200, withLines.Status);
        var rows = Rows(withLines.Body);
        Assert.Equal((1, 4), (rows.Rows.Count, Assert.Single(rows.Included!).Rows.Count));

        // The two sales and their 24 lines: past the budget whichever way they are asked for.
        var both = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteLoad
        {
            Entity = MiddleTierModel.SaleId, Association = "Lines", OwnerKeys = [SpoWireValue.From(small), SpoWireValue.From(big)],
        })));
        Assert.Equal((400, "SPO1210"), (both.Status, both.Error?.Code));
    }

    [Fact]
    public async Task AQueryMayAskForTheLookAheadRowAndNoMore()
    {
        await using var host = await TestServerHost.StartAsync(o => o.MaxPageSize = 2);
        await SeedSalesAsync(host);
        var sales = new SpoRemoteQuery { Entity = MiddleTierModel.SaleLineId, Sort = [new SpoRemoteSort { Path = [1] }] };

        var ahead = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead { Query = sales with { Take = 3 } })));
        Assert.Equal(200, ahead.Status);
        Assert.Equal(3, Rows(ahead.Body).Rows.Count);
        var past = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead { Query = sales with { Take = 4 } })));
        Assert.Equal((400, "SPO1210", "MaxPageSize"), (past.Status, past.Error?.Code, past.Error?.Limit));
        // No page size: the budget itself, and 24 lines are more.
        var unpaged = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead { Query = sales })));
        Assert.Equal((400, "SPO1210", "MaxPageSize"), (unpaged.Status, unpaged.Error?.Code, unpaged.Error?.Limit));
    }

    // ---- Company mode: the company column with the rows ----

    [Fact]
    public async Task ACompanyModeAnswerReadsTheCompaniesOfItsRowsWithoutAStatementPerRow()
    {
        var trace = new StatementTrace();
        await using var host = await TestServerHost.StartAsync(o => o.Expose<MtLedger>().Expose<MtLedgerEntry>().Expose<MtCountry>(SpoRemoteAccess.Read),
            definition: MiddleTierModel.CompanyDefinition(trace));
        var company = CompanyA.ToString();

        // A commit whose server hook creates 50 rows: each comes back as a created row with its company.
        var set = new SpoChangeSet
        {
            RequestId = Guid.CreateVersion7(),
            Entries = [new SpoChangeInsert { Entity = MiddleTierModel.LedgerId, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [new SpoWireField(1, SpoWireValue.From("spawn:50"))] }],
        };
        trace.Clear();
        var commit = await host.SendAsync(WithCompany(host.Request(SpoWireProtocol.CommitRoute, TestServerHost.Json(set, SpoWireJsonContext.Default.SpoChangeSet), companies: company)));
        Assert.True(commit.Status == 200, $"{commit.Status} {commit.Error?.Code}");
        var answer = SpoWireJson.Read(Encoding.UTF8.GetBytes(commit.Body), SpoWireJsonContext.Default.SpoRemoteCommitAnswer);
        Assert.Equal(50, answer.Created!.Count);
        Assert.All(answer.Created, row => Assert.Equal(CompanyA, row.Company));
        var commitSelects = trace.Selects;
        Assert.True(commitSelects < 10, $"{commitSelects} selects for a commit answer of 50 created rows");

        // A read of the 50 rows: the rows, then their companies together.
        trace.Clear();
        var read = await host.SendAsync(WithCompany(host.Request(SpoWireProtocol.ReadRoute,
            Read(new SpoRemoteQueryRead { Query = new SpoRemoteQuery { Entity = MiddleTierModel.LedgerEntryId, Take = 100 } }), companies: company)));
        Assert.True(read.Status == 200, $"{read.Status} {read.Error?.Code}");
        var rows = Rows(read.Body).Rows;
        Assert.Equal(50, rows.Count);
        Assert.All(rows, row => Assert.Equal(CompanyA, row.Company));
        Assert.True(trace.Selects <= 3, $"{trace.Selects} selects for a 50-row answer: {string.Join(" | ", trace.Statements)}");
    }

    [Fact]
    public async Task ARemoteQuerySendsAnOrderOnlyForASortOrASkip()
    {
        var trace = new StatementTrace();
        await using var host = await TestServerHost.StartAsync(o => o.Expose<MtLedger>().Expose<MtLedgerEntry>().Expose<MtCountry>(SpoRemoteAccess.Read),
            definition: MiddleTierModel.CompanyDefinition(trace));
        async Task<string> QuerySql(SpoRemoteQuery query)
        {
            trace.Clear();
            var (status, error, _) = await host.SendAsync(WithCompany(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead { Query = query }), companies: CompanyA.ToString())));
            Assert.True(status == 200, $"{status} {error?.Code}");
            return Assert.Single(trace.Statements, s => s.Contains("country", StringComparison.OrdinalIgnoreCase));
        }
        var countries = new SpoRemoteQuery { Entity = MiddleTierModel.CountryId };

        // D-170: a plain list, First's Take = 1 and an unpaged read send no ORDER BY.
        Assert.DoesNotContain("ORDER BY", await QuerySql(countries), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ORDER BY", await QuerySql(countries with { Take = 1 }), StringComparison.OrdinalIgnoreCase);
        // A sort or a skip orders, with the key behind it.
        Assert.Contains("ORDER BY", await QuerySql(countries with { Sort = [new SpoRemoteSort { Path = [1] }] }), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ORDER BY", await QuerySql(countries with { Skip = 1, Take = 5 }), StringComparison.OrdinalIgnoreCase);
    }

    // ---- The envelope for every failure ----

    public static TheoryData<string, string, int, string> Failures() => new()
    {
        { "read", "nul", 400, SpoValueException.TextContainsNulCode },
        { "read", "too-long", 400, SpoValueException.ValueTooLongCode },
        { "commit", "provider-range", 400, "SPO1262" },
        { "read", "mistyped-reference", 409, SpoObjectSpaceException.ReferenceTypeMismatch },
        { "read", "transient", 503, SpoTransientException.ErrorCode },
        { "read", "not-company-owned", 403, SpoObjectSpaceException.NotCompanyOwned },
        { "read", "company-not-active", 403, SpoObjectSpaceException.CompanyNotActive },
        { "read", "no-tenant", 403, SpoExecutionContextException.TenantMissingCode },
        { "read", "no-company", 403, SpoExecutionContextException.CurrentCompanyMissingCode },
        { "read", "row-budget", 400, "SPO1210" },
        { "scalar", "overflow", 400, "SPO1226" },
        { "read", "overflow", 500, "SPO1225" },
        { "read", "anything", 500, "SPO1225" },
        { "commit", "anything", 500, "SPO1225" },
    };

    private static Exception FailureOf(string kind) => kind switch
    {
        "nul" => SpoValueException.TextContainsNul("secret_table", "secret_column"),
        "too-long" => SpoValueException.ValueTooLong("secret_table", "secret_column"),
        "provider-range" => SpoValueException.ProviderValueOutOfRange("secret_table", new InvalidOperationException("secret value")),
        "mistyped-reference" => new SpoObjectSpaceException(SpoObjectSpaceException.ReferenceTypeMismatch, "secret_table secret_column"),
        "transient" => new SpoTransientException(new InvalidOperationException("secret_table secret value")),
        "not-company-owned" => new SpoObjectSpaceException(SpoObjectSpaceException.NotCompanyOwned, "secret_table"),
        "company-not-active" => new SpoObjectSpaceException(SpoObjectSpaceException.CompanyNotActive, "secret_table"),
        "no-tenant" => new SpoExecutionContextException(SpoExecutionContextKind.TenantMissing),
        "no-company" => new SpoExecutionContextException(SpoExecutionContextKind.CurrentCompanyMissing),
        "row-budget" => new SpoServerRowLimitException(),
        "overflow" => new OverflowException("secret value"),
        _ => new InvalidOperationException("SELECT secret_column FROM secret_table WHERE x = 'secret value'"),
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task EveryFailureEndsAsAnEnvelopeWithItsCodeOnlyEvenWithExceptionDetailsOn(string route, string kind, int status, string code)
    {
        // Development: the host's developer exception page is on, so an exception that escaped the pipeline would show its details.
        await using var host = await TestServerHost.StartAsync(environment: "Development");
        var logs = new CollectingLoggerProvider();
        host.App.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        var failure = FailureOf(kind);
        host.Operations.Set(route switch { "scalar" => RemoteRoute.Scalar, "commit" => RemoteRoute.Commit, _ => RemoteRoute.Read }, (_, _) => throw failure);

        var body = route switch
        {
            "scalar" => Scalar(new SpoRemoteQuery { Entity = MiddleTierModel.InvoiceId, Terminal = SpoRemoteTerminal.Count }),
            "commit" => TestServerHost.Json(new SpoChangeSet { RequestId = Guid.CreateVersion7(), Entries = [] }, SpoWireJsonContext.Default.SpoChangeSet),
            _ => Read(new SpoRemoteGet { Entity = MiddleTierModel.InvoiceId, Key = SpoWireValue.From(Guid.CreateVersion7()) }),
        };
        var (actual, error, text) = await host.SendAsync(host.Request(route, body));

        Assert.Equal((status, code), (actual, error?.Code));
        AssertNoLeak(text);
        // The envelope has the code and at most safe fields: never a message.
        using var json = JsonDocument.Parse(text);
        Assert.DoesNotContain(json.RootElement.EnumerateObject(), p => p.Name is "message" or "detail" or "title" or "type");
        // Only the generic failure is logged, with the exception's type for the server's operators; never the exception or its message.
        if (status == 500)
        {
            var logged = Assert.Single(logs.Entries);
            Assert.Equal(LogLevel.Error, logged.Level);
            Assert.Null(logged.Exception);
            Assert.Contains(failure.GetType().FullName!, logged.Message, StringComparison.Ordinal);
            AssertNoData(logged.Message);
        }
        else
            Assert.Empty(logs.Entries);
    }

    [Fact]
    public async Task TheLogOfAGenericFailureNamesEveryInnerTypeAndTheCodeButNoMessage()
    {
        await using var host = await TestServerHost.StartAsync();
        var logs = new CollectingLoggerProvider();
        host.App.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        // As a provider reports a value: at the bottom of the chain, under Frelis SPO's own exception (card P1.INNER).
        var failure = new InvalidOperationException("outer secret value", new SpoTransientException(
            new FormatException("Truncated value: 'secret value'")));
        host.Operations.Set(RemoteRoute.Read, (_, _) => throw failure);

        var (status, error, text) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute,
            Read(new SpoRemoteGet { Entity = MiddleTierModel.InvoiceId, Key = SpoWireValue.From(Guid.CreateVersion7()) })));

        Assert.Equal((500, "SPO1225"), (status, error?.Code));
        AssertNoLeak(text);
        var logged = Assert.Single(logs.Entries);
        Assert.Null(logged.Exception);
        Assert.Contains("System.InvalidOperationException > Frelis.SPO.Abstractions.Exceptions.SpoTransientException > System.FormatException", logged.Message, StringComparison.Ordinal);
        Assert.Contains(SpoTransientException.ErrorCode, logged.Message, StringComparison.Ordinal);
        AssertNoData(logged.Message);
    }

    // ---- The context the model needs, before any ObjectSpace ----

    [Fact]
    public async Task ATenantModeIdentityWithoutATenantIsRefusedBeforeAnObjectSpace()
    {
        await using var host = await TestServerHost.StartAsync(o => o.Expose<MtInvoice>(), definition: MiddleTierModel.TenantDefinition());
        var get = Read(new SpoRemoteGet { Entity = MiddleTierModel.InvoiceId, Key = SpoWireValue.From(Guid.CreateVersion7()) });
        // An operation that would fail the test if it ran: the refusal comes first.
        var ran = false;
        host.Operations.Set(RemoteRoute.Read, (_, _) =>
        {
            ran = true;
            return ValueTask.FromResult("{\"rows\":[]}"u8.ToArray());
        });

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, get));
        Assert.Equal((403, SpoExecutionContextException.TenantMissingCode), (status, error?.Code));
        Assert.False(ran);
        var (withTenant, _, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, get, tenant: TenantA.ToString()));
        Assert.Equal(200, withTenant);
        Assert.True(ran);
    }

    [Fact]
    public async Task ACompanyModeRequestWithoutCompaniesIsRefusedBeforeAnObjectSpaceExceptTheSession()
    {
        await using var host = await TestServerHost.StartAsync(o => o.Expose<MtLedger>().Expose<MtLedgerEntry>().Expose<MtCountry>(SpoRemoteAccess.Read),
            definition: MiddleTierModel.CompanyDefinition());
        var read = Read(new SpoRemoteQueryRead { Query = new SpoRemoteQuery { Entity = MiddleTierModel.LedgerId, Take = 10 } });

        var (status, error, text) = await host.SendAsync(WithCompany(host.Request(SpoWireProtocol.ReadRoute, read)));
        Assert.Equal((403, SpoExecutionContextException.CurrentCompanyMissingCode), (status, error?.Code));
        AssertNoLeak(text);
        Assert.Equal(200, (await host.SendAsync(WithCompany(host.Request(SpoWireProtocol.SessionRoute)))).Status);
        Assert.Equal(200, (await host.SendAsync(WithCompany(host.Request(SpoWireProtocol.ReadRoute, read, companies: CompanyA.ToString())))).Status);
    }

    // ---- Authentication on every path ----

    [Theory]
    [InlineData("POST", "/spo/v1/read")]
    [InlineData("POST", "/spo/v1/unknown")]
    [InlineData("POST", "/spo/v2/read")]
    [InlineData("GET", "/spo/v1/read")]
    [InlineData("DELETE", "/spo/v1/commit")]
    [InlineData("GET", "/spo/deep/unknown/path")]
    [InlineData("GET", "/spo/")]
    public async Task AnUnauthenticatedRequestToAnyPathUnderTheBaseIs401(string method, string path)
    {
        await using var host = await TestServerHost.StartAsync();
        using var anonymous = new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        var (status, error, _) = await host.SendAsync(anonymous);
        Assert.Equal((401, "SPO1206"), (status, error?.Code));

        // With a user, an unknown path is still the typed 404.
        if (path.Contains("unknown", StringComparison.Ordinal) || path.Contains("v2", StringComparison.Ordinal))
        {
            using var signedIn = new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            signedIn.Headers.Add("Test-User", "u1");
            var known = await host.SendAsync(signedIn);
            Assert.Equal((404, "SPO1208"), (known.Status, known.Error?.Code));
            var reason = path == "/spo/v2/read" ? "spo.protocol-version.v2.v1" : null;
            Assert.Equal(reason, known.Error?.Reason);
        }
    }

    // ---- Request edges ----

    [Theory]
    [InlineData("""{"x":1}""")]
    [InlineData("""[1,2]""")]
    [InlineData("""[[[[[[[[[[1]]]]]]]]]]""")]
    public async Task AnObjectOrArrayWhereAValueBelongsIsMalformed(string value)
    {
        await using var host = await TestServerHost.StartAsync();
        // Valid messages first, then the placeholder value replaced by the hostile one.
        var set = new SpoChangeSet
        {
            RequestId = Guid.CreateVersion7(),
            Entries = [new SpoChangeInsert { Entity = MiddleTierModel.InvoiceId, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [new SpoWireField(1, SpoWireValue.From("PLACEHOLDER"))] }],
        };
        var insert = TestServerHost.Json(set, SpoWireJsonContext.Default.SpoChangeSet).Replace("\"PLACEHOLDER\"", value, StringComparison.Ordinal);
        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, insert));
        Assert.Equal((400, "SPO1200"), (status, error?.Code));

        var get = Read(new SpoRemoteGet { Entity = MiddleTierModel.InvoiceId, Key = SpoWireValue.From("PLACEHOLDER") }).Replace("\"PLACEHOLDER\"", value, StringComparison.Ordinal);
        (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, get));
        Assert.Equal((400, "SPO1200"), (status, error?.Code));
    }

    [Theory]
    [InlineData("\"a\\ud800b\"")]
    [InlineData("\"\\udc00\"")]
    public async Task ATextThatIsNotUnicodeIsRefusedAsAValueNeverAServerFault(string value)
    {
        await using var host = await TestServerHost.StartAsync();
        var get = Read(new SpoRemoteGet { Entity = MiddleTierModel.InvoiceId, Key = SpoWireValue.From("PLACEHOLDER") }).Replace("\"PLACEHOLDER\"", value, StringComparison.Ordinal);
        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, get));
        Assert.Equal((400, "SPO1317"), (status, error?.Code));

        // A complete pair passes the check: the request fails, if at all, for what it asks.
        (_, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute,
            Read(new SpoRemoteGet { Entity = MiddleTierModel.InvoiceId, Key = SpoWireValue.From("\ud83d\ude00") })));
        Assert.NotEqual("SPO1317", error?.Code);
    }

    [Fact]
    public async Task TheFieldsOfASoftDeleteCountAgainstTheLimit()
    {
        await using var host = await TestServerHost.StartAsync(o => o.MaxChangeSetFields = 2);
        var set = new SpoChangeSet
        {
            RequestId = Guid.CreateVersion7(),
            Entries = [new SpoChangeDelete
            {
                Entity = MiddleTierModel.OrderId, Key = SpoWireValue.From(Guid.CreateVersion7()), Version = 1,
                Fields = [.. Enumerable.Range(1, 3).Select(n => new SpoWireField(n, SpoWireValue.From("x")))],
            }],
        };
        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, TestServerHost.Json(set, SpoWireJsonContext.Default.SpoChangeSet)));
        Assert.Equal((400, "SPO1210", "MaxChangeSetFields"), (status, error?.Code, error?.Limit));
    }

    [Fact]
    public async Task FieldsPerChangeSetEntryAreLimited()
    {
        await using var host = await TestServerHost.StartAsync(o => o.MaxChangeSetFields = 2);
        SpoChangeSet Set(int fields) => new()
        {
            RequestId = Guid.CreateVersion7(),
            Entries = [new SpoChangeInsert
            {
                Entity = MiddleTierModel.OrderId, Key = SpoWireValue.From(Guid.CreateVersion7()),
                Fields = [.. Enumerable.Range(1, fields).Select(n => new SpoWireField(n, SpoWireValue.From("x")))],
            }],
        };
        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, TestServerHost.Json(Set(3), SpoWireJsonContext.Default.SpoChangeSet)));
        Assert.Equal((400, "SPO1210", "MaxChangeSetFields"), (status, error?.Code, error?.Limit));
        (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, TestServerHost.Json(Set(2), SpoWireJsonContext.Default.SpoChangeSet)));
        Assert.NotEqual("SPO1210", error?.Code);
    }

    [Fact]
    public async Task AFilterLiteralPastTheCapIsTheLimitError()
    {
        await using var host = await TestServerHost.StartAsync(o => o.MaxFilterLiteralLength = 4);
        async Task<(int, string?, string?)> Query(string number)
        {
            var read = Read(new SpoRemoteQueryRead { Query = new SpoRemoteQuery { Entity = MiddleTierModel.InvoiceId, Take = 5, Filter = FilterOf(SpoFilter.FromLambda<MtInvoice>(i => i.Number == number)) } });
            var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, read));
            return (status, error?.Code, error?.Limit);
        }
        Assert.Equal((400, "SPO1210", "MaxFilterLiteralLength"), await Query("ABCDE"));
        Assert.Equal(200, (await Query("ABCD")).Item1);
    }

    // ---- Card P1.F26.37: null elements and the bounds of the lists ----

    [Theory]
    [InlineData("include")]
    [InlineData("sort")]
    [InlineData("select")]
    public async Task ANullElementInAQueryListIsAMalformedBodyNeverAServerFault(string list)
    {
        await using var host = await TestServerHost.StartAsync(o => o.Expose<MtSale>().Expose<MtSaleLine>());
        var logs = new CollectingLoggerProvider();
        host.App.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        var body = Read(new SpoRemoteQueryRead { Query = new SpoRemoteQuery { Entity = MiddleTierModel.SaleId, Take = 1 } })
            .Replace("\"query\":{", $"\"query\":{{\"{list}\":[null],", StringComparison.Ordinal);
        Assert.Contains("[null]", body, StringComparison.Ordinal);

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, body));

        Assert.Equal((400, "SPO1200"), (status, error?.Code));
        Assert.DoesNotContain(logs.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task ANullEntryOfAChangeSetIsAMalformedBodyNeverAServerFault()
    {
        await using var host = await TestServerHost.StartAsync();
        var logs = new CollectingLoggerProvider();
        host.App.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        var empty = new SpoChangeSet { RequestId = Guid.CreateVersion7(), Entries = [] };
        var body = TestServerHost.Json(empty, SpoWireJsonContext.Default.SpoChangeSet).Replace("\"entries\":[]", "\"entries\":[null]", StringComparison.Ordinal);
        Assert.Contains("[null]", body, StringComparison.Ordinal);

        var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.CommitRoute, body));

        Assert.Equal((400, "SPO1200"), (status, error?.Code));
        Assert.DoesNotContain(logs.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task TheFixedListBoundsAnswerTheLimitBeforeTheAllowlistDoes()
    {
        // MtStranger is not exposed: an over-long list is still the limit (the same answer an exposed entity gets), a short one is the allowlist's.
        await using var host = await TestServerHost.StartAsync(o => o.Expose<MtInvoice>());
        async Task<(int, string?, string?)> Ask(SpoRemoteQuery query)
        {
            var (status, error, _) = await host.SendAsync(host.Request(SpoWireProtocol.ReadRoute, Read(new SpoRemoteQueryRead { Query = query })));
            return (status, error?.Code, error?.Limit);
        }
        var sale = new SpoRemoteQuery { Entity = MiddleTierModel.StrangerId, Take = 1 };
        Assert.Equal((400, "SPO1210", "MaxSortKeys"), await Ask(sale with { Sort = [.. Enumerable.Repeat(new SpoRemoteSort { Path = [1] }, PathCheck.MaxSortKeys + 1)] }));
        Assert.Equal((400, "SPO1210", "MaxIncludePaths"), await Ask(sale with { Include = [.. Enumerable.Repeat<IReadOnlyList<string>>(["Lines"], PathCheck.MaxIncludePaths + 1)] }));
        Assert.Equal((400, "SPO1210", "MaxSelectPaths"), await Ask(sale with { Select = [.. Enumerable.Repeat<IReadOnlyList<int>>([1], PathCheck.MaxSelectPaths + 1)] }));
        Assert.Equal(403, (await Ask(sale with { Sort = [new SpoRemoteSort { Path = [1] }] })).Item1);
    }

    private static HttpRequestMessage WithCompany(HttpRequestMessage request)
    {
        request.Headers.Add("Test-Company", CompanyA.ToString());
        return request;
    }

    private static SpoRemoteRows Rows(string body) => SpoWireJson.Read(Encoding.UTF8.GetBytes(body), SpoWireJsonContext.Default.SpoRemoteRows);

    private static JsonElement FilterOf(SpoFilter filter)
    {
        using var document = JsonDocument.Parse(filter.ToJson());
        return document.RootElement.Clone();
    }
}
