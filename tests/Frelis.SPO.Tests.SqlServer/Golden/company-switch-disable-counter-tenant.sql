ALTER TABLE [dbo].[spo_sequence] DROP CONSTRAINT [pk_spo_sequence]
ALTER TABLE [dbo].[spo_sequence] DROP CONSTRAINT IF EXISTS [df_spo_sequence_CompanyId]
ALTER TABLE [dbo].[spo_sequence] DROP COLUMN [CompanyId]
ALTER TABLE [dbo].[spo_sequence] ALTER COLUMN [series_key] nvarchar(432) COLLATE Latin1_General_100_BIN2 NOT NULL
ALTER TABLE [dbo].[spo_sequence] ADD CONSTRAINT [pk_spo_sequence] PRIMARY KEY CLUSTERED ([TenantId], [entity_id], [field_no], [series_key])
