UPDATE [dbo].[HsDocument] SET [ModifiedAt] = @p0, [Version] = @p1 WHERE [Id] = @p2 AND [Version] = @p3;
UPDATE [dbo].[HsCreditNote] SET [Share] = @p0 WHERE [Id] = @p1
