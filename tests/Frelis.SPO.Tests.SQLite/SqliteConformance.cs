using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The shared conformance suites, run on SQLite. Each class keeps the suite's name so the evidence in features.json still names it.

public sealed class ColumnNameTests(SqliteFixture fixture) : Conformance.ColumnNameTests(fixture), IClassFixture<SqliteFixture>;

public sealed class SetterRowBindingTests(SqliteFixture fixture) : Conformance.SetterRowBindingTests(fixture), IClassFixture<SqliteFixture>;

public sealed class PropertyChangingTests(SqliteFixture fixture) : Conformance.PropertyChangingTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ConcurrencyTests(SqliteFixture fixture) : Conformance.ConcurrencyTests(fixture), IClassFixture<SqliteFixture>;

public sealed class AggregateTests(SqliteFixture fixture) : Conformance.AggregateTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ObjectSpaceTests(SqliteFixture fixture) : Conformance.ObjectSpaceTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ProjectionTests(SqliteFixture fixture) : Conformance.ProjectionTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ProjectionCacheTests(SqliteFixture fixture) : Conformance.ProjectionCacheTests(fixture), IClassFixture<SqliteFixture>;
public sealed class QueryCacheProjectionTests(SqliteFixture fixture) : Conformance.QueryCacheProjectionTests(fixture), IClassFixture<SqliteFixture>;

public sealed class NamingConventionTests(SqliteFixture fixture) : Conformance.NamingConventionTests(fixture), IClassFixture<SqliteFixture>;

public sealed class TablePrefixTests(SqliteFixture fixture) : Conformance.TablePrefixTests(fixture), IClassFixture<SqliteFixture>;

public sealed class DeleteTests(SqliteFixture fixture) : Conformance.DeleteTests(fixture), IClassFixture<SqliteFixture>;
public sealed class WideEnumTests(SqliteFixture fixture) : Conformance.WideEnumTests(fixture), IClassFixture<SqliteFixture>;
public sealed class FindObjectTests(SqliteFixture fixture) : Conformance.FindObjectTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SpoFilterSqlTests(SqliteFixture fixture) : Conformance.SpoFilterSqlTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SpoFilterEquivalenceTests(SqliteFixture fixture) : Conformance.SpoFilterEquivalenceTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ReadOnlyQueryTests(SqliteFixture fixture) : Conformance.ReadOnlyQueryTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CancellationTests(SqliteFixture fixture) : Conformance.CancellationTests(fixture), IClassFixture<SqliteFixture>;
public sealed class RollbackAndStateTests(SqliteFixture fixture) : Conformance.RollbackAndStateTests(fixture), IClassFixture<SqliteFixture>;
public sealed class NotVersionedTests(SqliteFixture fixture) : Conformance.NotVersionedTests(fixture), IClassFixture<SqliteFixture>;
public sealed class PendingIntentTests(SqliteFixture fixture) : Conformance.PendingIntentTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyFieldAccessTests(SqliteFixture fixture) : Conformance.HierarchyFieldAccessTests(fixture), IClassFixture<SqliteFixture>;
public sealed class NonPersistentSourceTests(SqliteFixture fixture) : Conformance.NonPersistentSourceTests(fixture), IClassFixture<SqliteFixture>;
public sealed class QueryFunctionTests(SqliteFixture fixture) : Conformance.QueryFunctionTests(fixture), IClassFixture<SqliteFixture>;
public sealed class FilterPredicateTests(SqliteFixture fixture) : Conformance.FilterPredicateTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SubtypeFilterTests(SqliteFixture fixture) : Conformance.SubtypeFilterTests(fixture), IClassFixture<SqliteFixture>;
public sealed class DiscardTests(SqliteFixture fixture) : Conformance.DiscardTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ReloadTests(SqliteFixture fixture) : Conformance.ReloadTests(fixture), IClassFixture<SqliteFixture>;
public sealed class RestoreAndPurgeTests(SqliteFixture fixture) : Conformance.RestoreAndPurgeTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CommitEventTests(SqliteFixture fixture) : Conformance.CommitEventTests(fixture), IClassFixture<SqliteFixture>;
public sealed class StateEventTests(SqliteFixture fixture) : Conformance.StateEventTests(fixture), IClassFixture<SqliteFixture>;
public sealed class TraceTests(SqliteFixture fixture) : Conformance.TraceTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ObjectSpaceApiTests(SqliteFixture fixture) : Conformance.ObjectSpaceApiTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CreateObjectAndLoadHookTests(SqliteFixture fixture) : Conformance.CreateObjectAndLoadHookTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SavingHookTests(SqliteFixture fixture) : Conformance.SavingHookTests(fixture), IClassFixture<SqliteFixture>;
public sealed class DeleteAndServerHookTests(SqliteFixture fixture) : Conformance.DeleteAndServerHookTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SavedHookTests(SqliteFixture fixture) : Conformance.SavedHookTests(fixture), IClassFixture<SqliteFixture>;
public sealed class KeyAndSystemFieldReviewTests(SqliteFixture fixture) : Conformance.KeyAndSystemFieldReviewTests(fixture), IClassFixture<SqliteFixture>;
public sealed class DeletedInstanceTests(SqliteFixture fixture) : Conformance.DeletedInstanceTests(fixture), IClassFixture<SqliteFixture>;

