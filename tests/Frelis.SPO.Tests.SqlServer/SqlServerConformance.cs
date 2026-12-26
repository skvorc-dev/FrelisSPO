using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

// The shared conformance suites on SQL Server. This is the first half (card P1.F12.7): objects, tracking, concurrency, keys, queries,
// projections, grouping, includes and loads, hooks and events. The rest got their wrappers with card P1.F12.8 (the list is checked by SqlServerWrapperCoverageTests):
// soft delete, storage formats, naming and prefixes, the schema check, migrations, the application's connection and the security suites.
// ConstraintViolationTests has no wrapper: SqlServerConstraintViolationTests covers the same errors (its remarks say why).
[assembly: ConformanceEnvironment(typeof(Frelis.SPO.Tests.SqlServer.SqlServerEnvironment))]

namespace Frelis.SPO.Tests.SqlServer;

public sealed class SetterRowBindingTests(SqlServerFixture fixture) : Conformance.SetterRowBindingTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class PropertyChangingTests(SqlServerFixture fixture) : Conformance.PropertyChangingTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ConcurrencyTests(SqlServerFixture fixture) : Conformance.ConcurrencyTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AggregateTests(SqlServerFixture fixture) : Conformance.AggregateTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ObjectSpaceTests(SqlServerFixture fixture) : Conformance.ObjectSpaceTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ProjectionTests(SqlServerFixture fixture) : Conformance.ProjectionTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ProjectionCacheTests(SqlServerFixture fixture) : Conformance.ProjectionCacheTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class QueryCacheProjectionTests(SqlServerFixture fixture) : Conformance.QueryCacheProjectionTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class FindObjectTests(SqlServerFixture fixture) : Conformance.FindObjectTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SpoFilterSqlTests(SqlServerFixture fixture) : Conformance.SpoFilterSqlTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SpoFilterEquivalenceTests(SqlServerFixture fixture) : Conformance.SpoFilterEquivalenceTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ReadOnlyQueryTests(SqlServerFixture fixture) : Conformance.ReadOnlyQueryTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CancellationTests(SqlServerFixture fixture) : Conformance.CancellationTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RollbackAndStateTests(SqlServerFixture fixture) : Conformance.RollbackAndStateTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class NotVersionedTests(SqlServerFixture fixture) : Conformance.NotVersionedTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class PendingIntentTests(SqlServerFixture fixture) : Conformance.PendingIntentTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyFieldAccessTests(SqlServerFixture fixture) : Conformance.HierarchyFieldAccessTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class NonPersistentSourceTests(SqlServerFixture fixture) : Conformance.NonPersistentSourceTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class QueryFunctionTests(SqlServerFixture fixture) : Conformance.QueryFunctionTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class FilterPredicateTests(SqlServerFixture fixture) : Conformance.FilterPredicateTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SubtypeFilterTests(SqlServerFixture fixture) : Conformance.SubtypeFilterTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class DiscardTests(SqlServerFixture fixture) : Conformance.DiscardTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ReloadTests(SqlServerFixture fixture) : Conformance.ReloadTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CommitEventTests(SqlServerFixture fixture) : Conformance.CommitEventTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class StateEventTests(SqlServerFixture fixture) : Conformance.StateEventTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class TraceTests(SqlServerFixture fixture) : Conformance.TraceTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ObjectSpaceApiTests(SqlServerFixture fixture) : Conformance.ObjectSpaceApiTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CreateObjectAndLoadHookTests(SqlServerFixture fixture) : Conformance.CreateObjectAndLoadHookTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SavingHookTests(SqlServerFixture fixture) : Conformance.SavingHookTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class DeleteAndServerHookTests(SqlServerFixture fixture) : Conformance.DeleteAndServerHookTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SavedHookTests(SqlServerFixture fixture) : Conformance.SavedHookTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class KeyAndSystemFieldReviewTests(SqlServerFixture fixture) : Conformance.KeyAndSystemFieldReviewTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class LiteObjectSaveTests(SqlServerFixture fixture) : Conformance.LiteObjectSaveTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class KeyValueTests(SqlServerFixture fixture) : Conformance.KeyValueTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SingleResultTests(SqlServerFixture fixture) : Conformance.SingleResultTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RowAccessTests(SqlServerFixture fixture) : Conformance.RowAccessTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class TransactionTests(SqlServerFixture fixture) : Conformance.TransactionTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class TransactionBlockTests(SqlServerFixture fixture) : Conformance.TransactionBlockTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class TransactionBlockRuleTests(SqlServerFixture fixture) : Conformance.TransactionBlockRuleTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class InnerCommitTests(SqlServerFixture fixture) : Conformance.InnerCommitTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BlockOutcomeTests(SqlServerFixture fixture) : Conformance.BlockOutcomeTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class GetForUpdateTests(SqlServerFixture fixture) : Conformance.GetForUpdateTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HookLockTests(SqlServerFixture fixture) : Conformance.HookLockTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HookSideTests(SqlServerFixture fixture) : Conformance.HookSideTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class LockErrorTests(SqlServerFixture fixture) : Conformance.LockErrorTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class QueryTests(SqlServerFixture fixture) : Conformance.QueryTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class JoinTests(SqlServerFixture fixture) : Conformance.JoinTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class LeftJoinTests(SqlServerFixture fixture) : Conformance.LeftJoinTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class IncludeReferenceTests(SqlServerFixture fixture) : Conformance.IncludeReferenceTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ReferenceQueryTests(SqlServerFixture fixture) : Conformance.ReferenceQueryTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ElementEntityQueryTests(SqlServerFixture fixture) : Conformance.ElementEntityQueryTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class ReferenceColumnTests(SqlServerFixture fixture) : Conformance.ReferenceColumnTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class KeyedLoadTests(SqlServerFixture fixture) : Conformance.KeyedLoadTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CollectionSyncTests(SqlServerFixture fixture) : Conformance.CollectionSyncTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CommitCollectionHandlerTests(SqlServerFixture fixture) : Conformance.CommitCollectionHandlerTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HandWrittenAssociationTests(SqlServerFixture fixture) : Conformance.HandWrittenAssociationTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BackingFieldReferenceTests(SqlServerFixture fixture) : Conformance.BackingFieldReferenceTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AddNewTests(SqlServerFixture fixture) : Conformance.AddNewTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CollectionPendingTests(SqlServerFixture fixture) : Conformance.CollectionPendingTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class LazyLoadTests(SqlServerFixture fixture) : Conformance.LazyLoadTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class LoadGroupTests(SqlServerFixture fixture) : Conformance.LoadGroupTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AggregatedTests(SqlServerFixture fixture) : Conformance.AggregatedTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class ManyToManyTests(SqlServerFixture fixture) : Conformance.ManyToManyTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class DeleteGuardTests(SqlServerFixture fixture) : Conformance.DeleteGuardTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class IncludeCollectionTests(SqlServerFixture fixture) : Conformance.IncludeCollectionTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class LoadTests(SqlServerFixture fixture) : Conformance.LoadTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SaveOrderTests(SqlServerFixture fixture) : Conformance.SaveOrderTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class GroupByTests(SqlServerFixture fixture) : Conformance.GroupByTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class ExecutionContextTests(SqlServerFixture fixture) : Conformance.ExecutionContextTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CommitEventIntentTests(SqlServerFixture fixture) : Conformance.CommitEventIntentTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class KeyTypeTests(SqlServerFixture fixture) : Conformance.KeyTypeTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BaseKeyTests(SqlServerFixture fixture) : Conformance.BaseKeyTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class BaseLevelKeyTests(SqlServerFixture fixture) : Conformance.BaseLevelKeyTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class LiteObjectTests(SqlServerFixture fixture) : Conformance.LiteObjectTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class KeyRuleTests(SqlServerFixture fixture) : Conformance.KeyRuleTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ChangeTrackingTests(SqlServerFixture fixture) : Conformance.ChangeTrackingTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class TypedRowPathTests(SqlServerFixture fixture) : Conformance.TypedRowPathTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class SchemaIndexTests(SqlServerFixture fixture) : Conformance.SchemaIndexTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class DeclaredIndexTests(SqlServerFixture fixture) : Conformance.DeclaredIndexTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ReferenceIndexTests(SqlServerFixture fixture) : Conformance.ReferenceIndexTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class MaxLengthTests(SqlServerFixture fixture) : Conformance.MaxLengthTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class NativeTypeFormatTests(SqlServerFixture fixture) : Conformance.NativeTypeFormatTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class ModelDefinitionTests(SqlServerFixture fixture) : Conformance.ModelDefinitionTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class DataLayerTests(SqlServerFixture fixture) : Conformance.DataLayerTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class SequenceSchemaTests(SqlServerFixture fixture) : Conformance.SequenceSchemaTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class TenantSchemaTests(SqlServerFixture fixture) : Conformance.TenantSchemaTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CompanySchemaTests(SqlServerFixture fixture) : Conformance.CompanySchemaTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class CompanyMigrationTests(SqlServerFixture fixture) : Conformance.CompanyMigrationTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CompanyModuleStreamTests(SqlServerFixture fixture) : Conformance.CompanyModuleStreamTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class CompanySwitchTests(SqlServerFixture fixture) : Conformance.CompanySwitchTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CompanyModeTests(SqlServerFixture fixture) : Conformance.CompanyModeTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CompanyRowAccessTests(SqlServerFixture fixture) : Conformance.CompanyRowAccessTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CompanyCounterTests(SqlServerFixture fixture) : Conformance.CompanyCounterTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class TenantIsolationTests(SqlServerFixture fixture) : Conformance.TenantIsolationTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class QueryFilterSeamTests(SqlServerFixture fixture) : Conformance.QueryFilterSeamTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class GlobalFilterTests(SqlServerFixture fixture) : Conformance.GlobalFilterTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class WriteGateTests(SqlServerFixture fixture) : Conformance.WriteGateTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SystemObjectSpaceTests(SqlServerFixture fixture) : Conformance.SystemObjectSpaceTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class FieldAccessTests(SqlServerFixture fixture) : Conformance.FieldAccessTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class DelayedPropertyTests(SqlServerFixture fixture) : Conformance.DelayedPropertyTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class DelayedGroupTests(SqlServerFixture fixture) : Conformance.DelayedGroupTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AliasPropertyTests(SqlServerFixture fixture) : Conformance.AliasPropertyTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AliasAndDelayedWiringTests(SqlServerFixture fixture) : Conformance.AliasAndDelayedWiringTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyAliasDelayedTests(SqlServerFixture fixture) : Conformance.HierarchyAliasDelayedTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RepeatedStatementWarningTests(SqlServerFixture fixture) : Conformance.RepeatedStatementWarningTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ResolvedDataLayerTests(SqlServerFixture fixture) : Conformance.ResolvedDataLayerTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class TenantMigrationTests(SqlServerFixture fixture) : Conformance.TenantMigrationTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SequentialAssignTests(SqlServerFixture fixture) : Conformance.SequentialAssignTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SequentialRuleTests(SqlServerFixture fixture) : Conformance.SequentialRuleTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SequentialAdminTests(SqlServerFixture fixture) : Conformance.SequentialAdminTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SequentialConcurrencyTests(SqlServerFixture fixture) : Conformance.SequentialConcurrencyTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SequentialSeedTests(SqlServerFixture fixture, Xunit.Abstractions.ITestOutputHelper output) : Conformance.SequentialSeedTests(fixture, output), IClassFixture<SqlServerFixture>;
public sealed class SequentialLockTests(SqlServerFixture fixture) : Conformance.SequentialLockTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class SequentialMigrationTests(SqlServerFixture fixture) : Conformance.SequentialMigrationTests(fixture), IClassFixture<SqlServerFixture>;

