using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Remote;
using Xunit;
using static Frelis.SPO.Abstractions.Providers.SpoCapability;

namespace Frelis.SPO.Tests.SqlServer.Remote;

/// <summary>The SqlServer fixture behind a middle-tier client and an in-process test server (card P1.F26.12a).</summary>
[ConformanceProviderCapabilities(AtomicSaveChanges, Savepoints, TransactionIsolation, RowLocks,
    TenantPolicy, RowPolicy, FieldPolicy)]
public sealed class SqlServerRemoteFixture() : RemoteFixture(new SqlServerFixture(), providerHoldsConnection: true)
{
    /// <summary>The shared skips; SQL Server needs none of its own since card P1.F26.24b (a commit cancelled by the timeout throws the cancellation).</summary>
    public static new IReadOnlyDictionary<string, string> KnownFailures { get; } = new Dictionary<string, string>(RemoteKnownFailures.All, StringComparer.Ordinal);
}

// The shared conformance suites in remote mode on SqlServer: every ObjectSpace a suite opens is a middle-tier client's. Each class keeps the suite's
// name; what a remote ObjectSpace refuses or does differently is skipped by name in RemoteKnownFailures. Suites about the schema and migrations
// (they open no ObjectSpace worth sending over the wire) are not listed; see tests/Frelis.SPO.Tests.Conformance/README.md.

