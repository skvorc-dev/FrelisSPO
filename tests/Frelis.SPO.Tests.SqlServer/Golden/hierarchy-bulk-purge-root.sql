DELETE FROM [dbo].[HsCreditNote] WHERE ([Id] IN (SELECT [h].[Id] FROM [dbo].[HsDocument] AS [h] WHERE ([h].[IsDeleted] IS NOT DISTINCT FROM @p0)));
DELETE FROM [dbo].[HsDocument] WHERE ([IsDeleted] IS NOT DISTINCT FROM @p0)