/// <summary>Scaffolded migrations change the schema, so they run apart from the suites that read it.</summary>
[Collection(SchemaChangeCollection.Name)]
public sealed class MigrationScaffoldTests(SqlServerFixture fixture) : Conformance.MigrationScaffoldTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class ScopedPipelineTests(SqlServerFixture fixture) : Conformance.ScopedPipelineTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class IsolationMatrixTests(SqlServerFixture fixture) : Conformance.Isolation.IsolationMatrixTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BulkSetTargetTests(SqlServerFixture fixture) : Conformance.BulkSetTargetTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class QueryOverflowTests(SqlServerFixture fixture) : Conformance.QueryOverflowTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class QueryResultParityTests(SqlServerFixture fixture) : Conformance.QueryResultParityTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BulkStatementTests(SqlServerFixture fixture) : Conformance.BulkStatementTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BulkGuardTests(SqlServerFixture fixture) : Conformance.BulkGuardTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BulkAuditTests(SqlServerFixture fixture) : Conformance.BulkAuditTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RawSqlQueryTests(SqlServerFixture fixture) : Conformance.RawSqlQueryTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RawSqlInjectionTests(SqlServerFixture fixture) : Conformance.Security.RawSqlInjectionTests(fixture), IClassFixture<SqlServerFixture>;