public sealed class AggregatedTests(SqlServerRemoteFixture fixture) : Conformance.AggregatedTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class AggregateTests(SqlServerRemoteFixture fixture) : Conformance.AggregateTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class AuditByColumnsTests(SqlServerRemoteFixture fixture) : Conformance.AuditByColumnsTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class AuditCommitTextTests(SqlServerRemoteFixture fixture) : Conformance.AuditCommitTextTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class BaseClassTests(SqlServerRemoteFixture fixture) : Conformance.BaseClassTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class BaseKeyTests(SqlServerRemoteFixture fixture) : Conformance.BaseKeyTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class BaseLevelKeyTests(SqlServerRemoteFixture fixture) : Conformance.BaseLevelKeyTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class BaseObjectSwitchTests(SqlServerRemoteFixture fixture) : Conformance.BaseObjectSwitchTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class BlockOutcomeTests(SqlServerRemoteFixture fixture) : Conformance.BlockOutcomeTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class BulkGuardTests(SqlServerRemoteFixture fixture) : Conformance.BulkGuardTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class BulkSetTargetTests(SqlServerRemoteFixture fixture) : Conformance.BulkSetTargetTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class BulkStatementTests(SqlServerRemoteFixture fixture) : Conformance.BulkStatementTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CancellationTests(SqlServerRemoteFixture fixture) : Conformance.CancellationTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ChangeTrackingTests(SqlServerRemoteFixture fixture) : Conformance.ChangeTrackingTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ChunkedStreamingTests(SqlServerRemoteFixture fixture) : Conformance.ChunkedStreamingTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CollationConformanceTests(SqlServerRemoteFixture fixture) : Conformance.CollationConformanceTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CollectionConditionTests(SqlServerRemoteFixture fixture) : Conformance.CollectionConditionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CollectionPendingTests(SqlServerRemoteFixture fixture) : Conformance.CollectionPendingTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CollectionSyncTests(SqlServerRemoteFixture fixture) : Conformance.CollectionSyncTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CommitCollectionHandlerTests(SqlServerRemoteFixture fixture) : Conformance.CommitCollectionHandlerTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HandWrittenAssociationTests(SqlServerRemoteFixture fixture) : Conformance.HandWrittenAssociationTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class LinkRestrictionTests(SqlServerRemoteFixture fixture) : Conformance.LinkRestrictionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class BackingFieldReferenceTests(SqlServerRemoteFixture fixture) : Conformance.BackingFieldReferenceTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class AddNewTests(SqlServerRemoteFixture fixture) : Conformance.AddNewTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CommitEventIntentTests(SqlServerRemoteFixture fixture) : Conformance.CommitEventIntentTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CommitEventTests(SqlServerRemoteFixture fixture) : Conformance.CommitEventTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CommitResultTests(SqlServerRemoteFixture fixture) : Conformance.CommitResultTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CompanyCounterTests(SqlServerRemoteFixture fixture) : Conformance.CompanyCounterTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CompanyModeTests(SqlServerRemoteFixture fixture) : Conformance.CompanyModeTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ConcurrencyTests(SqlServerRemoteFixture fixture) : Conformance.ConcurrencyTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CreateObjectAndLoadHookTests(SqlServerRemoteFixture fixture) : Conformance.CreateObjectAndLoadHookTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CursorPagingTests(SqlServerRemoteFixture fixture) : Conformance.CursorPagingTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class CursorValueTypeTests(SqlServerRemoteFixture fixture) : Conformance.CursorValueTypeTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class DateOnlyTimeOnlyTests(SqlServerRemoteFixture fixture) : Conformance.DateOnlyTimeOnlyTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class DateTimeTextUtcTests(SqlServerRemoteFixture fixture) : Conformance.DateTimeTextUtcTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class DecimalScaleTrackingTests(SqlServerRemoteFixture fixture) : Conformance.DecimalScaleTrackingTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class DeleteAndServerHookTests(SqlServerRemoteFixture fixture) : Conformance.DeleteAndServerHookTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class DeletedInstanceTests(SqlServerRemoteFixture fixture) : Conformance.DeletedInstanceTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class DeleteGuardTests(SqlServerRemoteFixture fixture) : Conformance.DeleteGuardTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class DeleteTests(SqlServerRemoteFixture fixture) : Conformance.DeleteTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class DistinctTests(SqlServerRemoteFixture fixture) : Conformance.DistinctTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class DynamicFilterTests(SqlServerRemoteFixture fixture) : Conformance.DynamicFilterTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ExecutionContextTests(SqlServerRemoteFixture fixture) : Conformance.ExecutionContextTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class FieldAccessTests(SqlServerRemoteFixture fixture) : Conformance.FieldAccessTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class FindObjectTests(SqlServerRemoteFixture fixture) : Conformance.FindObjectTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class GetByKeyCacheTests(SqlServerRemoteFixture fixture) : Conformance.GetByKeyCacheTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class GetManyTests(SqlServerRemoteFixture fixture) : Conformance.GetManyTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class GetForUpdateTests(SqlServerRemoteFixture fixture) : Conformance.GetForUpdateTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class GlobalFilterTests(SqlServerRemoteFixture fixture) : Conformance.GlobalFilterTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class GroupByTests(SqlServerRemoteFixture fixture) : Conformance.GroupByTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchyAssociationTests(SqlServerRemoteFixture fixture) : Conformance.HierarchyAssociationTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchyBulkTests(SqlServerRemoteFixture fixture) : Conformance.HierarchyBulkTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchyCounterTests(SqlServerRemoteFixture fixture) : Conformance.HierarchyCounterTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchyFilterTests(SqlServerRemoteFixture fixture) : Conformance.HierarchyFilterTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchyKeyedWriteFilterTests(SqlServerRemoteFixture fixture) : Conformance.HierarchyKeyedWriteFilterTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchyLoadTests(SqlServerRemoteFixture fixture) : Conformance.HierarchyLoadTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchyQueryTests(SqlServerRemoteFixture fixture) : Conformance.HierarchyQueryTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchySaveTests(SqlServerRemoteFixture fixture) : Conformance.HierarchySaveTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchyTypeFilterTests(SqlServerRemoteFixture fixture) : Conformance.HierarchyTypeFilterTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchyVariantTests(SqlServerRemoteFixture fixture) : Conformance.HierarchyVariantTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchyWiringTests(SqlServerRemoteFixture fixture) : Conformance.HierarchyWiringTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HookLockTests(SqlServerRemoteFixture fixture) : Conformance.HookLockTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HookSideTests(SqlServerRemoteFixture fixture) : Conformance.HookSideTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class IncludeCollectionTests(SqlServerRemoteFixture fixture) : Conformance.IncludeCollectionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class IncludeReferenceTests(SqlServerRemoteFixture fixture) : Conformance.IncludeReferenceTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class InnerCommitTests(SqlServerRemoteFixture fixture) : Conformance.InnerCommitTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class JoinTests(SqlServerRemoteFixture fixture) : Conformance.JoinTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class LeftJoinTests(SqlServerRemoteFixture fixture) : Conformance.LeftJoinTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class KeyAndSystemFieldReviewTests(SqlServerRemoteFixture fixture) : Conformance.KeyAndSystemFieldReviewTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class KeyedLoadTests(SqlServerRemoteFixture fixture) : Conformance.KeyedLoadTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class KeyRuleTests(SqlServerRemoteFixture fixture) : Conformance.KeyRuleTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class KeyTypeTests(SqlServerRemoteFixture fixture) : Conformance.KeyTypeTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class KeyValueTests(SqlServerRemoteFixture fixture) : Conformance.KeyValueTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class LazyLoadTests(SqlServerRemoteFixture fixture) : Conformance.LazyLoadTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ListWiringTests(SqlServerRemoteFixture fixture) : Conformance.ListWiringTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class LiteObjectSaveTests(SqlServerRemoteFixture fixture) : Conformance.LiteObjectSaveTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class LiteObjectTests(SqlServerRemoteFixture fixture) : Conformance.LiteObjectTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class LoadGroupTests(SqlServerRemoteFixture fixture) : Conformance.LoadGroupTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class LoadTests(SqlServerRemoteFixture fixture) : Conformance.LoadTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class LockErrorTests(SqlServerRemoteFixture fixture) : Conformance.LockErrorTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class LookupListTests(SqlServerRemoteFixture fixture) : Conformance.LookupListTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ManyToManyTests(SqlServerRemoteFixture fixture) : Conformance.ManyToManyTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class MaxLengthTests(SqlServerRemoteFixture fixture) : Conformance.MaxLengthTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class MovedReferenceLoadTests(SqlServerRemoteFixture fixture) : Conformance.MovedReferenceLoadTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class NativeTypeFormatTests(SqlServerRemoteFixture fixture) : Conformance.NativeTypeFormatTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class NestedCommitTests(SqlServerRemoteFixture fixture) : Conformance.NestedCommitTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class NestedCollectionHandlerTests(SqlServerRemoteFixture fixture) : Conformance.NestedCollectionHandlerTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class NestedLifecycleTests(SqlServerRemoteFixture fixture) : Conformance.NestedLifecycleTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class NestedObjectSpaceTests(SqlServerRemoteFixture fixture) : Conformance.NestedObjectSpaceTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class NestedWiringTests(SqlServerRemoteFixture fixture) : Conformance.NestedWiringTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class NonPersistentObjectTests(SqlServerRemoteFixture fixture) : Conformance.NonPersistentObjectTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class NonPersistentSpaceTests(SqlServerRemoteFixture fixture) : Conformance.NonPersistentSpaceTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class NullRuleTests(SqlServerRemoteFixture fixture) : Conformance.NullRuleTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ObjectSpaceApiTests(SqlServerRemoteFixture fixture) : Conformance.ObjectSpaceApiTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ObjectSpaceTests(SqlServerRemoteFixture fixture) : Conformance.ObjectSpaceTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class PagingTests(SqlServerRemoteFixture fixture) : Conformance.PagingTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class PerEntityBaseObjectTests(SqlServerRemoteFixture fixture) : Conformance.PerEntityBaseObjectTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ProjectionCacheTests(SqlServerRemoteFixture fixture) : Conformance.ProjectionCacheTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ProjectionTests(SqlServerRemoteFixture fixture) : Conformance.ProjectionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class PropertyChangingTests(SqlServerRemoteFixture fixture) : Conformance.PropertyChangingTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class QueryFilterSeamTests(SqlServerRemoteFixture fixture) : Conformance.QueryFilterSeamTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class QueryTests(SqlServerRemoteFixture fixture) : Conformance.QueryTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class RawSqlQueryTests(SqlServerRemoteFixture fixture) : Conformance.RawSqlQueryTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class RawSqlResultTests(SqlServerRemoteFixture fixture) : Conformance.RawSqlResultTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ReadOnlyQueryTests(SqlServerRemoteFixture fixture) : Conformance.ReadOnlyQueryTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ReferenceColumnTests(SqlServerRemoteFixture fixture) : Conformance.ReferenceColumnTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ReferencePathTests(SqlServerRemoteFixture fixture) : Conformance.ReferencePathTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ReferenceQueryTests(SqlServerRemoteFixture fixture) : Conformance.ReferenceQueryTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ElementEntityQueryTests(SqlServerRemoteFixture fixture) : Conformance.ElementEntityQueryTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ReloadTests(SqlServerRemoteFixture fixture) : Conformance.ReloadTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class RestoreAndPurgeTests(SqlServerRemoteFixture fixture) : Conformance.RestoreAndPurgeTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class RollbackAndStateTests(SqlServerRemoteFixture fixture) : Conformance.RollbackAndStateTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class NotVersionedTests(SqlServerRemoteFixture fixture) : Conformance.NotVersionedTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class PendingIntentTests(SqlServerRemoteFixture fixture) : Conformance.PendingIntentTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class HierarchyFieldAccessTests(SqlServerRemoteFixture fixture) : Conformance.HierarchyFieldAccessTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class NonPersistentSourceTests(SqlServerRemoteFixture fixture) : Conformance.NonPersistentSourceTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class QueryFunctionTests(SqlServerRemoteFixture fixture) : Conformance.QueryFunctionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class FilterPredicateTests(SqlServerRemoteFixture fixture) : Conformance.FilterPredicateTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SubtypeFilterTests(SqlServerRemoteFixture fixture) : Conformance.SubtypeFilterTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class DiscardTests(SqlServerRemoteFixture fixture) : Conformance.DiscardTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class RowAccessTests(SqlServerRemoteFixture fixture) : Conformance.RowAccessTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SavedHookTests(SqlServerRemoteFixture fixture) : Conformance.SavedHookTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SaveOrderTests(SqlServerRemoteFixture fixture) : Conformance.SaveOrderTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SavingHookTests(SqlServerRemoteFixture fixture) : Conformance.SavingHookTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ScaledDecimalTests(SqlServerRemoteFixture fixture) : Conformance.ScaledDecimalTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ScopedPipelineTests(SqlServerRemoteFixture fixture) : Conformance.ScopedPipelineTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SequentialAdminTests(SqlServerRemoteFixture fixture) : Conformance.SequentialAdminTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SequentialAssignTests(SqlServerRemoteFixture fixture) : Conformance.SequentialAssignTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SequentialConcurrencyTests(SqlServerRemoteFixture fixture) : Conformance.SequentialConcurrencyTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SequentialRuleTests(SqlServerRemoteFixture fixture) : Conformance.SequentialRuleTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ServerChangeApplyTests(SqlServerRemoteFixture fixture) : Conformance.ServerChangeApplyTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ServerChangeCaptureTests(SqlServerRemoteFixture fixture) : Conformance.ServerChangeCaptureTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ServerCollectionBehaviorTests(SqlServerRemoteFixture fixture) : Conformance.ServerCollectionBehaviorTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ServerCollectionTests(SqlServerRemoteFixture fixture) : Conformance.ServerCollectionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SetterRowBindingTests(SqlServerRemoteFixture fixture) : Conformance.SetterRowBindingTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SingleResultTests(SqlServerRemoteFixture fixture) : Conformance.SingleResultTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SpoFilterEquivalenceTests(SqlServerRemoteFixture fixture) : Conformance.SpoFilterEquivalenceTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SpoFilterQueryTests(SqlServerRemoteFixture fixture) : Conformance.SpoFilterQueryTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SpoFilterSqlTests(SqlServerRemoteFixture fixture) : Conformance.SpoFilterSqlTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class StateEventTests(SqlServerRemoteFixture fixture) : Conformance.StateEventTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class StorageFormatTests(SqlServerRemoteFixture fixture) : Conformance.StorageFormatTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class StreamingTests(SqlServerRemoteFixture fixture) : Conformance.StreamingTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class SuppliedAuditTimesTests(SqlServerRemoteFixture fixture) : Conformance.SuppliedAuditTimesTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class TenantIsolationTests(SqlServerRemoteFixture fixture) : Conformance.TenantIsolationTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class TextEnumFormatTests(SqlServerRemoteFixture fixture) : Conformance.TextEnumFormatTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ToSqlStringTests(SqlServerRemoteFixture fixture) : Conformance.ToSqlStringTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class TraceTests(SqlServerRemoteFixture fixture) : Conformance.TraceTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class TransactionBlockRuleTests(SqlServerRemoteFixture fixture) : Conformance.TransactionBlockRuleTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class TransactionBlockTests(SqlServerRemoteFixture fixture) : Conformance.TransactionBlockTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class TransactionTests(SqlServerRemoteFixture fixture) : Conformance.TransactionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class TypedRowPathTests(SqlServerRemoteFixture fixture) : Conformance.TypedRowPathTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ValueTypeHierarchyTests(SqlServerRemoteFixture fixture) : Conformance.ValueTypeHierarchyTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ValueTypeQueryTests(SqlServerRemoteFixture fixture) : Conformance.ValueTypeQueryTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ValueRoundTripTests(SqlServerRemoteFixture fixture) : Conformance.ValueRoundTripTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ValueTypeTests(SqlServerRemoteFixture fixture) : Conformance.ValueTypeTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class WideEnumTests(SqlServerRemoteFixture fixture) : Conformance.WideEnumTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class AuditRefusedWriteTests(SqlServerRemoteFixture fixture) : Conformance.AuditRefusedWriteTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class WriteGateTests(SqlServerRemoteFixture fixture) : Conformance.WriteGateTests(fixture), IClassFixture<SqlServerRemoteFixture>;