public sealed class BeginFailureTests(SqliteFixture fixture) : Conformance.BeginFailureTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BaseObjectSwitchTests(SqliteFixture fixture) : Conformance.BaseObjectSwitchTests(fixture), IClassFixture<SqliteFixture>;

public sealed class SuppliedAuditTimesTests(SqliteFixture fixture) : Conformance.SuppliedAuditTimesTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditByColumnsTests(SqliteFixture fixture) : Conformance.AuditByColumnsTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditCommitTextTests(SqliteFixture fixture) : Conformance.AuditCommitTextTests(fixture), IClassFixture<SqliteFixture>;

public sealed class TextEnumFormatTests(SqliteFixture fixture) : Conformance.TextEnumFormatTests(fixture), IClassFixture<SqliteFixture>;

public sealed class MigrationReplayTests(SqliteFixture fixture) : Conformance.MigrationReplayTests(fixture), IClassFixture<SqliteFixture>;

public sealed class LiteObjectSaveTests(SqliteFixture fixture) : Conformance.LiteObjectSaveTests(fixture), IClassFixture<SqliteFixture>;

public sealed class BaseColumnNameTests(SqliteFixture fixture) : Conformance.BaseColumnNameTests(fixture), IClassFixture<SqliteFixture>;

public sealed class PerEntityBaseObjectTests(SqliteFixture fixture) : Conformance.PerEntityBaseObjectTests(fixture), IClassFixture<SqliteFixture>;

public sealed class KeyValueTests(SqliteFixture fixture) : Conformance.KeyValueTests(fixture), IClassFixture<SqliteFixture>;

/// <summary>Existing-column value parity on SQLite.</summary>
public sealed class ExistingColumnParityTests(SqliteFixture fixture) : Conformance.ExistingColumnParityTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ExistingColumnTypeTests(SqliteFixture fixture) : Conformance.ExistingColumnTypeTests(fixture), IClassFixture<SqliteFixture>
{
    [Fact]
    public void IsoUtcTextComparesAtTickPrecisionAndNumericDateTextIsRefused() => CheckSqliteDateText();

    [Fact]
    public void ARealValueInAScaledIntegerColumnIsRefusedBeforeCoercion() => CheckSqliteRealDecimal();

    [Fact]
    public async Task OneCheckedModelKeepsDifferentPhysicalLayoutsOnConcurrentDatabases()
    {
        using var other = fixture.CreateDatabase();
        await CheckSqliteSharedModel(other);
    }

}

public sealed class SchemaCheckOnlyTests(SqliteFixture fixture) : Conformance.SchemaCheckOnlyTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SchemaCheckAtFirstOpenTests(SqliteFixture fixture) : Conformance.SchemaCheckAtFirstOpenTests(fixture), IClassFixture<SqliteFixture>;

public sealed class SingleResultTests(SqliteFixture fixture) : Conformance.SingleResultTests(fixture), IClassFixture<SqliteFixture>;

public sealed class RowAccessTests(SqliteFixture fixture) : Conformance.RowAccessTests(fixture), IClassFixture<SqliteFixture>;

