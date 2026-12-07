MERGE INTO [dbo].[spo_sequence] AS t USING (SELECT [TenantId], [entity_id], [field_no], [series_key], MAX([next_value]) AS [next_value] FROM [dbo].[spo_sequence] WHERE [entity_id] IN (CONVERT(uniqueidentifier, '045d4b3a-2f1d-0e8c-4f6a-7a1c3e502b4d')) AND [CompanyId] <> CONVERT(uniqueidentifier, '00000000-0000-0000-0000-000000000000') GROUP BY [TenantId], [entity_id], [field_no], [series_key]) AS s ON t.[CompanyId] = CONVERT(uniqueidentifier, '00000000-0000-0000-0000-000000000000') AND t.[TenantId] = s.[TenantId] AND t.[entity_id] = s.[entity_id] AND t.[field_no] = s.[field_no] AND t.[series_key] = s.[series_key] WHEN MATCHED AND s.[next_value] > t.[next_value] THEN UPDATE SET [next_value] = s.[next_value] WHEN NOT MATCHED THEN INSERT ([TenantId], [CompanyId], [entity_id], [field_no], [series_key], [next_value]) VALUES (s.[TenantId], CONVERT(uniqueidentifier, '00000000-0000-0000-0000-000000000000'), s.[entity_id], s.[field_no], s.[series_key], s.[next_value]);
DELETE FROM [dbo].[spo_sequence] WHERE [entity_id] IN (CONVERT(uniqueidentifier, '045d4b3a-2f1d-0e8c-4f6a-7a1c3e502b4d')) AND [CompanyId] <> CONVERT(uniqueidentifier, '00000000-0000-0000-0000-000000000000')
ALTER TABLE [dbo].[CoCustomer] DROP CONSTRAINT [fk_CoCustomer_TenantId_CompanyId_Parent]
ALTER TABLE [dbo].[CoOrder] DROP CONSTRAINT [fk_CoOrder_TenantId_CompanyId_Customer]
ALTER TABLE [dbo].[CoCustomerTags] DROP CONSTRAINT [fk_CoCustomerTags_TenantId_CompanyId_CoCustomer]
ALTER TABLE [dbo].[CoCustomerTags] DROP CONSTRAINT [fk_CoCustomerTags_TenantId_CompanyId_CoTag]
DROP INDEX [ix_CoCustomer_TenantId_CompanyId_Parent] ON [dbo].[CoCustomer]
DROP INDEX [ux_CoCustomer_TenantId_CompanyId_Code] ON [dbo].[CoCustomer]
ALTER TABLE [dbo].[CoCustomer] DROP CONSTRAINT [ux_CoCustomer_TenantId_CompanyId_Id]
ALTER TABLE [dbo].[CoTag] DROP CONSTRAINT [ux_CoTag_TenantId_CompanyId_Id]
DROP INDEX [ix_CoOrder_TenantId_CompanyId_Customer] ON [dbo].[CoOrder]
DROP INDEX [ux_CoOrder_TenantId_CompanyId_Number] ON [dbo].[CoOrder]
ALTER TABLE [dbo].[CoOrder] DROP CONSTRAINT [ux_CoOrder_TenantId_CompanyId_Id]
DROP INDEX [ux_CoBranch_TenantId_CompanyId_Country] ON [dbo].[CoBranch]
ALTER TABLE [dbo].[CoBranch] DROP CONSTRAINT [ux_CoBranch_TenantId_CompanyId_Id]
DROP INDEX [ix_CoCustomerTags_TenantId_CompanyId_CoTag] ON [dbo].[CoCustomerTags]
ALTER TABLE [dbo].[CoCustomerTags] DROP CONSTRAINT [pk_CoCustomerTags]
ALTER TABLE [dbo].[CoCustomer] DROP CONSTRAINT IF EXISTS [df_CoCustomer_CompanyId]
ALTER TABLE [dbo].[CoCustomer] DROP COLUMN [CompanyId]
ALTER TABLE [dbo].[CoTag] DROP CONSTRAINT IF EXISTS [df_CoTag_CompanyId]
ALTER TABLE [dbo].[CoTag] DROP COLUMN [CompanyId]
ALTER TABLE [dbo].[CoOrder] DROP CONSTRAINT IF EXISTS [df_CoOrder_CompanyId]
ALTER TABLE [dbo].[CoOrder] DROP COLUMN [CompanyId]
ALTER TABLE [dbo].[CoBranch] DROP CONSTRAINT IF EXISTS [df_CoBranch_CompanyId]
ALTER TABLE [dbo].[CoBranch] DROP COLUMN [CompanyId]
ALTER TABLE [dbo].[CoCustomerTags] DROP CONSTRAINT IF EXISTS [df_CoCustomerTags_CompanyId]
ALTER TABLE [dbo].[CoCustomerTags] DROP COLUMN [CompanyId]
CREATE NONCLUSTERED INDEX [ix_CoCustomer_TenantId_Parent] ON [dbo].[CoCustomer] ([TenantId], [Parent])
CREATE UNIQUE NONCLUSTERED INDEX [ux_CoCustomer_TenantId_Code] ON [dbo].[CoCustomer] ([TenantId], [Code])
CREATE NONCLUSTERED INDEX [ix_CoOrder_TenantId_Customer] ON [dbo].[CoOrder] ([TenantId], [Customer])
CREATE UNIQUE NONCLUSTERED INDEX [ux_CoOrder_TenantId_Number] ON [dbo].[CoOrder] ([TenantId], [Number])
CREATE UNIQUE NONCLUSTERED INDEX [ux_CoBranch_TenantId_Country] ON [dbo].[CoBranch] ([TenantId], [Country]) WHERE ([Country] IS NOT NULL)
ALTER TABLE [dbo].[CoCustomerTags] ADD CONSTRAINT [pk_CoCustomerTags] PRIMARY KEY CLUSTERED ([TenantId], [CoCustomer], [CoTag])
CREATE NONCLUSTERED INDEX [ix_CoCustomerTags_TenantId_CoTag] ON [dbo].[CoCustomerTags] ([TenantId], [CoTag])
ALTER TABLE [dbo].[CoCustomer] ADD CONSTRAINT [fk_CoCustomer_TenantId_Parent] FOREIGN KEY ([TenantId], [Parent]) REFERENCES [dbo].[CoCustomer] ([TenantId], [Id])
ALTER TABLE [dbo].[CoOrder] ADD CONSTRAINT [fk_CoOrder_TenantId_Customer] FOREIGN KEY ([TenantId], [Customer]) REFERENCES [dbo].[CoCustomer] ([TenantId], [Id])
ALTER TABLE [dbo].[CoCustomerTags] ADD CONSTRAINT [fk_CoCustomerTags_TenantId_CoCustomer] FOREIGN KEY ([TenantId], [CoCustomer]) REFERENCES [dbo].[CoCustomer] ([TenantId], [Id])
ALTER TABLE [dbo].[CoCustomerTags] ADD CONSTRAINT [fk_CoCustomerTags_TenantId_CoTag] FOREIGN KEY ([TenantId], [CoTag]) REFERENCES [dbo].[CoTag] ([TenantId], [Id])
