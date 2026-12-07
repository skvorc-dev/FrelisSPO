-- FrankenSPO migration script: stream 'app', version 1, 'Initial', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
CREATE TABLE [dbo].[app_ScShelf] ([Id] uniqueidentifier NOT NULL, [Name] nvarchar(40) COLLATE Latin1_General_100_BIN2 NOT NULL, CONSTRAINT [pk_app_ScShelf] PRIMARY KEY CLUSTERED ([Id]));
CREATE TABLE [dbo].[app_ScNote] ([Id] uniqueidentifier NOT NULL, [Code] nvarchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL, [Memo] nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL, [Body] nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL, [Rank] int NULL, [Shelf] uniqueidentifier NULL, CONSTRAINT [pk_app_ScNote] PRIMARY KEY CLUSTERED ([Id]));
CREATE TABLE [dbo].[app_Order] ([Id] uniqueidentifier NOT NULL, [Select] nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL, CONSTRAINT [pk_app_Order] PRIMARY KEY CLUSTERED ([Id]));
CREATE INDEX [ix_app_ScNote_Shelf] ON [dbo].[app_ScNote] ([Shelf]);
CREATE INDEX [ix_app_ScNote_Code] ON [dbo].[app_ScNote] ([Code]);
ALTER TABLE [dbo].[app_ScNote] ADD CONSTRAINT [fk_app_ScNote_Shelf] FOREIGN KEY ([Shelf]) REFERENCES [dbo].[app_ScShelf] ([Id]);
COMMIT TRANSACTION;
