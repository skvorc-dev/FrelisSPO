using Frelis.SPO.Security;

namespace Frelis.SPO.Tests.Remote;

/// <summary>Data and users from a seed.</summary>
internal static class SmGenerator
{
    private static readonly string?[] Regions = ["n", "s", null];
    private static readonly string?[] Notes = ["a", "b", "ab", "", null];
    private static readonly string?[] Owners = ["u0", "u1", "u2", "U0", null];

    private static Guid Id(SmRandom random)
    {
        var bytes = new byte[16];
        for (var i = 0; i < 16; i++)
            bytes[i] = (byte)random.Next(256);
        bytes[7] = (byte)(0x70 | (bytes[7] & 0x0F));
        bytes[8] = (byte)(0x80 | (bytes[8] & 0x3F));
        return new Guid(bytes);
    }

    public static SmData Data(SmRandom random, int itemsPerCompany)
    {
        var categories = new List<SmCategoryRow>();
        var folders = new List<SmFolderRow>();
        var tags = new List<SmTagRow>();
        var items = new List<SmItemRow>();
        for (var tenant = 0; tenant < 2; tenant++)
        {
            var mine = Enumerable.Range(0, 4).Select(_ => new SmCategoryRow(Id(random), tenant, random.Pick(Regions), random.Next(4))).ToList();
            categories.AddRange(mine);
            for (var company = 0; company < 3; company++)
            {
                var shelf = Enumerable.Range(0, 4).Select(k => new SmFolderRow(Id(random), tenant, company, $"f{tenant}{company}{k}", random.Next(3))).ToList();
                var labels = Enumerable.Range(0, 3).Select(k => new SmTagRow(Id(random), tenant, company, $"t{tenant}{company}{k}")).ToList();
                folders.AddRange(shelf);
                tags.AddRange(labels);
                for (var i = 0; i < itemsPerCompany; i++)
                {
                    items.Add(new SmItemRow(Id(random), tenant, company, random.Chance(30), random.Chance(8), $"i{items.Count:d4}", random.Next(8),
                        random.Chance(30) ? null : random.Next(4), random.Pick(Notes), random.Pick(Owners),
                        random.Chance(25) ? null : random.Pick(mine), random.Chance(20) ? null : random.Pick(shelf), random.Next(8), 0,
                        [.. labels.Where(_ => random.Chance(20))]));
                }
            }
        }
        return new SmData(categories, folders, tags, items);
    }

    public static SmCriterion Criterion(SmRandom random, int depth)
    {
        if (depth > 0 && random.Chance(40))
        {
            return random.Next(3) switch
            {
                0 => new SmCriterion.And(Criterion(random, depth - 1), Criterion(random, depth - 1)),
                1 => new SmCriterion.Or(Criterion(random, depth - 1), Criterion(random, depth - 1)),
                _ => new SmCriterion.Not(Criterion(random, depth - 1)),
            };
        }
        var op = (SmOp)random.Next(6);
        var equal = random.Chance(60);
        return random.Next(6) switch
        {
            0 => new SmCriterion.Number(SmField.Amount, op, random.Next(8)),
            1 => new SmCriterion.Number(SmField.Level, op, random.Next(4)),
            2 => new SmCriterion.Number(SmField.Level, equal ? SmOp.Eq : SmOp.Ne, null),
            3 => new SmCriterion.Text(SmField.Note, equal, random.Pick(Notes)),
            4 => new SmCriterion.OwnerIsUser(equal),
            _ => new SmCriterion.NoCategory(equal),
        };
    }

    public static SmUser User(SmRandom random, int number)
    {
        var tenant = random.Next(2);
        var allowed = Enumerable.Range(0, 3).Where(_ => random.Chance(60)).ToList();
        if (allowed.Count == 0)
            allowed.Add(random.Next(3));
        var current = random.Pick(allowed);
        var active = allowed.Where(c => c == current || random.Chance(70)).ToList();
        var pool = Enumerable.Range(0, 1 + random.Next(3)).Select(k => Role(random, $"r{number}-{k}")).ToList();
        var uniform = random.Chance(60);
        var roles = allowed.ToDictionary(c => c, c => (IReadOnlyList<SmRole>)(uniform ? pool : [random.Pick(pool)]));
        return new SmUser($"u{random.Next(3)}", tenant, allowed, active, current, roles, uniform);
    }

    /// <summary>
    /// The user with grants on the view added to some of its roles. A generator of its own, so the data and the class rules of a seed stay as they
    /// are. With <paramref name="openSources"/> every role also reads every row of both sources of the view, or the view would rarely show any.
    /// </summary>
    public static SmUser WithViewGrants(SmRandom random, SmUser user, bool openSources)
    {
        var changed = user.Roles.Values.SelectMany(r => r).DistinctBy(r => r.Name).ToDictionary(r => r.Name, r =>
        {
            var role = random.Chance(openSources ? 85 : 50) ? r with { View = new SmViewGrant(random.Chance(50) ? null : random.Next(8)) } : r;
            return openSources
                ? role with { Rules = [.. role.Rules, new SmRule(SmClass.Item, SpoOperations.Read, null), new SmRule(SmClass.Folder, SpoOperations.Read, null)] }
                : role;
        });
        return user with { Roles = user.Roles.ToDictionary(p => p.Key, p => (IReadOnlyList<SmRole>)[.. p.Value.Select(r => changed[r.Name])]) };
    }

    private static SmRole Role(SmRandom random, string name)
    {
        var rules = new List<SmRule>();
        SmCriterion? Where() => random.Chance(25) ? null : Criterion(random, 2);
        if (random.Chance(85))
        {
            rules.Add(new SmRule(SmClass.Item, SpoOperations.Read, Where()));
            if (random.Chance(30))
                rules.Add(new SmRule(SmClass.Item, SpoOperations.Read, Where()));
        }
        foreach (var operation in new[] { SpoOperations.Write, SpoOperations.Delete, SpoOperations.Create })
        {
            if (random.Chance(55))
                rules.Add(new SmRule(SmClass.Item, operation, Where()));
        }
        if (random.Chance(70))
            rules.Add(new SmRule(SmClass.Folder, SpoOperations.Read, null, random.Chance(50) ? null : random.Next(3)));
        return new SmRole(name, rules, random.Chance(50), random.Chance(40));
    }
}