// Hostile values through the lambda paths; a text match longer than 1 998 characters is refused with SPO1231 (card P1.F18.5).
public sealed class ValueInjectionTests(SqlServerFixture fixture) : Conformance.Security.ValueInjectionTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RawSqlResultTests(SqlServerFixture fixture) : Conformance.RawSqlResultTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RawSqlGuardTests(SqlServerFixture fixture) : Conformance.RawSqlGuardTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RawSqlWriteTests(SqlServerFixture fixture) : Conformance.RawSqlWriteTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CommitResultTests(SqlServerFixture fixture) : Conformance.CommitResultTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ServerChangeCaptureTests(SqlServerFixture fixture) : Conformance.ServerChangeCaptureTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ServerChangeApplyTests(SqlServerFixture fixture) : Conformance.ServerChangeApplyTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class StatementCacheLayerTests(SqlServerFixture fixture) : Conformance.StatementCacheLayerTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class GetByKeyCacheTests(SqlServerFixture fixture) : Conformance.GetByKeyCacheTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class GetManyTests(SqlServerFixture fixture) : Conformance.GetManyTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SecuredRowAccessTests(SqlServerFixture fixture) : Conformance.SecuredRowAccessTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SecuredBatchTests(SqlServerFixture fixture) : Conformance.SecuredBatchTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyDeclarationTests(SqlServerFixture fixture) : Conformance.HierarchyDeclarationTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchySchemaTests(SqlServerFixture fixture) : Conformance.HierarchySchemaTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyMigrationTests(SqlServerFixture fixture) : Conformance.HierarchyMigrationTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ValueTypeSchemaTests(SqlServerFixture fixture) : Conformance.ValueTypeSchemaTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ValueRoundTripTests(SqlServerFixture fixture) : Conformance.ValueRoundTripTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ValueTypeTests(SqlServerFixture fixture) : Conformance.ValueTypeTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ValueTypeHierarchyTests(SqlServerFixture fixture) : Conformance.ValueTypeHierarchyTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ValueTypeQueryTests(SqlServerFixture fixture) : Conformance.ValueTypeQueryTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ValueTypeIndexTests(SqlServerFixture fixture) : Conformance.ValueTypeIndexTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchySaveTests(SqlServerFixture fixture) : Conformance.HierarchySaveTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyLoadTests(SqlServerFixture fixture) : Conformance.HierarchyLoadTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyQueryTests(SqlServerFixture fixture) : Conformance.HierarchyQueryTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyTypeFilterTests(SqlServerFixture fixture) : Conformance.HierarchyTypeFilterTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class TypeTableTests(SqlServerFixture fixture) : Conformance.TypeTableTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BaseClassTests(SqlServerFixture fixture) : Conformance.BaseClassTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class MovedReferenceLoadTests(SqlServerFixture fixture) : Conformance.MovedReferenceLoadTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CollationConformanceTests(SqlServerFixture fixture) : Conformance.CollationConformanceTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyAssociationTests(SqlServerFixture fixture) : Conformance.HierarchyAssociationTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyBulkTests(SqlServerFixture fixture) : Conformance.HierarchyBulkTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyFilterTests(SqlServerFixture fixture) : Conformance.HierarchyFilterTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyKeyedWriteFilterTests(SqlServerFixture fixture) : Conformance.HierarchyKeyedWriteFilterTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class CompanyHierarchyKeyedWriteFilterTests(SqlServerFixture fixture) : Conformance.CompanyHierarchyKeyedWriteFilterTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyWiringTests(SqlServerFixture fixture) : Conformance.HierarchyWiringTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyVariantTests(SqlServerFixture fixture) : Conformance.HierarchyVariantTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class HierarchyCounterTests(SqlServerFixture fixture) : Conformance.HierarchyCounterTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class DecimalScaleTrackingTests(SqlServerFixture fixture) : Conformance.DecimalScaleTrackingTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BatchedInsertTests(SqlServerFixture fixture) : Conformance.BatchedInsertTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BatchFailureTests(SqlServerFixture fixture) : Conformance.BatchFailureTests(fixture), IClassFixture<SqlServerFixture>
{
    protected override int? ExpectedUpdateStatements => 1;
}

