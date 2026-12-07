-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
CREATE TABLE [dbo].[app_Order] ([Id] uniqueidentifier NOT NULL, [Select] nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL, CONSTRAINT [pk_app_Order] PRIMARY KEY CLUSTERED ([Id]));
COMMIT TRANSACTION;