public sealed class TransactionTests(SqliteFixture fixture) : Conformance.TransactionTests(fixture), IClassFixture<SqliteFixture>;
public sealed class TransactionBlockTests(SqliteFixture fixture) : Conformance.TransactionBlockTests(fixture), IClassFixture<SqliteFixture>;
public sealed class TransactionBlockRuleTests(SqliteFixture fixture) : Conformance.TransactionBlockRuleTests(fixture), IClassFixture<SqliteFixture>;
public sealed class InnerCommitTests(SqliteFixture fixture) : Conformance.InnerCommitTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BlockOutcomeTests(SqliteFixture fixture) : Conformance.BlockOutcomeTests(fixture), IClassFixture<SqliteFixture>;
public sealed class GetForUpdateTests(SqliteFixture fixture) : Conformance.GetForUpdateTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HookLockTests(SqliteFixture fixture) : Conformance.HookLockTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HookSideTests(SqliteFixture fixture) : Conformance.HookSideTests(fixture), IClassFixture<SqliteFixture>;
public sealed class LockErrorTests(SqliteFixture fixture) : Conformance.LockErrorTests(fixture), IClassFixture<SqliteFixture>;

public sealed class DateTimeTextUtcTests(SqliteFixture fixture) : Conformance.DateTimeTextUtcTests(fixture), IClassFixture<SqliteFixture>;

public sealed class StorageFormatTests(SqliteFixture fixture) : Conformance.StorageFormatTests(fixture), IClassFixture<SqliteFixture>;

public sealed class QueryTests(SqliteFixture fixture) : Conformance.QueryTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ConstraintViolationTests(SqliteFixture fixture) : Conformance.ConstraintViolationTests(fixture), IClassFixture<SqliteFixture>;

public sealed class JoinTests(SqliteFixture fixture) : Conformance.JoinTests(fixture), IClassFixture<SqliteFixture>;
public sealed class LeftJoinTests(SqliteFixture fixture) : Conformance.LeftJoinTests(fixture), IClassFixture<SqliteFixture>;

public sealed class IncludeReferenceTests(SqliteFixture fixture) : Conformance.IncludeReferenceTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ReferenceQueryTests(SqliteFixture fixture) : Conformance.ReferenceQueryTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ElementEntityQueryTests(SqliteFixture fixture) : Conformance.ElementEntityQueryTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ReferenceColumnTests(SqliteFixture fixture) : Conformance.ReferenceColumnTests(fixture), IClassFixture<SqliteFixture>;
public sealed class KeyedLoadTests(SqliteFixture fixture) : Conformance.KeyedLoadTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CollectionSyncTests(SqliteFixture fixture) : Conformance.CollectionSyncTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CommitCollectionHandlerTests(SqliteFixture fixture) : Conformance.CommitCollectionHandlerTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HandWrittenAssociationTests(SqliteFixture fixture) : Conformance.HandWrittenAssociationTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BackingFieldReferenceTests(SqliteFixture fixture) : Conformance.BackingFieldReferenceTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AddNewTests(SqliteFixture fixture) : Conformance.AddNewTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CollectionPendingTests(SqliteFixture fixture) : Conformance.CollectionPendingTests(fixture), IClassFixture<SqliteFixture>;
public sealed class LazyLoadTests(SqliteFixture fixture) : Conformance.LazyLoadTests(fixture), IClassFixture<SqliteFixture>;
public sealed class LoadGroupTests(SqliteFixture fixture) : Conformance.LoadGroupTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AggregatedTests(SqliteFixture fixture) : Conformance.AggregatedTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ManyToManyTests(SqliteFixture fixture) : Conformance.ManyToManyTests(fixture), IClassFixture<SqliteFixture>;
public sealed class DeleteGuardTests(SqliteFixture fixture) : Conformance.DeleteGuardTests(fixture), IClassFixture<SqliteFixture>;

public sealed class IncludeCollectionTests(SqliteFixture fixture) : Conformance.IncludeCollectionTests(fixture), IClassFixture<SqliteFixture>;

public sealed class LoadTests(SqliteFixture fixture) : Conformance.LoadTests(fixture), IClassFixture<SqliteFixture>;

public sealed class DateOnlyTimeOnlyTests(SqliteFixture fixture) : Conformance.DateOnlyTimeOnlyTests(fixture), IClassFixture<SqliteFixture>;

public sealed class SaveOrderTests(SqliteFixture fixture) : Conformance.SaveOrderTests(fixture), IClassFixture<SqliteFixture>;

