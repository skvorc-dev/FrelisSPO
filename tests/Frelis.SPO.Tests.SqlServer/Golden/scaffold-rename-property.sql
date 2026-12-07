-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
EXEC sp_rename N'[dbo].[app_ScNote].[Content]', N'Body', N'COLUMN';
IF OBJECT_ID(N'[dbo].[df_app_ScNote_Content]', N'D') IS NOT NULL EXEC sp_rename N'[dbo].[df_app_ScNote_Content]', N'df_app_ScNote_Body', N'OBJECT';
COMMIT TRANSACTION;
