using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;

namespace Frelis.SPO.Tests.Remote;

/// <summary>The ways in. Each compares what the product does for a user with what the oracle says, in both directions.</summary>
internal sealed class SmWays(SmWorld world, SmUser user, ISpoObjectSpace space, bool remote, SmRandom random)
{
    private readonly List<string> problems = [];

    private IEnumerable<SmItemRow> Visible => world.Data.Items.Where(user.Sees);

    private IEnumerable<SmFolderRow> VisibleFolders => world.Data.Folders.Where(user.Sees);

    private bool ItemsGranted => user.Granted(SmClass.Item, SpoOperations.Read);

    private static string List(IEnumerable<string> values) => string.Join(",", values.Order(StringComparer.Ordinal));

    private static string Outcome(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (SpoFieldNotGrantedException)
        {
            return "!SPO1169";
        }
        catch (SpoAccessDeniedException)
        {
            return "!SPO1168";
        }
        catch (Exception e)
        {
            return "!" + e.GetType().Name + ": " + e.Message.ReplaceLineEndings(" ");
        }
    }

    private static async Task<string> OutcomeAsync(Func<Task<string>> read)
    {
        try
        {
            return await read();
        }
        catch (SpoFieldNotGrantedException)
        {
            return "!SPO1169";
        }
        catch (SpoAccessDeniedException)
        {
            return "!SPO1168";
        }
        catch (Exception e)
        {
            return "!" + e.GetType().Name + ": " + e.Message.ReplaceLineEndings(" ");
        }
    }

    private void Compare(string what, string expected, string actual, bool granted = true)
    {
        // A class nothing grants: a direct read is refused (SPO1168); an empty answer shows nothing either.
        if (expected == actual || (!granted && actual == "!SPO1168"))
            return;
        problems.Add($"{what}: expected [{expected}] got [{actual}]");
    }

    private void Read(string what, string expected, Func<string> read, bool granted = true) => Compare(what, expected, Outcome(read), granted);

    private void Secret(string what, string expected, Func<string> read)
    {
        var actual = Outcome(read);
        if (!ItemsGranted)
        {
            if (actual is not ("!SPO1168" or "!SPO1169" or "") && actual != expected)
                problems.Add($"{what}: no class grant, got [{actual}]");
        }
        else if (user.ReadsSecret)
        {
            Compare(what, expected, actual);
        }
        // With no row to read, an empty answer shows nothing.
        else if (actual is not ("!SPO1169" or "!SPO1168") && !(actual.Length == 0 && !Visible.Any()))
        {
            problems.Add($"{what}: the protected field is not granted, got [{actual}]");
        }
    }

