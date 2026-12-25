using Frelis.SPO.Tests.Conformance;
using Xunit;

[assembly: ConformanceEnvironment(typeof(Frelis.SPO.Tests.PostgreSQL.PostgreSqlEnvironment))]

namespace Frelis.SPO.Tests.PostgreSQL;

// The shared conformance suites, run on PostgreSQL. Each class keeps the suite's name so the evidence in features.json still names it.

public sealed class ColumnNameTests(PostgreSqlFixture fixture) : Conformance.ColumnNameTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class SetterRowBindingTests(PostgreSqlFixture fixture) : Conformance.SetterRowBindingTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class PropertyChangingTests(PostgreSqlFixture fixture) : Conformance.PropertyChangingTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ConcurrencyTests(PostgreSqlFixture fixture) : Conformance.ConcurrencyTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class AggregateTests(PostgreSqlFixture fixture) : Conformance.AggregateTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ObjectSpaceTests(PostgreSqlFixture fixture) : Conformance.ObjectSpaceTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ProjectionTests(PostgreSqlFixture fixture) : Conformance.ProjectionTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ProjectionCacheTests(PostgreSqlFixture fixture) : Conformance.ProjectionCacheTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class QueryCacheProjectionTests(PostgreSqlFixture fixture) : Conformance.QueryCacheProjectionTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class NamingConventionTests(PostgreSqlFixture fixture) : Conformance.NamingConventionTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class TablePrefixTests(PostgreSqlFixture fixture) : Conformance.TablePrefixTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class DeleteTests(PostgreSqlFixture fixture) : Conformance.DeleteTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class WideEnumTests(PostgreSqlFixture fixture) : Conformance.WideEnumTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class FindObjectTests(PostgreSqlFixture fixture) : Conformance.FindObjectTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SpoFilterSqlTests(PostgreSqlFixture fixture) : Conformance.SpoFilterSqlTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SpoFilterEquivalenceTests(PostgreSqlFixture fixture) : Conformance.SpoFilterEquivalenceTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ReadOnlyQueryTests(PostgreSqlFixture fixture) : Conformance.ReadOnlyQueryTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CancellationTests(PostgreSqlFixture fixture) : Conformance.CancellationTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class RollbackAndStateTests(PostgreSqlFixture fixture) : Conformance.RollbackAndStateTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class NotVersionedTests(PostgreSqlFixture fixture) : Conformance.NotVersionedTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class PendingIntentTests(PostgreSqlFixture fixture) : Conformance.PendingIntentTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyFieldAccessTests(PostgreSqlFixture fixture) : Conformance.HierarchyFieldAccessTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class NonPersistentSourceTests(PostgreSqlFixture fixture) : Conformance.NonPersistentSourceTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class QueryFunctionTests(PostgreSqlFixture fixture) : Conformance.QueryFunctionTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class FilterPredicateTests(PostgreSqlFixture fixture) : Conformance.FilterPredicateTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SubtypeFilterTests(PostgreSqlFixture fixture) : Conformance.SubtypeFilterTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class DiscardTests(PostgreSqlFixture fixture) : Conformance.DiscardTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ReloadTests(PostgreSqlFixture fixture) : Conformance.ReloadTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class RestoreAndPurgeTests(PostgreSqlFixture fixture) : Conformance.RestoreAndPurgeTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CommitEventTests(PostgreSqlFixture fixture) : Conformance.CommitEventTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class StateEventTests(PostgreSqlFixture fixture) : Conformance.StateEventTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class TraceTests(PostgreSqlFixture fixture) : Conformance.TraceTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ObjectSpaceApiTests(PostgreSqlFixture fixture) : Conformance.ObjectSpaceApiTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CreateObjectAndLoadHookTests(PostgreSqlFixture fixture) : Conformance.CreateObjectAndLoadHookTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SavingHookTests(PostgreSqlFixture fixture) : Conformance.SavingHookTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class DeleteAndServerHookTests(PostgreSqlFixture fixture) : Conformance.DeleteAndServerHookTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SavedHookTests(PostgreSqlFixture fixture) : Conformance.SavedHookTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class KeyAndSystemFieldReviewTests(PostgreSqlFixture fixture) : Conformance.KeyAndSystemFieldReviewTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class DeletedInstanceTests(PostgreSqlFixture fixture) : Conformance.DeletedInstanceTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class BeginFailureTests(PostgreSqlFixture fixture) : Conformance.BeginFailureTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BaseObjectSwitchTests(PostgreSqlFixture fixture) : Conformance.BaseObjectSwitchTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class SuppliedAuditTimesTests(PostgreSqlFixture fixture) : Conformance.SuppliedAuditTimesTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditByColumnsTests(PostgreSqlFixture fixture) : Conformance.AuditByColumnsTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditCommitTextTests(PostgreSqlFixture fixture) : Conformance.AuditCommitTextTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class TextEnumFormatTests(PostgreSqlFixture fixture) : Conformance.TextEnumFormatTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class MigrationReplayTests(PostgreSqlFixture fixture) : Conformance.MigrationReplayTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class LiteObjectSaveTests(PostgreSqlFixture fixture) : Conformance.LiteObjectSaveTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class BaseColumnNameTests(PostgreSqlFixture fixture) : Conformance.BaseColumnNameTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class PerEntityBaseObjectTests(PostgreSqlFixture fixture) : Conformance.PerEntityBaseObjectTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class KeyValueTests(PostgreSqlFixture fixture) : Conformance.KeyValueTests(fixture), IClassFixture<PostgreSqlFixture>;

