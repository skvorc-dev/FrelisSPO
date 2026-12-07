-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- This script loses data: it drops tables or columns.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
-- Check: the column is in no primary key, index or foreign key, or the executor refuses the drop.
ALTER TABLE [dbo].[app_ScNote] DROP CONSTRAINT IF EXISTS [df_app_ScNote_Obsolete];
ALTER TABLE [dbo].[app_ScNote] DROP COLUMN [Obsolete];
COMMIT TRANSACTION;
