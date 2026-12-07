-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
DROP INDEX [ix_app_ScNote_Code] ON [dbo].[app_ScNote];
ALTER TABLE [dbo].[app_ScNote] ALTER COLUMN [Code] nvarchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL;
CREATE INDEX [ix_app_ScNote_Code] ON [dbo].[app_ScNote] ([Code]);
COMMIT TRANSACTION;