// Card P1.F26.12b: the isolation matrix over the wire; its cells open their ObjectSpaces through the remote factory of the database.
public sealed class IsolationMatrixTests(SqlServerRemoteFixture fixture) : Conformance.Isolation.IsolationMatrixTests(fixture), IClassFixture<SqlServerRemoteFixture>;

// Card P1.F26.12b: the injection suites over the wire.
public sealed class ValueInjectionTests(SqlServerRemoteFixture fixture) : Conformance.Security.ValueInjectionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class FindObjectInjectionTests(SqlServerRemoteFixture fixture) : Conformance.Security.FindObjectInjectionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class DynamicFilterInjectionTests(SqlServerRemoteFixture fixture) : Conformance.Security.DynamicFilterInjectionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class RawSqlInjectionTests(SqlServerRemoteFixture fixture) : Conformance.Security.RawSqlInjectionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class ColumnNameInjectionTests(SqlServerRemoteFixture fixture) : Conformance.Security.ColumnNameInjectionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
// Card P1.F9.17: the suite creates a table with a hostile column and compares catalog reads around a schema check, where one of those
// statements ended as a deadlock victim beside the parallel classes, so it runs without them.
[Collection(SchemaChangeCollection.Name)]
public sealed class QueryAndSchemaInjectionTests(SqlServerRemoteFixture fixture) : Conformance.Security.QueryAndSchemaInjectionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class IdentifierInjectionTests(SqlServerRemoteFixture fixture) : Conformance.Security.IdentifierInjectionTests(fixture), IClassFixture<SqlServerRemoteFixture>;
public sealed class StorageFormatInjectionTests(SqlServerRemoteFixture fixture) : Conformance.Security.StorageFormatInjectionTests(fixture), IClassFixture<SqlServerRemoteFixture>;

public sealed class CloneTests(SqlServerRemoteFixture fixture) : Conformance.CloneTests(fixture), IClassFixture<SqlServerRemoteFixture>;

public sealed class ObjectSpaceModelTests(SqlServerRemoteFixture fixture) : Conformance.ObjectSpaceModelTests(fixture), IClassFixture<SqlServerRemoteFixture>;