    public async Task<List<string>> ReadsAsync()
    {
        var granted = ItemsGranted;
        var all = world.Data.Items;
        Read("query", List(Visible.Select(r => r.Name)), () => List(space.Query<SmItem>().ToList().Select(x => x.Name)), granted);
        Read("query values",
            List(Visible.Select(r => $"{r.Name}:{r.Amount}:{r.Level}:{r.Note}:{r.Owner}:{r.Memo}")),
            () => List(space.Query<SmItem>().ToList().Select(x => $"{x.Name}:{x.Amount}:{x.Level}:{x.Note}:{x.Owner}:{x.Memo}")), granted);
        Read("derived query", List(Visible.Where(r => r.Special).Select(r => r.Name)), () => List(space.Query<SmSpecial>().ToList().Select(x => x.Name)), granted);
        // Refused on a remote ObjectSpace (site/middle-tier.md): GroupBy, OfType and streaming.
        if (!remote)
            Read("OfType", List(Visible.Where(r => r.Special).Select(r => r.Name)),
            () => List(space.Query<SmItem>().OfType<SmSpecial>().ToList().Select(x => x.Name)), granted);
        Read("count", Visible.Count().ToString(CultureInfo.InvariantCulture), () => space.Query<SmItem>().Count().ToString(CultureInfo.InvariantCulture), granted || Visible.Any());
        var limit = random.Next(8);
        Read("count where", Visible.Count(r => r.Amount > limit).ToString(CultureInfo.InvariantCulture),
            () => space.Query<SmItem>().Count(x => x.Amount > limit).ToString(CultureInfo.InvariantCulture), granted);
        Read("any", Visible.Any(r => r.Level == null && r.Amount == limit).ToString(),
            () => space.Query<SmItem>().Any(x => x.Level == null && x.Amount == limit).ToString(), granted);
        Read("page", string.Join(",", Visible.Select(r => r.Name).Order(StringComparer.Ordinal).Skip(3).Take(5)),
            () => string.Join(",", space.Query<SmItem>().OrderBy(x => x.Name).Skip(3).Take(5).ToList().Select(x => x.Name)), granted);
        Read("projection", List(Visible.Select(r => $"{r.Name}:{r.Amount}:{r.Category?.Rank}")),
            () => List(space.Query<SmItem>().Select(x => new { x.Name, x.Amount, Rank = (int?)x.Category!.Rank }).ToList().Select(x => $"{x.Name}:{x.Amount}:{x.Rank}")), granted);
        if (!remote)
            Read("group", List(Visible.GroupBy(r => r.Amount).Select(g => $"{g.Key}x{g.Count()}")),
            () => List(space.Query<SmItem>().GroupBy(x => x.Amount).Select(g => new { g.Key, Count = g.Count() }).ToList().Select(g => $"{g.Key}x{g.Count}")), granted);
        Read("sum", Visible.Sum(r => r.Amount).ToString(CultureInfo.InvariantCulture),
            () => space.Query<SmItem>().Sum(x => x.Amount).ToString(CultureInfo.InvariantCulture), granted);
        Read("max", Visible.Max(r => r.Level)?.ToString(CultureInfo.InvariantCulture) ?? "", () => space.Query<SmItem>().Max(x => x.Level)?.ToString(CultureInfo.InvariantCulture) ?? "", granted);

        var page = random.Next(3) + 1;
        Read($"page {page} with total", $"{Visible.Count()}:{string.Join(",", Visible.Select(r => r.Name).Order(StringComparer.Ordinal).Skip((page - 1) * 4).Take(4))}", () =>
        {
            // The totals form of ToPage is refused remotely (site/middle-tier.md), so the count is asked for separately there.
            var result = space.Query<SmItem>().OrderBy(x => x.Name).ToPage(page, 4, count: !remote);
            var total = remote ? space.Query<SmItem>().Count() : result.TotalCount;
            return $"{total}:{string.Join(",", result.Items.Select(x => x.Name))}";
        }, granted);

        // A field of the folder is read through the join, under the folder's rules (querying.md, "Reference paths").
        var kind = random.Next(3);
        Read("path to folder", List(Visible.Where(r => r.Folder is { } f && user.Sees(f) && f.Kind == kind).Select(r => r.Name)),
            () => List(space.Query<SmItem>().Where(x => x.Folder!.Kind == kind).ToList().Select(x => x.Name)), granted);

        Secret("secret values", List(Visible.Select(r => $"{r.Name}:{r.Secret}")),
            () => List(space.Query<SmItem>().ToList().Select(x => $"{x.Name}:{x.Secret}")));
        Secret("secret projection", List(Visible.Select(r => $"{r.Name}:{r.Secret}")),
            () => List(space.Query<SmItem>().Select(x => new { x.Name, x.Secret }).ToList().Select(x => $"{x.Name}:{x.Secret}")));
        Secret("secret condition", List(Visible.Where(r => r.Secret > 4).Select(r => r.Name)),
            () => List(space.Query<SmItem>().Where(x => x.Secret > 4).ToList().Select(x => x.Name)));
        Secret("secret count", Visible.Count(r => r.Secret == 3).ToString(CultureInfo.InvariantCulture),
            () => space.Query<SmItem>().Count(x => x.Secret == 3).ToString(CultureInfo.InvariantCulture));
        Secret("secret sort", string.Join(",", Visible.OrderBy(r => r.Secret).ThenBy(r => r.Name, StringComparer.Ordinal).Select(r => r.Name)),
            () => string.Join(",", space.Query<SmItem>().OrderBy(x => x.Secret).ThenBy(x => x.Name).ToList().Select(x => x.Name)));
        Secret("secret sum", Visible.Sum(r => r.Secret).ToString(CultureInfo.InvariantCulture),
            () => space.Query<SmItem>().Sum(x => x.Secret).ToString(CultureInfo.InvariantCulture));

        for (var i = 0; i < 12; i++)
        {
            var row = random.Pick(i % 2 == 0 && Visible.Any() ? [.. Visible] : all);
            Read("get by key " + row.Name, user.Sees(row) ? row.Name : "", () => space.GetObjectByKey<SmItem>(row.Id)?.Name ?? "", granted);
            var name = random.Pick(all).Name;
            Read("find " + name, Visible.Any(r => r.Name == name) ? name : "", () => space.FindObject<SmItem>(x => x.Name == name)?.Name ?? "", granted);
        }

        Read("include reference", List(Visible.Select(r => $"{r.Name}>{(r.Folder is { } f && user.Sees(f) ? f.Title : "")}")),
            () => List(space.Query<SmItem>().Include(x => x.Folder).ToList().Select(x => $"{x.Name}>{x.Folder?.Title}")), granted);
        Read("lazy reference", List(Visible.Select(r => $"{r.Name}>{(r.Folder is { } f && user.Sees(f) ? f.Title : "")}:{r.Category?.Rank}")),
            () => List(space.Query<SmItem>().ToList().Select(x => $"{x.Name}>{x.Folder?.Title}:{x.Category?.Rank}")), granted);

        var folderGranted = user.Granted(SmClass.Folder, SpoOperations.Read);
        string Contents(IEnumerable<SmFolderRow> folders) =>
            string.Join(";", folders.OrderBy(f => f.Title, StringComparer.Ordinal).Select(f => $"{f.Title}={List(Visible.Where(r => r.Folder?.Id == f.Id).Select(r => r.Name))}"));
        Read("folders lazy items", Contents(VisibleFolders),
            () => string.Join(";", space.Query<SmFolder>().ToList().OrderBy(f => f.Title, StringComparer.Ordinal).Select(f => $"{f.Title}={List(f.Items.Select(x => x.Name))}")),
            folderGranted && (granted || !VisibleFolders.Any()));
        Read("folders include items", Contents(VisibleFolders),
            () => string.Join(";", space.Query<SmFolder>().Include(f => f.Items).ToList().OrderBy(f => f.Title, StringComparer.Ordinal).Select(f => $"{f.Title}={List(f.Items.Select(x => x.Name))}")),
            folderGranted && granted);
        var tag = random.Pick(world.Data.Tags.Where(t => t.Tenant == user.Tenant).ToList());
        Read("items with a tag", List(Visible.Where(r => r.Tags.Any(user.SeesTag)).Select(r => r.Name)),
            () => List(space.Query<SmItem>().Where(x => x.Tags.Any()).ToList().Select(x => x.Name)), granted);
        Read("items without tag " + tag.Label, List(Visible.Where(r => !(user.SeesTag(tag) && r.Tags.Any(t => t.Id == tag.Id))).Select(r => r.Name)),
            () => List(space.Query<SmItem>().Where(x => !x.Tags.Any(t => t.Label == tag.Label)).ToList().Select(x => x.Name)), granted);
        Read("tags include items",
            string.Join(";", world.Data.Tags.Where(user.SeesTag).OrderBy(t => t.Label, StringComparer.Ordinal).Select(t => $"{t.Label}={List(Visible.Where(r => r.Tags.Any(x => x.Id == t.Id)).Select(r => r.Name))}")),
            () => string.Join(";", space.Query<SmTag>().Include(t => t.Items).ToList().OrderBy(t => t.Label, StringComparer.Ordinal).Select(t => $"{t.Label}={List(t.Items.Select(x => x.Name))}")),
            granted);
        Read("item tags", List(Visible.Select(r => $"{r.Name}={List(r.Tags.Where(user.SeesTag).Select(t => t.Label))}")),
            () => List(space.Query<SmItem>().ToList().Select(x => $"{x.Name}={List(x.Tags.Select(t => t.Label))}")), granted);

        if (!remote)
            Compare("stream", List(Visible.Select(r => r.Name)), await OutcomeAsync(async () =>
        {
            var names = new List<string>();
            await foreach (var item in space.Query<SmItem>().AsAsyncEnumerable(7))
                names.Add(item.Name);
            return List(names);
        }), granted);

        // A view does not exist on a remote ObjectSpace (site/security.md, "Views").
        if (!remote)
            ViewReads(limit);
        else if (!Outcome(() => space.Query<SmItemView>().Count().ToString(CultureInfo.InvariantCulture)).StartsWith("!SpoObjectSpaceException", StringComparison.Ordinal))
            problems.Add("view: a remote ObjectSpace answered a view query");

        using var child = space.CreateNestedObjectSpace();
        Read("child query", List(Visible.Select(r => r.Name)), () => List(child.Query<SmItem>().ToList().Select(x => x.Name)), granted);
        var sample = random.Pick(all);
        Read("child get by key " + sample.Name, user.Sees(sample) ? sample.Name : "", () => child.GetObjectByKey<SmItem>(sample.Id)?.Name ?? "", granted);
        return problems;
    }

