-- FrankenSPO migration script: stream 'app', version 1, 'Identity', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
CREATE TABLE [dbo].[DkEntry] ([Id] bigint IDENTITY(1,1) NOT NULL, [Name] nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL, CONSTRAINT [pk_DkEntry] PRIMARY KEY CLUSTERED ([Id]));
COMMIT TRANSACTION;
