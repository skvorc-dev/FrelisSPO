UPDATE [dbo].[Contact] SET [Email] = @p0 WHERE [TenantId] = @p1 AND ((([Id] IS NOT DISTINCT FROM @p2) AND ([Email] IS NOT NULL AND [Email] = @p3 AND DATALENGTH([Email]) = DATALENGTH(@p3))))