public sealed class MigrationHistoryTests(SqliteFixture fixture) : Conformance.MigrationHistoryTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ScaledDecimalTests(SqliteFixture fixture) : Conformance.ScaledDecimalTests(fixture), IClassFixture<SqliteFixture>;

public sealed class GroupByTests(SqliteFixture fixture) : Conformance.GroupByTests(fixture), IClassFixture<SqliteFixture>;

public sealed class MigrationOperationTests(SqliteFixture fixture) : Conformance.MigrationOperationTests(fixture), IClassFixture<SqliteFixture>;

public sealed class MigrationRunnerTests(SqliteFixture fixture) : Conformance.MigrationRunnerTests(fixture), IClassFixture<SqliteFixture>;
public sealed class UpdateScriptTests(SqliteFixture fixture) : Conformance.UpdateScriptTests(fixture), IClassFixture<SqliteFixture>
{
    protected override void AssertUpdateLockReleased()
    {
        var databasePath = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(Db.ConnectionString).DataSource;
        Assert.False(File.Exists($"{databasePath}.{RecordTable}.lock"));
    }
}

public sealed class MigrationAdoptionTests(SqliteFixture fixture) : Conformance.MigrationAdoptionTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ExecutionContextTests(SqliteFixture fixture) : Conformance.ExecutionContextTests(fixture), IClassFixture<SqliteFixture>;

public sealed class CommitEventIntentTests(SqliteFixture fixture) : Conformance.CommitEventIntentTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ApplicationConnectionTests(SqliteFixture fixture) : Conformance.ApplicationConnectionTests(fixture), IClassFixture<SqliteFixture>;

