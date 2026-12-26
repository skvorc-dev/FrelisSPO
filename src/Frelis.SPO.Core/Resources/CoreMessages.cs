using System.Globalization;
using System.Resources;
using Frelis.SPO.Abstractions.Localization;

namespace Frelis.SPO.Core.Resources;

/// <summary>Reads Core's user-visible messages from the embedded <c>CoreMessages</c> resources (D-40, D-41).</summary>
/// <remarks>Messages never contain SQL text or values. Lookups follow <see cref="CultureInfo.CurrentUICulture"/>; an unsupported culture falls back to English.</remarks>
internal static class CoreMessages
{
    private static readonly ResourceManager Resources =
        new("Frelis.SPO.Core.Resources.CoreMessages", typeof(CoreMessages).Assembly);

    internal static string ModelColumnDefaultInvalid(string entity, string field, string provider, bool missing) =>
        string.Format(CultureInfo.CurrentUICulture, Get(missing ? "ModelColumnDefaultMissing" : "ModelColumnDefaultInvalid"), entity, field, provider);

    internal static string ColumnDefaultDiffers(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ColumnDefaultDiffers)), table, column);

    internal static string ModelRecreateFileSchema => Get(nameof(ModelRecreateFileSchema));

    internal static string SqlIdentifierInvalid => Get(nameof(SqlIdentifierInvalid));

    internal static string DateTimeNotUtc(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DateTimeNotUtc)), table, column);

    internal static string DateTimeOffsetNotRepresentable(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DateTimeOffsetNotRepresentable)), table, column);

    internal static string DateTimeNotRepresentable(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DateTimeNotRepresentable)), table, column);

    internal static string EnumValueUnknown(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(EnumValueUnknown)), table, column);

    internal static string SeriesKeyTooLong(string table, string column, int maxLength) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(SeriesKeyTooLong)), table, column, maxLength);

    internal static string MatchTextTooLong(string table, string column, int maxLength, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(MatchTextTooLong)), table, column, maxLength, provider);

    internal static string TextTooLong(string table, string column, int maxLength) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TextTooLong)), table, column, maxLength);

    internal static string ValueTooLong => Get(nameof(ValueTooLong));

    internal static string ProviderValueOutOfRange => Get(nameof(ProviderValueOutOfRange));

    internal static string InvalidObjectHandle => Get(nameof(InvalidObjectHandle));

    // Card P1.F26.22: a value error a middle-tier server sent by its code; the table and column are the client's own names for the field.
    internal static string ValueRefusedByServer(string table, string column, string code) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ValueRefusedByServer)), table, column, code);

    internal static string ValueRefusedByServerNoColumn(string code) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ValueRefusedByServerNoColumn)), code);

    internal static string TextTrailingSpace(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TextTrailingSpace)), table, column);

    internal static string TextContainsNul(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TextContainsNul)), table, column);

    internal static string ValueOutsideColumnRange(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ValueOutsideColumnRange)), table, column);

    internal static string StoredValueInvalid(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(StoredValueInvalid)), table, column);

    internal static string TimeOnlyNotRepresentable(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TimeOnlyNotRepresentable)), table, column);

    internal static string DecimalNotRepresentable(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(DecimalNotRepresentable)), table, column);

    internal static string KeyTooLong(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(KeyTooLong)), table, column);

    internal static string NullInNotNull(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(NullInNotNull)), table, column);

    internal static string ObjectSpaceBulkOnHierarchy(string entity, string reason) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceBulkOnHierarchy)), entity, reason);

    internal static string ObjectSpaceReferenceTypeMismatch(string entity, string reference, string declared, string stored) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceReferenceTypeMismatch)), entity, reference, declared, stored);

    internal static string ObjectSpaceUnknownStoredType(string table) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceUnknownStoredType)), table);

    internal static string RequiredValueNull(string table, string column, string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RequiredValueNull)), table, column, entity, property);

    internal static string ModelDecimalScaledIntegerNeedsPrecision(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDecimalScaledIntegerNeedsPrecision)), entity, property);

    internal static string ModelDuplicateEntityId(Guid id) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDuplicateEntityId)), id);

    internal static string ModelInvalidName(string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelInvalidName)), name);

    internal static string ModelDuplicateTableName(string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDuplicateTableName)), name);

    internal static string ModelEnumNameCollision(string enumName, string storedName) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelEnumNameCollision)), enumName, storedName);

    internal static string ModelTooManyColumns(string table, int limit) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelTooManyColumns)), table, limit);

    internal static string ModelDuplicateColumnName(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDuplicateColumnName)), table, column);

    internal static string ModelUnsupportedStorageType(string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelUnsupportedStorageType)), name);

    internal static string ModelTablePrefixRequired(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelTablePrefixRequired)), entity);

    internal static string ModelAssociationNotPaired(string association, string ends) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelAssociationNotPaired)), association, ends);


    internal static string ModelHierarchyParentChanged(string entity, string parent) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelHierarchyParentChanged)), entity, parent);

    internal static string ModelHierarchyIncomplete(string entity, string missing) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelHierarchyIncomplete)), entity, missing);

    internal static string ModelHierarchyCompanyOwnedDiffers(string entity, string root) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelHierarchyCompanyOwnedDiffers)), entity, root);

    internal static string TextNotUnicode(string table, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TextNotUnicode)), table, column);

    internal static string ModelSubjectPathMissing(string entity, string property, string reached, string missing) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelSubjectPathMissing)), entity, property, reached, missing);

    internal static string ModelSubjectPathSeveral(string entity, string property, string paths) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelSubjectPathSeveral)), entity, property, paths);

    internal static string ModelSubjectViaInvalid(string entity, string property, string via, string paths) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelSubjectViaInvalid)), entity, property, via, paths);

    internal static string ModelDatabaseKeyNotSupported(string entity, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDatabaseKeyNotSupported)), entity, provider);

    internal static string ModelDatabaseKeyInTenantMode(string entity, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDatabaseKeyInTenantMode)), entity, provider);

    internal static string ObjectSpaceGeneratedKeyAssigned(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceGeneratedKeyAssigned)), entity);

    internal static string ObjectSpaceKeyPendingCycle(string referrer, string target) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceKeyPendingCycle)), referrer, target);

    internal static string ObjectSpaceKeyPendingTargetNotSaved(string referrer, string target) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceKeyPendingTargetNotSaved)), referrer, target);

    internal static string ObjectSpaceKeyPendingNotSupported(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceKeyPendingNotSupported)), entity);

    internal static string ObjectSpaceGeneratedKeyAlreadyTracked(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceGeneratedKeyAlreadyTracked)), entity);

    internal static string ModelDeleteMarkerNotSupported(string entity, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDeleteMarkerNotSupported)), entity, provider);

    internal static string ModelLockCounterNotSupported(string entity, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelLockCounterNotSupported)), entity, provider);

    internal static string ModelDatabaseValueNotSupported(string entity, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDatabaseValueNotSupported)), entity, provider);

    internal static string ModelDeleteMarkerMixedAggregation(string owner, string association, string owned) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDeleteMarkerMixedAggregation)), owner, association, owned);

    internal static string ModelTypeTableWithoutGenerator(string table) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelTypeTableWithoutGenerator)), table);

    internal static string ModelLegacyTypeColumnNotSupported(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelLegacyTypeColumnNotSupported)), entity);

    internal static string ModelProtectedGeneratedKey(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelProtectedGeneratedKey)), entity);

    internal static string ModelTenantKeysMissing(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelTenantKeysMissing)), entity, property);

    internal static string ModelTenantKeysNotConfigured(string layer) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelTenantKeysNotConfigured)), layer);

    internal static string ModelTenantKeysExist(Guid tenantId) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelTenantKeysExist)), tenantId);

    internal static string ModelKeyRotationRefused(Guid tenantId) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelKeyRotationRefused)), tenantId);

    internal static string TraceTenantKeysUnprotected => Get(nameof(TraceTenantKeysUnprotected));

    internal static string ModelDatabaseUnavailable(string layer, int retries) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDatabaseUnavailable)), layer, retries);

    internal static string ModelDelayedInHierarchy(string entity, string property, string other) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDelayedInHierarchy)), entity, property, other);

    internal static string ModelDelayedNotGuarded(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDelayedNotGuarded)), entity, property);

    // Card P1.F5e.2a: aliases (SPO1454 to SPO1458).
    internal static string ModelAliasInvalid(string entity, string alias) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelAliasInvalid)), entity, alias);

    internal static string ModelAliasInputNotStored(string entity, string alias, string input) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelAliasInputNotStored)), entity, alias, input);

    internal static string ModelAliasNameClash(string entity, string alias) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelAliasNameClash)), entity, alias);

    internal static string ModelAliasDecimalNotExact(string entity, string alias, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelAliasDecimalNotExact)), entity, alias, provider);

    internal static string QueryAliasNotSupportedHere(string alias, string use) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryAliasNotSupportedHere)), alias, use);

    internal static string QueryAliasNotTranslated(string alias, string reason) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryAliasNotTranslated)), alias, reason);

    internal static string ObjectSpaceNotDelayed(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceNotDelayed)), entity, property);

    internal static string ModelProtectedInHierarchy(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelProtectedInHierarchy)), entity, property);

    internal static string ModelPurposeConflict(string purpose, string first, string second) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelPurposeConflict)), purpose, first, second);

    internal static string ModelPurposeCaseClash(string purpose, string other) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelPurposeCaseClash)), purpose, other);

    internal static string ModelRetentionSourceInvalid(string entity, string property, string source) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelRetentionSourceInvalid)), entity, property, source);

    internal static string ModelRetentionNeedsSource(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelRetentionNeedsSource)), entity, property);

    internal static string ObjectSpaceSubjectMissing(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSubjectMissing)), entity, property);

    internal static string QueryProtectedField(string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryProtectedField)), property);

    internal static string ModelUnknownDataLayer(string name, string layers) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelUnknownDataLayer)), name, layers);

    internal static string ModelSystemReasonInvalid(int max) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelSystemReasonInvalid)), max);

    internal static string ModelSystemScopeInvalid(string layer) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelSystemScopeInvalid)), layer);

    internal static string ModelSystemObjectSpaceNotAllowed(string layer) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelSystemObjectSpaceNotAllowed)), layer);

    internal static string ModelDataLayerOpenFailed(string layer, string setting, string error) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDataLayerOpenFailed)), layer, setting, error);

    internal static string DefaultDataLayer => Get(nameof(DefaultDataLayer));

    internal static string ModelResolvedTargetMissing(string layer) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelResolvedTargetMissing)), layer);

    internal static string ModelResolvedTargetOtherKey(string layer, string asked, string returned) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelResolvedTargetOtherKey)), layer, asked, returned);

    internal static string ModelResolvedLayersExhausted(string layer, string key, int max) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelResolvedLayersExhausted)), layer, key, max);

    internal static string ModelTargetKeyRequired(string layer) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelTargetKeyRequired)), layer);

    internal static string ModelTargetKeyNotResolved(string layer) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelTargetKeyNotResolved)), layer);

    internal static string ModelUnknownProviderKey(string key, string known) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelUnknownProviderKey)), key, known);

    internal static string ModelProviderKeyConflict(string key, string registered, string other) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelProviderKeyConflict)), key, registered, other);

    internal static string ModelProviderSettingUnknown(string provider, string key) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelProviderSettingUnknown)), provider, key);

    internal static string ModelProviderSettingInvalid(string provider, string key) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelProviderSettingInvalid)), provider, key);

    internal static string ModelDataLayerProviderMissing(string layer) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDataLayerProviderMissing)), layer);

    internal static string ModelDataLayerProviderTwice(string layer) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDataLayerProviderTwice)), layer);

    internal static string ModelTenantModeWithMigrations() => Get(nameof(ModelTenantModeWithMigrations));

    internal static string ModelReferenceToCompanyOwned(string entity, string property, string target) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelReferenceToCompanyOwned)), entity, property, target);

    internal static string ModelLinkAcrossCompanyOwnership(string entity, string property, string target) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelLinkAcrossCompanyOwnership)), entity, property, target);

    internal static string ModelCompanyReferenceWithoutForeignKey(string entity, string property, string target) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelCompanyReferenceWithoutForeignKey)), entity, property, target);

    internal static string ModelCompanyOwnedWithoutCompanyMode(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelCompanyOwnedWithoutCompanyMode)), entity);

    internal static string ModelCompanyModeIncomplete() => Get(nameof(ModelCompanyModeIncomplete));

    internal static string UnscopedStatement(string table) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(UnscopedStatement)), table);

    internal static string NoTenant() => Get(nameof(NoTenant));

    internal static string CompanyNotActive(string entity) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(CompanyNotActive)), entity);

    internal static string NotCompanyOwned(string entity) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(NotCompanyOwned)), entity);

    internal static string CompanyOfSavedRow(string entity) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(CompanyOfSavedRow)), entity);

    internal static string GlobalFilterUnknown(string entity, string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(GlobalFilterUnknown)), entity, name);

    internal static string ObjectSpaceAllTenantsReadOnly => Get(nameof(ObjectSpaceAllTenantsReadOnly));

    internal static string ObjectSpaceNumberAdministrationDenied(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceNumberAdministrationDenied)), entity);

    internal static string ObjectSpaceBulkRefused(string entity, string reason) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceBulkRefused)), entity, reason);

    internal static string BulkNotAnObjectSpaceQuery => Get(nameof(BulkNotAnObjectSpaceQuery));

    internal static string ObjectSpaceBulkRowLimit(string entity, int rows, int limit) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceBulkRowLimit)), entity, rows, limit);

    internal static string ObjectSpaceRawSqlInvalid(string detail) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceRawSqlInvalid)), detail);

    internal static string ObjectSpaceRawSqlRefused(string detail) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceRawSqlRefused)), detail);

    internal static string ObjectSpaceServerChangesUnknown(string detail) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceServerChangesUnknown)), detail);

    internal static string ObjectSpaceRawSqlResult(string detail) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceRawSqlResult)), detail);

    internal static string TraceRawUnfiltered(string reason, string hash) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TraceRawUnfiltered)), reason, hash);

    internal static string BulkNoAssignment => Get(nameof(BulkNoAssignment));

    internal static string FieldAccessRequired(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(FieldAccessRequired)), entity, property);

    internal static string GlobalFilterNotIgnorable(string entity, string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(GlobalFilterNotIgnorable)), entity, name);

    internal static string QueryCollationNotSupported(string column, string culture) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryCollationNotSupported)), column, culture);

    internal static string QueryCollationNotDeclared(string column, string culture, bool ignoreCase) =>
        string.Format(CultureInfo.CurrentUICulture, Get(ignoreCase ? "QueryCollationNotDeclaredIgnoreCase" : nameof(QueryCollationNotDeclared)), column, culture);

    internal static string ModelCollationUnavailable(string table, string column, string name, bool invariantGlobalization) =>
        string.Format(CultureInfo.CurrentUICulture, Get(invariantGlobalization ? "ModelCollationInvariant" : nameof(ModelCollationUnavailable)), table, column, name);

    internal static string ModelCollationNoNative(string table, string column, string name, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelCollationNoNative)), table, column, name, provider);

    internal static string ModelCollationNotSupported(string table, string column, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelCollationNotSupported)), table, column, provider);

    internal static string ModelGlobalFilterInvalid(string entity, string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelGlobalFilterInvalid)), entity, name);

    internal static string ModelRowFilterPath(string entity, string path) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelRowFilterPath)), entity, path);

    internal static string QueryFilterEntityMismatch(string filter, string built, string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryFilterEntityMismatch)), filter, built, entity);

    internal static string CompanyOfOwnedRow(string entity) => string.Format(CultureInfo.CurrentUICulture, Get(nameof(CompanyOfOwnedRow)), entity);

    internal static string ModelTenantColumnReserved(string entity, string property, string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelTenantColumnReserved)), entity, property, column);

    internal static string ModelSubsetNotClosed(string entity, string property, string target) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelSubsetNotClosed)), entity, property, target);

    internal static string ModelLinkAcrossStreams(string association, string first, string second) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelLinkAcrossStreams)), association, first, second);

    internal static string ModelIndexPropertyWithoutColumn(string entity, int fieldNumber) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelIndexPropertyWithoutColumn)), entity, fieldNumber);

    internal static string ModelIndexNotDeletedWithoutSoftDelete(string entity, string index) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelIndexNotDeletedWithoutSoftDelete)), entity, index);

    internal static string ModelDuplicateIndexName(string index, string table) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelDuplicateIndexName)), index, table);

    internal static string ModelIndexNotSupported(string index, string table, string column, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelIndexNotSupported)), index, table, column, provider);

    internal static string ModelRequiredReferenceCycle(string path) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelRequiredReferenceCycle)), path);

    internal static string ModelMigrationDuplicateVersion(string stream, long version) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelMigrationDuplicateVersion)), stream, version);

    internal static string ModelMigrationUnknownStream(string stream, string migration) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelMigrationUnknownStream)), stream, migration);

    internal static string ModelMigrationDependencyCycle(string path) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelMigrationDependencyCycle)), path);

    internal static string ModelMigrationDependencyMissing(string migration, string target) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelMigrationDependencyMissing)), migration, target);

    internal static string ModelMigrationDependencyAppliedLater(string migration, string target) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelMigrationDependencyAppliedLater)), migration, target);

    internal static string ModelMigrationDataLossNotAllowed(string migration) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelMigrationDataLossNotAllowed)), migration);

    internal static string ModelMigrationBaselineInvalid(string name, string stream) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelMigrationBaselineInvalid)), name, stream);

    internal static string ModelConnectionStringRequired(string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelConnectionStringRequired)), provider);

    internal static string ModelConnectionStringNotSupported(string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelConnectionStringNotSupported)), provider);

    internal static string ObjectSpaceEntityNotInModel(string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceEntityNotInModel)), type);

    internal static string ObjectSpaceNotQueryable(string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceNotQueryable)), type);

    internal static string ModelNonPersistentSourceTwice(string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelNonPersistentSourceTwice)), type);

    internal static string ModelSourceNotNonPersistent(string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelSourceNotNonPersistent)), type);

    internal static string ObjectSpaceSourceResultUnusable(string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSourceResultUnusable)), type);

    internal static string ModelSourceRestricted(string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelSourceRestricted)), type);

    internal static string ObjectSpaceSourceRestricted(string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSourceRestricted)), type);

    internal static string ObjectSpaceSourceAsyncOnly(string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSourceAsyncOnly)), type);

    internal static string ObjectSpaceNonPersistentNotQueryable(string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceNonPersistentNotQueryable)), type);

    internal static string NonPersistentNoLink => Get(nameof(NonPersistentNoLink));

    internal static string NonPersistentLinkDisposed => Get(nameof(NonPersistentLinkDisposed));

    internal static string NonPersistentMemberRefused(string member) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(NonPersistentMemberRefused)), member);

    internal static string ObjectSpaceConcurrencyConflict(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceConcurrencyConflict)), entity);

    internal static string ObjectSpaceReferencedObject(string entity, string referrers) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceReferencedObject)), entity, referrers);

    internal static string ObjectSpaceReferencedNewObject(string entity, string referrers) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceReferencedNewObject)), entity, referrers);

    internal static string ObjectSpaceKeyAlreadyTracked(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceKeyAlreadyTracked)), entity);

    internal static string ObjectSpaceKeyMismatch(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceKeyMismatch)), entity);

    internal static string ObjectSpaceCloneSourceRefused(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceCloneSourceRefused)), entity);

    internal static string ObjectSpaceFileIdTaken(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceFileIdTaken)), entity);

    internal static string ObjectSpaceCloneKeyRequired(string entity, string option) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceCloneKeyRequired)), entity, option);

    internal static string ObjectSpaceKeyRequired(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceKeyRequired)), entity);

    internal static string ObjectSpaceSyncCallInBrowser(string asyncName) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSyncCallInBrowser)), asyncName);

    internal static string RemoteMemberRefused(string member) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RemoteMemberRefused)), member);

    internal static string RemoteModelHasNoDatabase => Get(nameof(RemoteModelHasNoDatabase));

    internal static string NestedCommitConflict(int count, string target, string kind) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(NestedCommitConflict)), count, target, kind);


    internal static string NestedMergeHandlersFailed(int count) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(NestedMergeHandlersFailed)), count);

    internal static string NestedMemberRefused(string member) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(NestedMemberRefused)), member);

    internal static string RemoteNotYet(string member) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RemoteNotYet)), member);

    internal static string RemoteFieldRefused(int index, int field, string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RemoteFieldRefused)), index, field, entity);

    internal static string RemoteSyncCallOnMobile(string asyncName) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RemoteSyncCallOnMobile)), asyncName);

    internal static string ObjectSpaceLockOutsideTransaction => Get(nameof(ObjectSpaceLockOutsideTransaction));

    internal static string ObjectSpaceGuardNotSynchronous => Get(nameof(ObjectSpaceGuardNotSynchronous));

    internal static string ObjectSpaceRetriesNeedCleanObjectSpace => Get(nameof(ObjectSpaceRetriesNeedCleanObjectSpace));

    internal static string ObjectSpaceTransactionOptionRefused(string option) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceTransactionOptionRefused)), option);

    internal static string ObjectSpaceNotAPersistentProperty(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceNotAPersistentProperty)), entity, property);

    internal static string ObjectSpaceNullInList => Get(nameof(ObjectSpaceNullInList));

    internal static string ObjectSpaceReloadRowGone(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceReloadRowGone)), entity);

    internal static string ObjectSpaceReloadNewObject(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceReloadNewObject)), entity);

    // Card P1.F5e.3: the statement text has parameter markers only; the cause names an association or a delayed property when the ObjectSpace knew it.
    internal static string TraceRepeatedStatement(int count, int threshold, string operation, string entity, string sql, Diagnostics.StatementCause? cause) =>
        cause is not { } known
            ? string.Format(CultureInfo.CurrentUICulture, Get(nameof(TraceRepeatedStatement)), operation, entity, count, threshold, sql)
            : string.Format(CultureInfo.CurrentUICulture, Get(known.IsDelayed ? "TraceRepeatedStatementDelayed" : "TraceRepeatedStatementAssociation"),
                operation, entity, count, threshold, sql, known.Name);

    // Card P1.F23.3: the duration and the limit in seconds, the statement text with parameter markers only, never a value.
    internal static string TraceSlowStatement(double seconds, double thresholdSeconds, string operation, string entity, string sql) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TraceSlowStatement)), operation, entity, seconds.ToString("0.###", CultureInfo.CurrentUICulture),
            thresholdSeconds.ToString("0.###", CultureInfo.CurrentUICulture), sql);

    // Card P1.F23.4: said once for a layer that switched parameter values on.
    internal static string TraceParameterValuesLogged(string layer) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TraceParameterValuesLogged)), layer);

    // Card P1.F23.6: the attempt, the number of attempts allowed, the pause in milliseconds and the error code only.
    internal static string TraceRetryAttempt(int attempt, int maxRetries, double delayMilliseconds, string operation, string? code) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TraceRetryAttempt)), operation, attempt, maxRetries,
            delayMilliseconds.ToString("0", CultureInfo.CurrentUICulture), code ?? "-");

    internal static string ObjectSpaceParameterValuesNotEnabled => Get(nameof(ObjectSpaceParameterValuesNotEnabled));

    internal static string TraceChangesDiscarded(int count, string entities) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TraceChangesDiscarded)), count, entities);

    internal static string ObjectSpaceNotDeleted(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceNotDeleted)), entity);

    internal static string QueryNoSoftDelete(string call, string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryNoSoftDelete)), call, entity);

    internal static string ObjectSpaceNotSaved(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceNotSaved)), entity);

    internal static string ObjectSpaceRowMissing(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceRowMissing)), entity);

    internal static string ObjectSpaceIdImmutable(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceIdImmutable)), entity);

    internal static string ObjectSpaceIdLinked(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceIdLinked)), entity);

    internal static string ObjectSpaceIdHeldByDeletedRow(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceIdHeldByDeletedRow)), entity);

    internal static string ObjectSpaceSequentialNumberChanged(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSequentialNumberChanged)), entity, property);

    internal static string ObjectSpaceSequentialSeriesChanged(string entity, string property, string number) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSequentialSeriesChanged)), entity, property, number);

    internal static string ObjectSpaceSequentialSeriesPast(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSequentialSeriesPast)), entity, property);

    internal static string ObjectSpaceNotSequential(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceNotSequential)), entity, property);

    internal static string ObjectSpaceSeriesValuesMismatch(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSeriesValuesMismatch)), entity, property);

    internal static string ObjectSpaceSavingPassLimit(int limit) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSavingPassLimit)), limit);

    internal static string ObjectSpaceCommitRejected(int count, string firstCode) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceCommitRejected)), count, firstCode);

    internal static string ObjectSpaceAsyncOnlyHook(string entity, string hook) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceAsyncOnlyHook)), entity, hook);

    internal static string ObjectSpaceHookCallRefused(string call, string hook) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceHookCallRefused)), call, hook);

    internal static string ObjectSpaceAfterCommitHooksFailed(int count) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceAfterCommitHooksFailed)), count);

    internal static string ObjectSpaceServerHookChangedOther(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceServerHookChangedOther)), entity);

    internal static string ObjectSpaceSystemFieldChanged(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSystemFieldChanged)), entity, property);

    internal static string TraceFileContentNotDeleted(Guid id, string entity, string store) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TraceFileContentNotDeleted)), id, entity, store);

    internal static string FileStoreContent(string code, string store) =>
        string.Format(CultureInfo.CurrentUICulture, Get("FileStore" + code), store);

    internal static string FileStoreRegistration(string code, string detail) =>
        string.Format(CultureInfo.CurrentUICulture, Get("FileStore" + code), detail);

    internal static string FileRejected(Abstractions.Exceptions.SpoFileRejection reason, string detail) =>
        string.Format(CultureInfo.CurrentUICulture, Get("File" + reason), detail);

    internal static string ModelFileOwnerDatabaseKey(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelFileOwnerDatabaseKey)), entity);

    internal static string ObjectSpaceFileAlreadyOwned(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceFileAlreadyOwned)), entity);

    internal static string OrphanFilePurgeNeedsCleanSpace => Get(nameof(OrphanFilePurgeNeedsCleanSpace));

    internal static string OrphanFilePurgeNeedsAudit => Get(nameof(OrphanFilePurgeNeedsAudit));

    internal static string ObjectSpaceFileMaintenanceRefused(string member) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceFileMaintenanceRefused)), member);

    internal static string ObjectSpaceFileReadRestricted(string file, string owner) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceFileReadRestricted)), file, owner);

    internal static string ObjectSpaceFileWithoutContent(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceFileWithoutContent)), entity);

    internal static string ObjectSpaceFileWithoutOwner(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceFileWithoutOwner)), entity);

    internal static string ObjectSpaceNotTracked(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceNotTracked)), entity);

    internal static string ObjectSpaceLoadNotTracked(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceLoadNotTracked)), entity);

    internal static string QueryTypeNotInHierarchy(string type, string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryTypeNotInHierarchy)), type, entity);

    internal static string QueryNotSupported(string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryNotSupported)), name);

    internal static string QuerySavedFilterNotSupported(string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QuerySavedFilterNotSupported)), name);

    internal static string QueryNaN() => Get(nameof(QueryNaN));

    internal static string QueryNotFiniteInJson() => Get(nameof(QueryNotFiniteInJson));

    internal static string QueryColumnNotSupported(string column, string type) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryColumnNotSupported)), column, type);

    internal static string QueryDecimalNotExact(string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryDecimalNotExact)), column);

    internal static string QueryValueNotExact(string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryValueNotExact)), column);

    internal static string QuerySetMayBeNull(string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QuerySetMayBeNull)), column);

    internal static string QueryLiteralNotExact(string column) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryLiteralNotExact)), column);

    internal static string ViewDefinitionNotSupported(string view, string name) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ViewDefinitionNotSupported)), view, name);

    internal static string ViewCycle(string view) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ViewCycle)), view);

    internal static string ViewSourceRestricted(string view, string source) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ViewSourceRestricted)), view, source);

    internal static string ViewSourceUnknown(string view, string source) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ViewSourceUnknown)), view, source);

    internal static string ViewIdsNotUnique(string view, long count) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ViewIdsNotUnique)), view, count);

    internal static string ViewNotInModel(string view) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ViewNotInModel)), view);

    internal static string ViewProviderCannotRender(string view, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ViewProviderCannotRender)), view, provider);

    internal static string LookupNoDefaultProperty(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(LookupNoDefaultProperty)), entity);

    internal static string LookupDefaultNotText(string entity, string property) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(LookupDefaultNotText)), entity, property);

    internal static string LookupSetReferenceArguments => Get(nameof(LookupSetReferenceArguments));

    internal static string ServerCollectionNoConnectionSource => Get(nameof(ServerCollectionNoConnectionSource));

    internal static string PagingNeedsOrder => Get(nameof(PagingNeedsOrder));

    internal static string PagingAfterNeedsOrder => Get(nameof(PagingAfterNeedsOrder));

    internal static string CursorInvalid => Get(nameof(CursorInvalid));

    internal static string CursorExpired => Get(nameof(CursorExpired));

    internal static string CursorNotThisQuery => Get(nameof(CursorNotThisQuery));

    internal static string CursorKeysInvalid => Get(nameof(CursorKeysInvalid));

    internal static string CursorNotIssuable(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(CursorNotIssuable)), entity);

    internal static string BatchInconsistent(string entity, int rows) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(BatchInconsistent)), entity, rows);

    internal static string QuerySequenceEmpty => Get(nameof(QuerySequenceEmpty));

    internal static string QuerySequenceMoreThanOne => Get(nameof(QuerySequenceMoreThanOne));

    internal static string CommitUncertain(int count) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(CommitUncertain)), count);

    internal static string ObjectSpaceDiscarded => Get(nameof(ObjectSpaceDiscarded));

    internal static string ObjectSpaceConcurrentUse => Get(nameof(ObjectSpaceConcurrentUse));

    internal static string ObjectSpacePersonalDataNeedsSystemSpace => Get(nameof(ObjectSpacePersonalDataNeedsSystemSpace));

    internal static string ObjectSpaceSubjectNotFound(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSubjectNotFound)), entity);

    internal static string ObjectSpaceSubjectExportTooLarge(string entity, int maxRows) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSubjectExportTooLarge)), entity, maxRows);

    internal static string ObjectSpaceSubjectExportNeedsStream => Get(nameof(ObjectSpaceSubjectExportNeedsStream));

    internal static string ObjectSpaceSubjectExportFileLimit(string entity, long maxBytes) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceSubjectExportFileLimit)), entity, maxBytes);

    internal static string ObjectSpaceSubjectExportNeedsOwnTransaction => Get(nameof(ObjectSpaceSubjectExportNeedsOwnTransaction));

    internal static string ScaffoldChangeRefused(string target, string kind, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ScaffoldChangeRefused)), target, kind, provider);

    internal static string ScaffoldRefused(int count, string first) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ScaffoldRefused)), count, first);

    internal static string ScaffoldSnapshotInvalid => Get(nameof(ScaffoldSnapshotInvalid));

    internal static string FilterColumnNotOnProvider(string field, string type, string provider) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(FilterColumnNotOnProvider)), field, type, provider);

    internal static string FilterTimeUnspecified(string field) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(FilterTimeUnspecified)), field);

    internal static string QueryPathFiltered(string path) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryPathFiltered)), path);

    internal static string QueryTooManyParameters(int limit) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryTooManyParameters)), limit);

    internal static string QueryValueTypeNotSupported(string member) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(QueryValueTypeNotSupported)), member);

    internal static string FilterReferenceNotLoaded(string field) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(FilterReferenceNotLoaded)), field);

    internal static string ModelAuditSealLagTooShort(TimeSpan lag, TimeSpan lockWait) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ModelAuditSealLagTooShort)), lag, lockWait);

    internal static string ObjectSpaceViewReadOnly(string view, string operation) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ObjectSpaceViewReadOnly)), view, operation);
    internal static string AuditImpersonationNotAllowed() => Get(nameof(AuditImpersonationNotAllowed));

    internal static string UnauditedWriteRefused(string targetTables) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(UnauditedWriteRefused)), targetTables);

    internal static string RawWriteUnauditedRefused(string targetTables) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RawWriteUnauditedRefused)), targetTables);

    internal static string RawWriteTablesRequired(string auditedTables) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RawWriteTablesRequired)), auditedTables);

    internal static string RawWriteTablesTooMany(int tableCount, int limit) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RawWriteTablesTooMany)), tableCount, limit);

    internal static string RawWriteUnauditedNeedsReason() => Get(nameof(RawWriteUnauditedNeedsReason));

    internal static string ViewGroupedCompanyMissing(string view, string source) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ViewGroupedCompanyMissing)), view, source);

    internal static string TraceViewUnrestricted(string view, string reason) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(TraceViewUnrestricted)), view, reason);
    internal static string RawReadTablesRequired() => Get(nameof(RawReadTablesRequired));

    internal static string ViewCrossStreamWithoutDependency(string view, string viewStream, string sourceStream) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(ViewCrossStreamWithoutDependency)), view, viewStream, sourceStream);

    internal static string AuditAccessDenied(string operation) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(AuditAccessDenied)), operation);

    internal static string AuditNotEnabled() => Get(nameof(AuditNotEnabled));

    internal static string ModelAuditSealKeysRequired() => Get(nameof(ModelAuditSealKeysRequired));

    internal static string AuditHistoryIncomplete(string entity) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(AuditHistoryIncomplete)), entity);

    internal static string RetentionPurposeInvalid() => Get(nameof(RetentionPurposeInvalid));

    internal static string RetentionPolicyExists(string purpose, DateOnly validFrom) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RetentionPolicyExists)), purpose, validFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    internal static string RetentionBackdateRequired(DateOnly validFrom) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(RetentionBackdateRequired)), validFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    internal static string RetentionCompanyModeRequired() => Get(nameof(RetentionCompanyModeRequired));

    internal static string AuditRevertRefused(string detail) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(AuditRevertRefused)), detail);

    internal static string AuditTextInvalid(string member, int maxLength) =>
        string.Format(CultureInfo.CurrentUICulture, Get(nameof(AuditTextInvalid)), member, maxLength);

    internal static string AuditTextRefusedByServer => Get(nameof(AuditTextRefusedByServer));

    private static string Get(string name) =>
        SpoLocalization.GetString(Resources, nameof(CoreMessages), name)
        ?? throw new InvalidOperationException($"Missing Core resource '{name}'.");
}