    private void ViewReads(int limit)
    {
        var rows = world.Data.Items.Where(user.SeesInView).ToList();
        static string Folder(SmItemRow r) => r.Folder?.Title ?? "";
        void View(string what, string expected, Func<string> read) => Compare("view " + what, user.GrantedView ? expected : "!SPO1168", Outcome(read));

        View("query", List(rows.Select(r => $"{r.Name}:{r.Amount}:{Folder(r)}")),
            () => List(space.Query<SmItemView>().ToList().Select(v => $"{v.Name}:{v.Amount}:{v.FolderTitle}")));
        View("count", rows.Count.ToString(CultureInfo.InvariantCulture), () => space.Query<SmItemView>().Count().ToString(CultureInfo.InvariantCulture));
        View("count where", rows.Count(r => r.Amount > limit).ToString(CultureInfo.InvariantCulture),
            () => space.Query<SmItemView>().Count(v => v.Amount > limit).ToString(CultureInfo.InvariantCulture));
        View("sum", rows.Sum(r => r.Amount).ToString(CultureInfo.InvariantCulture),
            () => space.Query<SmItemView>().Sum(v => v.Amount).ToString(CultureInfo.InvariantCulture));
        View("page", string.Join(",", rows.Select(r => r.Name).Order(StringComparer.Ordinal).Skip(2).Take(5)),
            () => string.Join(",", space.Query<SmItemView>().OrderBy(v => v.Name).Skip(2).Take(5).ToList().Select(v => v.Name)));
        var row = random.Pick(rows.Count > 0 && random.Chance(60) ? rows : world.Data.Items);
        View("get by key " + row.Name, rows.Contains(row) ? row.Name : "", () => space.GetObjectByKey<SmItemView>(row.Id)?.Name ?? "");
        // The protected field: asked for, it is refused; a row read as a whole comes without it.
        View("secret values", List(rows.Select(r => $"{r.Name}:{(user.ReadsSecretInView ? r.Secret : 0)}")),
            () => List(space.Query<SmItemView>().ToList().Select(v => $"{v.Name}:{v.Secret}")));
        View("secret projection", user.ReadsSecretInView ? List(rows.Select(r => $"{r.Name}:{r.Secret}")) : "!SPO1169",
            () => List(space.Query<SmItemView>().Select(v => new { v.Name, v.Secret }).ToList().Select(v => $"{v.Name}:{v.Secret}")));
        View("secret condition", user.ReadsSecretInView ? rows.Count(r => r.Secret == 3).ToString(CultureInfo.InvariantCulture) : "!SPO1169",
            () => space.Query<SmItemView>().Count(v => v.Secret == 3).ToString(CultureInfo.InvariantCulture));
    }

