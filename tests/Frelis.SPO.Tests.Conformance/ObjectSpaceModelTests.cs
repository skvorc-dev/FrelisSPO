using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Random sequences of ordinary calls, checked after every step against a reference model of plain dictionaries that follows the
/// documented behaviour (<c>objectspace.md</c>, <c>tracking.md</c>, <c>associations.md</c>, <c>nested.md</c>, <c>transactions.md</c>):
/// object states, values, both ends of the associations, and after a commit a fresh ObjectSpace and the rows. A failing sequence is
/// shortened by dropping steps and printed with its seed. <c>SPO_STATE_SEEDS</c> runs more seeds than the committed set, from <c>SPO_STATE_FIRST</c> on.
/// </summary>
public abstract class ObjectSpaceModelTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int Seeds = 24;
    private const int Length = 45;

    // The rows every sequence starts from; half of the sequences read them again in a new ObjectSpace before they go on.
    private static readonly SmoStep[] Start =
    [
        new(SmoOp.Create, 0), new(SmoOp.Create, 0), new(SmoOp.Create, 1), new(SmoOp.Create, 1), new(SmoOp.Create, 2),
        new(SmoOp.Create, 3, 0), new(SmoOp.Create, 3, 1), new(SmoOp.Create, 4), new(SmoOp.Create, 4),
        new(SmoOp.SetReference, 0, 1), new(SmoOp.SetReference, 1, 2), new(SmoOp.Link, 0, 0), new(SmoOp.Link, 1, 1),
        new(SmoOp.Commit),
    ];

    [ConformanceFact]
    public void TheObjectSpaceAgreesWithTheReferenceModelAfterEveryStep()
    {
        var more = int.TryParse(Environment.GetEnvironmentVariable("SPO_STATE_SEEDS"), CultureInfo.InvariantCulture, out var n);
        var model = NewModel();
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // SPO_STATE_FIRST starts a long run later, to go on where another one stopped or to repeat one seed.
        var seed = more && int.TryParse(Environment.GetEnvironmentVariable("SPO_STATE_FIRST"), CultureInfo.InvariantCulture, out var first) ? first : 1;
        // A long run stops by itself after seven minutes and reports one sequence per failing check.
        for (; seed <= (more ? n : Seeds) && (more ? clock.Elapsed < TimeSpan.FromMinutes(7) : failures.Count == 0); seed++)
        {
            var steps = Start.ToList();
            if (seed % 2 == 0)
                steps.Add(new SmoStep(SmoOp.OtherChanges, 0, -1));
            steps.AddRange(SmoRandom.Sequence((ulong)seed, Length));
            if (Run(model, steps) is not { } failure || failures.ContainsKey(failure.Check))
                continue;
            var (shorter, what) = Shorten(model, steps, failure);
            failures[failure.Check] = $"seed {seed}: {what}\n  [{string.Join(", ", shorter)}]";
        }
        Assert.True(failures.Count == 0, $"{seed - 1} seeds run\n" + string.Join("\n", failures.Values));
        if (more)
            Assert.Fail($"{seed - 1} seeds run, no disagreement");
    }

    private SpoModel NewModel()
    {
        var model = new SpoModelBuilder().AddModule<ObjectSpaceModelModule>().Build(NewProvider());
        using (Db.OpenObjectSpace(model)) { }
        return model;
    }

    private (List<SmoStep> Steps, Failure What) Shorten(SpoModel model, List<SmoStep> steps, Failure failure)
    {
        steps = steps.Take(failure.Step + 1).ToList();
        for (var changed = true; changed;)
        {
            changed = false;
            for (var i = steps.Count - 1; i >= 0; i--)
            {
                if (i >= steps.Count)
                    continue;
                var candidate = steps.ToList();
                candidate.RemoveAt(i);
                if (Run(model, candidate) is { } other && other.Check == failure.Check)
                    (steps, failure, changed) = (candidate.Take(other.Step + 1).ToList(), other, true);
            }
        }
        return (steps, failure);
    }

    private sealed record Failure(int Step, string Check, string Detail)
    {
        public override string ToString() => $"step {Step} {Check}: {Detail}";
    }

    private Failure? Run(SpoModel model, List<SmoStep> steps)
    {
        foreach (var table in new[] { "SmoTags", "SmoLine", "SmoItem", "SmoTag", "SmoOwner" })
            Db.Execute($"DELETE FROM \"{table}\"");
        using var runner = new Runner(this, model);
        for (var i = 0; i < steps.Count; i++)
        {
            try
            {
                runner.Apply(steps[i]);
                runner.Compare();
            }
            catch (Mismatch mismatch)
            {
                return new Failure(i, mismatch.Check, mismatch.Message);
            }
            catch (Exception exception)
            {
                return new Failure(i, "threw " + (Code(exception) ?? exception.GetType().Name), exception.Message);
            }
        }
        return null;
    }

#pragma warning disable CA1064 // Never leaves the class.
    private sealed class Mismatch(string check, string message) : Exception(message)