// Card P1.F12.8: the rest of the suites. Schema-changing suites share the non-parallel collection (see SchemaChangeCollection).
// Card P1.F9.14: this suite checks and creates schemas inside the application's transaction, where a catalog read ended as a deadlock victim
// cannot be repeated, so it runs without other classes beside it.
[Collection(SchemaChangeCollection.Name)]
public sealed class ApplicationConnectionTests(SqlServerFixture fixture) : Conformance.ApplicationConnectionTests(fixture), IClassFixture<SqlServerFixture>
{
    [ConformanceFact]
    public void AfterAnOpenWithoutATransactionAnOpenOnTheTransactionReadsNoCatalog()
    {
        var model = new SpoModelBuilder().AddModule<Conformance.SaveHookModule>().Build(NewProvider());
        using (Db.OpenObjectSpace(model)) { }
        CheckSchemaOnApplicationConnection(model);

        using var app = Db.OpenApplicationConnection();
        app.Begin();
        app.Execute("DROP TABLE \"LiteNote\"");

        // A catalog read would now report the missing table.
        app.OpenObjectSpace(model, inTransaction: true).Dispose();
        app.Rollback();
    }
}
public sealed class AuditByColumnsTests(SqlServerFixture fixture) : Conformance.AuditByColumnsTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditCommitTextTests(SqlServerFixture fixture) : Conformance.AuditCommitTextTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BaseColumnNameTests(SqlServerFixture fixture) : Conformance.BaseColumnNameTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BeginFailureTests(SqlServerFixture fixture) : Conformance.BeginFailureTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class BaseObjectSwitchTests(SqlServerFixture fixture) : Conformance.BaseObjectSwitchTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ColumnNameTests(SqlServerFixture fixture) : Conformance.ColumnNameTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class DateOnlyTimeOnlyTests(SqlServerFixture fixture) : Conformance.DateOnlyTimeOnlyTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class DateTimeTextUtcTests(SqlServerFixture fixture) : Conformance.DateTimeTextUtcTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class DeleteTests(SqlServerFixture fixture) : Conformance.DeleteTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class DeletedInstanceTests(SqlServerFixture fixture) : Conformance.DeletedInstanceTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class NamingConventionTests(SqlServerFixture fixture) : Conformance.NamingConventionTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class PerEntityBaseObjectTests(SqlServerFixture fixture) : Conformance.PerEntityBaseObjectTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RestoreAndPurgeTests(SqlServerFixture fixture) : Conformance.RestoreAndPurgeTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ScaledDecimalTests(SqlServerFixture fixture) : Conformance.ScaledDecimalTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class StorageFormatTests(SqlServerFixture fixture) : Conformance.StorageFormatTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SuppliedAuditTimesTests(SqlServerFixture fixture) : Conformance.SuppliedAuditTimesTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class TablePrefixTests(SqlServerFixture fixture) : Conformance.TablePrefixTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class TextEnumFormatTests(SqlServerFixture fixture) : Conformance.TextEnumFormatTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class WideEnumTests(SqlServerFixture fixture) : Conformance.WideEnumTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class MigrationAdoptionTests(SqlServerFixture fixture) : Conformance.MigrationAdoptionTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class MigrationHistoryTests(SqlServerFixture fixture) : Conformance.MigrationHistoryTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class MigrationOperationTests(SqlServerFixture fixture) : Conformance.MigrationOperationTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class MigrationReplayTests(SqlServerFixture fixture) : Conformance.MigrationReplayTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class MigrationRunnerTests(SqlServerFixture fixture) : Conformance.MigrationRunnerTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
public sealed class SchemaCheckAtFirstOpenTests(SqlServerFixture fixture) : Conformance.SchemaCheckAtFirstOpenTests(fixture), IClassFixture<SqlServerFixture>;
[Collection(SchemaChangeCollection.Name)]
/// <summary>Existing-column value parity on SQL Server.</summary>
public sealed class ExistingColumnParityTests(SqlServerFixture fixture) : Conformance.ExistingColumnParityTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class ExistingColumnTypeTests(SqlServerFixture fixture) : Conformance.ExistingColumnTypeTests(fixture), IClassFixture<SqlServerFixture>;

