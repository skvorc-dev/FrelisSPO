-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
-- This script loses data: it drops tables or columns.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
DROP TABLE [dbo].[app_ScGone];
COMMIT TRANSACTION;
