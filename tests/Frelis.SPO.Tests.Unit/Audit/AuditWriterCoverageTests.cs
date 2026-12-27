using System.Text.RegularExpressions;
using Frelis.SPO.Abstractions.Audit;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Audit;

public sealed class AuditWriterCoverageTests
{
    private readonly record struct WriterTest(string Project, string File, string Method);

    [Fact]
    public void EveryAuditKindHasAWriterTest()
    {
        var writers = WriterTests();
        Assert.Equal(Enum.GetValues<SpoAuditKind>().Order(), writers.Keys.Order());

        var root = RepositoryRoot();
        foreach (var (kind, test) in writers)
        {
            var path = Path.Combine(root, "tests", test.Project, test.File + ".cs");
            var source = File.ReadAllText(path);
            var signature = $@"(?m)^    \[(?:Conformance)?(?:Fact|Theory)(?:\([^\r\n]*\))?\](?:\s*\[[^\r\n]*\])*\s*public\s+(?:async\s+)?(?:Task|void)\s+{Regex.Escape(test.Method)}\(";
            var declaration = Regex.Match(source, signature, RegexOptions.CultureInvariant);
            Assert.True(declaration.Success, $"Audit kind {kind} has no test named {test.Method} in {test.File}.");
            var end = source.IndexOf("\n    }", declaration.Index + declaration.Length, StringComparison.Ordinal);
            Assert.True(end > declaration.Index, $"The body of {test.Method} was not found.");
            var body = source[declaration.Index..end];
            Assert.Matches($@"\bSpoAuditKind\.{kind}\b", body);
            Assert.Contains("Assert.", body, StringComparison.Ordinal);
        }
    }

