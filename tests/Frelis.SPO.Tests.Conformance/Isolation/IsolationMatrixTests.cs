using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Query;
using System.Reflection;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.Isolation;

/// <summary>
/// The isolation matrix (card P1.F10.11c, D-88): two tenants × two companies × every read and write path of an ObjectSpace × the
/// injection cases. Each cell is an ObjectSpace of one tenant and one company that runs one path; no row, count, sum, key or error
/// text of another tenant or of the other company may reach it, and no row outside the cell may change. Every cell has its own database.
/// </summary>
/// <remarks>
/// Hostile sort names join the matrix with dynamic sort (step F18): the typed <c>OrderBy</c> takes no text, so until then the injection
/// cases here are hostile filter values, hostile keys and hostile stored text.
/// <para>
/// <see cref="Paths"/> is the table of paths: one row per public method name of <see cref="ISpoObjectSpace"/> (its async twin runs in the
/// same row). A row that only reads or sets in-memory state has no body and says why. A meta-test compares the table with the
/// interface, so a new member without a row fails it.
/// </para>
/// </remarks>
public abstract class IsolationMatrixTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly string[] HostileKeys = ["tag2", "tag1' OR '1'='1", "tag1'; DROP TABLE \"IxTag\"; --", "%", "tag%", "", " tag1"];
    private static readonly string[] HostileTexts = ["x' OR '1'='1", "' OR 1=1 --", "%' OR Name LIKE '%", "_", "100%", "a\\", "\"; DROP TABLE IxDoc; --"];

    /// <summary>One path: the public member (without <c>Async</c>), what the row does, and the body; a null body means "no database access".</summary>
    internal sealed record PathRow(string Member, string What, Action<IsolationScenario>? Run, string? NoData = null);

    internal static readonly PathRow[] Paths =
    [
        // Reads of one object.
        new("GetObjectByKey", "own key found, foreign keys and hostile keys give null", s =>
        {
            using var space = s.User();
            Assert.StartsWith(s.Prefix, space.GetObjectByKey<IxDoc>(s.OwnIds[0])!.Name, StringComparison.Ordinal);
            Assert.Null(space.GetObjectByKey<IxDoc>(s.ForeignCompanyDoc));
            Assert.Null(space.GetObjectByKey<IxDoc>(s.ForeignCompanyDoc + 2));
            Assert.Equal(s.OwnTag + "|" + s.Prefix + "-tag", space.GetObjectByKey<IxTag>(new SpoKeyValue(s.OwnTag))!.Id + "|" + space.GetObjectByKey<IxTag>(new SpoKeyValue(s.OwnTag))!.Name);
            foreach (var key in HostileKeys)
                Assert.Null(space.GetObjectByKey<IxTag>(new SpoKeyValue(key)) is { } tag && tag.Id != s.OwnTag ? tag : null);
            Assert.Null(space.GetObjectByKeyAsync<IxDoc>(s.ForeignCompanyDoc).GetAwaiter().GetResult());
            Assert.Null(space.GetObjectByKey<IxTag>(new SpoKeyValue("tag" + (s.ForeignCompanyDoc))));
        }),
        new("GetObjectHandle", "formats the object identity held in memory", null, "Formats the class and key without a read."),
        new("GetObjectByHandle", "a handle resolves within the cell, including for a repeated ID", s =>
        {
            using var space = s.User();
            using var otherCompany = s.Open(s.Tenant, 1 - s.Company);
            using var otherTenant = s.OtherTenant();
            var own = space.GetObjectByKey<IxDoc>(s.OwnIds[0])!;
            var companyDoc = otherCompany.GetObjectByKey<IxDoc>(s.ForeignCompanyDoc)!;
            var tenantDoc = otherTenant.GetObjectByKey<IxDoc>(s.OwnIds[0])!;
            var handle = space.GetObjectHandleAsync(own).GetAwaiter().GetResult();

            Assert.Same(own, space.GetObjectByHandle(handle));
            Assert.Null(space.GetObjectByHandle(otherTenant.GetObjectHandle(tenantDoc)));
            Assert.Null(space.GetObjectByHandleAsync(otherCompany.GetObjectHandle(companyDoc)).GetAwaiter().GetResult());
            Assert.Equal(SpoObjectSpaceException.InvalidObjectHandle,
                Assert.Throws<SpoObjectSpaceException>(() => space.GetObjectByHandle(HostileKeys[1])).Code);
        }),
        new("GetObjectsByKey", "a list with foreign and hostile keys gives the own rows only", s =>
        {
            using var space = s.User();
            var docs = space.GetObjectsByKey<IxDoc>([s.ForeignCompanyDoc, s.OwnIds[0], s.ForeignCompanyDoc + 2]);
            Assert.StartsWith(s.Prefix, Assert.Single(docs).Name, StringComparison.Ordinal);
            var tags = space.GetObjectsByKeyAsync<IxTag>([.. HostileKeys.Where(key => key != s.OwnTag).Select(static key => new SpoKeyValue(key)), new SpoKeyValue(s.OwnTag)]).GetAwaiter().GetResult();
            Assert.Equal(s.OwnTag, Assert.Single(tags).Id);
        }),
        new("GetObject", "an object of the other tenant's ObjectSpace is not this tenant's row", s =>
        {
            using var other = s.OtherTenant();
            var foreign = other.GetObjectByKey<IxDoc>(s.OwnIds[0])!;
            using var space = s.User();
            var mine = space.GetObject(foreign);
            Assert.StartsWith(s.Prefix, mine.Name, StringComparison.Ordinal);
            Assert.Equal(mine.Name, space.GetObjectAsync(foreign).GetAwaiter().GetResult().Name);
        }),
        new("FindObject", "hostile values in predicates, cold and on a warm plan", s =>
        {
            using var space = s.User();
            foreach (var text in HostileTexts)
            {
                Assert.Null(space.FindObject<IxDoc>(x => x.Name == text));
                Assert.Null(space.FindObjectAsync<IxDoc>(x => x.Name == text).GetAwaiter().GetResult());
                Assert.Null(space.FindObject<IxDoc>(x => x.Name.StartsWith(text)));
            }
            var opposite = s.Tenant == 0 ? 100 : 10;
            Assert.Null(space.FindObject<IxDoc>(x => x.Amount >= opposite + 0 && x.Name.Contains(s.Tenant == 0 ? "B-" : "A-")));
            Assert.Null(space.FindObject<IxDoc>(x => x.Id == s.ForeignCompanyDoc));
            Assert.StartsWith(s.Prefix, space.FindObject<IxDoc>(x => x.Id == s.OwnIds[0])!.Name, StringComparison.Ordinal);
            Assert.Null(space.FindObject<IxDoc>(x => x.Name == "x" || x.Id > 1000 || x.Number == -1));
        }),
        new("Evaluate", "filtered aggregates include only rows visible to the cell", s =>
        {
            using var space = s.User();
            var present = SpoFilter.FromLambda<IxDoc>(d => d.Id > 0);
            var foreignId = s.ForeignCompanyDoc;
            var foreign = SpoFilter.FromLambda<IxDoc>(d => d.Id == foreignId);
            Assert.Equal(s.OwnIds.Length, Assert.IsType<int>(space.Evaluate(typeof(IxDoc), SpoAggregate.Count, null, present)));
            Assert.False(Assert.IsType<bool>(space.EvaluateAsync(typeof(IxDoc), SpoAggregate.Exists, null, foreign, default).GetAwaiter().GetResult()));
            Assert.Equal(s.OwnIds.Length, space.Evaluate<IxDoc, int>(present, q => q.Count()));
            Assert.False(space.EvaluateAsync<IxDoc, bool>(foreign, q => q.Any()).GetAwaiter().GetResult());
        }),
        new("Query", "reads, count, sum, any, grouping and ordering see the cell only; hostile values stay data", s =>
        {
            using var space = s.User();
            var docs = space.Query<IxDoc>().OrderBy(x => x.Id).ToList();
            Assert.Equal(s.OwnIds, docs.Select(d => d.Id).ToArray());
            s.AssertOwn(docs.Select(d => d.Name));
            Assert.Equal(2, space.Query<IxDoc>().Count());
            Assert.Equal(1, space.Query<IxTag>().Count());
            var expected = docs.Sum(d => d.Amount);
            Assert.Equal(expected, space.Query<IxDoc>().Sum(x => x.Amount));
            Assert.Equal(docs.Max(d => d.Amount), space.Query<IxDoc>().Max(x => x.Amount));
            Assert.False(space.Query<IxDoc>().Any(x => x.Id == s.ForeignCompanyDoc));
            Assert.Equal(2, space.Query<IxDoc>().GroupBy(x => x.Amount).Select(g => new { g.Key, Count = g.Count() }).AsEnumerable().Sum(g => g.Count));
            foreach (var text in HostileTexts)
            {
                Assert.Empty(space.Query<IxDoc>().Where(x => x.Name == text).ToList());
                Assert.Empty(space.Query<IxDoc>().Where(x => x.Name.Contains(text)).ToList());
                Assert.Equal(2, space.Query<IxDoc>().Where(x => x.Name == text || true).Count());
            }
            Assert.Equal(s.OwnIds.Length, space.Query<IxDoc>().Where(x => x.Id < 0 || x.Id >= 0).Select(x => x.Name).ToList().Count);
            var included = space.Query<IxDoc>().Include(x => x.Parent).Include(x => x.Tags).OrderBy(x => x.Id).ToList();
            s.AssertOwn(included.Where(d => d.Parent is not null).Select(d => d.Parent!.Name));
            s.AssertOwn(included.SelectMany(d => d.Tags).Select(t => t.Name));
            s.AssertOwn(space.Query<IxDoc>().OrderByDescending(x => x.Name).Skip(0).Take(100).Select(x => x.Name).ToList());
        }),
        new("Load", "a reference, a collection and a link collection load the cell's rows only", s =>
        {
            using var space = s.User();
            var child = space.GetObjectByKey<IxDoc>(s.OwnIds[1])!;
            space.Load(child, x => x.Parent);
            Assert.StartsWith(s.Prefix, child.Parent!.Name, StringComparison.Ordinal);
            var parent = space.GetObjectByKey<IxDoc>(s.OwnIds[0])!;
            space.LoadAsync(parent, x => x.Children).GetAwaiter().GetResult();
            space.Load([parent], x => x.Tags);
            space.LoadAsync([parent], x => x.Tags).GetAwaiter().GetResult();
            s.AssertOwn(parent.Children.Select(c => c.Name));
            s.AssertOwn(parent.Tags.Select(t => t.Name));
            Assert.Single(parent.Tags);
            // The all-tenants ObjectSpace holds no object: it materializes nothing (SPO1172), so a lazy load has no object to start from, and an
            // object of another ObjectSpace is not tracked there (SPO1035). Either way nothing is answered from any tenant.
            using (var all = s.AllTenants())
            {
                Assert.Equal(SpoObjectSpaceException.AllTenantsReadOnly, Assert.Throws<SpoObjectSpaceException>(() => all.Query<IxDoc>().ToList()).Code);
                Assert.Equal(SpoObjectSpaceException.LoadNotTracked, Assert.Throws<SpoObjectSpaceException>(() => all.Load(parent, x => x.Children)).Code);
                Assert.Equal(SpoObjectSpaceException.LoadNotTracked,
                    Assert.ThrowsAsync<SpoObjectSpaceException>(() => all.LoadAsync([parent], x => x.Tags)).GetAwaiter().GetResult().Code);
            }
            // A lazy read of the navigation is the same pipeline.
            using var lazy = s.User();
            s.AssertOwn(lazy.GetObjectByKey<IxDoc>(s.OwnIds[0])!.Children.Select(c => c.Name));
        }),
        new("LoadDelayed", "a delayed value loads from the own row only, with the cell's tenant and company in the statement", s =>
        {
            Guid id;
            using (var write = s.User())
            {
                var note = write.CreateObject<IxNote>();
                (note.Text, note.Body) = (s.Prefix + "-text", s.Prefix + "-body");
                write.CommitChanges();
                id = note.Id;
            }
            using (var read = s.User())
            {
                var note = read.GetObjectByKey<IxNote>(id)!;
                Assert.False(read.IsDelayedLoaded(note, nameof(IxNote.Body)));
                Assert.Equal(s.Prefix + "-body", note.Body); // the first read loads it
                read.LoadDelayed(note, x => x.Body);
                read.LoadDelayedAsync([note], x => x.Body).GetAwaiter().GetResult();
                Assert.True(read.IsDelayedLoaded(note, nameof(IxNote.Body)));
                // An object another cell holds is not tracked here: nothing is asked of any other tenant or company.
                using var all = s.AllTenants();
                Assert.Equal(SpoObjectSpaceException.LoadNotTracked, Assert.Throws<SpoObjectSpaceException>(() => all.LoadDelayed(note, x => x.Body)).Code);
            }
            // The row under the same key is not there for another tenant or another company.
            using (var other = s.OtherTenant())
                Assert.Null(other.GetObjectByKey<IxNote>(id));
            using (var otherCompany = s.Open(s.Tenant, 1 - s.Company))
                Assert.Null(otherCompany.GetObjectByKey<IxNote>(id));
        }),
        new("ReloadObject", "a reload reads the own row, whatever the other tenant holds under the same key", s =>
        {
            using (var other = s.OtherTenant())
            {
                other.GetObjectByKey<IxDoc>(s.OwnIds[0])!.Name = "changed-by-other";
                other.CommitChanges();
            }
            s.Remember(); // the other tenant's change is this row's setup
            using var space = s.User();
            var doc = space.GetObjectByKey<IxDoc>(s.OwnIds[0])!;
            doc.Name = "edited";
            space.ReloadObject(doc);
            Assert.StartsWith(s.Prefix, doc.Name, StringComparison.Ordinal);
            doc.Name = "edited";
            space.ReloadObjectAsync(doc).GetAwaiter().GetResult();
            Assert.StartsWith(s.Prefix, doc.Name, StringComparison.Ordinal);
        }),
        new("Refresh", "a refresh rereads the cell's rows only", s =>
        {
            using var space = s.User();
            var docs = space.Query<IxDoc>().ToList();
            foreach (var doc in docs)
                doc.Amount = -1;
            space.Refresh();
            space.RefreshAsync().GetAwaiter().GetResult();
            s.AssertOwn(docs.Select(d => d.Name));
            Assert.All(docs, d => Assert.True(d.Amount > 0));
        }),
        new("GetForUpdate", "a locked read finds the own row and not a foreign one", s =>
        {
            using var space = s.User();
            space.ExecuteInTransaction(_ =>
            {
                Assert.StartsWith(s.Prefix, space.GetForUpdate<IxDoc>(s.OwnIds[0], SpoLockMode.None)!.Name, StringComparison.Ordinal);
                Assert.Null(space.GetForUpdate<IxDoc>(s.ForeignCompanyDoc, SpoLockMode.None));
                Assert.Null(space.GetForUpdate<IxTag>(new SpoKeyValue("tag" + s.ForeignCompanyDoc), SpoLockMode.None));
            });
            space.ExecuteInTransactionAsync(async _ =>
                Assert.Null(await space.GetForUpdateAsync<IxDoc>(s.ForeignCompanyDoc, SpoLockMode.None))).GetAwaiter().GetResult();
        }),

        new("SqlQuery", "a raw read goes around the tenant and company scope, so it is refused (SPO1180) in both forms and with a hostile value", s =>
        {
            using var space = s.User();
            var hostile = "' OR '1'='1";
            Assert.Equal(SpoObjectSpaceException.RawSqlRefused,
                Assert.Throws<SpoObjectSpaceException>(() => space.SqlQuery<int>($"SELECT COUNT(*) FROM x WHERE a = {hostile}").ToList()).Code);
            Assert.Equal(SpoObjectSpaceException.RawSqlRefused,
                Assert.Throws<SpoObjectSpaceException>(() => space.SqlQuery<int>("SELECT 1", new SpoSqlParameters()).FirstOrDefault()).Code);
        }),

        new("ExecuteSql", "a raw write goes around the tenant and company scope, so it is refused (SPO1180) in every form and with a hostile value", s =>
        {
            using var space = s.User();
            var hostile = "' OR '1'='1";
            Assert.Equal(SpoObjectSpaceException.RawSqlRefused,
                Assert.Throws<SpoObjectSpaceException>(() => space.ExecuteSql($"DELETE FROM x WHERE a = {hostile}")).Code);
            Assert.Equal(SpoObjectSpaceException.RawSqlRefused,
                Assert.Throws<SpoObjectSpaceException>(() => space.ExecuteSql("DELETE FROM x", new SpoSqlParameters())).Code);
            Assert.Equal(SpoObjectSpaceException.RawSqlRefused,
                Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.ExecuteSqlAsync($"DELETE FROM x WHERE a = {hostile}")).GetAwaiter().GetResult().Code);
        }),

        new("CreateNestedObjectSpace", "a child reads through the root's scope: its query sees the own rows only and a foreign key finds nothing (cards P1.F5b.1 and P1.F5b.7: its collections, links and merge stay in the cell too)", s =>
        {
            using var space = s.User();
            using var child = space.CreateNestedObjectSpace();
            s.AssertOwn(child.Query<IxDoc>().ToList().Select(d => d.Name));
            Assert.Null(child.GetObjectByKey<IxDoc>(s.ForeignCompanyDoc));
            Assert.Same(child.GetObjectByKey<IxDoc>(s.OwnIds[0]), child.GetObject(space.GetObjectByKey<IxDoc>(s.OwnIds[0])!));
            // Card P1.F5b.7: the collections and links of a copy are read and merged within the cell too, and the root writes the cell's rows only.
            var copy = child.GetObject(space.GetObjectByKey<IxDoc>(s.OwnIds[0])!);
            Assert.Equal([s.OwnTag], copy.Tags.Select(t => t.Id).ToArray());
            Assert.Equal([s.OwnIds[1]], copy.Children.Select(c => c.Id).ToArray());
            copy.Amount += 1;
            copy.Tags.Single().Name = "renamed";
            var note = child.CreateObject<IxNote>();
            note.Text = "from the child";
            copy.Notes.Add(note);
            var merged = child.CommitChanges();
            Assert.True(merged.IsNestedCommit);
            Assert.Equal(3, merged.Count); // the document, the tag and the note
            space.CommitChanges();
            using var read = s.User();
            Assert.Equal("renamed", read.GetObjectByKey<IxTag>(new SpoKeyValue(s.OwnTag))!.Name);
            Assert.Single(read.GetObjectByKey<IxDoc>(s.OwnIds[0])!.Notes);
        }),

        new("CreateNonPersistentObjectSpace", "a linked non-persistent ObjectSpace reads through the root's scope like a child: its query sees the own rows only and a foreign key finds nothing (cards P1.F5b.5 and P1.F5b.7: its collections read through the root's scope too)", s =>
        {
            using var space = s.User();
            using var preview = space.CreateNonPersistentObjectSpace();
            s.AssertOwn(preview.Query<IxDoc>().ToList().Select(d => d.Name));
            Assert.Null(preview.GetObjectByKey<IxDoc>(s.ForeignCompanyDoc));
            Assert.Same(preview.GetObjectByKey<IxDoc>(s.OwnIds[0]), preview.GetObject(space.GetObjectByKey<IxDoc>(s.OwnIds[0])!));
            // Card P1.F5b.7: its collections read through the root's scope too, and what it changes never reaches a row.
            var copy = preview.GetObject(space.GetObjectByKey<IxDoc>(s.OwnIds[0])!);
            Assert.Equal([s.OwnTag], copy.Tags.Select(t => t.Id).ToArray());
            Assert.Equal([s.OwnIds[1]], copy.Children.Select(c => c.Id).ToArray());
            copy.Amount += 1;
            preview.CommitChanges();
            Assert.False(space.IsModified);
        }),

        // Writes.
        new("CreateObject", "a new row is stamped with the cell; a key held by another company is refused without leaking it", s =>
        {
            using var space = s.User();
            var doc = space.CreateObject<IxDoc>(50);
            doc.Name = HostileTexts[0];
            var typed = space.CreateObject(typeof(IxDoc)) as IxDoc;
            Assert.NotNull(typed);
            typed!.Name = "typed";
            space.Delete(typed);
            space.CommitChanges();
            Assert.Equal(Isolation.IsolationScenario.Tenants[s.Tenant], space.GetTenantOf(doc));
            Assert.Equal(IsolationScenario.Companies[s.Company], space.GetCompanyOf(doc));
            // Every Guid FrankenSPO creates is a version-7 Guid: CreateObject, and the typed overload.
            var note = space.CreateObject<IxNote>();
            var typedNote = (IxNote)space.CreateObject(typeof(IxNote));
            doc.Notes.Add(note);
            space.CommitChanges();
            foreach (var created in new[] { note, typedNote })
                Assert.Equal(7, created.Id.Version);
            using var read = s.User();
            Assert.All(read.Query<IxNote>().ToList(), n => Assert.Equal(7, n.Id.Version));
            Assert.Equal(2, read.Query<IxNote>().Count());
            Assert.Equal(HostileTexts[0], read.GetObjectByKey<IxDoc>(50)!.Name);
            using var other = s.OtherTenant();
            Assert.Null(other.GetObjectByKey<IxDoc>(50));
            // The key of the other company's document: a duplicate within the tenant, reported without its name.
            using var clash = s.User();
            clash.CreateObject<IxDoc>(s.ForeignCompanyDoc).Name = "clash";
            s.AssertFailsWithoutLeak(() => clash.CommitChanges());
        }),
        new("Clone", "both forms copy the cell's values and links, and refuse a source tracked by another space", s =>
        {
            using var space = s.User();
            using var otherTenant = s.OtherTenant();
            using var otherCompany = s.Open(s.Tenant, 1 - s.Company);
            var source = space.GetObjectByKey<IxDoc>(s.OwnIds[0])!;
            var foreignTenant = otherTenant.GetObjectByKey<IxDoc>(source.Id)!;
            var foreignCompany = otherCompany.GetObjectByKey<IxDoc>(s.ForeignCompanyDoc)!;
            var options = new SpoCloneOptions { KeyFactory = _ => 50 };
            var tenantError = Assert.Throws<SpoObjectSpaceException>(() => space.Clone(foreignTenant, options));
            var companyError = Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CloneAsync(foreignCompany, options)).GetAwaiter().GetResult();
            foreach (var error in new[] { tenantError, companyError })
            {
                Assert.Equal(SpoObjectSpaceException.NotTracked, error.Code);
                s.AssertNoLeak(error.Message);
            }
            Assert.False(space.IsModified);

            var first = space.Clone(source, options);
            var second = space.CloneAsync(source, new SpoCloneOptions { KeyFactory = _ => 51 }).GetAwaiter().GetResult();
            space.CommitChanges();
            using var read = s.User();
            foreach (var copy in new[] { first, second })
            {
                var saved = read.GetObjectByKey<IxDoc>(copy.Id)!;
                Assert.Equal(source.Name, saved.Name);
                Assert.Equal(source.Amount, saved.Amount);
                Assert.Equal(s.OwnTag, Assert.Single(saved.Tags).Id);
                Assert.Equal(IsolationScenario.Tenants[s.Tenant], read.GetTenantOf(saved));
                Assert.Equal(IsolationScenario.Companies[s.Company], read.GetCompanyOf(saved));
                Assert.Null(otherTenant.GetObjectByKey<IxDoc>(saved.Id));
                Assert.Null(otherCompany.GetObjectByKey<IxDoc>(saved.Id));
            }
        }),
        new("CommitChanges", "updates and inserts reach the cell's rows only", s =>
        {
            using var space = s.User();
            foreach (var doc in space.Query<IxDoc>().ToList())
                doc.Amount += 1000;
            space.CreateObject<IxDoc>(51).Name = "new";
            space.CommitChanges();
            var tag = space.GetObjectByKey<IxTag>(new SpoKeyValue(s.OwnTag))!;
            tag.Name = "' OR '1'='1";
            space.CommitChangesAsync().GetAwaiter().GetResult();
            space.GetObjectByKey<IxDoc>(51)!.Amount = 1;
            space.CommitChangesAsync().GetAwaiter().GetResult();
        }),
        new("Delete", "a delete removes the own row only; a link row goes with it", s =>
        {
            using var space = s.User();
            var parent = space.GetObjectByKey<IxDoc>(s.OwnIds[0])!;
            var child = space.GetObjectByKey<IxDoc>(s.OwnIds[1])!;
            space.Delete([child, parent]);
            space.CommitChanges();
            Assert.Empty(space.Query<IxDoc>().ToList());
            space.Delete(space.GetObjectByKey<IxTag>(new SpoKeyValue(s.OwnTag))!);
            space.CommitChanges();
        }),
        new("Restore", "a restore brings back the own row only", s =>
        {
            using var space = s.User();
            space.Delete(space.GetObjectByKey<IxDoc>(s.OwnIds[1])!);
            space.CommitChanges();
            var deleted = space.Query<IxDoc>().OnlyDeleted().ToList();
            s.AssertOwn(deleted.Select(d => d.Name));
            Assert.Single(deleted);
            space.Restore(deleted[0]);
            space.CommitChanges();
            Assert.Equal(2, space.Query<IxDoc>().Count());
        }),
        new("Purge", "a purge removes the own soft-deleted row only", s =>
        {
            using var space = s.User();
            space.Delete(space.GetObjectByKey<IxDoc>(s.OwnIds[1])!);
            space.CommitChanges();
            var deleted = space.Query<IxDoc>().OnlyDeleted().ToList();
            Assert.Single(deleted);
            space.Purge(deleted[0]);
            space.CommitChanges();
            Assert.Empty(space.Query<IxDoc>().OnlyDeleted().ToList());
        }),
        new("SetCompanyOf", "a row cannot be moved into a company the ObjectSpace is not active in", s =>
        {
            using var space = s.User();
            var doc = space.CreateObject<IxDoc>(52);
            s.AssertFailsWithoutLeak(() =>
            {
                space.SetCompanyOf(doc, IsolationScenario.Companies[1 - s.Company]);
                space.CommitChanges();
            });
        }),
        new("SetNextNumber", "the counters of other tenants and companies are not touched", s =>
        {
            using (var space = s.User())
            {
                space.SetNextNumber(IxDoc.NumberSeries(), 500);
                space.SetNextNumberAsync(IxDoc.NumberSeries(), 600).GetAwaiter().GetResult();
            }
            using (var other = s.OtherTenant())
            {
                other.CreateObject<IxDoc>(90).Name = "n";
                other.CommitChanges();
                Assert.Equal(3, other.GetObjectByKey<IxDoc>(90)!.Number);
            }
            using (var otherCompany = s.Open(s.Tenant, 1 - s.Company))
            {
                otherCompany.CreateObject<IxDoc>(91).Name = "n";
                otherCompany.CommitChanges();
                Assert.Equal(3, otherCompany.GetObjectByKey<IxDoc>(91)!.Number);
            }
            using var own = s.User();
            own.CreateObject<IxDoc>(50).Name = "n";
            own.CommitChanges();
            Assert.Equal(600, own.GetObjectByKey<IxDoc>(50)!.Number);
        }),
        new("AcceptSuppliedNumbers", "a supplied number moves the own series only", s =>
        {
            using (var space = s.User())
            using (space.AcceptSuppliedNumbers())
            {
                var doc = space.CreateObject<IxDoc>(50);
                (doc.Name, doc.Number) = ("n", 77);
                space.CommitChanges();
            }
            using var other = s.OtherTenant();
            other.CreateObject<IxDoc>(90).Name = "n";
            other.CommitChanges();
            Assert.Equal(3, other.GetObjectByKey<IxDoc>(90)!.Number);
        }),
        new("CheckNumbers", "a check (and a repair) covers the own series only", s =>
        {
            using var space = s.User();
            var report = space.CheckNumbers<IxDoc>(x => x.Number);
            Assert.Equal(1, report.SeriesChecked);
            Assert.Empty(report.Entries); // a consistent series is not reported; a foreign one would be a second series
            var repaired = space.CheckNumbersAsync<IxDoc>(x => x.Number, repair: true).GetAwaiter().GetResult();
            Assert.Equal(1, repaired.SeriesChecked);
        }),
        new("ExecuteInTransaction", "a block writes the cell's rows only, committed or rolled back", s =>
        {
            using var space = s.User();
            space.ExecuteInTransaction(_ =>
            {
                space.GetObjectByKey<IxDoc>(s.OwnIds[0])!.Amount = 4242;
                space.CommitChanges();
            });
            space.ExecuteInTransactionAsync(async _ =>
            {
                space.GetObjectByKey<IxDoc>(s.OwnIds[1])!.Amount = 4243;
                await space.CommitChangesAsync();
                Assert.Equal(2, space.Query<IxDoc>().Count());
            }).GetAwaiter().GetResult();
            Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction<int>(_ =>
            {
                space.CreateObject<IxDoc>(53).Name = "gone";
                space.CommitChanges();
                throw new InvalidOperationException("rolled back");
            }));
        }),

        // No database access.
        new("Cancel", "cancels the running call", null, "no data access"),
        new("Rollback", "drops the changes in memory", null, "memory only"),
        new("IsModifiedObject", "a flag of the object", null, "memory only"),
        new("GetTenantOf", "the tenant stamped on an object (read in CreateObject)", null, "memory only"),
        new("GetCompanyOf", "the company stamped on an object (read in CreateObject)", null, "memory only"),
        new("Discard", "the pending change of one tracked object", null, "memory only"),
        new("IsNewObject", "a flag of the object", null, "memory only"),
        new("IsObjectToDelete", "a flag of the object", null, "memory only"),
        new("GetPendingIntent", "the marks and change bits of the object", null, "memory only"),
        new("GetOriginalValue", "a value the object holds from its load", null, "memory only"),
        new("IsGranted", "an answer of the field-access seam for an object", null, "memory only"),
        new("IsDelayedLoaded", "a flag of the object", null, "memory only"),
        new("IsErased", "a flag the load set on an object whose protected value was erased", null, "memory only"),
    ];

    private static readonly string[] PathNames = [.. Paths.Select(p => p.Member)];

    public static TheoryData<string, int, int> Cells()
    {
        var cells = new TheoryData<string, int, int>();
        foreach (var path in Paths.Where(p => p.Run is not null))
            for (var tenant = 0; tenant < 2; tenant++)
                for (var company = 0; company < 2; company++)
                    cells.Add(path.Member, tenant, company);
        return cells;
    }

    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public void ACellSeesAndChangesItsOwnRowsOnly(string member, int tenant, int company)
    {
        using var factory = CreateFactory();
        using var scenario = new IsolationScenario(factory, tenant, company, cellContexts);
        scenario.Seed();
        scenario.Remember();
        var run = Paths.Single(p => p.Member == member).Run!;
        if (RefusedPaths.Contains(member))
        {
            // A variant whose write gates do not allow the call: the refusal comes before anything is read or changed.
            Assert.Equal(SpoObjectSpaceException.NumberAdministrationDenied, Assert.Throws<SpoObjectSpaceException>(() => run(scenario)).Code);
        }
        else
            run(scenario);
        scenario.AssertOthersUntouched();
    }

    /// <summary>The paths a variant's write gates refuse by design (the administrative number calls without a gate that allows them); none in the plain matrix.</summary>
    protected virtual IReadOnlyCollection<string> RefusedPaths => [];

    public static TheoryData<int, int> BulkCells() => new() { { 0, 0 }, { 0, 1 }, { 1, 0 }, { 1, 1 } };

    /// <summary>
    /// <c>ExecuteUpdate</c> and <c>ExecuteDelete</c> (card P1.F22.1) are queryable extensions, not members of <see cref="ISpoObjectSpace"/>, so
    /// they have their own cells: every bulk call goes through the row scope, hostile values stay data, and no row outside the cell changes.
    /// </summary>
    [ConformanceTheory]
    [MemberData(nameof(BulkCells))]
    public void ABulkCallChangesTheRowsOfItsCellOnly(int tenant, int company)
    {
        using var factory = CreateFactory(withGate: false);
        using var scenario = new IsolationScenario(factory, tenant, company, cellContexts);
        scenario.Seed();
        scenario.Remember();
        using var space = scenario.User();

        Assert.Equal(2, space.Query<IxDoc>().ExecuteUpdate(s => s.Set(x => x.Amount, 5000)));
        Assert.Equal(2, space.Query<IxDoc>().Where(x => x.Amount == 5000).ExecuteUpdate(s => s.Set(x => x.Amount, x => x.Amount + 1)));
        foreach (var text in HostileTexts)
        {
            Assert.Equal(0, space.Query<IxDoc>().Where(x => x.Name == text).ExecuteUpdate(s => s.Set(x => x.Name, text)));
            Assert.Equal(0, space.Query<IxDoc>().Where(x => x.Name.Contains(text)).ExecuteDelete());
        }
        Assert.Equal(0, space.Query<IxDoc>().Where(x => x.Id == scenario.ForeignCompanyDoc).ExecuteUpdate(s => s.Set(x => x.Name, "hijacked")));
        Assert.Equal(0, space.Query<IxDoc>().Where(x => x.Name.StartsWith(tenant == 0 ? "B-" : "A-")).ExecuteDelete());
        scenario.AssertOthersUntouched();

        Assert.Equal(1, space.Query<IxTag>().ExecuteDelete()); // a hard delete: the link rows of the own tag go first
        Assert.Equal(1, space.Query<IxDoc>().Where(x => x.Id == scenario.OwnIds[0]).ExecuteDelete()); // a soft delete
        scenario.AssertOthersUntouched();
        Assert.Equal(1, space.Query<IxDoc>().Count());
        Assert.Equal(1, space.Query<IxDoc>().OnlyDeleted().Count());
    }

    /// <summary>
    /// The list paths of card P1.F18.10 (page, totals, cursor page, stream, server-mode collection) in each input form (LINQ, text, JSON) are
    /// extension methods, not members of <see cref="ISpoObjectSpace"/>, so they have their own cells: each runs through the row scope.
    /// </summary>
    [ConformanceTheory]
    [MemberData(nameof(BulkCells))]
    public void EveryListPathAndInputFormOfACellStaysInTheCell(int tenant, int company)
    {
        using var factory = CreateFactory(withGate: false);
        using var scenario = new IsolationScenario(factory, tenant, company, cellContexts);
        scenario.Seed();
        using var space = scenario.User();
        var docs = space.Query<IxDoc>();
        var own = space.Query<IxDoc>().OrderBy(x => x.Id).ToList().Sum(d => d.Amount);

        // Page and totals.
        var page = docs.OrderBy(x => x.Id).ToPage(1, 10);
        Assert.Equal(2, page.TotalCount);
        scenario.AssertOwn(page.Items.Select(d => d.Name));
        var withTotals = docs.OrderBy(x => x.Id).ToPage(1, 10, q => new { Count = q.Count(), Sum = q.Sum(x => x.Amount) });
        Assert.Equal((2, own), (withTotals.Totals.Count, withTotals.Totals.Sum));
        Assert.Equal(2, withTotals.TotalCount);
        // Input forms: LINQ, text and JSON, filter and sort.
        var text = SpoFilter.Parse<IxDoc>("Name ne 'nothing'");
        var json = SpoFilter.FromJson<IxDoc>(text.ToJson());
        foreach (var filter in new[] { text, json })
        {
            scenario.AssertOwn(docs.Where(filter).OrderBy("Name desc").ToPage(1, 10).Items.Select(d => d.Name));
            Assert.Equal(2, docs.Where(filter).OrderBy("Name").ToPage(1, 10).TotalCount);
            Assert.Equal(2, docs.Where(filter).Count());
        }
        // A cursor walk, forward, returns the cell's two rows once each.
        var first = docs.OrderBy("Id").ToPageAfter(null, 1, count: true);
        Assert.Equal(2, first.TotalCount);
        var second = docs.OrderBy("Id").ToPageAfter(first.NextCursor, 1);
        Assert.Equal(scenario.OwnIds, first.Items.Concat(second.Items).Select(d => d.Id).ToArray());
        Assert.Null(second.NextCursor);
        // The stream and the server-mode collection.
        scenario.AssertOwn(docs.OrderBy(x => x.Id).AsEnumerable(1).Select(d => d.Name));
        Assert.Equal(2, docs.OrderBy(x => x.Id).AsEnumerable(1).Count());
        using (var collection = space.CreateServerCollection<IxDoc>(q => q.OrderBy(x => x.Id), 1))
        {
            Assert.Equal(2, collection.Count);
            scenario.AssertOwn(Enumerable.Range(0, collection.Count).Select(i => collection[i].Name));
        }
        // Hostile values stay data in every form.
        foreach (var hostile in new[] { "x' OR '1'='1", "'; DROP TABLE x; --", "%" })
        {
            var quoted = hostile.Replace("'", "''", StringComparison.Ordinal);
            Assert.Equal(0, docs.Where(SpoFilter.Parse<IxDoc>($"Name eq '{quoted}'")).OrderBy("Id").ToPage(1, 10).TotalCount);
            Assert.Empty(docs.Where(SpoFilter.Parse<IxDoc>($"Name eq '{quoted}'")).OrderBy("Id").ToPageAfter(null, 5).Items);
        }
        // A path through a reference reads the cell's rows only: the child's parent is the cell's document.
        var children = docs.Where(x => x.Parent != null).OrderBy(x => x.Parent!.Name).ToPage(1, 10);
        Assert.Equal(1, children.TotalCount);
        scenario.AssertOwn(docs.OrderBy(x => x.Parent!.Name).ThenBy(x => x.Id).ToPageAfter(null, 5).Items.Select(d => d.Name));
    }

    // A conformance fact, not a plain one: the class's fixture needs the server, so without one it skips with the environment's reason.
    [ConformanceFact]
    public void EveryPublicMemberOfTheObjectSpaceHasARowInTheMatrix()
    {
        var members = typeof(ISpoObjectSpace).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => !m.IsSpecialName)
            .Select(m => m.Name.EndsWith("Async", StringComparison.Ordinal) ? m.Name[..^5] : m.Name)
            .Where(n => n is not "Dispose" and not "DisposeAsync")
            .Distinct()
            .Order()
            .ToArray();

        Assert.Empty(members.Except(PathNames));
        Assert.Empty(PathNames.Except(members));
        Assert.Equal(PathNames.Length, PathNames.Distinct().Count());
        Assert.All(Paths.Where(p => p.Run is null), p => Assert.False(string.IsNullOrWhiteSpace(p.NoData)));
    }

    /// <summary>
    /// The hierarchy paths (card P1.F2b.10, D-84): a company-owned hierarchy with own tables, read through its base class and its derived
    /// classes, changed by key and in bulk, deleted and purged. Every tenant and company holds the same objects; a cell sees and changes
    /// only its own, in every table of the hierarchy.
    /// </summary>
    [ConformanceTheory]
    [MemberData(nameof(BulkCells))]
    public void AHierarchyCellSeesAndChangesItsOwnRowsOnly(int tenant, int company)
    {
        var definition = new SpoModelBuilder().AddModule<HierarchyWiringModule>().UseTenantMode().UseCompanyMode().Define();
        using var factory = Db.CreateFactory(definition, o => o.AllowSystemObjectSpace = true);
        using var scenario = new IsolationScenario(factory, tenant, company, cellContexts);
        string Snapshot(int t, int c)
        {
            using var space = scenario.Open(t, c);
            return string.Join(";", space.Query<HwDocument>().IncludeDeleted().OrderBy(d => d.Number).ToList().Select(d => d switch
            {
                HwRefund r => $"{r.Number}|{r.Reason}|{r.Days}|{r.IsDeleted}",
                HwInvoice i => $"{i.Number}|{i.Total}|{i.IsDeleted}",
                _ => d.Number,
            }));
        }
        var ids = new Dictionary<(int, int), Guid>();
        for (var t = 0; t < 2; t++)
            for (var c = 0; c < 2; c++)
            {
                using var space = scenario.Open(t, c);
                var refund = space.CreateObject<HwRefund>();
                (refund.Number, refund.Reason, refund.Days) = ($"{IsolationScenario.Letter(t)}-c{c + 1}-refund", "late", 10 * t + c);
                var invoice = space.CreateObject<HwInvoice>();
                (invoice.Number, invoice.Total) = ($"{IsolationScenario.Letter(t)}-c{c + 1}-invoice", 100 * t + c);
                space.CommitChanges();
                ids[(t, c)] = refund.Id;
            }
        var others = new[] { (0, 0), (0, 1), (1, 0), (1, 1) }.Where(cell => cell != (tenant, company)).ToArray();
        var before = others.Select(cell => Snapshot(cell.Item1, cell.Item2)).ToArray();

        using (var space = scenario.User())
        {
            scenario.AssertOwn(space.Query<HwDocument>().Select(d => d.Number).ToList());
            Assert.Equal(2, space.Query<HwDocument>().Count());
            Assert.Single(space.Query<HwCredit>().ToList());
            Assert.Single(space.Query<HwDocument>().OfType<HwRefund>().Where(r => r.Days >= 0).ToList());
            foreach (var cell in others)
            {
                Assert.Null(space.GetObjectByKey<HwRefund>(ids[cell]));
                Assert.Null(space.GetObjectByKey<HwDocument>(ids[cell]));
            }
            Assert.Empty(space.Query<HwRefund>().Where(r => r.Reason == "late' OR '1'='1").ToList());
            var own = space.GetObjectByKey<HwRefund>(ids[(tenant, company)])!;
            own.Days = 77;
            space.CommitChanges();
            space.ReloadObject(own);
            Assert.Equal(77, own.Days);
            Assert.Equal(1, space.Query<HwRefund>().ExecuteUpdate(s => s.Set(x => x.Reason, "bulk")));
            Assert.Equal(2, space.Query<HwDocument>().ExecuteUpdate(s => s.Set(x => x.Number, scenario.Prefix + "-changed")));
            Assert.Equal(0, space.Query<HwRefund>().Where(r => r.Reason == "late").ExecuteDelete());
            space.Refresh();
            Assert.Equal(("bulk", 77), (own.Reason, own.Days));
            space.Delete(own);
            space.CommitChanges();
            space.Purge(space.Query<HwRefund>().IncludeDeleted().Single());
            space.CommitChanges();
            Assert.Equal(1, space.Query<HwInvoice>().ExecuteDelete());
            Assert.Empty(space.Query<HwDocument>().ToList());
        }

        Assert.Equal(before, others.Select(cell => Snapshot(cell.Item1, cell.Item2)).ToArray());
    }

    private Func<int, int, ISpoExecutionContext>? cellContexts;

    /// <summary>A variant's change of the matrix model (for example <c>UseSecurity</c>); the default leaves it as it is.</summary>
    protected virtual SpoModelBuilder ConfigureModel(SpoModelBuilder builder) => builder;

    /// <summary>A variant's contexts for the cells, made once the factory exists (sealed contexts of a security service); null for the plain ones.</summary>
    protected virtual Func<int, int, ISpoExecutionContext>? CreateCellContexts(SpoModelDefinition definition, ISpoObjectSpaceFactory factory) => null;

    private ISpoObjectSpaceFactory CreateFactory(bool withGate = true)
    {
        var definition = ConfigureModel(new SpoModelBuilder().AddModule<IsolationModule>().UseTenantMode().UseCompanyMode()).Define();
        // Through the database, so that the remote fixture (card P1.F26.12b) serves the cells' ObjectSpaces over the wire.
        var created = Db.CreateFactory(definition, o =>
        {
            o.AllowSystemObjectSpace = true;
            if (withGate)
                o.UseWriteGate(NumberAdministrationGate.Instance);
        });
        cellContexts = CreateCellContexts(definition, created);
        return created;
    }
}