public sealed class KeyTypeTests(SqliteFixture fixture) : Conformance.KeyTypeTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BaseKeyTests(SqliteFixture fixture) : Conformance.BaseKeyTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BaseLevelKeyTests(SqliteFixture fixture) : Conformance.BaseLevelKeyTests(fixture), IClassFixture<SqliteFixture>;
public sealed class LiteObjectTests(SqliteFixture fixture) : Conformance.LiteObjectTests(fixture), IClassFixture<SqliteFixture>;
public sealed class KeyRuleTests(SqliteFixture fixture) : Conformance.KeyRuleTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ChangeTrackingTests(SqliteFixture fixture) : Conformance.ChangeTrackingTests(fixture), IClassFixture<SqliteFixture>;
public sealed class TypedRowPathTests(SqliteFixture fixture) : Conformance.TypedRowPathTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SchemaIndexTests(SqliteFixture fixture) : Conformance.SchemaIndexTests(fixture), IClassFixture<SqliteFixture>;
public sealed class DeclaredIndexTests(SqliteFixture fixture) : Conformance.DeclaredIndexTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ReferenceIndexTests(SqliteFixture fixture) : Conformance.ReferenceIndexTests(fixture), IClassFixture<SqliteFixture>;
public sealed class MaxLengthTests(SqliteFixture fixture) : Conformance.MaxLengthTests(fixture), IClassFixture<SqliteFixture>;
public sealed class NativeTypeFormatTests(SqliteFixture fixture) : Conformance.NativeTypeFormatTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ModelDefinitionTests(SqliteFixture fixture) : Conformance.ModelDefinitionTests(fixture), IClassFixture<SqliteFixture>;
public sealed class DataLayerTests(SqliteFixture fixture) : Conformance.DataLayerTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SequenceSchemaTests(SqliteFixture fixture) : Conformance.SequenceSchemaTests(fixture), IClassFixture<SqliteFixture>;
public sealed class TenantSchemaTests(SqliteFixture fixture) : Conformance.TenantSchemaTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CompanySchemaTests(SqliteFixture fixture) : Conformance.CompanySchemaTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CompanyMigrationTests(SqliteFixture fixture) : Conformance.CompanyMigrationTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CompanySwitchTests(SqliteFixture fixture) : Conformance.CompanySwitchTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CompanyModeTests(SqliteFixture fixture) : Conformance.CompanyModeTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CompanyRowAccessTests(SqliteFixture fixture) : Conformance.CompanyRowAccessTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CompanyCounterTests(SqliteFixture fixture) : Conformance.CompanyCounterTests(fixture), IClassFixture<SqliteFixture>;
public sealed class TenantIsolationTests(SqliteFixture fixture) : Conformance.TenantIsolationTests(fixture), IClassFixture<SqliteFixture>;
public sealed class QueryFilterSeamTests(SqliteFixture fixture) : Conformance.QueryFilterSeamTests(fixture), IClassFixture<SqliteFixture>;
public sealed class GlobalFilterTests(SqliteFixture fixture) : Conformance.GlobalFilterTests(fixture), IClassFixture<SqliteFixture>;
public sealed class WriteGateTests(SqliteFixture fixture) : Conformance.WriteGateTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SystemObjectSpaceTests(SqliteFixture fixture) : Conformance.SystemObjectSpaceTests(fixture), IClassFixture<SqliteFixture>;
public sealed class FieldAccessTests(SqliteFixture fixture) : Conformance.FieldAccessTests(fixture), IClassFixture<SqliteFixture>;
public sealed class DelayedPropertyTests(SqliteFixture fixture) : Conformance.DelayedPropertyTests(fixture), IClassFixture<SqliteFixture>;
public sealed class DelayedGroupTests(SqliteFixture fixture) : Conformance.DelayedGroupTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AliasPropertyTests(SqliteFixture fixture) : Conformance.AliasPropertyTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AliasAndDelayedWiringTests(SqliteFixture fixture) : Conformance.AliasAndDelayedWiringTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyAliasDelayedTests(SqliteFixture fixture) : Conformance.HierarchyAliasDelayedTests(fixture), IClassFixture<SqliteFixture>;
public sealed class RepeatedStatementWarningTests(SqliteFixture fixture) : Conformance.RepeatedStatementWarningTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ResolvedDataLayerTests(SqliteFixture fixture) : Conformance.ResolvedDataLayerTests(fixture), IClassFixture<SqliteFixture>;
public sealed class TenantMigrationTests(SqliteFixture fixture) : Conformance.TenantMigrationTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SequentialAssignTests(SqliteFixture fixture) : Conformance.SequentialAssignTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SequentialRuleTests(SqliteFixture fixture) : Conformance.SequentialRuleTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SequentialAdminTests(SqliteFixture fixture) : Conformance.SequentialAdminTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SequentialConcurrencyTests(SqliteFixture fixture) : Conformance.SequentialConcurrencyTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SequentialSeedTests(SqliteFixture fixture, Xunit.Abstractions.ITestOutputHelper output) : Conformance.SequentialSeedTests(fixture, output), IClassFixture<SqliteFixture>;
public sealed class SequentialMigrationTests(SqliteFixture fixture) : Conformance.SequentialMigrationTests(fixture), IClassFixture<SqliteFixture>;
public sealed class MigrationScaffoldTests(SqliteFixture fixture) : Conformance.MigrationScaffoldTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ScopedPipelineTests(SqliteFixture fixture) : Conformance.ScopedPipelineTests(fixture), IClassFixture<SqliteFixture>;