    private static Dictionary<SpoAuditKind, WriterTest> WriterTests()
    {
        var tracked = Conformance("AuditChangesTests", "CreateUpdateSoftDeleteRestorePurgeAndHardDeleteWriteOneEntryPerOperation");
        var links = Conformance("AuditLinkTests", "ManyToManyLinkBetweenBasicAndValuesWritesLinkAddedAndLinkRemovedWithBothEnds");
        var userAdministration = Security("SignInTests", "OnlyCommittedAdministrationWritesGenerateTypedAuditEvents");
        var secondFactor = Security("SecondFactorTests", "AuthenticatorAndRecoverySecretsAreAbsentFromTraceAndAudit");
        var passkeys = Security("PasskeyTests", "CounterRollbackIsAuditedAndSyncedCredentialsCanKeepZero");
        return new()
        {
            [SpoAuditKind.Create] = tracked,
            [SpoAuditKind.Update] = tracked,
            [SpoAuditKind.Delete] = tracked,
            [SpoAuditKind.Restore] = tracked,
            [SpoAuditKind.Purge] = tracked,
            [SpoAuditKind.Revert] = Conformance("AuditReconstructionTests", "RevertRestoresUpdateThroughNormalCommitAndEnforcesAllRefusals"),
            [SpoAuditKind.LinkAdded] = links,
            [SpoAuditKind.LinkRemoved] = links,
            [SpoAuditKind.Denied] = Conformance("AuditSecurityTests", "DeniedSaveByGateAndFieldAccessWritesEntryOutsideRollbackAndInsideTransactionBlocks"),
            [SpoAuditKind.LockTimeout] = Conformance("RowLockTests", "ALockTimeoutIsAuditedUnderTheSameKeyTextAsTheOtherEntriesOfTheRow"),
            [SpoAuditKind.Migration] = Conformance("MigrationRunnerTests", "ConcurrentModuleMigrationsWriteOneModelWideEntryThatSealsAndVerifies"),
            [SpoAuditKind.LevelChanged] = Conformance("AuditCoverageTests", "RaisingAuditLevelWritesLevelChangedOnceAndRecordsSystemActor"),
            [SpoAuditKind.KeyRotation] = Conformance("KeyRotationTests", "RootRotationAndResumedDataRotationWriteOneVerifiableEntryPerPhase"),
            [SpoAuditKind.KeyDestroyed] = Conformance("KeyDestructionTests", "SubjectAndTenantKeyDestructionRecordTheirOwnTrails"),
            [SpoAuditKind.NumberAdministration] = Conformance("SequentialAdminTests", "StartImportAndRepairWriteNumberAdministrationButACheckWritesNothing"),
            [SpoAuditKind.AuditDecrypt] = Conformance("AuditReaderTests", "ForObjectQueryReadsOfDecryptAndPermissionsWorkEndToEnd"),
            [SpoAuditKind.AuditVerify] = Conformance("AuditCoverageTests", "ANewTenantHasNoSealUntilAnEntryIsWritten"),
            [SpoAuditKind.AuditPurge] = Conformance("AuditCoverageTests", "AChainContainingOnlyPurgedBusinessEntriesCanSealItsPurgeRecord"),
            [SpoAuditKind.Custom] = Conformance("AuditCustomEntryTests", "PendingCustomEntriesCommitWithTransactionClearOnRollbackAndVerifyInSealChain"),
            [SpoAuditKind.PrivacyExport] = Conformance("SubjectExportExtensionTests", "ExportLogsItsReasonAndReturnsOnlyBoundedReadHistoryForTheSubject"),
            [SpoAuditKind.PrivacyErase] = Conformance("SubjectEraseTests", "EraseDestroysPersonalValuesAndHashesKeepsRetainedConfidentialRowsAndAuditIsUnreadable"),
            [SpoAuditKind.PrivacyRestrict] = Conformance("SubjectRestrictionTests", "SystemSpaceRefusedWithoutOverrideAndSucceedsWithAuditedOverrideAndLiftRestoresWrites"),
            [SpoAuditKind.PrivacyLift] = Conformance("SubjectRestrictionTests", "SystemSpaceRefusedWithoutOverrideAndSucceedsWithAuditedOverrideAndLiftRestoresWrites"),
            [SpoAuditKind.PrivacyPolicyChanged] = Conformance("RetentionPolicyTests", "AppendOnlyBackdateAuditAndCompanyModeEnforcement"),
            [SpoAuditKind.PrivacyRetentionErase] = Conformance("RetentionTests", "EraseExpiredNullsFieldsAndHashesBumpsVersionAuditsSkipsStaleAndRestrictedAndKeepsKeys"),
            [SpoAuditKind.BulkUpdate] = Conformance("BulkAuditTests", "LevelChangesWritesOneBulkEntryPerChangedRowInOneTransactionWithTheNewVersion"),
            [SpoAuditKind.BulkDelete] = Conformance("BulkAuditTests", "ADeleteWritesDeleteEntriesAPurgeWritesPurgeEntriesAndAHardDeleteLeavesNoVersion"),
            [SpoAuditKind.BulkPurge] = Conformance("BulkAuditTests", "ADeleteWritesDeleteEntriesAPurgeWritesPurgeEntriesAndAHardDeleteLeavesNoVersion"),
            [SpoAuditKind.RawWrite] = Conformance("RawSqlWriteTests", "AnAcceptedWriteChangesTheRowsAndWritesExactlyOneRawWriteEntryWithTablesReasonCountAndHashButNoValue"),
            [SpoAuditKind.SignIn] = Security("SignInTests", "TransparentRehashKeepsTheAccessStampAndDoesNotAuditAPasswordChange"),
            [SpoAuditKind.SignInFailed] = Security("SignInTests", "RejectedContinuationsAndLockedAttemptsAreAuditedWithoutCredentialValues"),
            [SpoAuditKind.LockedOut] = Security("SignInTests", "ALockedAccountAnswersARightPasswordLikeAWrongOneAndAttemptsDoNotExtendTheLock"),
            [SpoAuditKind.PasswordChanged] = Security("SecuritySchemaTests", "CredentialChangedDuringServerSavingRotatesTheAccessStamp"),
            [SpoAuditKind.LoginAdded] = userAdministration,
            [SpoAuditKind.LoginRemoved] = userAdministration,
            [SpoAuditKind.UserLocked] = userAdministration,
            [SpoAuditKind.UserUnlocked] = userAdministration,
            [SpoAuditKind.UserDeactivated] = userAdministration,
            [SpoAuditKind.SettingsChanged] = userAdministration,
            [SpoAuditKind.SecuritySeed] = Security("RoleSeedingConcurrencyTests", "SeedingFromSeveralInstancesAtOnceWritesTheRolesOnce"),
            [SpoAuditKind.RecoveryCodeUsed] = secondFactor,
            [SpoAuditKind.RecoveryCodesRegenerated] = secondFactor,
            [SpoAuditKind.MfaEnrolled] = secondFactor,
            [SpoAuditKind.PasskeyRegistered] = passkeys,
            [SpoAuditKind.PasskeyCloneSuspected] = passkeys,
            [SpoAuditKind.PasskeyRemoved] = Security("PasskeyTests", "RemovedPasskeysNoLongerSignInAndTheUserGetsANewStamp"),
            [SpoAuditKind.SecondFactorReset] = Security("SecondFactorTests", "AResetSecondFactorRemovesTheAuthenticatorAndRecoveryCodesAndAudits"),
        };
    }

    private static WriterTest Conformance(string file, string method) => new("Frelis.SPO.Tests.Conformance", file, method);
    private static WriterTest Security(string file, string method) => new("Frelis.SPO.Tests.Security", file, method);

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "FrankenSPO.slnx")))
                return directory.FullName;
        throw new InvalidOperationException("The repository root was not found above the test's folder.");
    }
}
