using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Audit;

/// <summary>
/// Lightweight <see cref="ISpoAudit"/> facade created on demand by <c>SpoObjectSpace.Audit</c> (0 extra fields on <c>SpoObjectSpace</c>).
/// </summary>
internal sealed class SpoAuditFacade(SpoObjectSpace space) : ISpoAudit
{
    public IReadOnlyList<SpoAuditEntry> ForObject(SPOLiteObject obj, bool includeAggregated = false) =>
        space.AuditForObjectAsync(false, obj, includeAggregated, CancellationToken.None).GetAwaiter().GetResult();

    public Task<IReadOnlyList<SpoAuditEntry>> ForObjectAsync(SPOLiteObject obj, bool includeAggregated = false, CancellationToken cancellationToken = default) =>
        space.AuditForObjectAsync(true, obj, includeAggregated, cancellationToken).AsTask();

    public SpoAuditQuery Query() => new CoreAuditQuery(space);

    public IReadOnlyList<SpoAuditReadEntry> ReadsOf<T>(SpoKeyValue key) where T : SPOLiteObject =>
        space.AuditReadsOfAsync<T>(false, key, CancellationToken.None).GetAwaiter().GetResult();

    public Task<IReadOnlyList<SpoAuditReadEntry>> ReadsOfAsync<T>(SpoKeyValue key, CancellationToken cancellationToken = default) where T : SPOLiteObject =>
        space.AuditReadsOfAsync<T>(true, key, cancellationToken).AsTask();

    public IReadOnlyList<SpoAuditEntry> Decrypt(IEnumerable<SpoAuditEntry> entries) =>
        space.AuditDecryptAsync(false, entries, CancellationToken.None).GetAwaiter().GetResult();

    public Task<IReadOnlyList<SpoAuditEntry>> DecryptAsync(IEnumerable<SpoAuditEntry> entries, CancellationToken cancellationToken = default) =>
        space.AuditDecryptAsync(true, entries, cancellationToken).AsTask();

    public SpoAuditPurgeResult Purge(DateTime olderThanUtc) =>
        space.AuditPurgeAsync(false, olderThanUtc, CancellationToken.None).GetAwaiter().GetResult();

    public Task<SpoAuditPurgeResult> PurgeAsync(DateTime olderThanUtc, CancellationToken cancellationToken = default) =>
        space.AuditPurgeAsync(true, olderThanUtc, cancellationToken).AsTask();

    public SpoAuditSealResult Seal(bool ignoreLag = false) =>
        space.AuditSealAsync(false, ignoreLag, CancellationToken.None).GetAwaiter().GetResult();

    public Task<SpoAuditSealResult> SealAsync(bool ignoreLag = false, CancellationToken cancellationToken = default) =>
        space.AuditSealAsync(true, ignoreLag, cancellationToken).AsTask();

    public SpoAuditVerifyReport Verify(DateTime? fromUtc = null, DateTime? toUtc = null) =>
        space.AuditVerifyAsync(false, fromUtc, toUtc, CancellationToken.None).GetAwaiter().GetResult();

    public Task<SpoAuditVerifyReport> VerifyAsync(DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default) =>
        space.AuditVerifyAsync(true, fromUtc, toUtc, cancellationToken).AsTask();

    public SpoAuditSnapshot<T>? GetStateAt<T>(T obj, DateTime atUtc) where T : SPOLiteObject =>
        space.AuditGetStateAtAsync(false, obj, atUtc, CancellationToken.None).GetAwaiter().GetResult();

    public Task<SpoAuditSnapshot<T>?> GetStateAtAsync<T>(T obj, DateTime atUtc, CancellationToken cancellationToken = default) where T : SPOLiteObject =>
        space.AuditGetStateAtAsync(true, obj, atUtc, cancellationToken).AsTask();

    public void Revert<T>(T obj, Guid transactionId, bool force = false) where T : SPOLiteObject =>
        space.AuditRevertAsync(false, obj, transactionId, force, CancellationToken.None).GetAwaiter().GetResult();

