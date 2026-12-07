-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
EXEC sp_rename N'[dbo].[app_OldShelf]', N'app_ScShelf';
IF OBJECT_ID(N'[dbo].[pk_app_OldShelf]', N'PK') IS NOT NULL EXEC sp_rename N'[dbo].[pk_app_OldShelf]', N'pk_app_ScShelf', N'OBJECT';
COMMIT TRANSACTION;
