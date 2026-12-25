using Frelis.SPO.Security;

namespace Frelis.SPO.Tests.Remote;

// The expected answers, written from site/security.md, security-seams.md, tenant-mode.md, company-mode.md, filters.md, bulk.md, views.md and
// the null table of querying.md. Nothing here asks the product.

/// <summary>A generator with a fixed algorithm (xorshift64*), so a seed means the same data on every runtime.</summary>
internal sealed class SmRandom(ulong seed)
{
    private ulong state = (seed * 0x9E3779B97F4A7C15UL) | 1;

    public int Next(int below)
    {
        state ^= state >> 12;
        state ^= state << 25;
        state ^= state >> 27;
        return (int)(((state * 0x2545F4914F6CDD1DUL) >> 33) % (ulong)below);
    }

    public bool Chance(int percent) => Next(100) < percent;

    public T Pick<T>(IReadOnlyList<T> items) => items[Next(items.Count)];
}

internal sealed record SmCategoryRow(Guid Id, int Tenant, string? Region, int Rank);

internal sealed record SmFolderRow(Guid Id, int Tenant, int Company, string Title, int Kind);

internal sealed record SmTagRow(Guid Id, int Tenant, int Company, string Label);

internal sealed record SmItemRow(Guid Id, int Tenant, int Company, bool Special, bool Deleted, string Name, int Amount, int? Level, string? Note,
    string? Owner, SmCategoryRow? Category, SmFolderRow? Folder, int Secret, int Memo, IReadOnlyList<SmTagRow> Tags);

internal sealed record SmData(IReadOnlyList<SmCategoryRow> Categories, IReadOnlyList<SmFolderRow> Folders, IReadOnlyList<SmTagRow> Tags, List<SmItemRow> Items);

internal enum SmField { Amount, Level, Note, Owner }

internal enum SmOp { Eq, Ne, Lt, Le, Gt, Ge }

/// <summary>A row criterion. Comparisons are C#'s, two-valued (querying.md, "C# null semantics").</summary>
internal abstract record SmCriterion
{
    public sealed record Number(SmField Field, SmOp Op, int? Value) : SmCriterion;

    public sealed record Text(SmField Field, bool Equal, string? Value) : SmCriterion;

    public sealed record OwnerIsUser(bool Equal) : SmCriterion;

    public sealed record NoCategory(bool Equal) : SmCriterion;

    public sealed record And(SmCriterion Left, SmCriterion Right) : SmCriterion;

    public sealed record Or(SmCriterion Left, SmCriterion Right) : SmCriterion;

    public sealed record Not(SmCriterion Inner) : SmCriterion;

    public bool Holds(SmItemRow row, string userId) => this switch
    {
        Number n => Compare(n.Field == SmField.Amount ? row.Amount : row.Level, n.Op, n.Value),
        Text t => Equals(t.Field == SmField.Note ? row.Note : row.Owner, t.Value) == t.Equal,
        OwnerIsUser o => (row.Owner == userId) == o.Equal,
        NoCategory c => (row.Category is null) == c.Equal,
        And a => a.Left.Holds(row, userId) && a.Right.Holds(row, userId),
        Or o => o.Left.Holds(row, userId) || o.Right.Holds(row, userId),
        Not n => !n.Inner.Holds(row, userId),
        _ => throw new InvalidOperationException(),
    };

    private static bool Compare(int? left, SmOp op, int? right) => op switch
    {
        SmOp.Eq => left == right,
        SmOp.Ne => left != right,
        SmOp.Lt => left < right,
        SmOp.Le => left <= right,
        SmOp.Gt => left > right,
        _ => left >= right,
    };
}

internal enum SmClass { Item, Folder }

/// <summary>One grant. A criterion of a folder rule tests its Kind.</summary>
internal sealed record SmRule(SmClass Class, SpoOperations Operations, SmCriterion? Where, int? FolderKind = null);

internal sealed record SmRole(string Name, IReadOnlyList<SmRule> Rules, bool SecretRead, bool SecretWrite)
{
    /// <summary>The role's grant on the view of the items, or null for none.</summary>
    public SmViewGrant? View { get; init; }
}

/// <summary>A grant on the view: every row, or the rows whose amount is below a limit.</summary>
internal sealed record SmViewGrant(int? AmountBelow);

/// <summary>A user: a tenant, its companies and the roles held in each.</summary>
internal sealed record SmUser(string UserId, int Tenant, IReadOnlyList<int> Allowed, IReadOnlyList<int> Active, int Current,
    IReadOnlyDictionary<int, IReadOnlyList<SmRole>> Roles, bool Uniform)
{
    private IEnumerable<SmRule> Rules(int company, SmClass type, SpoOperations operation) =>
        Roles[company].SelectMany(r => r.Rules).Where(r => r.Class == type && (r.Operations & operation) != 0);

    private bool InScope(int tenant, int company) => tenant == Tenant && Active.Contains(company);

    /// <summary>Whether any active company grants the operation on the class at all.</summary>
    public bool Granted(SmClass type, SpoOperations operation) => Active.Any(c => Rules(c, type, operation).Any());

    // Grants only: rules of one operation combine with OR, a rule without criteria grants every row (security.md, "Roles, rules").
    public bool Matches(SmItemRow row, SpoOperations operation) =>
        Rules(row.Company, SmClass.Item, operation).Any(r => r.Where is null || r.Where.Holds(row, UserId));

    public bool Sees(SmItemRow row) => InScope(row.Tenant, row.Company) && !row.Deleted && Matches(row, SpoOperations.Read);

    public bool Sees(SmFolderRow folder) => InScope(folder.Tenant, folder.Company)
        && Rules(folder.Company, SmClass.Folder, SpoOperations.Read).Any(r => r.FolderKind is null || r.FolderKind == folder.Kind);

    // security.md, "Views": a grant on the view counts in the companies it is held in, and a view without a rule of its own shows rows only
    // when every row of every class it reads is granted (a rule without criteria) in every active company.
    public bool GrantedView => Active.Any(c => Roles[c].Any(r => r.View is not null));

    private bool ReadsAllSources => Active.All(c => Rules(c, SmClass.Item, SpoOperations.Read).Any(r => r.Where is null)
        && Rules(c, SmClass.Folder, SpoOperations.Read).Any(r => r.FolderKind is null));

    public bool SeesInView(SmItemRow row) => InScope(row.Tenant, row.Company) && !row.Deleted && ReadsAllSources
        && Roles[row.Company].Any(r => r.View is { } view && (view.AmountBelow is not { } limit || row.Amount < limit));

    // A protected field in a view needs what it needs in its class: the right to read the class and the member grant.
    public bool ReadsSecretInView => Granted(SmClass.Item, SpoOperations.Read) && ReadsSecret;

    public bool SeesTag(SmTagRow tag) => InScope(tag.Tenant, tag.Company);

    // security-seams.md, "Field access": every active company that grants Read on the class must grant the field too.
    public bool ReadsSecret => Active.Where(c => Rules(c, SmClass.Item, SpoOperations.Read).Any()).All(c => Roles[c].Any(r => r.SecretRead));

    public bool WritesSecret(int company) => Roles[company].Any(r => r.SecretWrite);
}
