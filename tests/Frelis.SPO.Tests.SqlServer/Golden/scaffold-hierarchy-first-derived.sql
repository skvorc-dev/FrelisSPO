-- FrankenSPO migration script: stream 'app', version 2, 'Change', for SQL Server.
-- Scaffolded from the model for review. It writes no row to the migration history: Migrate records the migration when it applies it.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SET LOCK_TIMEOUT 5000;
ALTER TABLE [dbo].[app_HmNote] ADD [spo_type] uniqueidentifier NOT NULL CONSTRAINT [df_app_HmNote_spo_type] DEFAULT CONVERT(uniqueidentifier, '01f7e5d4-c3b2-618a-4f50-4a7b8c102d3e');
ALTER TABLE [dbo].[app_HmNote] ADD [Level] int NULL;
CREATE INDEX [ix_app_HmNote_spo_type] ON [dbo].[app_HmNote] ([spo_type]);
COMMIT TRANSACTION;
