-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
ALTER TABLE [dbo].[app_ScNote] ADD [Shelf] uniqueidentifier NULL CONSTRAINT [fk_app_ScNote_Shelf] FOREIGN KEY REFERENCES [dbo].[app_ScShelf] ([Id]);
CREATE INDEX [ix_app_ScNote_Shelf] ON [dbo].[app_ScNote] ([Shelf]);
COMMIT TRANSACTION;