/// <summary>Existing-column value parity in a non-UTC PostgreSQL session.</summary>
public sealed class ExistingColumnParityTests(PostgreSqlExistingColumnFixture fixture) : Conformance.ExistingColumnParityTests(fixture), IClassFixture<PostgreSqlExistingColumnFixture>;

public sealed class ExistingColumnTypeTests(PostgreSqlExistingColumnFixture fixture) : Conformance.ExistingColumnTypeTests(fixture), IClassFixture<PostgreSqlExistingColumnFixture>
{
    [ConformanceFact]
    public void TheRawChecksUseANonUtcSession()
    {
        Assert.Equal(PostgreSqlExistingColumnFixture.SessionTimeZone, Db.Scalar("SHOW TimeZone"));
    }

    [ConformanceFact]
    public void APhysicalCharKeyParameterCanUseThePrimaryKeyIndex()
    {
        Db.Execute("""CREATE TABLE "ExistingSeek" ("Id" char(36) NOT NULL PRIMARY KEY)""");
        using var connection = OpenConnection();
        var provider = Assert.IsType<Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlSpoConnection>(connection);
        using var command = provider.Raw.CreateCommand();
        command.CommandText = "SET enable_seqscan = off";
        command.ExecuteNonQuery();

        var column = new Frelis.SPO.Abstractions.Schema.SchemaColumn("Id", Frelis.SPO.Abstractions.Schema.SpoStorageType.Guid, false)
        {
            ExistingStorage = new(Frelis.SPO.Abstractions.Schema.ExistingColumnKind.FixedText, 36),
        };
        var id = Guid.Parse("010ceabb-abcd-4123-a88a-0123456789ab");
        var bound = Assert.IsType<Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlExistingParameter>(
            Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlValueConverter.ToStored(column, id, "ExistingSeek"));
        command.CommandText = """EXPLAIN (COSTS OFF) SELECT "Id" FROM "ExistingSeek" WHERE "Id" = @id""";
        command.Parameters.Add(new Npgsql.NpgsqlParameter("id", Frelis.SPO.Provider.PostgreSQL.Data.PostgreSqlExistingParameter.TypeOf(bound.Storage))
        {
            Value = bound.Value,
        });
        using var plan = command.ExecuteReader();
        var lines = new List<string>();
        while (plan.Read())
            lines.Add(plan.GetString(0));
        Assert.Contains(lines, line => line.Contains("Index Cond:", StringComparison.Ordinal));
    }
}

