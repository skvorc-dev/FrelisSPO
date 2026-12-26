SELECT [Id], [Email] FROM [dbo].[Contact] WHERE [TenantId] = @p0 AND (([Id] IS NOT DISTINCT FROM @p1)) ORDER BY [TenantId] ASC, [Id] ASC OFFSET @p2 ROWS FETCH NEXT @p3 ROWS ONLY
