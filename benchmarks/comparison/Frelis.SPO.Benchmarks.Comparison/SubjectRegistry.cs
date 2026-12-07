using Frelis.SPO.Benchmarks.Comparison.Subjects;

namespace Frelis.SPO.Benchmarks.Comparison;

/// <summary>Central registry of all comparison subjects in this solution.</summary>
public static class SubjectRegistry
{
    public static Func<IComparisonSubject> BaselineFactory { get; } = static () => new AdoNetSubject();

    public static IReadOnlyList<Func<IComparisonSubject>> AllFactories { get; } =
    [
        static () => new AdoNetSubject(),
        static () => new FrankenSpoSubject(SubjectLifecycle.ShortLived, TrackingMode.Tracked),
        static () => new FrankenSpoSubject(SubjectLifecycle.ShortLived, TrackingMode.Untracked),
        static () => new FrankenSpoSubject(SubjectLifecycle.LongLived, TrackingMode.Tracked),
        static () => new EfCoreSubject(SubjectLifecycle.ShortLived, TrackingMode.Tracked),
        static () => new EfCoreSubject(SubjectLifecycle.ShortLived, TrackingMode.Untracked),
        static () => new EfCoreSubject(SubjectLifecycle.LongLived, TrackingMode.Tracked),
        static () => new DapperSubject(),
        static () => new Linq2DbSubject(),
        static () => new NHibernateSubject(SubjectLifecycle.ShortLived, TrackingMode.Tracked),
        static () => new NHibernateSubject(SubjectLifecycle.ShortLived, TrackingMode.Untracked),
        static () => new NHibernateSubject(SubjectLifecycle.LongLived, TrackingMode.Tracked),
        static () => new RepoDbSubject(),
        static () => new FreeSqlSubject(),
        static () => new SqlSugarSubject(),
        static () => new NPocoSubject()
    ];

    public static IComparisonSubject CreateById(string subjectId)
    {
        foreach (var factory in AllFactories)
        {
            var subject = factory();
            if (string.Equals(subject.Id, subjectId, StringComparison.Ordinal))
            {
                return subject;
            }

            subject.Dispose();
        }

        throw new ArgumentException($"Unknown comparison subject '{subjectId}'.", nameof(subjectId));
    }
}
