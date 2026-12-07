ALTER TABLE [dbo].[spo_sequence] DROP CONSTRAINT [pk_spo_sequence]
ALTER TABLE [dbo].[spo_sequence] ADD [CompanyId] uniqueidentifier NOT NULL CONSTRAINT [df_spo_sequence_CompanyId] DEFAULT CONVERT(uniqueidentifier, '00000000-0000-0000-0000-000000000000')
ALTER TABLE [dbo].[spo_sequence] DROP CONSTRAINT [df_spo_sequence_CompanyId]
ALTER TABLE [dbo].[spo_sequence] ALTER COLUMN [series_key] nvarchar(424) COLLATE Latin1_General_100_BIN2 NOT NULL
ALTER TABLE [dbo].[spo_sequence] ADD CONSTRAINT [pk_spo_sequence] PRIMARY KEY CLUSTERED ([TenantId], [CompanyId], [entity_id], [field_no], [series_key])
