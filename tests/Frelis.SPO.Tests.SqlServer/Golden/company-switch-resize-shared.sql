ALTER TABLE [dbo].[CoChild] DROP CONSTRAINT [fk_CoChild_Shared]
DROP INDEX [ix_CoChild_Shared] ON [dbo].[CoChild]
ALTER TABLE [dbo].[CoShared] DROP CONSTRAINT [pk_CoShared]
ALTER TABLE [dbo].[CoShared] ALTER COLUMN [Id] nvarchar(442) COLLATE Latin1_General_100_BIN2 NOT NULL
ALTER TABLE [dbo].[CoChild] ALTER COLUMN [Shared] nvarchar(442) COLLATE Latin1_General_100_BIN2 NULL
ALTER TABLE [dbo].[CoShared] ADD CONSTRAINT [pk_CoShared] PRIMARY KEY CLUSTERED ([Id])
CREATE NONCLUSTERED INDEX [ix_CoChild_Shared] ON [dbo].[CoChild] ([Shared])
ALTER TABLE [dbo].[CoChild] ADD CONSTRAINT [fk_CoChild_Shared] FOREIGN KEY ([Shared]) REFERENCES [dbo].[CoShared] ([Id])