#pragma warning restore CA1064
    {
        public string Check { get; } = check;
    }

    private static void Same<T>(string check, T expected, T actual, string where)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Mismatch(check, $"{where}: expected {expected?.ToString() ?? "null"}, actual {actual?.ToString() ?? "null"}");
    }

    private static string? Code(Exception exception) => exception.GetType().GetProperty("Code")?.GetValue(exception) as string;

    private static string Short(Guid id) => id.ToString("N")[..8];

    private sealed class Runner : IDisposable
    {
        private readonly ObjectSpaceModelTests _tests;
        private readonly SpoModel _model;
        private readonly SortedDictionary<Guid, SmoRow> _rows = [];
        private readonly HashSet<(Guid Owner, Guid Tag)> _links = [];
        private readonly Dictionary<Guid, SPOBaseObject> _handles = [];
        private readonly Dictionary<Guid, SPOBaseObject> _childHandles = [];
        private ISpoObjectSpace _space;
        private SmoSession _main = new();
        private ISpoObjectSpace? _childSpace;
        private SmoSession? _child;
        // The objects the parent had marked for delete when the child was made.
        private HashSet<Guid> _hiddenOwners = [];
        private int _ids;
        private int _codes;

        public Runner(ObjectSpaceModelTests tests, SpoModel model)
        {
            (_tests, _model) = (tests, model);
            _space = tests.Db.OpenObjectSpace(model);
        }

        public void Dispose()
        {
            _childSpace?.Dispose();
            _space.Dispose();
        }

        private SmoSession Session => _child ?? _main;
        private ISpoObjectSpace Space => _childSpace ?? _space;

        private SPOBaseObject Handle(Guid id)
        {
            if (_child is null)
                return _handles[id];
            if (!_childHandles.TryGetValue(id, out var copy))
                _childHandles.Add(id, copy = (SPOBaseObject)_childSpace!.GetObject((SPOLiteObject)_handles[id]));
            return copy;
        }

        private static T? Pick<T>(IEnumerable<T> candidates, int number)
            where T : class
        {
            var list = candidates.ToList();
            return list.Count == 0 ? null : list[number % list.Count];
        }

        private IEnumerable<SmoObject> Live(params SmoKind[] kinds) =>
            Session.Objects.Values.Where(o => !o.Deleted && (kinds.Length == 0 || kinds.Contains(o.Kind)));

        public void Apply(SmoStep step)
        {
            var (op, a, b) = step;
            switch (op)
            {
                case SmoOp.Create:
                    Create((SmoKind)(a % 5), b);
                    break;
                case SmoOp.Set when Pick(Live(), a) is { } target:
                    Set(target, target.Kind == SmoKind.Special && b % 2 == 1 ? "Extra" : "Rank", b % 4);
                    break;
                case SmoOp.SetSame when Pick(Live(), a) is { } target:
                    if (b % 2 == 1 && !Hidden(target) && target.Values.TryGetValue("Owner", out var current) && (current is not Guid c || Session.Live(c)))
                        SetOwner(target, (Guid?)current);
                    else
                        Set(target, "Rank", (int)target.Values["Rank"]!);
                    break;
                case SmoOp.SetBack when Pick(Live().Where(static o => o.Original.Count > 0), a) is { } target:
                    var name = target.Original.Keys.Order(StringComparer.Ordinal).ElementAt(b % target.Original.Count);
                    var original = target.Original[name];
                    if (name != "Owner")
                        Set(target, name, original);
                    else if (!Hidden(target) && (original is not Guid o || Session.Live(o)))
                        SetOwner(target, (Guid?)original);
                    break;
                case SmoOp.SetReference when Pick(Live(SmoKind.Item, SmoKind.Special, SmoKind.Line), a) is { } target:
                    var owners = Live(SmoKind.Owner).Select(static o => (Guid?)o.Id).ToList();
                    if (target.Kind != SmoKind.Line)
                        owners.Insert(0, null);
                    if (owners.Count > 0)
                        SetOwner(target, owners[b % owners.Count]);
                    break;
                case SmoOp.CollectionAdd when Pick(Live(SmoKind.Item, SmoKind.Special, SmoKind.Line), a) is { } child && Pick(Live(SmoKind.Owner), b) is { } owner:
                    var into = (SmoOwner)Handle(owner.Id);
                    if (child.Kind == SmoKind.Line)
                        into.Lines.Add((SmoLine)Handle(child.Id));
                    else
                        into.Items.Add((SmoItem)Handle(child.Id));
                    child.Set("Owner", owner.Id);
                    break;
                case SmoOp.CollectionRemove when Pick(Live(SmoKind.Item, SmoKind.Special, SmoKind.Line)
                    .Where(o => o.Values["Owner"] is Guid id && Session.Live(id)), a) is { } child:
                    var from = (SmoOwner)Handle((Guid)child.Values["Owner"]!);
                    // A collection read again after someone else deleted the row does not list it, so there is nothing to remove.
                    if (_rows.TryGetValue(child.Id, out var stored) && stored.Deleted && child.Kind != SmoKind.Line && !from.Items.Contains((SmoItem)Handle(child.Id)))
                        break;
                    if (child.Kind == SmoKind.Line)
                    {
                        from.Lines.Remove((SmoLine)Handle(child.Id));
                        Deleted(child);
                    }
                    else
                    {
                        from.Items.Remove((SmoItem)Handle(child.Id));
                        child.Set("Owner", null);
                    }
                    break;
                case SmoOp.Link or SmoOp.Unlink when Pick(Live(SmoKind.Owner), a) is { } owner && Pick(Live(SmoKind.Tag), b) is { } tag:
                    var (left, right) = ((SmoOwner)Handle(owner.Id), (SmoTag)Handle(tag.Id));
                    if (op == SmoOp.Link)
                    {
                        if (b % 2 == 0)
                            left.Tags.Add(right);
                        else
                            right.Owners.Add(left);
                        Session.Link(owner.Id, tag.Id);
                    }
                    else
                    {
                        if (b % 2 == 0)
                            left.Tags.Remove(right);
                        else
                            right.Owners.Remove(left);
                        Session.Unlink(owner.Id, tag.Id);
                    }
                    break;
                case SmoOp.Delete when Pick(Live().Where(MayDelete), a) is { } target:
                    Space.Delete((SPOLiteObject)Handle(target.Id));
                    Deleted(target);
                    break;
                case SmoOp.DuplicateCode when Pick(Live(SmoKind.Owner), a) is { } owner
                    && Pick(_rows.Where(r => r.Value.Kind == SmoKind.Owner && r.Key != owner.Id).Select(static r => (string)r.Value.Values["Code"]!), b) is { } code:
                    Set(owner, "Code", code);
                    break;
                case SmoOp.FreshCodes:
                    foreach (var owner in Live(SmoKind.Owner).Where(static o => o.IsNew || o.Original.ContainsKey("Code")).ToList())
                        Set(owner, "Code", NextCode());
                    break;
                case SmoOp.Commit when _child is null:
                    Commit();
                    break;
                case SmoOp.Rollback:
                    Space.Rollback();
                    if (_child is null)
                        Rollback();
                    else
                        ResetChild();
                    break;
                case SmoOp.Reload when Pick(Session.Objects.Values.Where(o => !Session.Added.Concat(Session.Removed).Any(l => l.Owner == o.Id || l.Tag == o.Id)), a) is { } target:
                    Reload(target);
                    break;
                case SmoOp.Refresh:
                    Space.Refresh();
                    if (_child is null)
                        Refresh();
                    else
                        ResetChild();
                    break;
                case SmoOp.BeginChild when _child is null && !Dangling(_main):
                    _childSpace = _space.CreateNestedObjectSpace();
                    _hiddenOwners = [.. _main.Objects.Values.Where(static o => o.Deleted).Select(static o => o.Id)];
                    ResetChild();
                    break;
                case SmoOp.CommitChild when _child is not null:
                    CommitChild();
                    break;
                case SmoOp.DropChild when _child is not null:
                    _childSpace!.Dispose();
                    (_childSpace, _child) = (null, null);
                    _childHandles.Clear();
                    break;
                // B = -1 is not made by the generator: it reads everything again in a new ObjectSpace, pending changes dropped.
                case SmoOp.OtherChanges when b < 0:
                    if (_child is null)
                        Reopen();
                    break;
                case SmoOp.OtherChanges:
                    OtherChanges(a, b);
                    break;
                case SmoOp.OtherDeletes:
                    OtherDeletes(a);
                    break;
            }
        }

        // In a child, a reference to an object the parent marked for delete before the child read it reads null; what is stored stays until
        // the reference is set. An owner the child itself deleted and committed may still be read, or be null after a reload.
        private bool Hidden(SmoObject item) =>
            _child is not null && item.Values.GetValueOrDefault("Owner") is Guid id && _hiddenOwners.Contains(id);

        private bool DeletedAbove(SmoObject item) =>
            _child is not null && item.Values.GetValueOrDefault("Owner") is Guid id && _main.Objects.TryGetValue(id, out var owner) && owner.Deleted;

        private string NextCode() => "c" + (++_codes).ToString(CultureInfo.InvariantCulture);

        private void Create(SmoKind kind, int b)
        {
            var owner = Pick(Live(SmoKind.Owner), b);
            if (kind == SmoKind.Line && owner is null)
                return;
            var id = new Guid(++_ids, 0, 0, new byte[8]);
            SPOBaseObject created = kind switch
            {
                SmoKind.Owner => Space.CreateObject<SmoOwner>(id),
                SmoKind.Item => Space.CreateObject<SmoItem>(id),
                SmoKind.Special => Space.CreateObject<SmoSpecial>(id),
                SmoKind.Line => Space.CreateObject<SmoLine>(id),
                _ => Space.CreateObject<SmoTag>(id),
            };
            (_child is null ? _handles : _childHandles)[id] = created;
            var item = new SmoObject { Id = id, Kind = kind, IsNew = true };
            item.Values["Rank"] = 0;
            if (kind == SmoKind.Special)
                item.Values["Extra"] = 0;
            if (kind is SmoKind.Item or SmoKind.Special or SmoKind.Line)
                item.Values["Owner"] = null;
            if (kind == SmoKind.Owner)
                item.Values["Code"] = "";
            Session.Objects.Add(id, item);
            if (kind == SmoKind.Owner)
                Set(item, "Code", NextCode());
            if (kind == SmoKind.Line)
                SetOwner(item, owner!.Id);
        }

        private void Set(SmoObject target, string name, object? value)
        {
            var handle = Handle(target.Id);
            switch (handle, name)
            {
                case (SmoOwner o, "Rank"): o.Rank = (int)value!; break;
                case (SmoOwner o, "Code"): o.Code = (string)value!; break;
                case (SmoSpecial s, "Extra"): s.Extra = (int)value!; break;
                case (SmoItem i, "Rank"): i.Rank = (int)value!; break;
                case (SmoLine l, "Rank"): l.Rank = (int)value!; break;
                case (SmoTag t, "Rank"): t.Rank = (int)value!; break;
                default: throw new InvalidOperationException(name);
            }
            target.Set(name, value);
        }

        private void SetOwner(SmoObject target, Guid? owner)
        {
            var value = owner is { } id ? (SmoOwner)Handle(id) : null;
            if (Handle(target.Id) is SmoLine line)
                line.Owner = value;
            else
                ((SmoItem)Handle(target.Id)).Owner = value;
            target.Set("Owner", owner);
        }

        // A new object that is deleted leaves at once. What still refers to it keeps the reference, and the commit refuses that (outside a
        // child; in a child the parent's side of it is not modelled). The documents do not say what happens to a link of it, to a pending
        // link of an object that is deleted, or to a new or moved-in line of a deleted owner: such a delete is not made.
        private bool MayDelete(SmoObject target)
        {
            var referring = Session.Objects.Values.Where(o => o.Values.TryGetValue("Owner", out var r) && r is Guid id && id == target.Id);
            bool Links((Guid Owner, Guid Tag) l) => l.Owner == target.Id || l.Tag == target.Id;
            if (target.IsNew || target.ParentNew)
                return (_child is null ? !referring.Any(static o => o.Kind == SmoKind.Line) : !referring.Any()) && !Session.Added.Concat(Session.Links).Any(Links);
            return !Session.Added.Any(Links)
                && !referring.Any(static o => o.Kind == SmoKind.Line && (o.IsNew || o.ParentNew || o.Original.ContainsKey("Owner")));
        }

        private void Deleted(SmoObject target)
        {
            if (target.IsNew)
                Session.Objects.Remove(target.Id);
            else
                target.Deleted = true;
        }

        // A reference to a new object that was deleted again: no row holds it and none will.
        private bool Dangling(SmoSession session) =>
            session.Objects.Values.Any(o => o.Values.GetValueOrDefault("Owner") is Guid id && !session.Objects.ContainsKey(id) && !_rows.ContainsKey(id));

        private void Rollback()
        {
            foreach (var item in _main.Objects.Values.ToList())
            {
                if (item.IsNew)
                {
                    _main.Objects.Remove(item.Id);
                    continue;
                }
                foreach (var (name, value) in item.Original)
                    item.Values[name] = value;
                item.Original.Clear();
                (item.Deleted, item.Cascaded) = (false, false);
            }
            _main.Added.Clear();
            _main.Removed.Clear();
        }

        private void ResetChild()
        {
            _child = _main.Child();
            _childHandles.Clear();
        }

        private static void Become(SmoObject item, SmoRow row)
        {
            foreach (var (name, value) in row.Values)
                item.Values[name] = value;
            item.Original.Clear();
            (item.Deleted, item.Cascaded) = (false, false);
            item.Version = row.Version;
        }

        private void Reload(SmoObject target)
        {
            var handle = (SPOLiteObject)Handle(target.Id);
            string? expected = null;
            var fromParent = _child is not null && _main.Objects.ContainsKey(target.Id);
            if (fromParent && _main.Objects[target.Id].Deleted)
                expected = "SPO1092";
            else if (!fromParent && target.IsNew)
                expected = "SPO1093";
            else if (!fromParent && _rows[target.Id].Deleted)
                expected = "SPO1092";

            string? actual = null;
            try
            {
                Space.ReloadObject(handle);
            }
            catch (Exception exception) when (Code(exception) is "SPO1092" or "SPO1093")
            {
                actual = Code(exception);
            }
            Same("reload error", expected, actual, $"ReloadObject of {target.Kind} {Short(target.Id)}");

            // What a failed commit marked because of this owner is not marked any more.
            foreach (var line in Session.Objects.Values.Where(o => o.Cascaded && Equals(o.Values["Owner"], target.Id)))
                (line.Deleted, line.Cascaded) = (false, false);

            if (expected == "SPO1092")
                Session.Objects.Remove(target.Id);
            else if (expected is null && fromParent)
            {
                var copy = _main.Objects[target.Id].Copy();
                copy.Original.Clear();
                copy.ParentNew = copy.IsNew;
                copy.IsNew = false;
                _child!.Objects[target.Id] = copy;
            }
            else if (expected is null)
            {
                Become(target, _rows[target.Id]);
            }
        }

        private void Refresh()
        {
            Rollback();
            foreach (var item in _main.Objects.Values.ToList())
            {
                if (_rows[item.Id].Deleted)
                    _main.Objects.Remove(item.Id);
                else
                    Become(item, _rows[item.Id]);
            }
        }

        private void Reopen()
        {
            _space.Dispose();
            _space = _tests.Db.OpenObjectSpace(_model);
            _handles.Clear();
            _main = new SmoSession { Links = [.. _links] };
            var loaded = new List<SPOBaseObject>();
            loaded.AddRange(_space.Query<SmoOwner>().ToList());
            loaded.AddRange(_space.Query<SmoItem>().ToList());
            loaded.AddRange(_space.Query<SmoLine>().ToList());
            loaded.AddRange(_space.Query<SmoTag>().ToList());
            foreach (var handle in loaded)
            {
                var row = _rows[handle.Id];
                var item = new SmoObject { Id = handle.Id, Kind = row.Kind };
                Become(item, row);
                _handles.Add(handle.Id, handle);
                _main.Objects.Add(handle.Id, item);
            }
        }

        private void OtherChanges(int a, int b)
        {
            var id = Pick(_rows.Where(static r => !r.Value.Deleted).Select(static r => r.Key.ToString()), a);
            if (id is null)
                return;
            var key = Guid.Parse(id);
            var row = _rows[key];
            var values = new Dictionary<string, object?>(row.Values, StringComparer.Ordinal) { ["Rank"] = (int)row.Values["Rank"]! + 10 };
            using var other = _tests.Db.OpenObjectSpace(_model);
            switch (row.Kind)
            {
                case SmoKind.Owner: other.GetObjectByKey<SmoOwner>(key)!.Rank += 10; break;
                case SmoKind.Line: other.GetObjectByKey<SmoLine>(key)!.Rank += 10; break;
                case SmoKind.Tag: other.GetObjectByKey<SmoTag>(key)!.Rank += 10; break;
                default: other.GetObjectByKey<SmoItem>(key)!.Rank += 10; break;
            }
            other.CommitChanges();
            _rows[key] = row with { Values = values, Version = row.Version + 1 };
        }

        private void OtherDeletes(int a)
        {
            var id = Pick(_rows.Where(static r => !r.Value.Deleted && r.Value.Kind is SmoKind.Item or SmoKind.Special).Select(static r => r.Key.ToString()), a);
            if (id is null)
                return;
            var key = Guid.Parse(id);
            using var other = _tests.Db.OpenObjectSpace(_model);
            other.Delete(other.GetObjectByKey<SmoItem>(key)!);
            other.CommitChanges();
            _rows[key] = _rows[key] with { Deleted = true, Version = _rows[key].Version + 1 };
        }

        private void Commit()
        {
            var session = _main;
            var doomedOwners = session.Objects.Values.Where(static o => o.Kind == SmoKind.Owner && o.Deleted).Select(static o => o.Id).ToHashSet();
            var cascade = session.Objects.Values.Where(o => !o.Deleted && session.Doomed(o)).Select(static o => o.Id).ToHashSet();
            var pending = session.Objects.Values.Any(static o => o.Pending != "None") || session.Added.Count > 0 || session.Removed.Count > 0;
            var conflict = session.Objects.Values.Any(o => (o.Pending is "Update" or "Delete" || cascade.Contains(o.Id)) && _rows[o.Id].Version != o.Version)
                // A line the commit has to load itself for a deleted owner is read with its current version.
                ;

            // The unique column: the codes as they would be after the commit; a code that moves from one row to another in one commit
            // may fail or not, depending on the order of the statements, which no document promises.
            var codes = _rows.Where(static r => r.Value.Kind == SmoKind.Owner).ToDictionary(static r => r.Key, static r => (string)r.Value.Values["Code"]!);
            var transient = false;
            foreach (var owner in session.Objects.Values.Where(static o => o.Kind == SmoKind.Owner && (o.IsNew || o.Original.ContainsKey("Code"))))
            {
                var code = (string)owner.Values["Code"]!;
                transient |= _rows.Any(r => r.Key != owner.Id && r.Value.Kind == SmoKind.Owner && (string)r.Value.Values["Code"]! == code) || owner.Deleted;
                codes[owner.Id] = code;
            }
            var duplicate = codes.Values.Distinct(StringComparer.Ordinal).Count() != codes.Count;

            string outcome;
            try
            {
                _space.CommitChanges();
                outcome = "success";
            }
            catch (SpoConcurrencyException)
            {
                outcome = "conflict";
            }
            catch (SpoUniqueViolationException)
            {
                outcome = "unique";
            }
            catch (SpoReferencedObjectException)
            {
                outcome = "referenced";
            }
            var allowed = new List<string>();
            // Refused before any statement, so nothing else can be found first.
            if (Dangling(session))
                allowed.Add("referenced");
            else
            {
                if (pending && conflict)
                    allowed.Add("conflict");
                if (pending && (duplicate || transient))
                    allowed.Add("unique");
                if (!pending || (!conflict && !duplicate))
                    allowed.Add("success");
            }
            if (!allowed.Contains(outcome))
                throw new Mismatch("commit outcome", $"CommitChanges: expected {string.Join(" or ", allowed)}, actual {outcome}");
            if (outcome != "success")
            {
                // The lines the failed commit marked stay marked.
                foreach (var id in cascade)
                    (session.Objects[id].Deleted, session.Objects[id].Cascaded) = (true, true);
                CompareRows();
                return;
            }
            if (!pending)
                return;

            foreach (var item in session.Objects.Values.ToList())
            {
                if (item.IsNew)
                {
                    _rows.Add(item.Id, new SmoRow(item.Kind, new(item.Values, StringComparer.Ordinal), 1, false));
                    (item.IsNew, item.Version) = (false, 1);
                }
                else if (item.Deleted || cascade.Contains(item.Id))
                {
                    // The documents do not say whether a soft delete writes the fields that were changed before it: the row decides.
                    var values = new Dictionary<string, object?>(_rows[item.Id].Values, StringComparer.Ordinal);
                    foreach (var name in item.Original.Keys)
                        values[name] = Stored(item.Kind, item.Id, name);
                    _rows[item.Id] = new SmoRow(item.Kind, values, _rows[item.Id].Version + 1, true);
                    session.Objects.Remove(item.Id);
                }
                else if (item.Original.Count > 0)
                {
                    var values = new Dictionary<string, object?>(_rows[item.Id].Values, StringComparer.Ordinal);
                    foreach (var name in item.Original.Keys)
                        values[name] = item.Values[name];
                    item.Version = _rows[item.Id].Version + 1;
                    _rows[item.Id] = new SmoRow(item.Kind, values, item.Version, false);
                    item.Original.Clear();
                }
            }
            // Lines of a deleted owner that this ObjectSpace no longer tracks go with it too.
            foreach (var (id, row) in _rows.Where(r => !r.Value.Deleted && r.Value.Kind == SmoKind.Line && r.Value.Values["Owner"] is Guid o && doomedOwners.Contains(o)).ToList())
            {
                if (!session.Objects.ContainsKey(id))
                    _rows[id] = row with { Deleted = true, Version = row.Version + 1 };
            }
            _links.UnionWith(session.Added);
            _links.ExceptWith(session.Removed);
            session.Links.UnionWith(session.Added);
            session.Links.ExceptWith(session.Removed);
            session.Added.Clear();
            session.Removed.Clear();
            CompareRows();
            CompareFresh();
        }

        private void CommitChild()
        {
            var child = _child!;
            _childSpace!.CommitChanges();
            foreach (var item in child.Objects.Values.Where(static o => o.IsNew))
            {
                _handles[item.Id] = (SPOBaseObject)_space.GetObject((SPOLiteObject)_childHandles[item.Id]);
                _main.Objects.Add(item.Id, item.Copy());
            }
            foreach (var item in child.Objects.Values.Where(static o => !o.IsNew).ToList())
            {
                if (!_main.Objects.TryGetValue(item.Id, out var parent))
                    continue;
                if (item.Deleted)
                {
                    foreach (var name in item.Original.Keys)
                        parent.Set(name, item.Values[name]);
                    if (parent.IsNew)
                        _main.Objects.Remove(item.Id);
                    else
                        parent.Deleted = true;
                    child.Objects.Remove(item.Id);
                    continue;
                }
                foreach (var name in item.Original.Keys)
                    parent.Set(name, item.Values[name]);
            }
            foreach (var (owner, tag) in child.Added)
                _main.Link(owner, tag);
            foreach (var (owner, tag) in child.Removed)
                _main.Unlink(owner, tag);
            // The child stays usable, with clean objects.
            foreach (var item in child.Objects.Values)
            {
                item.ParentNew |= item.IsNew;
                item.IsNew = false;
                item.Original.Clear();
            }
            child.Links.UnionWith(child.Added);
            child.Links.ExceptWith(child.Removed);
            child.Added.Clear();
            child.Removed.Clear();
        }

        public void Compare()
        {
            CompareSpace("parent", _space, _main, _handles);
            if (_child is not null)
                CompareSpace("child", _childSpace!, _child, null);
        }

        private void CompareSpace(string where, ISpoObjectSpace space, SmoSession session, Dictionary<Guid, SPOBaseObject>? handles)
        {
            SPOBaseObject Of(Guid id) => handles is null ? Handle(id) : handles[id];
            var unsure = false;
            foreach (var item in session.Objects.Values)
            {
                var handle = (SPOLiteObject)Of(item.Id);
                var label = $"{where} {item.Kind} {Short(item.Id)}";
                if (item.ParentNew || session.Doomed(item))
                {
                    unsure = true;
                }
                else
                {
                    Same("IsNewObject", item.IsNew, space.IsNewObject(handle), label);
                    Same("GetPendingIntent", item.Pending, space.GetPendingIntent(handle).ToString(), label);
                    Same("IsModifiedObject", item.Pending != "None", space.IsModifiedObject(handle), label);
                }
                if (item.Deleted)
                    continue;
                foreach (var (name, value) in item.Values)
                {
                    var read = Value(handle, name);
                    var shown = name == "Owner" && handles is null && (Hidden(item) || (read is null && DeletedAbove(item))) ? null : value;
                    Same("value", shown, read, label + "." + name);
                    if (name != "Owner" && !item.ParentNew)
                        Same("original value", item.Original.GetValueOrDefault(name, value), space.GetOriginalValue(handle, name), label + "." + name);
                }
                if (handle is SmoOwner owner)
                {
                    Both("Items", label, owner.Items.Select(static i => i.Id), session, o => o.Kind is SmoKind.Item or SmoKind.Special && Equals(o.Values["Owner"], item.Id));
                    Both("Lines", label, owner.Lines.Select(static l => l.Id), session, o => o.Kind == SmoKind.Line && Equals(o.Values["Owner"], item.Id));
                    Both("Tags", label, owner.Tags.Select(static t => t.Id), session, o => o.Kind == SmoKind.Tag && session.Linked(item.Id, o.Id));
                }
                if (handle is SmoTag tag)
                    Both("Owners", label, tag.Owners.Select(static o => o.Id), session, o => o.Kind == SmoKind.Owner && session.Linked(o.Id, item.Id));
            }
            if (unsure)
                return;
            var expected = string.Join(",", session.Objects.Values.Where(static o => o.Pending != "None").Select(static o => Short(o.Id)).Order(StringComparer.Ordinal));
            var actual = string.Join(",", space.ModifiedObjects.Select(static o => Short(((SPOBaseObject)o).Id)).Order(StringComparer.Ordinal));
            Same("ModifiedObjects", expected, actual, where);
            Same("IsModified", expected.Length > 0 || session.Added.Count > 0 || session.Removed.Count > 0, space.IsModified, where);
        }

        // A collection holds every live object that belongs to it. Whether it still lists one that is marked for delete, or one that
        // another ObjectSpace deleted and this one has not read again, the documents do not say: either is accepted.
        private void Both(string collection, string label, IEnumerable<Guid> actual, SmoSession session, Func<SmoObject, bool> belongs)
        {
            var listed = actual.ToList();
            var all = session.Objects.Values.Where(belongs).ToList();
            bool Optional(SmoObject o) => o.Deleted || session.Doomed(o) || (_rows.TryGetValue(o.Id, out var row) && row.Deleted);
            var missing = all.Where(o => !Optional(o) && !listed.Contains(o.Id)).Select(static o => Short(o.Id)).ToList();
            var extra = listed.Where(id => !all.Any(o => o.Id == id) && !(session.Objects.TryGetValue(id, out var o) && o.Deleted)).Select(Short).ToList();
            if (missing.Count > 0 || extra.Count > 0 || listed.Distinct().Count() != listed.Count)
                throw new Mismatch("collection " + collection,
                    $"{label}.{collection}: expected [{string.Join(",", all.Select(static o => Short(o.Id)))}], actual [{string.Join(",", listed.Select(Short))}]");
        }

        private static object? Value(SPOLiteObject handle, string name) => (handle, name) switch
        {
            (SmoOwner o, "Rank") => o.Rank,
            (SmoOwner o, "Code") => o.Code,
            (SmoSpecial s, "Extra") => s.Extra,
            (SmoItem i, "Rank") => i.Rank,
            (SmoItem i, "Owner") => (object?)i.Owner?.Id,
            (SmoLine l, "Rank") => l.Rank,
            (SmoLine l, "Owner") => (object?)l.Owner?.Id,
            (SmoTag t, "Rank") => t.Rank,
            _ => throw new InvalidOperationException(name),
        };

        private static string Table(SmoKind kind) => kind switch
        {
            SmoKind.Owner => "SmoOwner",
            SmoKind.Line => "SmoLine",
            SmoKind.Tag => "SmoTag",
            _ => "SmoItem",
        };

        private object? Stored(SmoKind kind, Guid id, string name)
        {
            var value = _tests.Db.Scalar($"SELECT \"{name}\" FROM \"{Table(kind)}\" WHERE \"Id\" = {_tests.Db.GuidLiteral(id)}");
            return value is null or DBNull ? null : name switch
            {
                "Owner" => _tests.Db.ToGuid(value),
                "Code" => (string)value,
                _ => Convert.ToInt32(value, CultureInfo.InvariantCulture),
            };
        }

        private static string Text(Guid id, long version, bool deleted, IEnumerable<object?> values) =>
            $"{Short(id)} v{version}{(deleted ? " deleted" : "")} {string.Join("/", values.Select(static v => v is Guid g ? Short(g) : v?.ToString() ?? "null"))}";

        private static readonly (string Table, string[] Columns)[] Tables =
        [
            ("SmoOwner", ["Code", "Rank"]), ("SmoItem", ["Rank", "Owner", "Extra"]), ("SmoLine", ["Rank", "Owner"]), ("SmoTag", ["Rank"]),
        ];

        private void CompareRows()
        {
            var db = _tests.Db;
            foreach (var (table, columns) in Tables)
            {
                var actual = db.Rows($"SELECT \"Id\", \"Version\", \"IsDeleted\", {string.Join(", ", columns.Select(static c => $"\"{c}\""))} FROM \"{table}\"")
                    .Select(r => Text(db.ToGuid(r[0]!), Convert.ToInt64(r[1], CultureInfo.InvariantCulture), db.ToBoolean(r[2]!),
                        columns.Select((c, i) => r[3 + i] is null or DBNull ? null
                            : c == "Owner" ? (object)db.ToGuid(r[3 + i]!)
                            : Convert.ToString(r[3 + i], CultureInfo.InvariantCulture))))
                    .Order(StringComparer.Ordinal);
                var expected = _rows.Where(r => Table(r.Value.Kind) == table)
                    .Select(r => Text(r.Key, r.Value.Version, r.Value.Deleted, columns.Select(c => r.Value.Values.GetValueOrDefault(c))))
                    .Order(StringComparer.Ordinal);
                Same("rows " + table, string.Join("; ", expected), string.Join("; ", actual), table);
            }
            var owners = _rows.Where(static r => r.Value.Kind == SmoKind.Owner).Select(static r => r.Key).ToHashSet();
            var links = db.Rows("SELECT * FROM \"SmoTags\"").Select(r =>
            {
                var (first, second) = (db.ToGuid(r[0]!), db.ToGuid(r[1]!));
                return owners.Contains(first) ? $"{Short(first)}-{Short(second)}" : $"{Short(second)}-{Short(first)}";
            }).Order(StringComparer.Ordinal);
            Same("rows SmoTags", string.Join("; ", _links.Select(static l => $"{Short(l.Owner)}-{Short(l.Tag)}").Order(StringComparer.Ordinal)),
                string.Join("; ", links), "SmoTags");
        }

        private void CompareFresh()
        {
            using var fresh = _tests.Db.OpenObjectSpace(_model);
            var loaded = new List<SPOBaseObject>();
            loaded.AddRange(fresh.Query<SmoOwner>().ToList());
            loaded.AddRange(fresh.Query<SmoItem>().ToList());
            loaded.AddRange(fresh.Query<SmoLine>().ToList());
            loaded.AddRange(fresh.Query<SmoTag>().ToList());
            string Ids(IEnumerable<Guid> ids) => string.Join(",", ids.Select(Short).Order(StringComparer.Ordinal));
            var live = _rows.Where(static r => !r.Value.Deleted).ToDictionary(static r => r.Key, static r => r.Value);
            Same("fresh objects", Ids(live.Keys), Ids(loaded.Select(static o => o.Id)), "fresh ObjectSpace");
            foreach (var handle in loaded)
            {
                var row = live[handle.Id];
                var label = $"fresh {row.Kind} {Short(handle.Id)}";
                Same("fresh class", row.Kind.ToString(), handle.GetType().Name[3..], label);
                foreach (var (name, value) in row.Values)
                    Same("fresh value", value, Value(handle, name), label + "." + name);
                if (handle is SmoOwner owner)
                {
                    Same("fresh Items", Ids(live.Where(r => r.Value.Kind is SmoKind.Item or SmoKind.Special && Equals(r.Value.Values["Owner"], handle.Id)).Select(static r => r.Key)),
                        Ids(owner.Items.Select(static i => i.Id)), label);
                    Same("fresh Lines", Ids(live.Where(r => r.Value.Kind == SmoKind.Line && Equals(r.Value.Values["Owner"], handle.Id)).Select(static r => r.Key)),
                        Ids(owner.Lines.Select(static l => l.Id)), label);
                    Same("fresh Tags", Ids(_links.Where(l => l.Owner == handle.Id && live.ContainsKey(l.Tag)).Select(static l => l.Tag)),
                        Ids(owner.Tags.Select(static t => t.Id)), label);
                }
                if (handle is SmoTag tag)
                {
                    Same("fresh Owners", Ids(_links.Where(l => l.Tag == handle.Id && live.ContainsKey(l.Owner)).Select(static l => l.Owner)),
                        Ids(tag.Owners.Select(static o => o.Id)), label);
                }
            }
        }
    }
}