[Collection(SchemaChangeCollection.Name)]
public sealed class SchemaCheckOnlyTests(SqlServerFixture fixture) : Conformance.SchemaCheckOnlyTests(fixture), IClassFixture<SqlServerFixture>;

// It listens to a meter in one test, so it runs beside no other class (see ProcessListenerCollection).
[Collection(ProcessListenerCollection.Name)]
public sealed class BatchFaultTests(SqlServerFixture fixture) : Conformance.BatchFaultTests(fixture), IClassFixture<SqlServerFixture>
{
    // 2627: violation of a primary key or unique constraint, as the driver reports a duplicate key.
    protected override Exception RowError() => SqlServerTestErrors.Create(2627);

    // 1222: lock request time out period exceeded.
    protected override Exception LockError() => SqlServerTestErrors.Create(1222);
}
public sealed class SimpleQueryCacheTests(SqlServerFixture fixture) : Conformance.SimpleQueryCacheTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RenderCacheTests(SqlServerFixture fixture) : Conformance.RenderCacheTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ListParameterTests(SqlServerFixture fixture) : Conformance.ListParameterTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditReaderTests(SqlServerFixture fixture) : Conformance.AuditReaderTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditTamperTests(SqlServerFixture fixture) : Conformance.AuditTamperTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditReconstructionTests(SqlServerFixture fixture) : Conformance.AuditReconstructionTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class AuditCustomEntryTests(SqlServerFixture fixture) : Conformance.AuditCustomEntryTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ViewQueryTests(SqlServerFixture fixture) : Conformance.ViewQueryTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RetentionPolicyTests(SqlServerFixture fixture) : Conformance.RetentionPolicyTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SubjectEraseTests(SqlServerFixture fixture) : Conformance.SubjectEraseTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class SubjectRestrictionTests(SqlServerFixture fixture) : Conformance.SubjectRestrictionTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class LinkRestrictionTests(SqlServerFixture fixture) : Conformance.LinkRestrictionTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class RetentionTests(SqlServerFixture fixture) : Conformance.RetentionTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ViewSecurityTests(SqlServerFixture fixture) : Conformance.ViewSecurityTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ViewMigrationTests(SqlServerFixture fixture) : Conformance.ViewMigrationTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class ViewCheckOnlyTests(SqlServerFixture fixture) : Conformance.ViewCheckOnlyTests(fixture), IClassFixture<SqlServerFixture>
{
    protected override bool ComparesExpressionColumnTypes => true;