    private Dictionary<string, string> Stored()
    {
        var stored = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var tenant = 0; tenant < SmWorld.Tenants.Length; tenant++)
        {
            using var system = world.System(tenant);
            foreach (var x in system.Query<SmItem>().IncludeDeleted().Include(i => i.Folder).ToList())
                stored.Add(x.Name, $"{x.Amount}:{x.Level}:{x.Note}:{x.IsDeleted}:{x.Memo}:{x.Secret}:{x.Folder?.Title}:{Array.IndexOf(SmWorld.Companies, system.GetCompanyOf(x))}");
        }
        return stored;
    }

    private void CompareStored(string what)
    {
        var expected = world.Data.Items.ToDictionary(r => r.Name, r => $"{r.Amount}:{r.Level}:{r.Note}:{r.Deleted}:{r.Memo}:{r.Secret}:{r.Folder?.Title}:{r.Company}", StringComparer.Ordinal);
        var actual = Stored();
        var wrong = expected.Keys.Union(actual.Keys).Where(k => expected.GetValueOrDefault(k) != actual.GetValueOrDefault(k)).Order(StringComparer.Ordinal).Take(5).ToList();
        if (wrong.Count > 0)
            problems.Add($"{what}: stored rows differ: {string.Join("; ", wrong.Select(k => $"{k} expected {expected.GetValueOrDefault(k)} stored {actual.GetValueOrDefault(k)}"))}");
    }

    private void Replace(SmItemRow row, SmItemRow with) => world.Data.Items[world.Data.Items.IndexOf(row)] = with;

    private async Task<bool> CommitAsync(string what, bool expected, Action change)
    {
        var actual = await OutcomeAsync(async () =>
        {
            change();
            await space.CommitChangesAsync();
            return "saved";
        });
        if (actual != "saved")
            space.Rollback();
        if (expected != (actual == "saved") || actual is not ("saved" or "!SPO1168" or "!SPO1169"))
            problems.Add($"{what}: expected {(expected ? "saved" : "refused")} got {actual}");
        return actual == "saved";
    }

    public async Task<List<string>> WritesAsync()
    {
        for (var turn = 0; turn < 8; turn++)
        {
            var visible = Visible.ToList();
            var kind = random.Next(remote ? 6 : 8);
            if (visible.Count == 0 && (kind < 4 || kind == 5))
                kind = 4;
            space.Rollback();
            switch (kind)
            {
                case 0 or 1: // change; with a new amount or level the row may leave the user's reach
                {
                    var row = random.Pick(visible);
                    var next = kind == 0 ? row with { Amount = random.Next(8) } : row with { Level = random.Chance(30) ? null : random.Next(4), Note = random.Chance(50) ? "a" : null };
                    if (next == row)
                        continue;
                    var item = space.GetObjectByKey<SmItem>(row.Id);
                    if (item is null)
                    {
                        problems.Add($"change {row.Name}: a visible row was not found");
                        continue;
                    }
                    var allowed = user.Matches(row, SpoOperations.Write) && user.Matches(next, SpoOperations.Write);
                    // The docs do not say whether an unchanged reference to a hidden row refuses a change: either answer is taken.
                    if (row.Folder is { } folder && !user.Sees(folder))
                    {
                        var actual = await OutcomeAsync(async () =>
                        {
                            (item.Amount, item.Level, item.Note) = (next.Amount, next.Level, next.Note);
                            await space.CommitChangesAsync();
                            return "saved";
                        });
                        if (actual == "saved" && !allowed)
                            problems.Add($"change {row.Name} (hidden folder): expected refused got saved");
                        if (actual == "saved")
                            Replace(row, next);
                        else
                            space.Rollback();
                    }
                    else if (await CommitAsync($"change {row.Name} to {next.Amount}/{next.Level}/{next.Note}", allowed,
                        () => (item.Amount, item.Level, item.Note) = (next.Amount, next.Level, next.Note)))
                    {
                        Replace(row, next);
                    }
                    break;
                }
                case 2:
                {
                    var row = random.Pick(visible);
                    var item = space.GetObjectByKey<SmItem>(row.Id);
                    if (item is null || (row.Folder is { } folder && !user.Sees(folder)) || (!user.ReadsSecret && user.WritesSecret(row.Company)))
                        continue;
                    var secret = (row.Secret + 1) % 8;
                    var allowed = user.WritesSecret(row.Company) && user.Matches(row, SpoOperations.Write);
                    if (await CommitAsync($"write secret {row.Name}", allowed, () => item.Secret = secret))
                        Replace(row, row with { Secret = secret });
                    break;
                }
                case 3:
                {
                    var row = random.Pick(visible);
                    var item = space.GetObjectByKey<SmItem>(row.Id);
                    if (item is null)
                        continue;
                    if (await CommitAsync($"delete {row.Name}", user.Matches(row, SpoOperations.Delete), () => space.Delete(item)))
                        Replace(row, row with { Deleted = true });
                    break;
                }
                case 4:
                {
                    var category = random.Chance(30) ? null : random.Pick(world.Data.Categories.Where(c => c.Tenant == user.Tenant).ToList());
                    var row = new SmItemRow(Guid.CreateVersion7(), user.Tenant, user.Current, random.Chance(30), false, $"n{world.Data.Items.Count:d4}",
                        random.Next(8), random.Chance(30) ? null : random.Next(4), random.Chance(50) ? "a" : null, user.UserId, category, null, 0, 0, []);
                    var granted = await CommitAsync($"insert {row.Name}", user.Matches(row, SpoOperations.Create), () =>
                    {
                        var item = row.Special ? space.CreateObject<SmSpecial>(row.Id) : space.CreateObject<SmItem>(row.Id);
                        (item.Name, item.Amount, item.Level, item.Note, item.Owner) = (row.Name, row.Amount, row.Level, row.Note, row.Owner);
                        if (category is not null)
                            item.Category = space.GetObjectByKey<SmCategory>(category.Id);
                    });
                    if (granted)
                        world.Data.Items.Add(row);
                    break;
                }
                case 5: // move to another folder of the row's company: a folder that is set must be readable (security.md)
                {
                    var row = random.Pick(visible);
                    var shelf = world.Data.Folders.Where(f => f.Tenant == row.Tenant && f.Company == row.Company && f.Id != row.Folder?.Id).ToList();
                    var folder = random.Pick(shelf);
                    var item = space.GetObjectByKey<SmItem>(row.Id);
                    var target = user.Granted(SmClass.Folder, SpoOperations.Read) ? space.GetObjectByKey<SmFolder>(folder.Id) : null;
                    if (item is null || user.Sees(folder) != (target is not null))
                    {
                        problems.Add($"move {row.Name}: row found {item is not null}, folder {folder.Title} found {target is not null}, visible {user.Sees(folder)}");
                        continue;
                    }
                    if (target is null || (row.Folder is { } old && !user.Sees(old)))
                        continue;
                    if (await CommitAsync($"move {row.Name} to folder {folder.Title}", user.Matches(row, SpoOperations.Write), () => item.Folder = target))
                        Replace(row, row with { Folder = folder });
                    break;
                }
                case 6: // a set statement on a field no rule reads
                {
                    var amount = random.Next(8);
                    var hit = Visible.Where(r => r.Amount == amount && user.Matches(r, SpoOperations.Write)).ToList();
                    var actual = Outcome(() => space.Query<SmItem>().Where(x => x.Amount == amount).ExecuteUpdate(s => s.Set(x => x.Memo, turn + 1))
                        .ToString(CultureInfo.InvariantCulture));
                    if (actual != hit.Count.ToString(CultureInfo.InvariantCulture) && !(hit.Count == 0 && actual == "!SPO1168"))
                        problems.Add($"ExecuteUpdate amount=={amount}: expected {hit.Count} got {actual}");
                    else
                        hit.ForEach(r => Replace(r, r with { Memo = turn + 1 }));
                    break;
                }
                default:
                {
                    var amount = random.Next(8);
                    var level = random.Next(4);
                    var hit = Visible.Where(r => r.Amount == amount && r.Level == level && user.Matches(r, SpoOperations.Delete)).ToList();
                    var actual = Outcome(() => space.Query<SmItem>().Where(x => x.Amount == amount && x.Level == level).ExecuteDelete().ToString(CultureInfo.InvariantCulture));
                    if (actual != hit.Count.ToString(CultureInfo.InvariantCulture) && !(hit.Count == 0 && actual == "!SPO1168"))
                        problems.Add($"ExecuteDelete amount=={amount} level=={level}: expected {hit.Count} got {actual}");
                    else
                        hit.ForEach(r => Replace(r, r with { Deleted = true }));
                    break;
                }
            }
            CompareStored($"after write {turn} (kind {kind})");
            if (problems.Count > 0)
                return problems;
        }
        space.Rollback();
        Refresh();
        return problems;
    }

    // A loaded row moved out of reach by somebody else: a reload must not bring the values the user may no longer see.
    private void Refresh()
    {
        var visible = Visible.ToList();
        if (visible.Count == 0)
            return;
        var row = random.Pick(visible);
        var item = space.GetObjectByKey<SmItem>(row.Id);
        if (item is null)
        {
            problems.Add($"refresh {row.Name}: a visible row was not found");
            return;
        }
        var next = row with { Amount = (row.Amount + 1 + random.Next(6)) % 8, Level = random.Next(4), Memo = 99 };
        using (var system = world.System(row.Tenant))
        {
            var stored = system.GetObjectByKey<SmItem>(row.Id)!; // Safe: the oracle holds the row, not deleted.
            (stored.Amount, stored.Level, stored.Memo) = (next.Amount, next.Level, next.Memo);
            system.CommitChanges();
        }
        Replace(row, next);
        var outcome = Outcome(() =>
        {
            space.ReloadObject(item);
            return $"{item.Amount}:{item.Level}:{item.Memo}";
        });
        var fresh = $"{next.Amount}:{next.Level}:{next.Memo}";
        if (user.Sees(next) ? outcome != fresh : outcome == fresh)
            problems.Add($"refresh {row.Name}: visible after the change {user.Sees(next)}, reload gave [{outcome}]");
    }
}