public sealed class IsolationMatrixTests(SqliteFixture fixture) : Conformance.Isolation.IsolationMatrixTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BulkSetTargetTests(SqliteFixture fixture) : Conformance.BulkSetTargetTests(fixture), IClassFixture<SqliteFixture>;
public sealed class QueryOverflowTests(SqliteFixture fixture) : Conformance.QueryOverflowTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BulkStatementTests(SqliteFixture fixture) : Conformance.BulkStatementTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BulkGuardTests(SqliteFixture fixture) : Conformance.BulkGuardTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BulkAuditTests(SqliteFixture fixture) : Conformance.BulkAuditTests(fixture), IClassFixture<SqliteFixture>;
public sealed class RawSqlQueryTests(SqliteFixture fixture) : Conformance.RawSqlQueryTests(fixture), IClassFixture<SqliteFixture>;
public sealed class RawSqlInjectionTests(SqliteFixture fixture) : Conformance.Security.RawSqlInjectionTests(fixture), IClassFixture<SqliteFixture>;
public sealed class RawSqlResultTests(SqliteFixture fixture) : Conformance.RawSqlResultTests(fixture), IClassFixture<SqliteFixture>;
public sealed class RawSqlGuardTests(SqliteFixture fixture) : Conformance.RawSqlGuardTests(fixture), IClassFixture<SqliteFixture>;
public sealed class RawSqlWriteTests(SqliteFixture fixture) : Conformance.RawSqlWriteTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CommitResultTests(SqliteFixture fixture) : Conformance.CommitResultTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ServerChangeCaptureTests(SqliteFixture fixture) : Conformance.ServerChangeCaptureTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ServerChangeApplyTests(SqliteFixture fixture) : Conformance.ServerChangeApplyTests(fixture), IClassFixture<SqliteFixture>;
public sealed class StatementCacheLayerTests(SqliteFixture fixture) : Conformance.StatementCacheLayerTests(fixture), IClassFixture<SqliteFixture>;
public sealed class GetByKeyCacheTests(SqliteFixture fixture) : Conformance.GetByKeyCacheTests(fixture), IClassFixture<SqliteFixture>;
public sealed class GetManyTests(SqliteFixture fixture) : Conformance.GetManyTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SecuredRowAccessTests(SqliteFixture fixture) : Conformance.SecuredRowAccessTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SecuredBatchTests(SqliteFixture fixture) : Conformance.SecuredBatchTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyDeclarationTests(SqliteFixture fixture) : Conformance.HierarchyDeclarationTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchySchemaTests(SqliteFixture fixture) : Conformance.HierarchySchemaTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyMigrationTests(SqliteFixture fixture) : Conformance.HierarchyMigrationTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ValueTypeSchemaTests(SqliteFixture fixture) : Conformance.ValueTypeSchemaTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ValueRoundTripTests(SqliteFixture fixture) : Conformance.ValueRoundTripTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ValueTypeTests(SqliteFixture fixture) : Conformance.ValueTypeTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ValueTypeHierarchyTests(SqliteFixture fixture) : Conformance.ValueTypeHierarchyTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ValueTypeQueryTests(SqliteFixture fixture) : Conformance.ValueTypeQueryTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ValueTypeIndexTests(SqliteFixture fixture) : Conformance.ValueTypeIndexTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchySaveTests(SqliteFixture fixture) : Conformance.HierarchySaveTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyLoadTests(SqliteFixture fixture) : Conformance.HierarchyLoadTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyQueryTests(SqliteFixture fixture) : Conformance.HierarchyQueryTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyTypeFilterTests(SqliteFixture fixture) : Conformance.HierarchyTypeFilterTests(fixture), IClassFixture<SqliteFixture>;
public sealed class TypeTableTests(SqliteFixture fixture) : Conformance.TypeTableTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BaseClassTests(SqliteFixture fixture) : Conformance.BaseClassTests(fixture), IClassFixture<SqliteFixture>;
public sealed class MovedReferenceLoadTests(SqliteFixture fixture) : Conformance.MovedReferenceLoadTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CollationConformanceTests(SqliteFixture fixture) : Conformance.CollationConformanceTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyAssociationTests(SqliteFixture fixture) : Conformance.HierarchyAssociationTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyBulkTests(SqliteFixture fixture) : Conformance.HierarchyBulkTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyFilterTests(SqliteFixture fixture) : Conformance.HierarchyFilterTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyKeyedWriteFilterTests(SqliteFixture fixture) : Conformance.HierarchyKeyedWriteFilterTests(fixture), IClassFixture<SqliteFixture>;
public sealed class CompanyHierarchyKeyedWriteFilterTests(SqliteFixture fixture) : Conformance.CompanyHierarchyKeyedWriteFilterTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyWiringTests(SqliteFixture fixture) : Conformance.HierarchyWiringTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyVariantTests(SqliteFixture fixture) : Conformance.HierarchyVariantTests(fixture), IClassFixture<SqliteFixture>;
public sealed class HierarchyCounterTests(SqliteFixture fixture) : Conformance.HierarchyCounterTests(fixture), IClassFixture<SqliteFixture>;

public sealed class DecimalScaleTrackingTests(SqliteFixture fixture) : Conformance.DecimalScaleTrackingTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BatchedInsertTests(SqliteFixture fixture) : Conformance.BatchedInsertTests(fixture), IClassFixture<SqliteFixture>;
public sealed class BatchFailureTests(SqliteFixture fixture) : Conformance.BatchFailureTests(fixture), IClassFixture<SqliteFixture>;
// It listens to a meter in one test, so it runs beside no other class (see ProcessListenerCollection).
[Collection(ProcessListenerCollection.Name)]
public sealed class BatchFaultTests(SqliteFixture fixture) : Conformance.BatchFaultTests(fixture), IClassFixture<SqliteFixture>
{
    // SQLITE_CONSTRAINT_PRIMARYKEY (1555) as the driver reports a duplicate key.
    protected override Exception RowError() => new Microsoft.Data.Sqlite.SqliteException("UNIQUE constraint failed: BiRow.Id", 19, 1555);