    protected override bool ComparesPassThroughColumnTypes => true;
}

public sealed class CloneTests(SqlServerFixture fixture) : Conformance.CloneTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class DeclaredDefaultCheckTests(SqlServerFixture fixture) : Conformance.DeclaredDefaultCheckTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class ViewHierarchySourceTests(SqlServerFixture fixture) : Conformance.ViewHierarchySourceTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class HiddenRowTests(SqlServerFixture fixture) : Conformance.HiddenRowTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class ViewChildScopeTests(SqlServerFixture fixture) : Conformance.ViewChildScopeTests(fixture), IClassFixture<SqlServerFixture>;

[Collection(SchemaChangeCollection.Name)]
public sealed class MigrationDataTests(SqlServerFixture fixture) : Conformance.MigrationDataTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class TenantProofTests(SqlServerFixture fixture) : Conformance.TenantProofTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class CompanyProofTests(SqlServerFixture fixture) : Conformance.CompanyProofTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class PersonalDataProofTests(SqlServerFixture fixture) : Conformance.PersonalDataProofTests(fixture), IClassFixture<SqlServerFixture>;

[Collection(SchemaChangeCollection.Name)]
public sealed class BuiltInStreamTests(SqlServerFixture fixture) : Conformance.BuiltInStreamTests(fixture), IClassFixture<SqlServerFixture>;

[Collection(SchemaChangeCollection.Name)]
public sealed class SuppressedReferenceMigrationTests(SqlServerFixture fixture) : Conformance.SuppressedReferenceMigrationTests(fixture), IClassFixture<SqlServerFixture>;
