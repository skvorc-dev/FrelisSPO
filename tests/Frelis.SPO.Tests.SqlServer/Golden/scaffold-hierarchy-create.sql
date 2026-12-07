-- FrankenSPO migration script: stream 'app', version 1, 'Initial', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
CREATE TABLE [dbo].[app_HdDocument] ([Id] uniqueidentifier NOT NULL, [CreatedAt] datetime2(6) NOT NULL, [ModifiedAt] datetime2(6) NOT NULL, [IsDeleted] bit NOT NULL, [DeletedAt] datetime2(6) NULL, [Version] bigint NOT NULL, [CreatedBy] nvarchar(250) COLLATE Latin1_General_100_BIN2 NULL, [ModifiedBy] nvarchar(250) COLLATE Latin1_General_100_BIN2 NULL, [DeletedBy] nvarchar(250) COLLATE Latin1_General_100_BIN2 NULL, [spo_type] uniqueidentifier NOT NULL, [Number] nvarchar(40) COLLATE Latin1_General_100_BIN2 NOT NULL, [Total] int NULL, CONSTRAINT [pk_app_HdDocument] PRIMARY KEY CLUSTERED ([Id]));
CREATE TABLE [dbo].[app_HdCreditNote] ([Id] uniqueidentifier NOT NULL, [Reason] nvarchar(40) COLLATE Latin1_General_100_BIN2 NOT NULL, [Share] int NULL, CONSTRAINT [pk_app_HdCreditNote] PRIMARY KEY CLUSTERED ([Id]));
CREATE TABLE [dbo].[app_HdMemo] ([Id] uniqueidentifier NOT NULL, [Text] nvarchar(40) COLLATE Latin1_General_100_BIN2 NOT NULL, CONSTRAINT [pk_app_HdMemo] PRIMARY KEY CLUSTERED ([Id]));
CREATE INDEX [ix_app_HdDocument_spo_type] ON [dbo].[app_HdDocument] ([spo_type]);
ALTER TABLE [dbo].[app_HdCreditNote] ADD CONSTRAINT [fk_app_HdCreditNote_Id] FOREIGN KEY ([Id]) REFERENCES [dbo].[app_HdDocument] ([Id]);
COMMIT TRANSACTION;