public sealed class SchemaCheckOnlyTests(PostgreSqlFixture fixture) : Conformance.SchemaCheckOnlyTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SchemaCheckAtFirstOpenTests(PostgreSqlFixture fixture) : Conformance.SchemaCheckAtFirstOpenTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class SingleResultTests(PostgreSqlFixture fixture) : Conformance.SingleResultTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class RowAccessTests(PostgreSqlFixture fixture) : Conformance.RowAccessTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class TransactionTests(PostgreSqlFixture fixture) : Conformance.TransactionTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class TransactionBlockTests(PostgreSqlFixture fixture) : Conformance.TransactionBlockTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class TransactionBlockRuleTests(PostgreSqlFixture fixture) : Conformance.TransactionBlockRuleTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class InnerCommitTests(PostgreSqlFixture fixture) : Conformance.InnerCommitTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BlockOutcomeTests(PostgreSqlFixture fixture) : Conformance.BlockOutcomeTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class GetForUpdateTests(PostgreSqlFixture fixture) : Conformance.GetForUpdateTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HookLockTests(PostgreSqlFixture fixture) : Conformance.HookLockTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HookSideTests(PostgreSqlFixture fixture) : Conformance.HookSideTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class LockErrorTests(PostgreSqlFixture fixture) : Conformance.LockErrorTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class DateTimeTextUtcTests(PostgreSqlFixture fixture) : Conformance.DateTimeTextUtcTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class StorageFormatTests(PostgreSqlFixture fixture) : Conformance.StorageFormatTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class QueryTests(PostgreSqlFixture fixture) : Conformance.QueryTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ConstraintViolationTests(PostgreSqlFixture fixture) : Conformance.ConstraintViolationTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class JoinTests(PostgreSqlFixture fixture) : Conformance.JoinTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class LeftJoinTests(PostgreSqlFixture fixture) : Conformance.LeftJoinTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class IncludeReferenceTests(PostgreSqlFixture fixture) : Conformance.IncludeReferenceTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ReferenceQueryTests(PostgreSqlFixture fixture) : Conformance.ReferenceQueryTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ElementEntityQueryTests(PostgreSqlFixture fixture) : Conformance.ElementEntityQueryTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ReferenceColumnTests(PostgreSqlFixture fixture) : Conformance.ReferenceColumnTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class KeyedLoadTests(PostgreSqlFixture fixture) : Conformance.KeyedLoadTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CollectionSyncTests(PostgreSqlFixture fixture) : Conformance.CollectionSyncTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CommitCollectionHandlerTests(PostgreSqlFixture fixture) : Conformance.CommitCollectionHandlerTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HandWrittenAssociationTests(PostgreSqlFixture fixture) : Conformance.HandWrittenAssociationTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BackingFieldReferenceTests(PostgreSqlFixture fixture) : Conformance.BackingFieldReferenceTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AddNewTests(PostgreSqlFixture fixture) : Conformance.AddNewTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CollectionPendingTests(PostgreSqlFixture fixture) : Conformance.CollectionPendingTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class LazyLoadTests(PostgreSqlFixture fixture) : Conformance.LazyLoadTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class LoadGroupTests(PostgreSqlFixture fixture) : Conformance.LoadGroupTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AggregatedTests(PostgreSqlFixture fixture) : Conformance.AggregatedTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ManyToManyTests(PostgreSqlFixture fixture) : Conformance.ManyToManyTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class DeleteGuardTests(PostgreSqlFixture fixture) : Conformance.DeleteGuardTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class IncludeCollectionTests(PostgreSqlFixture fixture) : Conformance.IncludeCollectionTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class LoadTests(PostgreSqlFixture fixture) : Conformance.LoadTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class DateOnlyTimeOnlyTests(PostgreSqlFixture fixture) : Conformance.DateOnlyTimeOnlyTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class SaveOrderTests(PostgreSqlFixture fixture) : Conformance.SaveOrderTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class MigrationHistoryTests(PostgreSqlFixture fixture) : Conformance.MigrationHistoryTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class MigrationOperationTests(PostgreSqlFixture fixture) : Conformance.MigrationOperationTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ScaledDecimalTests(PostgreSqlFixture fixture) : Conformance.ScaledDecimalTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class GroupByTests(PostgreSqlFixture fixture) : Conformance.GroupByTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class MigrationRunnerTests(PostgreSqlFixture fixture) : Conformance.MigrationRunnerTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class UpdateScriptTests(PostgreSqlFixture fixture) : Conformance.UpdateScriptTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class MigrationAdoptionTests(PostgreSqlFixture fixture) : Conformance.MigrationAdoptionTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ExecutionContextTests(PostgreSqlFixture fixture) : Conformance.ExecutionContextTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class CommitEventIntentTests(PostgreSqlFixture fixture) : Conformance.CommitEventIntentTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ApplicationConnectionTests(PostgreSqlFixture fixture) : Conformance.ApplicationConnectionTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class KeyTypeTests(PostgreSqlFixture fixture) : Conformance.KeyTypeTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BaseKeyTests(PostgreSqlFixture fixture) : Conformance.BaseKeyTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BaseLevelKeyTests(PostgreSqlFixture fixture) : Conformance.BaseLevelKeyTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class LiteObjectTests(PostgreSqlFixture fixture) : Conformance.LiteObjectTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class KeyRuleTests(PostgreSqlFixture fixture) : Conformance.KeyRuleTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ChangeTrackingTests(PostgreSqlFixture fixture) : Conformance.ChangeTrackingTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class TypedRowPathTests(PostgreSqlFixture fixture) : Conformance.TypedRowPathTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SchemaIndexTests(PostgreSqlFixture fixture) : Conformance.SchemaIndexTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class DeclaredIndexTests(PostgreSqlFixture fixture) : Conformance.DeclaredIndexTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ReferenceIndexTests(PostgreSqlFixture fixture) : Conformance.ReferenceIndexTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class MaxLengthTests(PostgreSqlFixture fixture) : Conformance.MaxLengthTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class NativeTypeFormatTests(PostgreSqlFixture fixture) : Conformance.NativeTypeFormatTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ModelDefinitionTests(PostgreSqlFixture fixture) : Conformance.ModelDefinitionTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class DataLayerTests(PostgreSqlFixture fixture) : Conformance.DataLayerTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SequenceSchemaTests(PostgreSqlFixture fixture) : Conformance.SequenceSchemaTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class TenantSchemaTests(PostgreSqlFixture fixture) : Conformance.TenantSchemaTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CompanySchemaTests(PostgreSqlFixture fixture) : Conformance.CompanySchemaTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CompanyMigrationTests(PostgreSqlFixture fixture) : Conformance.CompanyMigrationTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CompanyModuleStreamTests(PostgreSqlFixture fixture) : Conformance.CompanyModuleStreamTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CompanySwitchTests(PostgreSqlFixture fixture) : Conformance.CompanySwitchTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CompanyModeTests(PostgreSqlFixture fixture) : Conformance.CompanyModeTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CompanyRowAccessTests(PostgreSqlFixture fixture) : Conformance.CompanyRowAccessTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CompanyCounterTests(PostgreSqlFixture fixture) : Conformance.CompanyCounterTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class TenantIsolationTests(PostgreSqlFixture fixture) : Conformance.TenantIsolationTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class QueryFilterSeamTests(PostgreSqlFixture fixture) : Conformance.QueryFilterSeamTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class GlobalFilterTests(PostgreSqlFixture fixture) : Conformance.GlobalFilterTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class WriteGateTests(PostgreSqlFixture fixture) : Conformance.WriteGateTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SystemObjectSpaceTests(PostgreSqlFixture fixture) : Conformance.SystemObjectSpaceTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class FieldAccessTests(PostgreSqlFixture fixture) : Conformance.FieldAccessTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class DelayedPropertyTests(PostgreSqlFixture fixture) : Conformance.DelayedPropertyTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class DelayedGroupTests(PostgreSqlFixture fixture) : Conformance.DelayedGroupTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AliasPropertyTests(PostgreSqlFixture fixture) : Conformance.AliasPropertyTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AliasAndDelayedWiringTests(PostgreSqlFixture fixture) : Conformance.AliasAndDelayedWiringTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyAliasDelayedTests(PostgreSqlFixture fixture) : Conformance.HierarchyAliasDelayedTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class RepeatedStatementWarningTests(PostgreSqlFixture fixture) : Conformance.RepeatedStatementWarningTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ResolvedDataLayerTests(PostgreSqlFixture fixture) : Conformance.ResolvedDataLayerTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class TenantMigrationTests(PostgreSqlFixture fixture) : Conformance.TenantMigrationTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SequentialAssignTests(PostgreSqlFixture fixture) : Conformance.SequentialAssignTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SequentialRuleTests(PostgreSqlFixture fixture) : Conformance.SequentialRuleTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SequentialAdminTests(PostgreSqlFixture fixture) : Conformance.SequentialAdminTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SequentialConcurrencyTests(PostgreSqlFixture fixture) : Conformance.SequentialConcurrencyTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SequentialSeedTests(PostgreSqlFixture fixture, Xunit.Abstractions.ITestOutputHelper output) : Conformance.SequentialSeedTests(fixture, output), IClassFixture<PostgreSqlFixture>;
public sealed class SequentialMigrationTests(PostgreSqlFixture fixture) : Conformance.SequentialMigrationTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class MigrationScaffoldTests(PostgreSqlFixture fixture) : Conformance.MigrationScaffoldTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ScopedPipelineTests(PostgreSqlFixture fixture) : Conformance.ScopedPipelineTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class IsolationMatrixTests(PostgreSqlFixture fixture) : Conformance.Isolation.IsolationMatrixTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BulkSetTargetTests(PostgreSqlFixture fixture) : Conformance.BulkSetTargetTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class QueryOverflowTests(PostgreSqlFixture fixture) : Conformance.QueryOverflowTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class QueryResultParityTests(PostgreSqlFixture fixture) : Conformance.QueryResultParityTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BulkStatementTests(PostgreSqlFixture fixture) : Conformance.BulkStatementTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BulkGuardTests(PostgreSqlFixture fixture) : Conformance.BulkGuardTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BulkAuditTests(PostgreSqlFixture fixture) : Conformance.BulkAuditTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class RawSqlQueryTests(PostgreSqlFixture fixture) : Conformance.RawSqlQueryTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class RawSqlInjectionTests(PostgreSqlFixture fixture) : Conformance.Security.RawSqlInjectionTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class RawSqlResultTests(PostgreSqlFixture fixture) : Conformance.RawSqlResultTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class RawSqlGuardTests(PostgreSqlFixture fixture) : Conformance.RawSqlGuardTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class RawSqlWriteTests(PostgreSqlFixture fixture) : Conformance.RawSqlWriteTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CommitResultTests(PostgreSqlFixture fixture) : Conformance.CommitResultTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ServerChangeCaptureTests(PostgreSqlFixture fixture) : Conformance.ServerChangeCaptureTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ServerChangeApplyTests(PostgreSqlFixture fixture) : Conformance.ServerChangeApplyTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class StatementCacheLayerTests(PostgreSqlFixture fixture) : Conformance.StatementCacheLayerTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class GetByKeyCacheTests(PostgreSqlFixture fixture) : Conformance.GetByKeyCacheTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class GetManyTests(PostgreSqlFixture fixture) : Conformance.GetManyTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SecuredRowAccessTests(PostgreSqlFixture fixture) : Conformance.SecuredRowAccessTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SecuredBatchTests(PostgreSqlFixture fixture) : Conformance.SecuredBatchTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyDeclarationTests(PostgreSqlFixture fixture) : Conformance.HierarchyDeclarationTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchySchemaTests(PostgreSqlFixture fixture) : Conformance.HierarchySchemaTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyMigrationTests(PostgreSqlFixture fixture) : Conformance.HierarchyMigrationTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ValueTypeSchemaTests(PostgreSqlFixture fixture) : Conformance.ValueTypeSchemaTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ValueRoundTripTests(PostgreSqlFixture fixture) : Conformance.ValueRoundTripTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ValueTypeTests(PostgreSqlFixture fixture) : Conformance.ValueTypeTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ValueTypeHierarchyTests(PostgreSqlFixture fixture) : Conformance.ValueTypeHierarchyTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ValueTypeQueryTests(PostgreSqlFixture fixture) : Conformance.ValueTypeQueryTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ValueTypeIndexTests(PostgreSqlFixture fixture) : Conformance.ValueTypeIndexTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchySaveTests(PostgreSqlFixture fixture) : Conformance.HierarchySaveTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyLoadTests(PostgreSqlFixture fixture) : Conformance.HierarchyLoadTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyQueryTests(PostgreSqlFixture fixture) : Conformance.HierarchyQueryTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyTypeFilterTests(PostgreSqlFixture fixture) : Conformance.HierarchyTypeFilterTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class TypeTableTests(PostgreSqlFixture fixture) : Conformance.TypeTableTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BaseClassTests(PostgreSqlFixture fixture) : Conformance.BaseClassTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class MovedReferenceLoadTests(PostgreSqlFixture fixture) : Conformance.MovedReferenceLoadTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CollationConformanceTests(PostgreSqlFixture fixture) : Conformance.CollationConformanceTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyAssociationTests(PostgreSqlFixture fixture) : Conformance.HierarchyAssociationTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyBulkTests(PostgreSqlFixture fixture) : Conformance.HierarchyBulkTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyFilterTests(PostgreSqlFixture fixture) : Conformance.HierarchyFilterTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyKeyedWriteFilterTests(PostgreSqlFixture fixture) : Conformance.HierarchyKeyedWriteFilterTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class CompanyHierarchyKeyedWriteFilterTests(PostgreSqlFixture fixture) : Conformance.CompanyHierarchyKeyedWriteFilterTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyWiringTests(PostgreSqlFixture fixture) : Conformance.HierarchyWiringTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyVariantTests(PostgreSqlFixture fixture) : Conformance.HierarchyVariantTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class HierarchyCounterTests(PostgreSqlFixture fixture) : Conformance.HierarchyCounterTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class DecimalScaleTrackingTests(PostgreSqlFixture fixture) : Conformance.DecimalScaleTrackingTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BatchedInsertTests(PostgreSqlFixture fixture) : Conformance.BatchedInsertTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class BatchFailureTests(PostgreSqlFixture fixture) : Conformance.BatchFailureTests(fixture), IClassFixture<PostgreSqlFixture>
{
    protected override int? ExpectedUpdateStatements => 1;
}

