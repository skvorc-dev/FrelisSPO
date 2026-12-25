-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
CREATE TABLE [dbo].[app_SrSource] ([CompanyId] uniqueidentifier NOT NULL, [Id] int NOT NULL, [Name] nvarchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL, [Target] int NULL, CONSTRAINT [pk_app_SrSource] PRIMARY KEY CLUSTERED ([Id]), CONSTRAINT [ux_app_SrSource_CompanyId_Id] UNIQUE ([CompanyId], [Id]));
CREATE INDEX [ix_app_SrSource_Target] ON [dbo].[app_SrSource] ([Target]);
COMMIT TRANSACTION;
