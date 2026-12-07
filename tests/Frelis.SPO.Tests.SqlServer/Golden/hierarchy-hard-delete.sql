DELETE FROM [dbo].[HsCreditNote] WHERE [Id] = @p0;
DELETE FROM [dbo].[HsDocument] WHERE [Id] = @p0 AND [Version] = @p1