    // SQLITE_BUSY (5): the database stayed locked for the whole busy timeout.
    protected override Exception LockError() => new Microsoft.Data.Sqlite.SqliteException("database is locked", 5);
}
public sealed class SimpleQueryCacheTests(SqliteFixture fixture) : Conformance.SimpleQueryCacheTests(fixture), IClassFixture<SqliteFixture>;
public sealed class RenderCacheTests(SqliteFixture fixture) : Conformance.RenderCacheTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ListParameterTests(SqliteFixture fixture) : Conformance.ListParameterTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditReaderTests(SqliteFixture fixture) : Conformance.AuditReaderTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditTamperTests(SqliteFixture fixture) : Conformance.AuditTamperTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditReconstructionTests(SqliteFixture fixture) : Conformance.AuditReconstructionTests(fixture), IClassFixture<SqliteFixture>;
public sealed class AuditCustomEntryTests(SqliteFixture fixture) : Conformance.AuditCustomEntryTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ViewQueryTests(SqliteFixture fixture) : Conformance.ViewQueryTests(fixture), IClassFixture<SqliteFixture>;
public sealed class RetentionPolicyTests(SqliteFixture fixture) : Conformance.RetentionPolicyTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SubjectEraseTests(SqliteFixture fixture) : Conformance.SubjectEraseTests(fixture), IClassFixture<SqliteFixture>;
public sealed class SubjectRestrictionTests(SqliteFixture fixture) : Conformance.SubjectRestrictionTests(fixture), IClassFixture<SqliteFixture>;
public sealed class LinkRestrictionTests(SqliteFixture fixture) : Conformance.LinkRestrictionTests(fixture), IClassFixture<SqliteFixture>;
public sealed class RetentionTests(SqliteFixture fixture) : Conformance.RetentionTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ViewSecurityTests(SqliteFixture fixture) : Conformance.ViewSecurityTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ViewMigrationTests(SqliteFixture fixture) : Conformance.ViewMigrationTests(fixture), IClassFixture<SqliteFixture>;
public sealed class ViewCheckOnlyTests(SqliteFixture fixture) : Conformance.ViewCheckOnlyTests(fixture), IClassFixture<SqliteFixture>;

public sealed class CloneTests(SqliteFixture fixture) : Conformance.CloneTests(fixture), IClassFixture<SqliteFixture>;

public sealed class DeclaredDefaultCheckTests(SqliteFixture fixture) : Conformance.DeclaredDefaultCheckTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ViewHierarchySourceTests(SqliteFixture fixture) : Conformance.ViewHierarchySourceTests(fixture), IClassFixture<SqliteFixture>;

public sealed class HiddenRowTests(SqliteFixture fixture) : Conformance.HiddenRowTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ViewChildScopeTests(SqliteFixture fixture) : Conformance.ViewChildScopeTests(fixture), IClassFixture<SqliteFixture>;

public sealed class MigrationDataTests(SqliteFixture fixture) : Conformance.MigrationDataTests(fixture), IClassFixture<SqliteFixture>;

public sealed class TenantProofTests(SqliteFixture fixture) : Conformance.TenantProofTests(fixture), IClassFixture<SqliteFixture>;

public sealed class CompanyProofTests(SqliteFixture fixture) : Conformance.CompanyProofTests(fixture), IClassFixture<SqliteFixture>;

public sealed class PersonalDataProofTests(SqliteFixture fixture) : Conformance.PersonalDataProofTests(fixture), IClassFixture<SqliteFixture>;

public sealed class QueryResultParityTests(SqliteFixture fixture) : Conformance.QueryResultParityTests(fixture), IClassFixture<SqliteFixture>;

public sealed class BuiltInStreamTests(SqliteFixture fixture) : Conformance.BuiltInStreamTests(fixture), IClassFixture<SqliteFixture>;

public sealed class SuppressedReferenceMigrationTests(SqliteFixture fixture) : Conformance.SuppressedReferenceMigrationTests(fixture), IClassFixture<SqliteFixture>;
