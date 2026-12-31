using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>An ObjectSpace on the application's own connection and transaction (CONN-01): ownership, visibility, rollback, errors.</summary>
public abstract class ApplicationConnectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<SaveHookModule>().Build(NewProvider());

    // The tables, created the ordinary way (FrankenSPO opens and closes its own connection).
    private SpoModel Prepared()
    {
        var model = Model();
        model.OpenObjectSpace(Db).Dispose();
        return model;
    }

    private long Committed(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""));

    private static long CountIn(ApplicationConnection app, string table) => Convert.ToInt64(app.Scalar($"SELECT count(*) FROM \"{table}\""));

    [ConformanceFact]
    public void ASaveInsideTheApplicationsTransactionIsVisibleToItBeforeCommit()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        using (var space = app.OpenObjectSpace(model, inTransaction: true))
        {
            space.CreateObject<LiteNote>(Guid.NewGuid()).Text = "inside";
            space.CommitChanges();
        }

        Assert.Equal(1, CountIn(app, "LiteNote"));
        Assert.Equal(0, Committed("LiteNote")); // other connections see nothing yet
        app.Commit();
        Assert.Equal(1, Committed("LiteNote"));
    }

    [ConformanceFact]
    public void TheApplicationsRollbackRemovesWhatTheSaveWrote()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        using (var space = app.OpenObjectSpace(model, inTransaction: true))
        {
            space.CreateObject<Person>().Name = "gone";
            space.CommitChanges();
        }
        Assert.Equal(1, CountIn(app, "Person"));

        app.Rollback();

        Assert.Equal(0, Committed("Person"));
        Assert.Equal(0, CountIn(app, "Person"));
    }

    [ConformanceFact]
    public void TheConnectionAndTransactionStayOpenAndUsableAfterTheObjectSpaceIsDisposed()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        var space = app.OpenObjectSpace(model, inTransaction: true);
        space.CreateObject<LiteNote>(Guid.NewGuid());
        space.CommitChanges();

        space.Dispose();

        Assert.True(app.IsOpen);
        Assert.Equal(1, CountIn(app, "LiteNote")); // still inside the application's transaction
        app.Execute("INSERT INTO \"LiteNote\" (\"Id\", \"Text\", \"Rank\") VALUES (" + Db.GuidLiteral(Guid.NewGuid()) + ", 'app', 2)");
        app.Commit();
        Assert.Equal(2, Committed("LiteNote"));
    }

    [ConformanceFact]
    public void ReadsJoinTheApplicationsTransactionAndSeeItsUncommittedRows()
    {
        var model = Prepared();
        var code = Guid.NewGuid();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        app.Execute("INSERT INTO \"LiteNote\" (\"Id\", \"Text\", \"Rank\") VALUES (" + Db.GuidLiteral(code) + ", 'uncommitted', 3)");

        using var space = app.OpenObjectSpace(model, inTransaction: true);

        Assert.Equal("uncommitted", space.GetObjectByKey<LiteNote>(code)!.Text);
        Assert.Single(space.Query<LiteNote>().Where(n => n.Rank == 3).ToList());
        app.Rollback();
    }

    [ConformanceFact]
    public void AFailedSaveRollsBackToItsSavepointAndTheApplicationsOtherWorkSurvives()
    {
        var model = Prepared();
        var existing = Guid.NewGuid();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        app.Execute("INSERT INTO \"LiteNote\" (\"Id\", \"Text\", \"Rank\") VALUES (" + Db.GuidLiteral(existing) + ", 'app work', 1)");
        using var space = app.OpenObjectSpace(model, inTransaction: true);
        space.CreateObject<Person>().Name = "written before the failure";
        space.CreateObject<LiteNote>(existing).Text = "duplicate key";

        Assert.ThrowsAny<Exception>(() => space.CommitChanges());

        // The savepoint undid this save only; the transaction is usable again and still holds the application's own insert.
        Assert.Equal(0, CountIn(app, "Person"));
        Assert.Equal(1, CountIn(app, "LiteNote"));
        app.Commit();
        Assert.Equal(1, Committed("LiteNote"));
    }

    // ---- transaction blocks on the application's transaction (D-59, D-86, card P1.F7.1b): a block is a savepoint in it

    [ConformanceFact]
    public void ABlockCommitsIntoTheApplicationsTransactionAndItsCommitMakesTheRowsVisible()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        using (var space = app.OpenObjectSpace(model, inTransaction: true))
        {
            space.ExecuteInTransaction(_ =>
            {
                space.CreateObject<LiteNote>(Guid.NewGuid()).Text = "first";
                space.CommitChanges();
                space.CreateObject<LiteNote>(Guid.NewGuid()).Text = "second";
                space.CommitChanges();
            });
        }

        Assert.Equal(2, CountIn(app, "LiteNote"));
        Assert.Equal(0, Committed("LiteNote")); // the block ended, the application's transaction did not
        app.Commit();
        Assert.Equal(2, Committed("LiteNote"));
    }

    [ConformanceFact]
    public async Task TheApplicationsRollbackRemovesWhatABlockWrote()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        await using (var space = app.OpenObjectSpace(model, inTransaction: true))
        {
            await space.ExecuteInTransactionAsync(async _ =>
            {
                space.CreateObject<LiteNote>(Guid.NewGuid()).Text = "undone";
                await space.CommitChangesAsync();
            });
        }

        Assert.Equal(1, CountIn(app, "LiteNote"));
        app.Rollback();
        Assert.Equal(0, Committed("LiteNote"));
    }

    [ConformanceFact]
    public void ABlockThatThrowsUndoesItselfAndTheApplicationsOtherWorkSurvives()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        app.Execute("INSERT INTO \"LiteNote\" (\"Id\", \"Text\", \"Rank\") VALUES (" + Db.GuidLiteral(Guid.NewGuid()) + ", 'app work', 1)");
        using (var space = app.OpenObjectSpace(model, inTransaction: true))
        {
            space.ExecuteInTransaction(_ =>
            {
                space.CreateObject<LiteNote>(Guid.NewGuid()).Text = "kept";
                space.CommitChanges();
            });
            Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
            {
                space.CreateObject<LiteNote>(Guid.NewGuid()).Text = "undone";
                space.CommitChanges();
                throw new InvalidOperationException("stop");
            }));
        }

        Assert.Equal(2, CountIn(app, "LiteNote")); // the application's row and the first block's
        app.Commit();
        Assert.Equal(2, Committed("LiteNote"));
    }

    [ConformanceFact]
    public async Task AFailedNestedBlockLeavesTheApplicationTransactionUsableAndItsRollbackUndoesTheRest()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        app.Execute("INSERT INTO \"LiteNote\" (\"Id\", \"Text\", \"Rank\") VALUES (" + Db.GuidLiteral(Guid.NewGuid()) + ", 'app work', 1)");

        await using (var space = app.OpenObjectSpace(model, inTransaction: true))
        {
            await space.ExecuteInTransactionAsync(async _ =>
            {
                var kept = space.CreateObject<LiteNote>(Guid.NewGuid());
                (kept.Text, kept.Rank) = ("outer work", 2);
                await space.CommitChangesAsync();

                LiteNote? rejected = null;
                var failure = new InvalidOperationException("stop nested block");
                Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => space.ExecuteInTransactionAsync(async _ =>
                {
                    rejected = space.CreateObject<LiteNote>(Guid.NewGuid());
                    (rejected.Text, rejected.Rank) = ("nested work", 3);
                    await space.CommitChangesAsync();
                    Assert.Equal(3, await space.Query<LiteNote>().CountAsync());
                    throw failure;
                })));

                Assert.True(space.IsNewObject(rejected!));
                Assert.Equal(["app work", "outer work"], await space.Query<LiteNote>().OrderBy(note => note.Rank)
                    .Select(note => note.Text).ToListAsync());
                space.Delete(rejected!);

                var later = space.CreateObject<LiteNote>(Guid.NewGuid());
                (later.Text, later.Rank) = ("continued work", 4);
                await space.CommitChangesAsync();
            });
        }

        Assert.True(app.IsOpen);
        Assert.Equal(3, CountIn(app, "LiteNote"));
        app.Rollback();
        Assert.Equal(0, CountIn(app, "LiteNote"));
        Assert.Equal(0, Committed("LiteNote"));
    }

    [ConformanceFact]
    public void AnIsolationLevelIsRefusedInsideTheApplicationsTransaction()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        using var space = app.OpenObjectSpace(model, inTransaction: true);
        var ran = false;

        var error = Assert.Throws<Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException>(() =>
            space.ExecuteInTransaction(_ => ran = true, new SpoTransactionOptions { Isolation = SpoIsolationLevel.Serializable }));

        Assert.Equal("SPO1111", error.Code);
        Assert.Contains("Isolation", error.Message, StringComparison.Ordinal);
        Assert.False(ran);
        // The application's transaction was not touched: it is usable and a block without a level runs in it.
        space.ExecuteInTransaction(_ =>
        {
            space.CreateObject<LiteNote>(Guid.NewGuid()).Text = "plain";
            space.CommitChanges();
        });
        Assert.Equal(1, CountIn(app, "LiteNote"));
        app.Commit();
    }

    [ConformanceFact]
    public void WithoutATransactionABlockOnTheApplicationsConnectionOpensItsOwnAndMaySetALevel()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        using var space = app.OpenObjectSpace(model, inTransaction: false);
        SpoIsolationLevel? seen = null;

        space.ExecuteInTransaction(scope =>
        {
            seen = scope.Isolation;
            space.CreateObject<LiteNote>(Guid.NewGuid()).Text = "own transaction";
            space.CommitChanges();
            Assert.Equal(0, Committed("LiteNote"));
        }, new SpoTransactionOptions { Isolation = SpoIsolationLevel.RepeatableRead });

        Assert.Equal(SpoIsolationLevel.RepeatableRead, seen);
        Assert.Equal(1, Committed("LiteNote"));
    }

    [ConformanceFact]
    public void AfterTheApplicationRollsBackTheObjectsStillLookSavedButTheDataIsGone()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        using var space = app.OpenObjectSpace(model, inTransaction: true);
        var note = space.CreateObject<LiteNote>(Guid.NewGuid());
        note.Text = "ghost";
        space.CommitChanges();

        app.Rollback();

        // Documented behaviour: tracking is not told. Dispose the ObjectSpace and open a new one after a rollback.
        Assert.Same(note, space.GetObjectByKey<LiteNote>(note.Id));
        Assert.Equal(0, Committed("LiteNote"));
    }

    [ConformanceFact]
    public async Task TheAsyncSavePathAlsoJoinsTheApplicationsTransaction()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        await using (var space = app.OpenObjectSpace(model, inTransaction: true))
        {
            space.CreateObject<LiteNote>(Guid.NewGuid());
            await space.CommitChangesAsync(CancellationToken.None);
        }

        Assert.Equal(1, CountIn(app, "LiteNote"));
        app.Rollback();
        Assert.Equal(0, Committed("LiteNote"));
    }

    [ConformanceFact]
    public void WithoutATransactionTheSaveUsesItsOwnOnTheApplicationsConnection()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        using (var space = app.OpenObjectSpace(model, inTransaction: false))
        {
            space.CreateObject<LiteNote>(Guid.NewGuid());
            space.CommitChanges();
        }

        Assert.Equal(1, Committed("LiteNote"));
        Assert.True(app.IsOpen);
    }

    [ConformanceFact]
    public void AClosedConnectionFailsWithItsCode()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        app.Close();

        var ex = Assert.Throws<SpoApplicationConnectionException>(() => app.OpenObjectSpace(model, inTransaction: false));

        Assert.Equal("SPO1062", ex.Code);
        Assert.Equal(SpoApplicationConnectionKind.Closed, ex.Kind);
    }

    [ConformanceFact]
    public void ATransactionOfAnotherConnectionFailsWithItsCode()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();

        var ex = Assert.Throws<SpoApplicationConnectionException>(() => app.OpenObjectSpaceWithForeignTransaction(model));

        Assert.Equal("SPO1063", ex.Code);
        Assert.Equal(SpoApplicationConnectionKind.TransactionMismatch, ex.Kind);
    }

    [ConformanceFact]
    public void MigrateIsRefusedOnTheApplicationsConnection()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();

        Assert.Throws<ArgumentException>(() => app.OpenObjectSpace(model, inTransaction: false, schemaMode: SpoSchemaMode.Migrate));
    }

    [ConformanceFact]
    public void TheDefaultSchemaCheckNeverCreatesTablesOnTheApplicationsConnection()
    {
        var model = Model(); // CreateOrCheck by default, but on someone else's connection the check does not create
        using var app = Db.OpenApplicationConnection();
        app.Begin();

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => app.OpenObjectSpace(model, inTransaction: true));

        Assert.Equal(SpoSchemaMismatchKind.MissingTable, ex.Kind);
        app.Rollback();
        Assert.Empty(Db.TableNames());
    }

    [ConformanceFact]
    public void CreateOrCheckCanBeAskedForAndRunsInsideTheApplicationsTransaction()
    {
        var model = Model();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        app.OpenObjectSpace(model, inTransaction: true, schemaMode: SpoSchemaMode.CreateOrCheck).Dispose();
        Assert.Equal(0, CountIn(app, "LiteNote"));

        app.Rollback();

        Assert.Empty(Db.TableNames());
    }

    [ConformanceFact]
    public void TheContextReachesTheObjectSpace()
    {
        var model = Prepared();
        using var app = Db.OpenApplicationConnection();
        var context = SpoExecutionContext.Create(b => b.UserId = "app-user");

        using var space = app.OpenObjectSpace(model, inTransaction: false, context);

        Assert.Same(context, space.Context);
    }
}