    public Task RevertAsync<T>(T obj, Guid transactionId, bool force = false, CancellationToken cancellationToken = default) where T : SPOLiteObject =>
        space.AuditRevertAsync(true, obj, transactionId, force, cancellationToken).AsTask();

    public void Stage(string code, string? message = null, SPOLiteObject? about = null) =>
        space.AuditWritePending(code, message, about);

    public void WriteNow(string code, string? message = null, SPOLiteObject? about = null) =>
        space.AuditWriteNowAsync(false, code, message, about, CancellationToken.None).GetAwaiter().GetResult();

    public Task WriteNowAsync(string code, string? message = null, SPOLiteObject? about = null, CancellationToken cancellationToken = default) =>
        space.AuditWriteNowAsync(true, code, message, about, cancellationToken).AsTask();

    public Task WriteSecurityEventAsync(SpoAuditKind kind, SPOLiteObject? about = null, CancellationToken cancellationToken = default) =>
        space.AuditWriteSecurityEventAsync(kind, about, cancellationToken).AsTask();

    public void StageSecurityEvent(SpoAuditKind kind, SPOLiteObject trigger, SPOLiteObject? about = null) =>
        space.AuditStageSecurityEvent(kind, trigger, about);

    private sealed class CoreAuditQuery(SpoObjectSpace space) : SpoAuditQuery
    {
        private string? actor;
        private SpoAuditKind? kind;
        private string? customCode;
        private Type? entityType;
        private string? entityKey;
        private Guid? transactionId;
        private DateTime? fromUtc;
        private DateTime? toUtc;
        private int? skip;
        private int? take;
        private bool includeValues = true;

        public override SpoAuditQuery ByActor(string value)
        {
            ArgumentNullException.ThrowIfNull(value);
            actor = value;
            return this;
        }

        public override SpoAuditQuery ByKind(SpoAuditKind value)
        {
            kind = value;
            return this;
        }

        public override SpoAuditQuery ByCode(string code)
        {
            AuditCustomEntries.ValidateCode(code);
            kind = SpoAuditKind.Custom;
            customCode = code;
            return this;
        }

        public override SpoAuditQuery ByEntity<T>()
        {
            entityType = typeof(T);
            return this;
        }

        public override SpoAuditQuery ByEntityKey(string value)
        {
            ArgumentNullException.ThrowIfNull(value);
            entityKey = value;
            return this;
        }

        public override SpoAuditQuery ByTransaction(Guid value)
        {
            transactionId = value;
            return this;
        }

        public override SpoAuditQuery From(DateTime value)
        {
            fromUtc = value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value.ToUniversalTime(), DateTimeKind.Utc);
            return this;
        }

        public override SpoAuditQuery To(DateTime value)
        {
            toUtc = value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value.ToUniversalTime(), DateTimeKind.Utc);
            return this;
        }

        public override SpoAuditQuery Skip(int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            skip = count;
            return this;
        }

        public override SpoAuditQuery Take(int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
            take = count;
            return this;
        }

        public override SpoAuditQuery IncludeValues(bool include = true)
        {
            includeValues = include;
            return this;
        }

        public override IReadOnlyList<SpoAuditEntry> ToList() =>
            space.AuditQueryAsync(false, actor, kind, entityType, entityKey, transactionId, fromUtc, toUtc, skip, take, includeValues, CancellationToken.None, customCode)
                .GetAwaiter().GetResult();

        public override Task<IReadOnlyList<SpoAuditEntry>> ToListAsync(CancellationToken cancellationToken = default) =>
            space.AuditQueryAsync(true, actor, kind, entityType, entityKey, transactionId, fromUtc, toUtc, skip, take, includeValues, cancellationToken, customCode)
                .AsTask();

        public override long Count() =>
            space.AuditQueryCountAsync(false, actor, kind, entityType, entityKey, transactionId, fromUtc, toUtc, CancellationToken.None, customCode)
                .GetAwaiter().GetResult();

        public override Task<long> CountAsync(CancellationToken cancellationToken = default) =>
            space.AuditQueryCountAsync(true, actor, kind, entityType, entityKey, transactionId, fromUtc, toUtc, cancellationToken, customCode)
                .AsTask();
    }
}
