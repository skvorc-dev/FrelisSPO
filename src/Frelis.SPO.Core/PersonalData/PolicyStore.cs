using System.Text;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>
/// Append-only retention policy store over <c>spo_retention_policy</c> (D-94, card P1.F17.2).
/// </summary>
internal static class PolicyStore
{
    internal static string? CleanLawReference(string? lawReference)
    {
        if (lawReference is null)
            return null;
        var sb = new StringBuilder(lawReference.Length);
        foreach (var ch in lawReference)
        {
            if (!char.IsControl(ch))
                sb.Append(ch);
        }
        var cleaned = sb.ToString().Trim();
        if (cleaned.Length == 0)
            return null;
        if (cleaned.Length > PersonalDataTables.LawReferenceMaxLength)
            throw new ArgumentException($"The law reference must be at most {PersonalDataTables.LawReferenceMaxLength} characters.", nameof(lawReference));
        return cleaned;
    }

    internal static async Task<SpoRetentionPolicy> SetAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        ISpoTransaction? externalTransaction,
        ISpoExecutionContext? context,
        string? systemReason,
        Guid tenantId,
        Guid? companyId,
        string purpose,
        SpoRetentionPeriod? retention,
        SpoLegalBasis? legalBasis,
        string? lawReference,
        DateOnly validFrom,
        string reason,
        string? backdate,
        CancellationToken cancellationToken)
    {
        var table = model.RetentionPolicyTable
            ?? throw new InvalidOperationException("The model has no personal data tables.");

        if (string.IsNullOrEmpty(purpose) || !SpoPurposeRules.IsValid(purpose))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.RetentionPurposeInvalid, CoreMessages.RetentionPurposeInvalid());

        if (companyId == Guid.Empty)
            throw new ArgumentException("Pass null for the tenant-wide default policy row rather than Guid.Empty.", nameof(companyId));

        if (companyId is not null && !model.CompanyMode)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.RetentionCompanyModeRequired, CoreMessages.RetentionCompanyModeRequired());

        var cleanedReason = SpoObjectSpaceFactory.CleanReason(reason);
        var cleanedLaw = CleanLawReference(lawReference);

        var now = model.TimeProvider.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        string? cleanedBackdate = null;
        if (validFrom < today)
        {
            if (string.IsNullOrWhiteSpace(backdate))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.RetentionBackdateRequired, CoreMessages.RetentionBackdateRequired(validFrom));
            cleanedBackdate = SpoObjectSpaceFactory.CleanReason(backdate);
        }
        else if (!string.IsNullOrWhiteSpace(backdate))
        {
            cleanedBackdate = SpoObjectSpaceFactory.CleanReason(backdate);
        }

        var id = SpoGuid.NewVersion7(model.TimeProvider, now);
        var storedCompany = companyId ?? Guid.Empty;
        var createdAt = TruncateToMicroseconds(now.UtcDateTime);
        var createdBy = Truncate(AuditEntryBuilder.ActorOf(context, systemReason), PersonalDataTables.ActorMaxLength);

        object?[] row =
        [
            id,
            tenantId,
            storedCompany,
            purpose,
            retention?.ToString(),
            legalBasis is { } b ? (int)b : null,
            cleanedLaw,
            validFrom,
            createdAt,
            createdBy,
            cleanedReason,
            cleanedBackdate,
        ];

        var ownedTx = externalTransaction is null
            ? (async ? await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false) : connection.BeginTransaction())
            : null;
        var tx = externalTransaction ?? ownedTx!;
        try
        {
            try
            {
                if (async)
                    await connection.InsertAsync(tx, table, row, cancellationToken).ConfigureAwait(false);
                else
                    connection.Insert(tx, table, row);
            }
            catch (Exception ex) when (ex is SpoUniqueViolationException
                || (connection as ISqlDialectProvider)?.Dialect.MapConstraintViolation(ex, table.Name) is SpoUniqueViolationException)
            {
                throw new SpoObjectSpaceException(
                    SpoObjectSpaceException.RetentionPolicyExists,
                    CoreMessages.RetentionPolicyExists(purpose, validFrom),
                    innerException: ex);
            }

            var auditReason = cleanedBackdate is not null
                ? $"{cleanedReason} (backdate: {cleanedBackdate})"
                : cleanedReason;
            await AuditWriter.WriteAdminEntryAsync(
                async,
                model,
                connection,
                tx,
                context,
                systemReason,
                SpoAuditKind.PrivacyPolicyChanged,
                null,
                PersonalDataTables.PolicyName,
                $"{purpose}@{validFrom:yyyy-MM-dd}",
                auditReason,
                cancellationToken).ConfigureAwait(false);

            if (ownedTx is not null)
            {
                if (async)
                    await ownedTx.CommitAsync(cancellationToken).ConfigureAwait(false);
                else
                    ownedTx.Commit();
            }
        }
        finally
        {
            if (ownedTx is not null)
            {
                if (async)
                    await ownedTx.DisposeAsync().ConfigureAwait(false);
                else
                    ownedTx.Dispose();
            }
        }

        return new SpoRetentionPolicy(
            id,
            companyId,
            purpose,
            retention,
            legalBasis,
            cleanedLaw,
            validFrom,
            createdAt,
            createdBy,
            cleanedReason,
            cleanedBackdate);
    }

    internal static async Task<SpoEffectiveRetention> GetEffectiveAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        Guid tenantId,
        Guid? companyId,
        string purpose,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var table = model.RetentionPolicyTable
            ?? throw new InvalidOperationException("The model has no personal data tables.");

        if (string.IsNullOrEmpty(purpose) || !SpoPurposeRules.IsValid(purpose))
            throw new SpoObjectSpaceException(SpoObjectSpaceException.RetentionPurposeInvalid, CoreMessages.RetentionPurposeInvalid());

        var predicate = new SpoAndPredicate(
            new SpoAndPredicate(
                new SpoComparisonPredicate(PersonalDataTables.TenantId, SpoComparisonOperator.Equal, tenantId),
                new SpoComparisonPredicate(PersonalDataTables.Purpose, SpoComparisonOperator.Equal, purpose)),
            new SpoComparisonPredicate(PersonalDataTables.ValidFrom, SpoComparisonOperator.LessThanOrEqual, date));

        var query = new SpoQuery(
            table,
            predicate,
            [new SpoOrdering(PersonalDataTables.ValidFrom, Descending: true)],
            null,
            null);

        var rows = await ReadPoliciesAsync(async, connection, query, cancellationToken).ConfigureAwait(false);

        // Precedence: latest company row valid on date -> latest tenant default row valid on date -> attribute default.
        // A retired row (Retention == null) explicitly falls back to the attribute default.
        if (model.CompanyMode && companyId is { } cid && cid != Guid.Empty)
        {
            var companyRow = rows.FirstOrDefault(r => r.CompanyId == cid);
            if (companyRow is not null)
            {
                if (companyRow.Retention is not null)
                    return new SpoEffectiveRetention(purpose, companyRow.Retention, companyRow.LegalBasis, companyRow.LawReference, SpoRetentionPolicySource.Company, companyRow);
                return AttributeDefaultOf(model, purpose);
            }
        }

        var defaultRow = rows.FirstOrDefault(r => r.CompanyId is null);
        if (defaultRow is not null)
        {
            if (defaultRow.Retention is not null)
                return new SpoEffectiveRetention(purpose, defaultRow.Retention, defaultRow.LegalBasis, defaultRow.LawReference, SpoRetentionPolicySource.TenantDefault, defaultRow);
            return AttributeDefaultOf(model, purpose);
        }

        return AttributeDefaultOf(model, purpose);
    }

    internal static async Task<IReadOnlyList<SpoRetentionPolicy>> ListAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var table = model.RetentionPolicyTable
            ?? throw new InvalidOperationException("The model has no personal data tables.");

        var query = new SpoQuery(
            table,
            new SpoComparisonPredicate(PersonalDataTables.TenantId, SpoComparisonOperator.Equal, tenantId),
            [
                new SpoOrdering(PersonalDataTables.Purpose, Descending: false),
                new SpoOrdering(PersonalDataTables.CompanyId, Descending: false),
                new SpoOrdering(PersonalDataTables.ValidFrom, Descending: false),
            ],
            null,
            null);

        return await ReadPoliciesAsync(async, connection, query, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<SpoPolicyCheckReport> CheckAsync(
        bool async,
        SpoModel model,
        ISpoConnection connection,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var inventory = model.PersonalDataInventory();
        var allRows = await ListAsync(async, model, connection, tenantId, cancellationToken).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(model.TimeProvider.GetUtcNow().UtcDateTime);

        var declaredPurposes = new HashSet<string>(StringComparer.Ordinal);
        var companyOwnedPurposes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in inventory)
        {
            if (field.Purpose is null)
                continue;
            declaredPurposes.Add(field.Purpose);
            if (model.FindEntity(field.Entity) is { Metadata.CompanyOwned: true })
                companyOwnedPurposes.Add(field.Purpose);
        }

        // 1. Purposes without active policies (no non-retired row with ValidFrom <= today).
        var activePurposes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in allRows.Where(r => r.ValidFrom <= today).GroupBy(r => (r.CompanyId, r.Purpose)))
        {
            var latest = group.OrderByDescending(r => r.ValidFrom).First();
            if (latest.Retention is not null)
                activePurposes.Add(latest.Purpose);
        }
        var purposesWithoutPolicies = declaredPurposes
            .Where(p => !activePurposes.Contains(p))
            .OrderBy(static p => p, StringComparer.Ordinal)
            .ToList();

        // 2. Rows for unused purposes (not declared on any field in the model).
        var unusedPolicyPurposes = allRows
            .Select(static r => r.Purpose)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !declaredPurposes.Contains(p))
            .OrderBy(static p => p, StringComparer.Ordinal)
            .ToList();

        // 3. Company rows for purposes used only on entities that are not company-owned.
        var companyForShared = allRows
            .Where(r => r.CompanyId is not null && declaredPurposes.Contains(r.Purpose) && !companyOwnedPurposes.Contains(r.Purpose))
            .Select(static r => new SpoUnusedCompanyPolicy(r.CompanyId!.Value, r.Purpose))
            .Distinct()
            .OrderBy(static x => x.Purpose, StringComparer.Ordinal)
            .ThenBy(static x => x.CompanyId)
            .ToList();

        // 4. Stored rows whose RetentionFrom column is NULL.
        var nullFindings = new List<SpoNullRetentionFromFinding>();
        var checkedPairs = new HashSet<(string Entity, string RetentionFrom)>();
        foreach (var field in inventory)
        {
            if (field.RetentionFrom is not { } fromName)
                continue;
            if (!checkedPairs.Add((field.Entity, fromName)))
                continue;
            var info = model.FindEntity(field.Entity);
            if (info is null)
                continue;
            var storedTable = info.Table.StoredTable ?? info.Table;
            var prop = info.Metadata.Properties.FirstOrDefault(p => string.Equals(p.ClrName, fromName, StringComparison.Ordinal));
            var colName = prop is null ? null : Schema.PropertyColumns.Of(prop, info.Metadata, model.BaseObjectOptions, model.NamingConvention);
            var column = colName is null ? null : storedTable.Columns.FirstOrDefault(c => string.Equals(c.Name, colName, StringComparison.Ordinal));
            if (column is null || !column.IsNullable)
                continue;

            SpoPredicate pred = new SpoNullCheckPredicate(column.Name, IsNull: true);
            if (model.CompanyMode && storedTable.CompanyColumn is { } companyCol)
                pred = new SpoAndPredicate(new SpoCompanyScopePredicate(companyCol, []) { AllCompanies = true }, pred);
            if (model.TenantMode && storedTable.TenantColumn is { } tenantCol)
                pred = new SpoAndPredicate(new SpoScopePredicate(tenantCol, tenantId), pred);

            var countQuery = new SpoQuery(storedTable, pred, [], null, null);
            var nullCount = async
                ? await connection.CountAsync(countQuery, cancellationToken).ConfigureAwait(false)
                : connection.Count(countQuery);

            if (nullCount > 0)
            {
                foreach (var matchingField in inventory.Where(f => f.Entity == field.Entity && f.RetentionFrom == fromName))
                    nullFindings.Add(new SpoNullRetentionFromFinding(matchingField.Entity, matchingField.Field, fromName, nullCount));
            }
        }

        return new SpoPolicyCheckReport(purposesWithoutPolicies, unusedPolicyPurposes, companyForShared, nullFindings);
    }

    private static SpoEffectiveRetention AttributeDefaultOf(SpoModel model, string purpose)
    {
        var field = model.PersonalDataInventory().FirstOrDefault(f => string.Equals(f.Purpose, purpose, StringComparison.Ordinal));
        if (field is null || (field.DefaultRetention is null && field.LegalBasis == SpoLegalBasis.Unspecified))
            return new SpoEffectiveRetention(purpose, null, null, null, SpoRetentionPolicySource.None, null);
        SpoLegalBasis? basis = field.LegalBasis == SpoLegalBasis.Unspecified ? null : field.LegalBasis;
        return new SpoEffectiveRetention(purpose, field.DefaultRetention, basis, null, SpoRetentionPolicySource.AttributeDefault, null);
    }

    private static async Task<List<SpoRetentionPolicy>> ReadPoliciesAsync(
        bool async,
        ISpoConnection connection,
        SpoQuery query,
        CancellationToken cancellationToken)
    {
        var raw = async
            ? await connection.QueryAsync(query, cancellationToken).ConfigureAwait(false)
            : connection.Query(query);

        var result = new List<SpoRetentionPolicy>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            var r = raw[i];
            var id = (Guid)r[0]!;
            var companyRaw = (Guid)r[2]!;
            var purpose = (string)r[3]!;
            var retentionText = r[4] as string;
            var legalBasisRaw = r[5];
            var lawRef = r[6] as string;
            var validFrom = (DateOnly)r[7]!;
            var createdAt = (DateTime)r[8]!;
            var createdBy = r[9] as string;
            var reason = (string)r[10]!;
            var backdateReason = r[11] as string;

            result.Add(new SpoRetentionPolicy(
                id,
                companyRaw == Guid.Empty ? null : companyRaw,
                purpose,
                retentionText is null ? null : SpoRetentionPeriod.Parse(retentionText),
                legalBasisRaw is null ? null : (SpoLegalBasis)Convert.ToInt32(legalBasisRaw, System.Globalization.CultureInfo.InvariantCulture),
                lawRef,
                validFrom,
                createdAt,
                createdBy,
                reason,
                backdateReason));
        }
        return result;
    }

    private static DateTime TruncateToMicroseconds(DateTime utc) =>
        new(utc.Ticks - (utc.Ticks % 10), DateTimeKind.Utc);

    private static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];
}