// It listens to a meter in one test, so it runs beside no other class (see ProcessListenerCollection).
[Collection(ProcessListenerCollection.Name)]
public sealed class BatchFaultTests(PostgreSqlFixture fixture) : Conformance.BatchFaultTests(fixture), IClassFixture<PostgreSqlFixture>
{
    // 23505: unique_violation, as the driver reports a duplicate key.
    protected override Exception RowError() => new Npgsql.PostgresException("duplicate key value violates unique constraint", "ERROR", "ERROR", Npgsql.PostgresErrorCodes.UniqueViolation);

    // 55P03: lock_not_available, a lock that timed out.
    protected override Exception LockError() => new Npgsql.PostgresException("canceling statement due to lock timeout", "ERROR", "ERROR", Npgsql.PostgresErrorCodes.LockNotAvailable);
}
public sealed class SimpleQueryCacheTests(PostgreSqlFixture fixture) : Conformance.SimpleQueryCacheTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class RenderCacheTests(PostgreSqlFixture fixture) : Conformance.RenderCacheTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ListParameterTests(PostgreSqlFixture fixture) : Conformance.ListParameterTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditReaderTests(PostgreSqlFixture fixture) : Conformance.AuditReaderTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditTamperTests(PostgreSqlFixture fixture) : Conformance.AuditTamperTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditReconstructionTests(PostgreSqlFixture fixture) : Conformance.AuditReconstructionTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class AuditCustomEntryTests(PostgreSqlFixture fixture) : Conformance.AuditCustomEntryTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ViewQueryTests(PostgreSqlFixture fixture) : Conformance.ViewQueryTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class RetentionPolicyTests(PostgreSqlFixture fixture) : Conformance.RetentionPolicyTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SubjectEraseTests(PostgreSqlFixture fixture) : Conformance.SubjectEraseTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class SubjectRestrictionTests(PostgreSqlFixture fixture) : Conformance.SubjectRestrictionTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class LinkRestrictionTests(PostgreSqlFixture fixture) : Conformance.LinkRestrictionTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class RetentionTests(PostgreSqlFixture fixture) : Conformance.RetentionTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ViewSecurityTests(PostgreSqlFixture fixture) : Conformance.ViewSecurityTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ViewMigrationTests(PostgreSqlFixture fixture) : Conformance.ViewMigrationTests(fixture), IClassFixture<PostgreSqlFixture>;
public sealed class ViewCheckOnlyTests(PostgreSqlFixture fixture) : Conformance.ViewCheckOnlyTests(fixture), IClassFixture<PostgreSqlFixture>
{
    protected override bool ComparesExpressionColumnTypes => true;

    protected override bool ComparesPassThroughColumnTypes => true;
}

public sealed class CloneTests(PostgreSqlFixture fixture) : Conformance.CloneTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class DeclaredDefaultCheckTests(PostgreSqlFixture fixture) : Conformance.DeclaredDefaultCheckTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ViewHierarchySourceTests(PostgreSqlFixture fixture) : Conformance.ViewHierarchySourceTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class HiddenRowTests(PostgreSqlFixture fixture) : Conformance.HiddenRowTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ViewChildScopeTests(PostgreSqlFixture fixture) : Conformance.ViewChildScopeTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class MigrationDataTests(PostgreSqlFixture fixture) : Conformance.MigrationDataTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class TenantProofTests(PostgreSqlFixture fixture) : Conformance.TenantProofTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class CompanyProofTests(PostgreSqlFixture fixture) : Conformance.CompanyProofTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class PersonalDataProofTests(PostgreSqlFixture fixture) : Conformance.PersonalDataProofTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class BuiltInStreamTests(PostgreSqlFixture fixture) : Conformance.BuiltInStreamTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class SuppressedReferenceMigrationTests(PostgreSqlFixture fixture) : Conformance.SuppressedReferenceMigrationTests(fixture), IClassFixture<PostgreSqlFixture>;
