using System.Diagnostics;
using System.Text;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// Generated users and row rules over generated data: what each way into the data shows and changes is compared with a plain function written from
/// the documented rules (site/security.md, security-seams.md, tenant-mode.md, company-mode.md). The fixed cases are in SecurityIsolationMatrixTests
/// and SecurityMeetingPointTests. SPO_SECURITY_SEEDS=first-last runs other seeds than the committed ones.
/// </summary>
public abstract class SecurityModelTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int UsersPerWorld = 5;

    private readonly ProviderFixture fixture = fixture;

    [ConformanceTheory]
    [InlineData(1UL, false)]
    [InlineData(2UL, false)]
    [InlineData(3UL, true)]
    public async Task TheAnswerIsTheSameOverEveryWayIn(ulong seed, bool remote)
    {
        var range = Environment.GetEnvironmentVariable("SPO_SECURITY_SEEDS")?.Split('-');
        if (range is null)
        {
            await RunAsync(seed, remote);
            return;
        }
        // One row of the theory runs the whole range.
        if (seed != 1)
            return;
        var minutes = Stopwatch.StartNew();
        var reports = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var done = 0UL;
        for (var s = ulong.Parse(range[0], System.Globalization.CultureInfo.InvariantCulture);
            s <= ulong.Parse(range[1], System.Globalization.CultureInfo.InvariantCulture) && minutes.Elapsed < TimeSpan.FromMinutes(14) && reports.Count < 12; s++)
        {
            foreach (var mode in new[] { false, true })
            {
                try
                {
                    await RunAsync(s, mode);
                }
                catch (Xunit.Sdk.XunitException e)
                {
                    var key = (mode ? "remote " : "local ") + e.Message.Split('\n').First(l => l.StartsWith("way: ", StringComparison.Ordinal)).Split(':')[1].Trim().Split(' ')[0];
                    if (seen.Add(key))
                        reports.Add(e.Message);
                }
            }
            done = s;
        }
        Assert.True(reports.Count == 0, $"seeds up to {done} in {minutes.Elapsed}\n{string.Join("\n\n", reports)}");
    }

    private async Task RunAsync(ulong seed, bool remote)
    {
        var random = new SmRandom(seed);
        var data = SmGenerator.Data(random, itemsPerCompany: 30);
        var users = Enumerable.Range(0, UsersPerWorld).Select(i => SmGenerator.User(random, i)).ToList();
        var views = new SmRandom((seed * 7919) + 1);
        users = [.. users.Select(u => SmGenerator.WithViewGrants(views, u, openSources: false))];
        // One more user who may read every row of the view's sources, so that the view has rows to show.
        users.Add(SmGenerator.WithViewGrants(views, SmGenerator.User(views, UsersPerWorld), openSources: true));
        // A client of the middle tier holds the same roles in every company.
        if (remote)
            users = [.. users.Where(u => u.Uniform)];
        await using var world = await SmWorld.CreateAsync(fixture.CreateDatabase(), data, users, remote);
        // The users share one data layer, so a plan or a result kept for one of them is there for the next; then the first ones again.
        var turns = users.Select((u, i) => (User: u, Number: i, Writes: false))
            .Concat(users.Take(3).Select((u, i) => (User: u, Number: i, Writes: false)))
            .Concat(users.Select((u, i) => (User: u, Number: i, Writes: true)));
        foreach (var (user, number, writes) in turns)
        {
            var before = world.Data with { Items = [.. world.Data.Items] };
            var waySeed = (seed * 1009) + (ulong)number + (writes ? 500UL : 0);
            var problems = await TryAsync(world, user, remote, writes, waySeed);
            if (problems.Count > 0)
                Assert.Fail(await ReportAsync(seed, number, before, user, remote, writes, waySeed, problems));
        }
    }

    private static async Task<List<string>> TryAsync(SmWorld world, SmUser user, bool remote, bool writes, ulong waySeed)
    {
        try
        {
            using var space = await world.OpenAsync(user, remote);
            var ways = new SmWays(world, user, space, remote, new SmRandom(waySeed));
            return writes ? await ways.WritesAsync() : await ways.ReadsAsync();
        }
        catch (Exception e)
        {
            return [$"harness: {e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")} {e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("SecurityModel", StringComparison.Ordinal))?.Trim()}"];
        }
    }

    // ---- shortening ----

    private static string Way(string problem) => problem.Split(':')[0];

    private async Task<string> ReportAsync(ulong seed, int number, SmData data, SmUser user, bool remote, bool writes, ulong waySeed, List<string> problems)
    {
        var way = Way(problems[0]);
        var budget = Stopwatch.StartNew();
        async Task<string?> Fails(SmData d, SmUser u)
        {
            await using var world = await SmWorld.CreateAsync(fixture.CreateDatabase(), d, [u], remote);
            return (await TryAsync(world, u, remote, writes, waySeed)).FirstOrDefault(p => Way(p) == way);
        }
        var shortest = await Fails(data, user);
        if (shortest is not null)
        {
            // Rules first: drop one, or put a part of a criterion for the whole.
            for (var changed = true; changed && budget.Elapsed < TimeSpan.FromSeconds(40);)
            {
                changed = false;
                foreach (var candidate in Simpler(user))
                {
                    if (budget.Elapsed > TimeSpan.FromSeconds(40))
                        break;
                    if (await Fails(data, candidate) is { } still)
                    {
                        (user, shortest, changed) = (candidate, still, true);
                        break;
                    }
                }
            }
            for (var size = data.Items.Count / 2; size > 0 && budget.Elapsed < TimeSpan.FromSeconds(90); size /= 2)
            {
                for (var start = 0; start < data.Items.Count && budget.Elapsed < TimeSpan.FromSeconds(90);)
                {
                    var fewer = data with { Items = [.. data.Items.Take(start), .. data.Items.Skip(start + size)] };
                    if (fewer.Items.Count > 0 && await Fails(fewer, user) is { } still)
                        (data, shortest) = (fewer, still);
                    else
                        start += size;
                }
            }
        }

        var text = new StringBuilder().AppendLine();
        text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"seed: {seed} user number: {number} {(remote ? "remote" : "local")} {(writes ? "writes" : "reads")} way seed {waySeed}");
        text.AppendLine("way: " + (shortest ?? problems[0] + " (not reproduced alone)"));
        text.AppendLine("first run: " + string.Join(" | ", problems.Take(6)));
        text.AppendLine(System.Globalization.CultureInfo.InvariantCulture,
            $"user: {user.UserId} tenant {user.Tenant} allowed [{string.Join(",", user.Allowed)}] active [{string.Join(",", user.Active)}] current {user.Current} uniform {user.Uniform}");
        foreach (var (company, roles) in user.Roles.OrderBy(p => p.Key))
            foreach (var role in roles)
                text.AppendLine(System.Globalization.CultureInfo.InvariantCulture,
                    $"  company {company} role {role.Name} secret r={role.SecretRead} w={role.SecretWrite}: {string.Join("; ", role.Rules.Select(r => $"{r.Class} {r.Operations} {r.Where?.ToString() ?? (r.FolderKind is { } k ? "kind==" + k : "all")}"))}");
        if (shortest is not null)
            foreach (var row in data.Items.Take(8))
                text.AppendLine(System.Globalization.CultureInfo.InvariantCulture,
                    $"  row {row.Name} t{row.Tenant} c{row.Company} special={row.Special} deleted={row.Deleted} amount={row.Amount} level={row.Level} note={row.Note ?? "null"} owner={row.Owner ?? "null"} category={(row.Category is { } c ? $"{c.Region ?? "null"}/{c.Rank}" : "null")} folder={(row.Folder is { } f ? $"{f.Title}/kind {f.Kind}" : "null")} secret={row.Secret}");
        text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"rows left: {data.Items.Count}");
        return text.ToString();
    }

    private static IEnumerable<SmUser> Simpler(SmUser user)
    {
        var roles = user.Roles.Values.SelectMany(r => r).DistinctBy(r => r.Name).ToList();
        SmUser With(SmRole old, SmRole? replacement) => user with
        {
            Roles = user.Roles.ToDictionary(p => p.Key, p => (IReadOnlyList<SmRole>)[.. p.Value.Select(r => r.Name == old.Name ? replacement : r).OfType<SmRole>()]),
        };
        foreach (var role in roles)
        {
            if (roles.Count > 1)
                yield return With(role, null);
            for (var i = 0; i < role.Rules.Count; i++)
            {
                yield return With(role, role with { Rules = [.. role.Rules.Where((_, k) => k != i)] });
                var rule = role.Rules[i];
                IEnumerable<SmCriterion> parts = rule.Where switch
                {
                    SmCriterion.And a => [a.Left, a.Right],
                    SmCriterion.Or o => [o.Left, o.Right],
                    SmCriterion.Not n => [n.Inner],
                    _ => [],
                };
                foreach (var part in parts)
                    yield return With(role, role with { Rules = [.. role.Rules.Select((r, k) => k == i ? rule with { Where = part } : r)] });
            }
            if (role.SecretRead)
                yield return With(role, role with { SecretRead = false });
        }
        foreach (var company in user.Active.Where(c => c != user.Current))
            yield return user with { Active = [.. user.Active.Where(c => c != company)] };
    }
}
